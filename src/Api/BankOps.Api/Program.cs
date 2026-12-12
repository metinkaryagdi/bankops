using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using Asp.Versioning;
using BankOps.Api.Infrastructure;
using BankOps.Modules.Approval;
using BankOps.Modules.Audit;
using BankOps.Modules.BatchOps;
using BankOps.Modules.Compliance;
using BankOps.Modules.Identity;
using BankOps.Modules.Ledger;
using BankOps.Modules.Loan;
using BankOps.Modules.Notification;
using BankOps.Shared.Infrastructure.Outbox;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Behaviors;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Modularity;
using FluentValidation;
using Serilog;

// -------------------------------------------------------------------------------------
// BankOps — Modular Monolith kompozisyon koku.
//
// Bu dosya, moduller hakkinda bilgi sahibi olan TEK yerdir. Moduller birbirini tanimaz;
// her biri IModule uzerinden kendi servislerini kaydeder. Bir modulu kaldirmak veya
// ayri bir servise tasimak, buradaki tek satirin silinmesiyle baslar.
// -------------------------------------------------------------------------------------

// KARAR NOTU — kultur: kullaniciya donen tum metinler (hata mesajlari, denetim ozetleri,
// gun sonu aciklamalari) Turkce; icerdikleri tutarlar da Turkce bicimde olmali
// ("4.321,00 TRY", "4,321.00 TRY" degil). Kultur atanmazsa bicim sunucunun isletim sistemi
// ayarina kalir ve ortamdan ortama degisirdi. Kalici veriye giden her yol (JSON, Npgsql,
// Marten, imlec kodlama) zaten InvariantCulture kullanir; bu ayar yalnizca gosterimi etkiler.
var turkishCulture = CultureInfo.GetCultureInfo("tr-TR");
CultureInfo.DefaultThreadCurrentCulture = turkishCulture;
CultureInfo.DefaultThreadCurrentUICulture = turkishCulture;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "BankOps"));

// --- Moduller ------------------------------------------------------------------------

var moduleRegistry = new ModuleRegistry()
    .Add(new IdentityModule())      // Once kimlik: auth semasi ve policy'ler burada kaydedilir.
    .Add(new LedgerModule())
    .Add(new ApprovalModule())
    .Add(new LoanModule())
    .Add(new ComplianceModule())
    .Add(new BatchOpsModule())
    .Add(new AuditModule())
    .Add(new NotificationModule());

builder.Services.AddSingleton(moduleRegistry);

var moduleAssemblies = moduleRegistry.Modules
    .Select(module => module.Assembly)
    .Distinct()
    .ToArray();

// --- Cross-cutting -------------------------------------------------------------------

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IClock, SystemClock>();
// Korelasyon kimligi is birimi (istek / job calismasi / outbox teslimi) basina SABIT kalir.
builder.Services.AddScoped<CorrelationContext>();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddScoped<DomainEventDispatchInterceptor>();

// Transactional outbox: IEventBus implementasyonunu saglar ve integration event'leri
// is verisiyle AYNI transaction'a yazar. Moduller bu kaydin varligini gormez.
builder.Services.AddBankOpsOutbox(builder.Configuration);

builder.Services.AddMediatR(configuration =>
{
    configuration.RegisterServicesFromAssemblies(moduleAssemblies);

    // Sira onemli: outbox bosaltma en disarida (tum transaction'lar kapandiktan sonra),
    // loglama ortada, dogrulama iceride (handler'dan hemen once).
    configuration.AddOpenBehavior(typeof(OutboxFlushBehavior<,>));
    configuration.AddOpenBehavior(typeof(LoggingBehavior<,>));
    configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
});

builder.Services.AddValidatorsFromAssemblies(moduleAssemblies, includeInternalTypes: true);

// --- Web -----------------------------------------------------------------------------

var mvcBuilder = builder.Services
    .AddControllers(options => options.Filters.Add<AuditActionFilter>())
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

// Controller'lar modul assembly'lerinde yasar; MVC'ye onlari nerede arayacagini soyluyoruz.
foreach (var assembly in moduleAssemblies)
{
    mvcBuilder.AddApplicationPart(assembly);
}

builder.Services
    .AddApiVersioning(options =>
    {
        options.DefaultApiVersion = new ApiVersion(1, 0);
        options.AssumeDefaultVersionWhenUnspecified = true;
        options.ReportApiVersions = true;
        options.ApiVersionReader = new UrlSegmentApiVersionReader();
    })
    .AddApiExplorer(options =>
    {
        options.GroupNameFormat = "'v'VVV";
        options.SubstituteApiVersionInUrl = true;
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddBankOpsSwagger();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Istek hizi siniri. Giris ucu ile para hareketi ucu AYNI limiti paylasmaz —
// gerekcesi RateLimitingExtensions icinde.
builder.Services.AddBankOpsRateLimiting(builder.Configuration);

builder.Services.AddHealthChecks();

const string FrontendCorsPolicy = "bankops-frontend";
var allowedOrigins = builder.Configuration.GetSection("BankOps:Cors:AllowedOrigins").Get<string[]>()
                     ?? ["http://localhost:5173", "http://localhost:4173"];

builder.Services.AddCors(options => options.AddPolicy(FrontendCorsPolicy, policy => policy
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials())); // SignalR icin gerekli.

// --- Modul servisleri ----------------------------------------------------------------

moduleRegistry.RegisterAll(builder.Services, builder.Configuration);

var app = builder.Build();

// --- Pipeline ------------------------------------------------------------------------

app.UseExceptionHandler();
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("CorrelationId", httpContext.TraceIdentifier);
        diagnosticContext.Set("UserName", httpContext.User.Identity?.Name ?? "anonymous");
    };
});

// Swagger gelistirmede daima acik; uretim profilinde YALNIZCA acikca istenirse.
// Docker compose'un `full` profili bir vitrin yigini oldugu icin bu bayragi kullanir —
// gercek bir kurulumda kapali kalir.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue("BankOps:EnableSwagger", false))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint($"/swagger/{ApiDocumentation.DocumentName}/swagger.json", "BankOps API v1");
        options.DocumentTitle = "BankOps API";
        options.DisplayRequestDuration();
    });
}

app.UseCors(FrontendCorsPolicy);
app.UseAuthentication();

// Sira onemli: kimlik dogrulamadan SONRA (sayac kullanici basina tutulabilsin),
// yetkilendirmeden ONCE (403 donecek bir istek bile kotayi harcamis olsun —
// aksi halde yetkisiz bir dongu sinirsizca calisirdi).
app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();
NotificationModule.MapHubs(app);
app.MapHealthChecks("/health").AllowAnonymous();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

// --- Baslangic: migration + seed -----------------------------------------------------

try
{
    // Outbox tablosu modullerden ONCE hazir olmali: modul seed'leri de olay yayinlar.
    await app.Services.InitializeBankOpsOutboxAsync(CancellationToken.None);

    Log.Information("Modüller başlatılıyor: {Modules}",
        string.Join(", ", moduleRegistry.Modules.Select(m => m.Name)));

    await moduleRegistry.InitializeAllAsync(app.Services, CancellationToken.None);

    Log.Information("Tüm modüller hazır.");
}
catch (Exception ex)
{
    Log.Fatal(ex,
        "Modül başlatma başarısız. PostgreSQL çalışıyor mu? " +
        "'docker compose up -d postgres' komutunu deneyin veya " +
        "ConnectionStrings:BankOps ayarını kontrol edin.");
    throw;
}

await app.RunAsync();

/// <summary>Entegrasyon testlerinin <c>WebApplicationFactory&lt;Program&gt;</c> ile baglanabilmesi icin.</summary>
public partial class Program
{
    private static readonly Assembly EntryAssembly = typeof(Program).Assembly;
}
