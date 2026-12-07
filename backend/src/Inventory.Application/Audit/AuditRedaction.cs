using System.Text.Json;
using System.Text.Json.Nodes;

namespace Inventory.Application.Audit;

public sealed record AuditReference(string Type, Guid Id);

/// <summary>A withheld value. The stored record keeps it; the API only states where and why it was withheld.</summary>
public sealed record AuditRedactionNote(string Path, string Reason);

/// <summary>Business snapshots are the recorded JSON object or array, with sensitive keys removed at any depth.</summary>
public sealed record BusinessAuditDetails(JsonNode? Before, JsonNode? After, IReadOnlyList<AuditReference> RelatedReferences,
    IReadOnlyList<AuditRedactionNote> Redactions);

public sealed record AccountAuthorizationSnapshot(bool IsActive, IReadOnlyList<string> RoleCodes);

public sealed record SecurityAuditDetails(AccountAuthorizationSnapshot? Before, AccountAuthorizationSnapshot? After,
    string? ApprovalReference, IReadOnlyList<AuditRedactionNote> Redactions);

/// <summary>
/// Converts stored audit JSON into API details. Security details use a closed allowlist; business snapshots keep
/// their recorded fields except credential-like or contact keys. Every withheld value is reported, never silently dropped.
/// </summary>
public static class AuditRedaction
{
    public const string Sensitive = "sensitive";
    public const string Unrecognized = "unrecognized";
    public const string Unreadable = "unreadable";

    private const int MaximumDepth = 32;
    private static readonly JsonDocumentOptions Parsing = new() { MaxDepth = MaximumDepth };
    private static readonly JsonNodeOptions Nodes = new() { PropertyNameCaseInsensitive = false };

    // Matched against lower-case key names with separators removed.
    private static readonly string[] SensitiveFragments =
        ["password", "secret", "token", "ticket", "cookie", "securitystamp", "concurrencystamp", "recovery",
         "apikey", "privatekey", "credential", "authenticator", "sessionkey"];
    private static readonly HashSet<string> SensitiveKeys = new(StringComparer.Ordinal)
        { "otp", "totp", "otpcode", "phone", "phonenumber", "email", "emailaddress", "contactname", "address" };
    // Job closure review tokens are SHA-256 fingerprints of the reviewed job state, not credentials.
    private static readonly HashSet<string> StateFingerprints = new(StringComparer.Ordinal)
        { "reviewtoken", "reviewedstatetoken" };

    public static BusinessAuditDetails ForBusiness(string? before, string? after, string? related)
    {
        var notes = new List<AuditRedactionNote>();
        var references = new List<AuditReference>();
        if (Parse(related, "relatedReferences", notes) is { } node)
        {
            if (node is JsonArray items)
            {
                for (var index = 0; index < items.Count; index++)
                {
                    if (items[index] is JsonObject item && ReadString(item, "type") is { Length: > 0 and <= 64 } type
                        && ReadString(item, "id") is { } id && Guid.TryParseExact(id, "D", out var key))
                        references.Add(new AuditReference(type, key));
                    else
                        notes.Add(new($"relatedReferences[{index}]", Unrecognized));
                }
            }
            else notes.Add(new("relatedReferences", Unrecognized));
        }

        return new BusinessAuditDetails(Snapshot(before, "before", notes), Snapshot(after, "after", notes), references, notes);
    }

    public static SecurityAuditDetails ForSecurity(string? before, string? after, string? related)
    {
        var notes = new List<AuditRedactionNote>();
        string? approval = null;
        if (Parse(related, "related", notes) is { } node)
        {
            if (node is JsonObject refs)
            {
                foreach (var (key, value) in refs)
                {
                    if (key == "approvalReference" && value is JsonValue text && text.TryGetValue<string>(out var reference)
                        && reference.Length is > 0 and <= 128 && !reference.Any(char.IsControl))
                        approval = reference;
                    else notes.Add(new($"related.{key}", IsSensitive(key) ? Sensitive : Unrecognized));
                }
            }
            else notes.Add(new("related", Unrecognized));
        }

        return new SecurityAuditDetails(Account(before, "before", notes), Account(after, "after", notes), approval, notes);
    }

    public static bool IsSensitive(string key)
    {
        var normalized = new string(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (StateFingerprints.Contains(normalized)) return false;
        return SensitiveKeys.Contains(normalized) || SensitiveFragments.Any(fragment => normalized.Contains(fragment, StringComparison.Ordinal));
    }

    private static JsonNode? Snapshot(string? json, string path, List<AuditRedactionNote> notes)
    {
        if (Parse(json, path, notes) is not { } node) return null;
        // Commands record objects or arrays (such as per-material positions); a bare value has no reviewed shape.
        if (node is not (JsonObject or JsonArray))
        {
            notes.Add(new(path, Unrecognized));
            return null;
        }

        Strip(node, path, notes);
        return node;
    }

    private static void Strip(JsonNode node, string path, List<AuditRedactionNote> notes)
    {
        switch (node)
        {
            case JsonObject value:
                foreach (var key in value.Select(property => property.Key).ToArray())
                {
                    var child = $"{path}.{key}";
                    if (IsSensitive(key))
                    {
                        value.Remove(key);
                        notes.Add(new(child, Sensitive));
                    }
                    else if (value[key] is { } nested) Strip(nested, child, notes);
                }
                break;
            case JsonArray items:
                for (var index = 0; index < items.Count; index++)
                    if (items[index] is { } item) Strip(item, $"{path}[{index}]", notes);
                break;
        }
    }

    private static AccountAuthorizationSnapshot? Account(string? json, string path, List<AuditRedactionNote> notes)
    {
        if (Parse(json, path, notes) is not { } node) return null;
        if (node is not JsonObject value)
        {
            notes.Add(new(path, Unrecognized));
            return null;
        }

        bool? active = null;
        List<string>? roles = null;
        foreach (var (key, field) in value)
        {
            if (key == "isActive" && field is JsonValue flag && flag.TryGetValue<bool>(out var parsed)) active = parsed;
            else if (key == "roleCodes" && field is JsonArray codes && codes.All(IsRoleCode))
                roles = codes.Select(code => code!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
            else notes.Add(new($"{path}.{key}", IsSensitive(key) ? Sensitive : Unrecognized));
        }

        if (active is { } isActive && roles is not null) return new AccountAuthorizationSnapshot(isActive, roles);
        notes.Add(new(path, Unrecognized));
        return null;
    }

    private static bool IsRoleCode(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var code) && code.Length is > 0 and <= 64
        && code.All(character => character is >= 'A' and <= 'Z' or '_');

    private static JsonNode? Parse(string? json, string path, List<AuditRedactionNote> notes)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonNode.Parse(json, Nodes, Parsing);
        }
        catch (JsonException)
        {
            notes.Add(new(path, Unreadable));
            return null;
        }
    }

    private static string? ReadString(JsonObject value, string key) =>
        value[key] is JsonValue text && text.TryGetValue<string>(out var result) ? result : null;
}
