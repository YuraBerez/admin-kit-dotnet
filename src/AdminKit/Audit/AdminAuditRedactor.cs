using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AdminKit.Audit;

/// <summary>
/// Turns the <c>before</c> and <c>after</c> values of an audit entry into redacted JSON (threat
/// T10): a member with <see cref="AdminAuditRedactAttribute"/> and a member or key with a secret
/// name become <c>***</c>, bytes become <c>[bytes]</c>, deep nodes become <c>[depth]</c>, and a value
/// larger than 16 KB is replaced by its size. String values are not scanned.
/// </summary>
internal static class AdminAuditRedactor
{
    public const string Redacted = "***";
    public const string Bytes = "[bytes]";
    public const string TooDeep = "[depth]";

    /// <summary>The deepest node that is kept; the root is at depth 1.</summary>
    public const int MaxDepth = 8;

    /// <summary>The largest stored JSON text in UTF-8 bytes.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>
    /// A normalized member name or key (lower case, without <c>_</c>, <c>-</c> and spaces) that
    /// contains one of these is redacted. False positives are accepted.
    /// </summary>
    internal static readonly IReadOnlyList<string> SecretNames =
    [
        "password", "passwd", "passphrase", "pwd", "jwt", "secret", "token", "apikey", "privatekey", "accesskey",
        "signingkey", "encryptionkey", "hash", "salt", "otp", "recovery", "credential", "connectionstring",
        "authorization", "cookie", "nonce", "pincode",
    ];

    /// <summary>
    /// A normalized name that ends with one of these is redacted too. Only as a suffix: inside a
    /// word they match neutral names (<c>shipping</c>, <c>mapping</c>).
    /// </summary>
    internal static readonly IReadOnlyList<string> SecretSuffixes = ["pin"];

    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        MaxDepth = 64,
        Converters = { new JsonStringEnumConverter(), new BytesConverter<byte[]>(), new BytesConverter<ReadOnlyMemory<byte>>(), new BytesConverter<Memory<byte>>() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RedactMarkedMembers } },
    };

    /// <summary>The redacted JSON text of <paramref name="value"/>, or null for null.</summary>
    /// <param name="value">The value to store.</param>
    /// <param name="error">The serialization error, or null. The JSON then holds only its type name.</param>
    public static string? ToJson(object? value, out Exception? error)
    {
        error = null;
        if (value is null)
        {
            return null;
        }

        JsonNode? node;
        try
        {
            node = Redact(JsonSerializer.SerializeToNode(value, value.GetType(), Options), 1);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;

            // The message is not stored: it can hold data.
            return new JsonObject { ["_error"] = error.GetType().Name }.ToJsonString();
        }

        var json = node?.ToJsonString() ?? "null";
        var bytes = Encoding.UTF8.GetByteCount(json);
        return bytes > MaxBytes ? new JsonObject { ["_truncated"] = true, ["bytes"] = bytes }.ToJsonString() : json;
    }

    /// <summary>True when the normalized name contains a secret name.</summary>
    public static bool IsSecretName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var normalized = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c is not ('_' or '-' or ' '))
            {
                normalized.Append(char.ToLowerInvariant(c));
            }
        }

        var text = normalized.ToString();
        return SecretNames.Any(s => text.Contains(s, StringComparison.Ordinal))
            || SecretSuffixes.Any(s => text.EndsWith(s, StringComparison.Ordinal));
    }

    private static JsonNode? Redact(JsonNode? node, int depth)
    {
        if (node is null)
        {
            return null;
        }

        if (depth > MaxDepth)
        {
            return JsonValue.Create(TooDeep);
        }

        switch (node)
        {
            case JsonObject obj:
                var copy = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    copy[key] = IsSecretName(key) ? JsonValue.Create(Redacted) : Redact(value, depth + 1);
                }

                return copy;
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array)
                {
                    items.Add(Redact(item, depth + 1));
                }

                return items;
            default:
                return node.DeepClone();
        }
    }

    // A marked member, or a member whose C# name is a secret name (also when [JsonPropertyName] gives
    // it a neutral JSON name), is replaced by a string member with the same JSON name, so its getter
    // never runs. The JSON names are checked again on the node tree.
    private static void RedactMarkedMembers(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        for (var i = 0; i < info.Properties.Count; i++)
        {
            var property = info.Properties[i];
            var member = property.AttributeProvider as MemberInfo;
            if (property.AttributeProvider?.IsDefined(typeof(AdminAuditRedactAttribute), inherit: true) == true
                || (member is not null && IsSecretName(member.Name)))
            {
                var redacted = info.CreateJsonPropertyInfo(typeof(string), property.Name);
                redacted.Get = _ => Redacted;
                info.Properties[i] = redacted;
            }
        }
    }

    private sealed class BytesConverter<T> : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("The audit redactor only writes.");

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            ArgumentNullException.ThrowIfNull(writer);
            writer.WriteStringValue(Bytes);
        }
    }
}
