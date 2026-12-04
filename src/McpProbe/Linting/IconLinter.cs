using System.Globalization;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace McpProbe.Linting;

public static partial class ToolLinter
{
    [GeneratedRegex("^(?:[0-9]+x[0-9]+|any)$")]
    private static partial Regex IconSize();

    [GeneratedRegex("^[A-Za-z0-9!#$&^_.+\\-]+/[A-Za-z0-9!#$&^_.+\\-]+$")]
    private static partial Regex MimeTypeShape();

    // MCPP028. Never fetches anything; only looks at the declared values.
    private static void LintIcons(LintListedContracts? contracts, LintOptions options, List<LintFinding> findings)
    {
        if (options.SeverityOf(LintRules.InvalidIcon) == LintSeverity.None || contracts is null)
        {
            return;
        }

        if (contracts.Tools is { } tools)
        {
            foreach (var tool in tools)
            {
                CheckIcons(tool?.Name ?? string.Empty, tool?.Icons, LintTargetKind.Tool, options, findings);
            }
        }

        if (contracts.Prompts is { } prompts)
        {
            foreach (var prompt in prompts)
            {
                CheckIcons(prompt?.Name ?? string.Empty, prompt?.Icons, LintTargetKind.Prompt, options, findings);
            }
        }

        if (contracts.ResourceTemplates is { } templates)
        {
            foreach (var template in templates)
            {
                CheckIcons(template?.UriTemplate ?? string.Empty, template?.Icons, LintTargetKind.ResourceTemplate, options, findings);
            }
        }

        if (options.LintResources && contracts.Resources is { } resources)
        {
            foreach (var resource in resources)
            {
                CheckIcons(resource?.Uri ?? string.Empty, resource?.Icons, LintTargetKind.Resource, options, findings);
            }
        }
    }

    private static void CheckIcons(string id, IList<Icon>? icons, LintTargetKind kind, LintOptions options, List<LintFinding> findings)
    {
        if (icons is null)
        {
            return;
        }

        for (var i = 0; i < icons.Count; i++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"icons[{i}]");
            var icon = icons[i];
            if (icon is null)
            {
                Add(findings, options, LintRules.InvalidIcon, id, path, "Icon entry is null. Remove it or give it a 'src'.", kind);
                continue;
            }

            var src = icon.Source;
            if (string.IsNullOrWhiteSpace(src))
            {
                Add(findings, options, LintRules.InvalidIcon, id, path + ".src", "Icon has no src. Use an https: URL or a data: URI.", kind);
            }
            else if (!HasAllowedIconScheme(src))
            {
                Add(findings, options, LintRules.InvalidIcon, id, path + ".src",
                    $"Icon src '{DescribeIconSrc(src)}' is not an http:, https: or data: URI.", kind);
            }

            if (icon.MimeType is { } mime && !MimeTypeShape().IsMatch(mime))
            {
                Add(findings, options, LintRules.InvalidIcon, id, path + ".mimeType",
                    $"Icon mimeType '{mime}' is not a type/subtype value, for example 'image/png'.", kind);
            }

            if (icon.Sizes is { } sizes)
            {
                for (var s = 0; s < sizes.Count; s++)
                {
                    if (sizes[s] is not { } size || !IconSize().IsMatch(size))
                    {
                        Add(findings, options, LintRules.InvalidIcon, id, string.Create(CultureInfo.InvariantCulture, $"{path}.sizes[{s}]"),
                            $"Icon size '{sizes[s]}' is not 'WxH' (for example '48x48') or 'any'.", kind);
                    }
                }
            }

            if (icon.Theme is { } theme && theme is not ("light" or "dark"))
            {
                Add(findings, options, LintRules.InvalidIcon, id, path + ".theme",
                    $"Icon theme '{theme}' is not 'light' or 'dark'.", kind);
            }
        }
    }

    private static bool HasAllowedIconScheme(string src) =>
        src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        src.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

    // data: URIs can be large base64 payloads; show only the media type.
    private static string DescribeIconSrc(string src)
    {
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',', StringComparison.Ordinal);
            return (comma < 0 ? src : src[..comma]) + ",...";
        }

        return src.Length > 100 ? src[..100] + "..." : src;
    }
}
