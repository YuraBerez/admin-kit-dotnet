using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AdminKit.FeatureFlags;

/// <summary>
/// Builds the body of the client endpoint (plan 9): the declared keys marked <c>Public</c> and the
/// dynamic keys with <c>public: true</c>, by their full keys, as <c>{ "values": { ... } }</c>. The values
/// come from the <see cref="IConfiguration"/> of the process (so the bound of plan 4.4 applies), else the
/// code default of a declared key. A key with no value, or with a value that does not parse, is left out
/// and logged once. No description, source, admin or time goes out.
/// </summary>
internal sealed partial class RemoteConfigBody(FlagsSettings settings, FlagsConfiguration configuration, FlagsPoller poller, ILogger<RemoteConfigBody> logger)
{
    private readonly HashSet<string> _logged = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public byte[] Build()
    {
        var entries = new SortedDictionary<string, FlagDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in settings.Declarations.Where(d => d.Public))
        {
            entries[declaration.Key] = declaration;
        }

        foreach (var row in poller.Last?.Dynamic.Values ?? [])
        {
            if (row.Schema is { Public: true } && row.Declaration is { } dynamic)
            {
                entries[dynamic.Key] = dynamic;
            }
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("values");
            foreach (var (key, declaration) in entries)
            {
                var value = configuration.Configuration[key] ?? declaration.Default;
                if (value is null || !FlagValues.TryParse(declaration, value, out var canonical, out _))
                {
                    if (value is not null)
                    {
                        LogOnce(key);
                    }

                    continue;
                }

                WriteValue(writer, key, declaration.Type, canonical);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    private static void WriteValue(Utf8JsonWriter writer, string key, FlagValueType type, string canonical)
    {
        switch (type)
        {
            case FlagValueType.Bool:
                writer.WriteBoolean(key, canonical == "true");
                break;
            case FlagValueType.Integer:
                writer.WriteNumber(key, long.Parse(canonical, CultureInfo.InvariantCulture));
                break;
            case FlagValueType.Number:
                writer.WriteNumber(key, decimal.Parse(canonical, CultureInfo.InvariantCulture));
                break;
            case FlagValueType.Json:
                writer.WritePropertyName(key);
                using (var document = JsonDocument.Parse(canonical))
                {
                    document.RootElement.WriteTo(writer);
                }

                break;
            default:
                writer.WriteString(key, canonical);
                break;
        }
    }

    private void LogOnce(string key)
    {
        lock (_gate)
        {
            if (!_logged.Add(key))
            {
                return;
            }
        }

        LogSkipped(logger, key);
    }

    [LoggerMessage(EventId = 60, Level = LogLevel.Warning, Message = "AdminKit remote config: the key {Key} has a value that does not parse as its type, so the endpoint leaves it out.")]
    private static partial void LogSkipped(ILogger logger, string key);
}
