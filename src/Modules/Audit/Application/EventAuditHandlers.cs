using BankOps.Shared.Contracts.Audit;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Audit.Application;

/// <summary>
/// TUM integration event'leri otomatik olarak audit'e yazar.
/// <para>
/// Acik generic olarak kaydedilir (<c>typeof(INotificationHandler&lt;&gt;)</c>); .NET'in DI
/// konteyneri generic kisitlari degerlendirdigi icin bu handler yalnizca
/// <see cref="IIntegrationEvent"/> tureyen bildirimler icin devreye girer.
/// </para>
/// <para>
/// Kazanc: yeni bir modul yeni bir integration event yayinladiginda audit kaydi
/// KENDILIGINDEN olusur — kimsenin "audit'e eklemeyi unuttuk" deme sansi yoktur.
/// </para>
/// </summary>
internal sealed class IntegrationEventAuditHandler<TEvent>(
    IAuditRecorder auditRecorder,
    ICurrentUser currentUser,
    ILogger<IntegrationEventAuditHandler<TEvent>> logger)
    : INotificationHandler<TEvent>
    where TEvent : IIntegrationEvent
{
    public async Task Handle(TEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            await auditRecorder.RecordAsync(new AuditEntry
            {
                Module = notification.SourceModule,
                Category = AuditCategory.DomainEvent,
                EventType = $"{notification.SourceModule}.{typeof(TEvent).Name.Replace("IntegrationEvent", string.Empty)}",
                OccurredAtUtc = notification.OccurredAtUtc,
                UserId = currentUser.IsAuthenticated ? currentUser.UserId : null,
                UserName = currentUser.IsAuthenticated ? currentUser.UserName : null,
                Role = currentUser.IsAuthenticated ? currentUser.Role : null,
                BranchId = currentUser.BranchId,
                EntityType = typeof(TEvent).Name,
                EntityId = notification.EventId.ToString(),
                DataJson = BankOpsJson.Serialize(notification),
                CorrelationId = currentUser.CorrelationId,
                IpAddress = currentUser.IpAddress,
                Summary = typeof(TEvent).Name
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            // Audit yazimi is akisini DURDURMAZ; aksi halde denetim altyapisindaki bir sorun
            // banka operasyonunu kilitlerdi. Kayip kayit ise ayri bir alarm konusudur.
            logger.LogError(ex, "Audit kaydı yazılamadı: {EventType}", typeof(TEvent).Name);
        }
    }
}

/// <summary>
/// Modul ICI domain event'leri audit'e yazar. Integration event'lerden ayri tutulur cunku
/// bunlar modulun ic hikayesidir (ornegin kredi durum gecisleri).
/// </summary>
internal sealed class DomainEventAuditHandler<TEvent>(
    IAuditRecorder auditRecorder,
    ICurrentUser currentUser,
    ILogger<DomainEventAuditHandler<TEvent>> logger)
    : INotificationHandler<TEvent>
    where TEvent : IDomainEvent
{
    public async Task Handle(TEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            var module = InferModule(typeof(TEvent).Namespace);

            await auditRecorder.RecordAsync(new AuditEntry
            {
                Module = module,
                Category = AuditCategory.DomainEvent,
                EventType = $"{module}.{typeof(TEvent).Name.Replace("DomainEvent", string.Empty)}",
                OccurredAtUtc = notification.OccurredAtUtc,
                UserId = currentUser.IsAuthenticated ? currentUser.UserId : null,
                UserName = currentUser.IsAuthenticated ? currentUser.UserName : null,
                Role = currentUser.IsAuthenticated ? currentUser.Role : null,
                BranchId = currentUser.BranchId,
                EntityType = typeof(TEvent).Name,
                EntityId = notification.EventId.ToString(),
                DataJson = BankOpsJson.Serialize(notification),
                CorrelationId = currentUser.CorrelationId,
                IpAddress = currentUser.IpAddress,
                Summary = typeof(TEvent).Name
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Audit kaydı yazılamadı: {EventType}", typeof(TEvent).Name);
        }
    }

    /// <summary><c>BankOps.Modules.Loan.Domain.Events</c> -> <c>Loan</c>.</summary>
    private static string InferModule(string? @namespace)
    {
        if (string.IsNullOrEmpty(@namespace)) return "Unknown";

        var parts = @namespace.Split('.');
        var index = Array.IndexOf(parts, "Modules");

        return index >= 0 && index + 1 < parts.Length ? parts[index + 1] : "Unknown";
    }
}
