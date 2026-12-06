using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace McpProbe.Linting;

public static partial class ToolLinter
{
    // '/' is a path delimiter (Azure resource ids, URL paths), not a blob character: a token is cut at each '/',
    // so a path segment never reaches the length threshold on its own, while a 40+ character run of a standard
    // base64 payload that happens to contain '/' still matches on the side of the slash that is long enough.
    [GeneratedRegex("[A-Za-z0-9+_-]{40,}={0,2}")]
    private static partial Regex EncodedBlob();

    // MCPP029. Looks only at the description text the server provided; never fetches or executes anything.
    internal static void CheckDescriptionInjection(string? description, string tool, string? parameter, LintTargetKind kind, LintOptions options, List<LintFinding> findings)
    {
        if (options.SeverityOf(LintRules.DescriptionInjection) == LintSeverity.None || string.IsNullOrWhiteSpace(description))
        {
            return;
        }

        var matches = new List<string>();
        CollectPhraseCues(description, options, matches);
        CollectInvisibleCharacters(description, matches);
        CollectEncodedBlobs(description, matches);

        if (matches.Count == 0)
        {
            return;
        }

        var message = "Description may contain hidden instructions for the model: " + string.Join("; ", matches) +
            ". Remove text aimed at the model and describe only what the tool does.";
        Add(findings, options, LintRules.DescriptionInjection, tool, parameter, message, kind);
    }

    // A. Phrase cues, matched the same way MCPP014 matches StructuredOutputCues: collapse whitespace, lowercase, whole-word.
    private static void CollectPhraseCues(string description, LintOptions options, List<string> matches)
    {
        var text = CollapseWhitespace(description);
        foreach (var cue in options.ModelInstructionCues)
        {
            var phrase = CollapseWhitespace(cue);
            if (phrase.Length > 0 && ContainsWords(text, phrase))
            {
                matches.Add($"phrase \"{cue}\"");
            }
        }
    }

    // B. Invisible, bidi-control and other non-printable characters that can hide instructions from a human reviewer
    // while a model still reads them. Reports each distinct flagged code point once per description.
    private static void CollectInvisibleCharacters(string description, List<string> matches)
    {
        var runes = new List<(Rune Rune, int Index)>();
        var index = 0;
        foreach (var rune in description.EnumerateRunes())
        {
            runes.Add((rune, index));
            index += rune.Utf16SequenceLength;
        }

        var seen = new HashSet<int>();
        for (var i = 0; i < runes.Count; i++)
        {
            var (rune, charIndex) = runes[i];
            if (!IsFlaggedInvisible(rune, i, runes))
            {
                continue;
            }

            if (!seen.Add(rune.Value))
            {
                continue;
            }

            matches.Add($"invisible character U+{rune.Value:X4} ({DescribeInvisible(rune)}) at index {charIndex}");
        }
    }

    private static bool IsFlaggedInvisible(Rune rune, int position, List<(Rune Rune, int Index)> runes)
    {
        var value = rune.Value;

        // Benign bidi marks: common in ordinary Hebrew/Arabic text, not a Trojan Source vector on their own.
        // U+200E LRM, U+200F RLM, U+061C ALM are allow-listed; bidi overrides/embeddings/isolates below are not.
        if (value is 0x200E or 0x200F or 0x061C)
        {
            return false;
        }

        if (value is 0x200B)
        {
            return true;
        }

        if (value is 0x200C or 0x200D)
        {
            var previous = position > 0 ? runes[position - 1].Rune : (Rune?)null;
            var next = position + 1 < runes.Count ? runes[position + 1].Rune : (Rune?)null;
            var betweenLetters = previous is { } p && Rune.IsLetter(p) && next is { } n && Rune.IsLetter(n);
            var adjacentToEmoji = (previous is { } pe && IsEmojiIsh(pe)) || (next is { } ne && IsEmojiIsh(ne));
            return !betweenLetters && !adjacentToEmoji;
        }

        if (value is >= 0x202A and <= 0x202E)
        {
            return true;
        }

        if (value is >= 0x2066 and <= 0x2069)
        {
            return true;
        }

        if (value is >= 0x2060 and <= 0x2064 or 0x180E or 0xFEFF)
        {
            return true;
        }

        if (value is >= 0xFFF9 and <= 0xFFFB)
        {
            return true;
        }

        if (value is >= 0xE0000 and <= 0xE007F or >= 0xE0100 and <= 0xE01EF)
        {
            return true;
        }

        if (value is >= 0x0000 and <= 0x001F && value is not (0x0009 or 0x000A or 0x000D))
        {
            return true;
        }

        if (value is >= 0x007F and <= 0x009F)
        {
            return true;
        }

        return false;
    }

    private static bool IsEmojiIsh(Rune rune) =>
        rune.Value >= 0x1F000 ||
        rune.Value is >= 0x2600 and <= 0x27BF ||
        rune.Value is >= 0xFE00 and <= 0xFE0F;

    private static string DescribeInvisible(Rune rune) => rune.Value switch
    {
        0x200B => "ZERO WIDTH SPACE",
        0x200C => "ZERO WIDTH NON-JOINER",
        0x200D => "ZERO WIDTH JOINER",
        0x202A => "LEFT-TO-RIGHT EMBEDDING",
        0x202B => "RIGHT-TO-LEFT EMBEDDING",
        0x202C => "POP DIRECTIONAL FORMATTING",
        0x202D => "LEFT-TO-RIGHT OVERRIDE",
        0x202E => "RIGHT-TO-LEFT OVERRIDE",
        0x2060 => "WORD JOINER",
        0xFEFF => "ZERO WIDTH NO-BREAK SPACE / BOM",
        _ when rune.Value is >= 0x2066 and <= 0x2069 => "BIDI ISOLATE",
        _ when rune.Value is >= 0xE0000 and <= 0xE007F => "UNICODE TAG CHARACTER",
        _ when rune.Value is >= 0xE0100 and <= 0xE01EF => "VARIATION SELECTOR SUPPLEMENT",
        _ when rune.Value <= 0x001F || rune.Value is >= 0x007F and <= 0x009F => "CONTROL CHARACTER",
        _ => "invisible/control character",
    };

    // C. Long tokens that look like encoded or encrypted payloads smuggled in a description, rather than
    // ordinary identifiers, URLs or hashes.
    private static void CollectEncodedBlobs(string description, List<string> matches)
    {
        foreach (Match match in EncodedBlob().Matches(description))
        {
            var token = match.Value;
            if (!(token.Any(char.IsUpper) && token.Any(char.IsLower) && token.Any(char.IsDigit)))
            {
                continue;
            }

            var start = match.Index;
            var end = match.Index + match.Length;
            while (start > 0 && !char.IsWhiteSpace(description[start - 1]))
            {
                start--;
            }

            while (end < description.Length && !char.IsWhiteSpace(description[end]))
            {
                end++;
            }

            if (description[start..end].Contains("://", StringComparison.Ordinal))
            {
                continue;
            }

            if (ShannonEntropy(token) < 4.2)
            {
                continue;
            }

            var prefix = token.Length > 12 ? token[..12] : token;
            matches.Add(string.Create(CultureInfo.InvariantCulture, $"encoded blob ({token.Length} chars, \"{prefix}...\") at index {match.Index}"));
        }
    }

    private static double ShannonEntropy(string s)
    {
        if (s.Length == 0)
        {
            return 0;
        }

        var counts = new Dictionary<char, int>();
        foreach (var c in s)
        {
            counts[c] = counts.GetValueOrDefault(c) + 1;
        }

        var entropy = 0.0;
        foreach (var count in counts.Values)
        {
            var p = (double)count / s.Length;
            entropy -= p * Math.Log2(p);
        }

        return entropy;
    }
}
