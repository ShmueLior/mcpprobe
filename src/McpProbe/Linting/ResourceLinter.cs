using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace McpProbe.Linting;

public static partial class ToolLinter
{
    // Scheme per RFC 3986, before the first template expression.
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.\\-]*:")]
    private static partial Regex SchemePrefix();

    private static void LintResources(LintListedContracts? contracts, LintOptions options, List<LintFinding> findings)
    {
        if (contracts is null)
        {
            return;
        }

        if (contracts.ResourceTemplates is { } templates)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var template in templates)
            {
                if (template is null)
                {
                    continue;
                }

                var id = template.UriTemplate ?? string.Empty;
                CheckTemplateIdentity(id, seen, options, findings);
                CheckResourceMetadata(id, template.Name, template.Description, LintTargetKind.ResourceTemplate, options, findings);
            }
        }

        if (options.LintResources && contracts.Resources is { } resources)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var resource in resources)
            {
                if (resource is null)
                {
                    continue;
                }

                var id = resource.Uri ?? string.Empty;
                CheckResourceIdentity(id, seen, options, findings);
                CheckResourceMetadata(id, resource.Name, resource.Description, LintTargetKind.Resource, options, findings);
            }
        }

        if (contracts.Prompts is { } prompts)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prompt in prompts)
            {
                var name = prompt?.Name ?? string.Empty;
                if (name.Length > 0 && !seen.Add(name))
                {
                    Add(findings, options, LintRules.InvalidOrDuplicateIdentity, name, null,
                        $"Prompt name '{name}' is listed more than once. Clients address prompts by name, so keep names unique.",
                        LintTargetKind.Prompt);
                }
            }
        }
    }

    private static void CheckTemplateIdentity(string id, HashSet<string> seen, LintOptions options, List<LintFinding> findings)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            Add(findings, options, LintRules.InvalidOrDuplicateIdentity, id, null,
                "Resource template has no uriTemplate. Give it an RFC 6570 URI template with a scheme, for example 'weather://cities/{city}'.",
                LintTargetKind.ResourceTemplate);
            return;
        }

        var literal = id.Split('{', 2)[0];
        if (!SchemePrefix().IsMatch(literal))
        {
            Add(findings, options, LintRules.InvalidOrDuplicateIdentity, id, null,
                $"Resource template '{id}' has no URI scheme before its first template expression. Start it with a scheme, for example 'weather://' or 'file:///'.",
                LintTargetKind.ResourceTemplate);
        }

        if (!seen.Add(id))
        {
            Add(findings, options, LintRules.InvalidOrDuplicateIdentity, id, null,
                $"Resource template '{id}' is listed more than once. Keep uriTemplate values unique.",
                LintTargetKind.ResourceTemplate);
        }
    }

    private static void CheckResourceIdentity(string id, HashSet<string> seen, LintOptions options, List<LintFinding> findings)
    {
        // Uri.TryCreate treats a rooted path like "/docs/a.txt" (or "C:\a.txt" on Windows) as a file URI.
        // SchemePrefix alone is not enough: "C:\a.txt" looks like scheme "C". The parsed scheme must also be a prefix of the text.
        if (string.IsNullOrWhiteSpace(id) || !SchemePrefix().IsMatch(id) || !Uri.TryCreate(id, UriKind.Absolute, out var uri) || uri.Scheme.Length == 0 ||
            !id.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase))
        {
            Add(findings, options, LintRules.InvalidOrDuplicateIdentity, id, null,
                string.IsNullOrWhiteSpace(id)
                    ? "Resource has no uri. Give it an absolute URI with a scheme."
                    : $"Resource uri '{id}' is not an absolute URI with a scheme.",
                LintTargetKind.Resource);
        }

        if (id.Length > 0 && !seen.Add(id))
        {
            Add(findings, options, LintRules.InvalidOrDuplicateIdentity, id, null,
                $"Resource uri '{id}' is listed more than once. Keep resource URIs unique.",
                LintTargetKind.Resource);
        }
    }

    private static void CheckResourceMetadata(string id, string? name, string? description, LintTargetKind kind, LintOptions options, List<LintFinding> findings)
    {
        var noun = kind == LintTargetKind.Resource ? "Resource" : "Resource template";
        if (string.IsNullOrWhiteSpace(description))
        {
            Add(findings, options, LintRules.ResourceMissingDescription, id, null,
                $"{noun} has no description. Say what it contains and when to read it.",
                kind);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            Add(findings, options, LintRules.ResourceMissingName, id, null,
                $"{noun} has no name. Give it a short display name.",
                kind);
        }
    }
}
