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

    private ToolSurface(
        IReadOnlyList<ToolContract> tools,
        IReadOnlyList<PromptContract>? prompts,
        IReadOnlyList<ResourceTemplateContract>? resourceTemplates,
        IReadOnlyList<ResourceContract>? resources)
    {
        Tools = tools;
        Prompts = prompts;
        ResourceTemplates = resourceTemplates;
        Resources = resources;
    }

    /// <summary>Gets the tools, sorted by name (ordinal).</summary>
    public IReadOnlyList<ToolContract> Tools { get; }

    /// <summary>
    /// Gets the prompts, sorted by name (ordinal), or <see langword="null"/> if they weren't captured (for example
    /// a snapshot file written before this was tracked, or a server with no prompts capability).
    /// </summary>
    public IReadOnlyList<PromptContract>? Prompts { get; }

    /// <summary>
    /// Gets the resource templates, sorted by URI template (ordinal), or <see langword="null"/> if they weren't
    /// captured (for example a snapshot file written before this was tracked, or a server with no resources capability).
    /// </summary>
    public IReadOnlyList<ResourceTemplateContract>? ResourceTemplates { get; }

    /// <summary>
    /// Gets the listed resources (<c>resources/list</c>), sorted by URI (ordinal), or <see langword="null"/> if they
    /// weren't captured: this is opt-in (see <see cref="SnapshotOptions.IncludeResources"/>), because a file-style
    /// server can list hundreds or thousands of resources.
    /// </summary>
    public IReadOnlyList<ResourceContract>? Resources { get; }

    /// <summary>Creates a surface from protocol tools (for example the result of <c>tools/list</c>).</summary>
    /// <param name="tools">The tools.</param>
    /// <returns>The surface.</returns>
    /// <exception cref="ArgumentException">Two tools have the same name.</exception>
    public static ToolSurface FromTools(IEnumerable<Tool> tools) => FromTools(tools, prompts: null, resourceTemplates: null, resources: null);

    /// <summary>
    /// Creates a surface from protocol tools, prompts, resource templates and (optionally) listed resources.
    /// </summary>
    /// <param name="tools">The tools (for example the result of <c>tools/list</c>).</param>
    /// <param name="prompts">The prompts (the result of <c>prompts/list</c>), or <see langword="null"/> if the server has no prompts capability.</param>
    /// <param name="resourceTemplates">The resource templates (the result of <c>resources/templates/list</c>), or <see langword="null"/> if the server has no resources capability.</param>
    /// <param name="resources">The listed resources (the result of <c>resources/list</c>), or <see langword="null"/> to leave them out of the surface.</param>
    /// <returns>The surface.</returns>
    /// <exception cref="ArgumentException">Two tools have the same name, two prompts have the same name, or two resource templates or resources share a URI.</exception>
    public static ToolSurface FromTools(
        IEnumerable<Tool> tools,
        IEnumerable<Prompt>? prompts,
        IEnumerable<ResourceTemplate>? resourceTemplates,
        IEnumerable<Resource>? resources)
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

        var promptContracts = prompts?.Select(ToPromptContract).ToList();
        var templateContracts = resourceTemplates?.Select(ToResourceTemplateContract).ToList();
        var resourceContracts = resources?.Select(ToResourceContract).ToList();

        return Create(contracts, promptContracts, templateContracts, resourceContracts);
    }

    /// <summary>Creates a surface from client tools (the result of <c>McpClient.ListToolsAsync</c>).</summary>
    /// <param name="tools">The tools.</param>
    /// <returns>The surface.</returns>
    public static ToolSurface FromClientTools(IEnumerable<McpClientTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return FromTools(tools.Select(t => t.ProtocolTool));
    }

    /// <summary>
    /// Creates a surface from client tools, prompts, resource templates and (optionally) listed resources.
    /// </summary>
    /// <param name="tools">The tools (the result of <c>McpClient.ListToolsAsync</c>).</param>
    /// <param name="prompts">The prompts (the result of <c>McpClient.ListPromptsAsync</c>), or <see langword="null"/> if the server has no prompts capability.</param>
    /// <param name="resourceTemplates">The resource templates (the result of <c>McpClient.ListResourceTemplatesAsync</c>), or <see langword="null"/> if the server has no resources capability.</param>
    /// <param name="resources">The listed resources (the result of <c>McpClient.ListResourcesAsync</c>), or <see langword="null"/> to leave them out of the surface.</param>
    /// <returns>The surface.</returns>
    public static ToolSurface FromClientTools(
        IEnumerable<McpClientTool> tools,
        IEnumerable<McpClientPrompt>? prompts,
        IEnumerable<McpClientResourceTemplate>? resourceTemplates,
        IEnumerable<McpClientResource>? resources)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return FromTools(
            tools.Select(t => t.ProtocolTool),
            prompts?.Select(p => p.ProtocolPrompt),
            resourceTemplates?.Select(t => t.ProtocolResourceTemplate),
            resources?.Select(r => r.ProtocolResource));
    }

    /// <summary>Lists all tools from a connected client and captures their surface.</summary>
    /// <param name="client">The client.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The surface.</returns>
    public static Task<ToolSurface> CaptureAsync(McpClient client, CancellationToken cancellationToken = default) =>
        CaptureAsync(client, includeResources: false, cancellationToken);

    /// <summary>
    /// Lists all tools from a connected client and captures their surface, including prompts and resource templates
    /// when the server declares those capabilities, and listed resources when <paramref name="includeResources"/> is set.
    /// </summary>
    /// <param name="client">The client.</param>
    /// <param name="includeResources">Whether to also list and capture resources (<c>resources/list</c>). Defaults to <see langword="false"/>, because a file-style server can list hundreds or thousands of them.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The surface.</returns>
    public static async Task<ToolSurface> CaptureAsync(McpClient client, bool includeResources, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var capabilities = client.ServerCapabilities;

        var tools = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

        IList<McpClientPrompt>? prompts = null;
        if (capabilities.Prompts is not null)
        {
            prompts = await client.ListPromptsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        IList<McpClientResourceTemplate>? templates = null;
        IList<McpClientResource>? resources = null;
        if (capabilities.Resources is not null)
        {
            templates = await client.ListResourceTemplatesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (includeResources)
            {
                resources = await client.ListResourcesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        return FromClientTools(tools, prompts, templates, resources);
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

        var prompts = obj["prompts"] is JsonArray promptsNode ? ParsePrompts(promptsNode) : null;
        var resourceTemplates = obj["resourceTemplates"] is JsonArray templatesNode ? ParseResourceTemplates(templatesNode) : null;
        var resources = obj["resources"] is JsonArray resourcesNode ? ParseResources(resourcesNode) : null;

        try
        {
            return Create(contracts, prompts, resourceTemplates, resources);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    private static List<PromptContract> ParsePrompts(JsonArray promptsNode)
    {
        var prompts = new List<PromptContract>();
        foreach (var item in promptsNode)
        {
            if (item is not JsonObject prompt || JsonSchemaReader.GetString(prompt, "name") is not { Length: > 0 } name)
            {
                throw new FormatException("Every prompt in the snapshot needs a non-empty 'name'.");
            }

            List<PromptArgumentContract>? arguments = null;
            if (prompt["arguments"] is JsonArray argumentsNode)
            {
                arguments = [];
                foreach (var argItem in argumentsNode)
                {
                    if (argItem is not JsonObject argument || JsonSchemaReader.GetString(argument, "name") is not { Length: > 0 } argName)
                    {
                        throw new FormatException($"Every argument of prompt '{name}' in the snapshot needs a non-empty 'name'.");
                    }

                    arguments.Add(new PromptArgumentContract(argName, JsonSchemaReader.GetString(argument, "description"), ReadBool(argument, "required") ?? false));
                }
            }

            prompts.Add(new PromptContract(name, JsonSchemaReader.GetString(prompt, "title"), JsonSchemaReader.GetString(prompt, "description"), arguments));
        }

        return prompts;
    }

    private static List<ResourceTemplateContract> ParseResourceTemplates(JsonArray templatesNode)
    {
        var templates = new List<ResourceTemplateContract>();
        foreach (var item in templatesNode)
        {
            if (item is not JsonObject template || JsonSchemaReader.GetString(template, "uriTemplate") is not { Length: > 0 } uriTemplate)
            {
                throw new FormatException("Every resource template in the snapshot needs a non-empty 'uriTemplate'.");
            }

            templates.Add(new ResourceTemplateContract(
                uriTemplate,
                JsonSchemaReader.GetString(template, "name"),
                JsonSchemaReader.GetString(template, "title"),
                JsonSchemaReader.GetString(template, "description"),
                JsonSchemaReader.GetString(template, "mimeType")));
        }

        return templates;
    }

    private static List<ResourceContract> ParseResources(JsonArray resourcesNode)
    {
        var resources = new List<ResourceContract>();
        foreach (var item in resourcesNode)
        {
            if (item is not JsonObject resource || JsonSchemaReader.GetString(resource, "uri") is not { Length: > 0 } uri)
            {
                throw new FormatException("Every resource in the snapshot needs a non-empty 'uri'.");
            }

            resources.Add(new ResourceContract(
                uri,
                JsonSchemaReader.GetString(resource, "name"),
                JsonSchemaReader.GetString(resource, "title"),
                JsonSchemaReader.GetString(resource, "description"),
                JsonSchemaReader.GetString(resource, "mimeType")));
        }

        return resources;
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

        if (Prompts is { } prompts)
        {
            var promptsNode = new JsonArray();
            foreach (var prompt in prompts)
            {
                var node = new JsonObject { ["name"] = prompt.Name };
                if (prompt.Title is not null)
                {
                    node["title"] = prompt.Title;
                }

                if (prompt.Description is not null)
                {
                    node["description"] = prompt.Description;
                }

                if (prompt.Arguments is { Count: > 0 } arguments)
                {
                    var argumentsNode = new JsonArray();
                    foreach (var argument in arguments)
                    {
                        var argNode = new JsonObject { ["name"] = argument.Name };
                        if (argument.Description is not null)
                        {
                            argNode["description"] = argument.Description;
                        }

                        if (argument.Required)
                        {
                            argNode["required"] = true;
                        }

                        argumentsNode.Add(argNode);
                    }

                    node["arguments"] = argumentsNode;
                }

                promptsNode.Add(node);
            }

            root["prompts"] = promptsNode;
        }

        if (ResourceTemplates is { } resourceTemplates)
        {
            var templatesNode = new JsonArray();
            foreach (var template in resourceTemplates)
            {
                templatesNode.Add(ResourceLikeNode(template.UriTemplate, "uriTemplate", template.Name, template.Title, template.Description, template.MimeType));
            }

            root["resourceTemplates"] = templatesNode;
        }

        if (Resources is { } resources)
        {
            var resourcesNode = new JsonArray();
            foreach (var resource in resources)
            {
                resourcesNode.Add(ResourceLikeNode(resource.Uri, "uri", resource.Name, resource.Title, resource.Description, resource.MimeType));
            }

            root["resources"] = resourcesNode;
        }

        // Older runtimes use the platform newline when indenting; snapshots are always LF.
        return root.ToJsonString(s_writeOptions).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static JsonObject ResourceLikeNode(string identity, string identityKey, string? name, string? title, string? description, string? mimeType)
    {
        var node = new JsonObject { [identityKey] = identity };
        if (name is not null)
        {
            node["name"] = name;
        }

        if (title is not null)
        {
            node["title"] = title;
        }

        if (description is not null)
        {
            node["description"] = description;
        }

        if (mimeType is not null)
        {
            node["mimeType"] = mimeType;
        }

        return node;
    }

    private static ToolSurface Create(
        List<ToolContract> contracts,
        List<PromptContract>? prompts = null,
        List<ResourceTemplateContract>? resourceTemplates = null,
        List<ResourceContract>? resources = null)
    {
        contracts.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
        CheckDuplicates(contracts, c => c.Name, "tool name");

        if (prompts is not null)
        {
            prompts.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
            CheckDuplicates(prompts, p => p.Name, "prompt name");

            foreach (var prompt in prompts)
            {
                if (prompt.Arguments is { Count: > 1 } arguments)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var argument in arguments)
                    {
                        if (!seen.Add(argument.Name))
                        {
                            throw new ArgumentException(
                                $"Duplicate prompt argument '{argument.Name}' in prompt '{prompt.Name}'.", nameof(prompts));
                        }
                    }
                }
            }
        }

        if (resourceTemplates is not null)
        {
            resourceTemplates.Sort((x, y) => string.CompareOrdinal(x.UriTemplate, y.UriTemplate));
            CheckDuplicates(resourceTemplates, t => t.UriTemplate, "resource template uriTemplate");
        }

        if (resources is not null)
        {
            resources.Sort((x, y) => string.CompareOrdinal(x.Uri, y.Uri));
            CheckDuplicates(resources, r => r.Uri, "resource uri");
        }

        return new ToolSurface(contracts, prompts, resourceTemplates, resources);
    }

    private static void CheckDuplicates<T>(List<T> sorted, Func<T, string> key, string what)
    {
        for (var i = 1; i < sorted.Count; i++)
        {
            var previous = key(sorted[i - 1]);
            if (string.Equals(previous, key(sorted[i]), StringComparison.Ordinal))
            {
                throw new ArgumentException($"Duplicate {what} '{previous}'.", nameof(sorted));
            }
        }
    }

    private static PromptContract ToPromptContract(Prompt prompt) => new(
        prompt.Name,
        prompt.Title,
        prompt.Description,
        prompt.Arguments?.Select(a => new PromptArgumentContract(a.Name, a.Description, a.Required ?? false)).ToList());

    private static ResourceTemplateContract ToResourceTemplateContract(ResourceTemplate template) =>
        new(template.UriTemplate, template.Name, template.Title, template.Description, template.MimeType);

    private static ResourceContract ToResourceContract(Resource resource) =>
        new(resource.Uri, resource.Name, resource.Title, resource.Description, resource.MimeType);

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
