using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Inventory.Application.Transactions;

public static class OperationFingerprint
{
    public const short Version = 1;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Payloads contain validated semantic values, including explicit defaults and typed dates, UUIDs and decimals.
    // Dynamic defaults such as the current business date are resolved only after a new receipt has been claimed.
    public static string Compute(string action, Guid? targetId, object payload)
    {
        var input = JsonSerializer.SerializeToElement(new { action, apiVersion = "v1", targetId, payload }, Json);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(input, writer);
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var value in element.EnumerateArray())
                {
                    Write(value, writer);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetDecimal().ToString("G29", CultureInfo.InvariantCulture));
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }
}
