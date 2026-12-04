using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace McpProbe.Internal;

/// <summary>Lists prompts when the server declares the prompts capability.</summary>
internal static class ListedContracts
{
    public static async Task<IReadOnlyList<Prompt>?> ListPromptsAsync(McpClient client, CancellationToken cancellationToken)
    {
        if (client.ServerCapabilities.Prompts is null)
        {
            return null;
        }

        var prompts = await client.ListPromptsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return prompts.Select(p => p.ProtocolPrompt).ToList();
    }
}
