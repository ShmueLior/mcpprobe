using System.Globalization;
using System.Net;
using System.Text;

namespace McpProbe.Internal;

/// <summary>A named block of label/count pairs rendered under the summary, for example counts by severity.</summary>
/// <param name="Heading">The heading text.</param>
/// <param name="Items">The label and count of each item, in the order to render.</param>
internal sealed record HtmlCounts(string Heading, IReadOnlyList<(string Label, int Count)> Items);

/// <summary>A group of table rows rendered together under a header row, for example all findings of one severity and rule.</summary>
/// <param name="Heading">The group header text.</param>
/// <param name="Rows">The rows: a fixed CSS class (never server text) and the cells.</param>
internal sealed record HtmlGroup(string Heading, IReadOnlyList<(string RowClass, string[] Cells)> Rows);

/// <summary>
/// Builds the self-contained HTML for lint and diff reports. Callers pass cells already run through
/// <see cref="Printable"/>; every cell, title and summary is HTML-encoded here, and only as element text.
/// </summary>
internal static class HtmlReport
{
    private const string Css =
        "body{font-family:system-ui,sans-serif;margin:2rem;background:#fff;color:#1f2328}" +
        ".banner{display:inline-block;padding:.25rem .75rem;border-radius:.25rem;font-weight:600;color:#fff}" +
        ".pass{background:#1a7f37}.fail{background:#cf222e}.note{background:#9a6700}" +
        "h2{font-size:1rem;margin:1rem 0 0}" +
        "ul.counts{display:flex;flex-wrap:wrap;gap:.25rem 1.5rem;list-style:none;padding:0;margin:.25rem 0}" +
        "table{border-collapse:collapse;margin-top:1rem;width:100%}th,td{border:1px solid #d0d7de;padding:.35rem .6rem;text-align:left;vertical-align:top}" +
        "thead th{position:sticky;top:0;z-index:1;background:#f6f8fa;box-shadow:inset 0 -1px #d0d7de}" +
        "tbody th{background:#eaeef2;text-align:left;font-weight:600}" +
        "th:nth-child(1),th:nth-child(2),th:nth-child(6),td:nth-child(1),td:nth-child(2),td:nth-child(6){white-space:nowrap}" +
        "th:nth-child(5){width:45%}" +
        "td:nth-child(3){overflow-wrap:break-word}td:nth-child(4),td:nth-child(5){overflow-wrap:anywhere}" +
        ".error td:first-child,.breaking td:first-child{color:#cf222e;font-weight:600}" +
        ".warning td:first-child,.non-breaking td:first-child{color:#9a6700;font-weight:600}";

    /// <param name="title">The page title and heading.</param>
    /// <param name="bannerClass">One of <c>pass</c>, <c>fail</c> or <c>note</c>; fixed values, never server text.</param>
    /// <param name="banner">The banner text.</param>
    /// <param name="summary">The one-line summary.</param>
    /// <param name="counts">Count breakdowns rendered under the summary, for example by severity and by rule. Empty when there is nothing to break down.</param>
    /// <param name="headers">The table headers.</param>
    /// <param name="groups">The row groups, most important first. Empty renders no table.</param>
    public static string Page(string title, string bannerClass, string banner, string summary, IReadOnlyList<HtmlCounts> counts, string[] headers, IReadOnlyList<HtmlGroup> groups)
    {
        var sb = new StringBuilder("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<title>").Append(Encode(title)).Append("</title><style>").Append(Css).Append("</style></head><body>\n");
        sb.Append("<h1>").Append(Encode(title)).Append("</h1>\n");
        sb.Append("<p><span class=\"banner ").Append(bannerClass).Append("\">").Append(Encode(banner)).Append("</span></p>\n");
        sb.Append("<p>").Append(Encode(summary)).Append("</p>\n");

        foreach (var count in counts)
        {
            sb.Append("<h2>").Append(Encode(count.Heading)).Append("</h2><ul class=\"counts\">");
            foreach (var (label, value) in count.Items)
            {
                sb.Append("<li>").Append(Encode(label)).Append(": ").Append(value.ToString(CultureInfo.InvariantCulture)).Append("</li>");
            }

            sb.Append("</ul>\n");
        }

        if (groups.Count > 0)
        {
            sb.Append("<table><thead><tr>");
            foreach (var header in headers)
            {
                sb.Append("<th>").Append(Encode(header)).Append("</th>");
            }

            sb.Append("</tr></thead>\n");

            foreach (var group in groups)
            {
                sb.Append("<tbody><tr class=\"group\"><th colspan=\"").Append(headers.Length.ToString(CultureInfo.InvariantCulture)).Append("\" scope=\"rowgroup\">")
                    .Append(Encode(group.Heading)).Append("</th></tr>\n");
                foreach (var (rowClass, cells) in group.Rows)
                {
                    sb.Append("<tr class=\"").Append(rowClass).Append("\">");
                    foreach (var cell in cells)
                    {
                        sb.Append("<td>").Append(Encode(cell)).Append("</td>");
                    }

                    sb.Append("</tr>\n");
                }

                sb.Append("</tbody>\n");
            }

            sb.Append("</table>\n");
        }

        return sb.Append("</body></html>\n").ToString();
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
