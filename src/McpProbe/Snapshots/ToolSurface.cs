using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using McpProbe.Internal;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Snapshots;

/// <summary>
/// A server's tool surface: every tool's name, description, input schema, output schema, annotations and icons.
/// This is what gets written to a snapshot file and compared between versions.
/// </summary>
public sealed class ToolSurface
{
    /// <summary>The snapshot file format version this library writes.</summary>
    public const int CurrentFormatVersion = 1;

    private static readonly JsonSerializerOptions s_writeOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private ToolSurface(IReadOnlyList<ToolContract> tools) => Tools = tools;

    /// <summary>Gets the tools, sorted by name (ordinal).</summary>
    public IReadOnlyList<ToolContract> Tools { get; }

    /// <summary>Creates a surface from protocol tools (for example the result of <c>tools/list</c>).</summary>
    /// <param name="tools">The tools.</param>
    /// <returns>The surface.</returns>
    /// <exception cref="ArgumentException">Two tools have the same name.</exception>
    public static ToolSurface FromTools(IEnumerable<Tool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var contracts = new List<ToolContract>();
        foreach (var tool in tools)
        {
            var annotations = tool.Annotations is { } a &&
                (a.ReadOnlyHint is not null || a.DestructiveHint is not null || a.IdempotentHint is not null || a.OpenWorldHint is not null)
                ? new ToolContractAnnotations(a.ReadOnlyHint, a.DestructiveHint, a.IdempotentHint, a.OpenWorldHint)
                : null;

            contracts.Add(new ToolContract(
                tool.Name,
                tool.Title ?? tool.Annotations?.Title,
                tool.Description,
                CanonicalElement(tool.InputSchema) ?? EmptyObjectSchema(),
                tool.OutputSchema is { } output ? CanonicalElement(output) : null,
                annotations,
                CopyIcons(tool.Icons),
                CanonicalMeta(tool.Meta)));
        }

        return Create(contracts);
    }

    /// <summary>Creates a surface from client tools (the result of <c>McpClient.ListToolsAsync</c>).</summary>
    /// <param name="tools">The tools.</param>
    /// <returns>The surface.</returns>
    public static ToolSurface FromClientTools(IEnumerable<McpClientTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return FromTools(tools.Select(t => t.ProtocolTool));
    }

    /// <summary>Lists all tools from a connected client and captures their surface.</summary>
    /// <param name="client">The client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The surface.</returns>
    public static async Task<ToolSurface> CaptureAsync(McpClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var tools = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return FromClientTools(tools);
    }

    /// <summary>Parses a snapshot file's content.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The surface.</returns>
    /// <exception cref="FormatException">The text is not a valid McpProbe snapshot.</exception>
    public static ToolSurface Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The snapshot is not valid JSON: {ex.Message}", ex);
        }

        if (root is not JsonObject obj)
        {
            throw new FormatException("The snapshot must be a JSON object.");
        }

        if (obj["formatVersion"] is not JsonValue versionNode || !versionNode.TryGetValue(out int version))
        {
            throw new FormatException("The snapshot has no 'formatVersion'.");
        }

        if (version != CurrentFormatVersion)
        {
            throw new FormatException($"Snapshot format version {version} is not supported. This version of McpProbe reads version {CurrentFormatVersion}.");
        }

        if (obj["tools"] is not JsonArray toolsNode)
        {
            throw new FormatException("The snapshot has no 'tools' array.");
        }

        var contracts = new List<ToolContract>();
        foreach (var item in toolsNode)
        {
            if (item is not JsonObject tool || JsonSchemaReader.GetString(tool, "name") is not { Length: > 0 } name)
            {
                throw new FormatException("Every tool in the snapshot needs a non-empty 'name'.");
            }

            var input = tool["inputSchema"] is JsonObject inputNode ? ToElement(inputNode) : EmptyObjectSchema();
            JsonElement? output = tool["outputSchema"] is JsonObject outputNode ? ToElement(outputNode) : null;
            ToolContractAnnotations? annotations = null;
            if (tool["annotations"] is JsonObject a)
            {
                annotations = new ToolContractAnnotations(ReadBool(a, "readOnlyHint"), ReadBool(a, "destructiveHint"), ReadBool(a, "idempotentHint"), ReadBool(a, "openWorldHint"));
            }

            contracts.Add(new ToolContract(name, JsonSchemaReader.GetString(tool, "title"), JsonSchemaReader.GetString(tool, "description"), input, output, annotations, ReadIcons(tool), ReadMeta(tool)));
        }

        try
        {
            return Create(contracts);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    /// <summary>Serializes the surface in the snapshot file format (indented, LF line endings, stable key order).</summary>
    /// <returns>The JSON text, ending with a newline.</returns>
    public string ToJson()
    {
        var tools = new JsonArray();
        foreach (var tool in Tools)
        {
            var node = new JsonObject { ["name"] = tool.Name };
            if (tool.Title is not null)
            {
                node["title"] = tool.Title;
            }

            if (tool.Description is not null)
            {
                node["description"] = tool.Description;
            }

            node["inputSchema"] = JsonSchemaReader.FromElement(tool.InputSchema);
            if (tool.OutputSchema is { } output)
            {
                node["outputSchema"] = JsonSchemaReader.FromElement(output);
            }

            if (tool.Annotations is { } a)
            {
                var annotations = new JsonObject();
                AddBool(annotations, "destructiveHint", a.DestructiveHint);
                AddBool(annotations, "idempotentHint", a.IdempotentHint);
                AddBool(annotations, "openWorldHint", a.OpenWorldHint);
                AddBool(annotations, "readOnlyHint", a.ReadOnlyHint);
                node["annotations"] = annotations;
            }

            if (tool.Icons is { Count: > 0 } icons)
            {
                node["icons"] = WriteIcons(icons);
            }

            if (tool.Meta is { } meta)
            {
                node["_meta"] = JsonSchemaReader.FromElement(meta);
            }

            tools.Add(node);
        }

        var root = new JsonObject
        {
            ["formatVersion"] = CurrentFormatVersion,
            ["tools"] = tools,
        };

        // Older runtimes use the platform newline when indenting; snapshots are always LF.
        return root.ToJsonString(s_writeOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static ToolSurface Create(List<ToolContract> contracts)
    {
        contracts.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
        for (var i = 1; i < contracts.Count; i++)
        {
            if (string.Equals(contracts[i - 1].Name, contracts[i].Name, StringComparison.Ordinal))
            {
                throw new ArgumentException($"Duplicate tool name '{contracts[i].Name}'.", nameof(contracts));
            }
        }

        return new ToolSurface(contracts);
    }

    private static JsonElement? CanonicalElement(JsonElement element) =>
        JsonSchemaReader.Canonicalize(JsonSchemaReader.FromElement(element)) is { } node ? ToElement(node) : null;

    // An empty `_meta` object carries no information, so it's treated the same as an absent one (matches icons' empty-list-is-null behavior).
    private static JsonElement? CanonicalMeta(JsonObject? meta)
    {
        if (meta is null || meta.Count == 0)
        {
            return null;
        }

        return JsonSchemaReader.Canonicalize(meta) is { } node ? ToElement(node) : null;
    }

    private static JsonElement ToElement(JsonNode node)
    {
        using var doc = JsonDocument.Parse(JsonSchemaReader.Canonicalize(node)!.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static JsonElement EmptyObjectSchema()
    {
        using var doc = JsonDocument.Parse("""{"type":"object"}""");
        return doc.RootElement.Clone();
    }

    private static bool? ReadBool(JsonObject obj, string name) =>
        obj[name] is JsonValue v && v.TryGetValue(out bool b) ? b : null;

    private static List<IconContract>? CopyIcons(IList<Icon>? icons)
    {
        if (icons is null || icons.Count == 0)
        {
            return null;
        }

        var copied = new List<IconContract>(icons.Count);
        foreach (var icon in icons)
        {
            // The snapshot parser requires a non-empty 'src', so an icon without one is left out
            // instead of writing a file that can't be read back. MCPP028 (icon lint) reports it.
            if (icon is null || string.IsNullOrEmpty(icon.Source))
            {
                continue;
            }

            copied.Add(new IconContract(icon.Source, icon.MimeType, icon.Sizes?.ToArray(), icon.Theme));
        }

        return copied.Count == 0 ? null : copied;
    }

    private static List<IconContract>? ReadIcons(JsonObject tool)
    {
        if (!tool.ContainsKey("icons"))
        {
            return null;
        }

        if (tool["icons"] is not JsonArray array)
        {
            throw new FormatException("The 'icons' field of a tool must be an array.");
        }

        if (array.Count == 0)
        {
            return null;
        }

        var icons = new List<IconContract>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonObject icon || JsonSchemaReader.GetString(icon, "src") is not { Length: > 0 } src)
            {
                throw new FormatException("Every icon in the snapshot needs a non-empty 'src'.");
            }

            icons.Add(new IconContract(src, ReadOptionalString(icon, "mimeType"), ReadSizes(icon), ReadOptionalString(icon, "theme")));
        }

        return icons;
    }

    private static JsonElement? ReadMeta(JsonObject tool)
    {
        if (!tool.ContainsKey("_meta"))
        {
            return null;
        }

        if (tool["_meta"] is not JsonObject meta)
        {
            throw new FormatException("The '_meta' field of a tool must be an object.");
        }

        return CanonicalMeta(meta);
    }

    private static string? ReadOptionalString(JsonObject obj, string name)
    {
        if (!obj.ContainsKey(name))
        {
            return null;
        }

        if (obj[name] is JsonValue value && value.TryGetValue(out string? text) && text is not null)
        {
            return text;
        }

        throw new FormatException($"The icon '{name}' field must be a string.");
    }

    private static List<string>? ReadSizes(JsonObject icon)
    {
        if (!icon.ContainsKey("sizes"))
        {
            return null;
        }

        if (icon["sizes"] is not JsonArray array)
        {
            throw new FormatException("The icon 'sizes' field must be an array of strings.");
        }

        if (array.Count == 0)
        {
            return null;
        }

        var sizes = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value || !value.TryGetValue(out string? size) || size is null)
            {
                throw new FormatException("The icon 'sizes' field must be an array of strings.");
            }

            sizes.Add(size);
        }

        return sizes;
    }

    private static JsonArray WriteIcons(IReadOnlyList<IconContract> icons)
    {
        var array = new JsonArray();
        foreach (var icon in icons)
        {
            var node = new JsonObject { ["src"] = icon.Source };
            if (icon.MimeType is not null)
            {
                node["mimeType"] = icon.MimeType;
            }

            if (icon.Sizes is { Count: > 0 } sizes)
            {
                var sizesNode = new JsonArray();
                foreach (var size in sizes)
                {
                    sizesNode.Add(size);
                }

                node["sizes"] = sizesNode;
            }

            if (icon.Theme is not null)
            {
                node["theme"] = icon.Theme;
            }

            array.Add(node);
        }

        return array;
    }

    private static void AddBool(JsonObject obj, string name, bool? value)
    {
        if (value is { } b)
        {
            obj[name] = b;
        }
    }
}
