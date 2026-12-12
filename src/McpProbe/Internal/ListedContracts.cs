using McpProbe.Linting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Internal;

/// <summary>Lists prompts, resource templates and (when opted in) resources, skipping contracts the server does not declare.</summary>
internal static class ListedContracts
{
    public static async Task<LintListedContracts> ListAsync(McpClient client, bool includeResources, CancellationToken cancellationToken)
    {
        var capabilities = client.ServerCapabilities;
        IReadOnlyList<Prompt>? prompts = null;
        IReadOnlyList<ResourceTemplate>? templates = null;
        IReadOnlyList<Resource>? resources = null;
        IReadOnlyList<Tool>? tools = null;

        if (capabilities.Tools is not null)
        {
            tools = (await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(t => t.ProtocolTool).ToList();
        }

        if (capabilities.Prompts is not null)
        {
            prompts = (await client.ListPromptsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(p => p.ProtocolPrompt).ToList();
        }

        if (capabilities.Resources is not null)
        {
            templates = (await client.ListResourceTemplatesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(t => t.ProtocolResourceTemplate).ToList();
            if (includeResources)
            {
                resources = (await client.ListResourcesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(r => r.ProtocolResource).ToList();
            }
        }

        return new LintListedContracts { Prompts = prompts, ResourceTemplates = templates, Resources = resources, Tools = tools ?? [], Instructions = client.ServerInstructions };
    }
}
