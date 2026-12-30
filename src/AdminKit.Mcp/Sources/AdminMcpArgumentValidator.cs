using System.Text;
using System.Text.Json;
using AdminKit.Mcp.Pipeline;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Sources;

/// <summary>
/// Checks the arguments of a source tool before its handler runs. The input is the dictionary that the SDK built
/// from the request (a duplicate property in the body is already one value there: the last one wins), and the
/// handler gets the values from this check only. Nothing here reads the request body again, so the checked value
/// is the executed value. A failure is <c>invalid_argument</c> that names the property of the definition and never
/// a value.
/// </summary>
internal static class AdminMcpArgumentValidator
{
    /// <summary>The values of the checked arguments by name: <see cref="string"/>, <see cref="bool"/> and <see cref="int"/>.</summary>
    /// <exception cref="AdminMcpRefusal"><c>invalid_argument</c>.</exception>
    public static IReadOnlyDictionary<string, object> Validate(IReadOnlyList<AdminMcpToolParameter> parameters, IEnumerable<KeyValuePair<string, object?>> arguments)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(arguments);
        var byName = parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (name, raw) in arguments)
        {
            if (!byName.TryGetValue(name, out var parameter))
            {
                // The name is text of the client: it is not echoed.
                throw Refuse(null);
            }

            values[name] = Check(parameter, raw);
        }

        foreach (var parameter in parameters.Where(p => p.Required && !values.ContainsKey(p.Name)))
        {
            throw Refuse(parameter.Name);
        }

        return values;
    }

    private static AdminMcpRefusal Refuse(string? property) => new(AdminMcpErrorCodes.InvalidArgument) { Property = property };

    private static object Check(AdminMcpToolParameter parameter, object? raw)
    {
        // A null is refused for every argument, also an optional one: an optional argument is left out.
        if (raw is not JsonElement element)
        {
            throw Refuse(parameter.Name);
        }

        return parameter.Type switch
        {
            AdminMcpParameterType.Boolean when element.ValueKind is JsonValueKind.True or JsonValueKind.False => element.GetBoolean(),
            AdminMcpParameterType.Integer when element.ValueKind == JsonValueKind.Number => CheckInteger(parameter, element),
            AdminMcpParameterType.String when element.ValueKind == JsonValueKind.String => CheckString(parameter, element),
            _ => throw Refuse(parameter.Name),
        };
    }

    private static int CheckInteger(AdminMcpToolParameter parameter, JsonElement element)
    {
        var text = element.GetRawText();
        if (text.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 || text == "-0" || !element.TryGetInt32(out var number)
            || number < (parameter.Minimum ?? int.MinValue) || number > (parameter.Maximum ?? int.MaxValue))
        {
            throw Refuse(parameter.Name);
        }

        return number;
    }

    private static string CheckString(AdminMcpToolParameter parameter, JsonElement element)
    {
        string text;
        try
        {
            text = element.GetString() ?? throw Refuse(parameter.Name);
        }
        catch (InvalidOperationException)
        {
            throw Refuse(parameter.Name);
        }

        if (HasLoneSurrogate(text))
        {
            throw Refuse(parameter.Name);
        }

        var length = parameter.LengthUnit == AdminMcpLengthUnit.Utf8Bytes ? Encoding.UTF8.GetByteCount(text) : text.Length;
        if (length < (parameter.MinLength ?? 0) || length > (parameter.MaxLength ?? int.MaxValue))
        {
            throw Refuse(parameter.Name);
        }

        return text;
    }

    /// <summary>True when <paramref name="text"/> has a high or low surrogate with no pair (not valid text).</summary>
    public static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }
}
