using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using AdminKit.Mcp.Pipeline;
using AdminKit.ToolSources;

namespace AdminKit.Mcp.Sources;

/// <summary>The JSON schemas of a source tool: the input from the parameters, the output from the type of the data.</summary>
internal static class AdminMcpToolSchemas
{
    /// <summary>The serializer options of the results of source tools: snake case names, no null properties, enum names.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        options.MakeReadOnly();
        return options;
    }

    /// <summary>The strict input schema: <c>additionalProperties: false</c> and the required names.</summary>
    public static JsonElement Input(AdminMcpToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var parameter in definition.Parameters)
        {
            var property = new JsonObject { ["type"] = parameter.Type switch { AdminMcpParameterType.Boolean => "boolean", AdminMcpParameterType.Integer => "integer", _ => "string" } };
            var description = parameter.Description;
            if (parameter.Type == AdminMcpParameterType.String)
            {
                if (parameter.MinLength is { } min)
                {
                    property["minLength"] = min;
                }

                if (parameter.MaxLength is { } max)
                {
                    property["maxLength"] = max;
                    description += parameter.LengthUnit == AdminMcpLengthUnit.Utf8Bytes ? $" At most {max} UTF-8 bytes." : $" At most {max} characters.";
                }
            }

            if (parameter.Type == AdminMcpParameterType.Integer)
            {
                if (parameter.Minimum is { } minimum)
                {
                    property["minimum"] = minimum;
                }

                if (parameter.Maximum is { } maximum)
                {
                    property["maximum"] = maximum;
                }
            }

            property["description"] = description;
            properties[parameter.Name] = property;
            if (parameter.Required)
            {
                required.Add(parameter.Name);
            }
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        if (required.Count > 0)
        {
            schema["required"] = required;
        }

        return JsonSerializer.SerializeToElement(schema);
    }

    /// <summary>The output schema <c>{ data, notice }</c>, with the schema of the data made from its type.</summary>
    public static JsonElement Output(AdminMcpToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var result = typeof(AdminMcpResult<>).MakeGenericType(definition.DataType);
        return JsonSchemaExporter.GetJsonSchemaAsNode(Options, result).Deserialize<JsonElement>();
    }
}
