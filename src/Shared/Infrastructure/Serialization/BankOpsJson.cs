using System.Text.Json;
using System.Text.Json.Serialization;

namespace BankOps.Shared.Infrastructure.Serialization;

/// <summary>
/// Approval payload'lari, audit DataJson ve API cikti serilestirmesi icin TEK ayar seti.
/// Onay motoru payload'i opak tasidigi icin consumer'in ayni ayarla deserialize etmesi sarttir.
/// </summary>
public static class BankOpsJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) =>
        string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}
