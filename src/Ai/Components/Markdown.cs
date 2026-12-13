using Base.Ui;

namespace Ai;

/// <summary>
/// The answer of a model as markup (SEC-02, SEC-05): a small Markdown subset written through the base's HTML writer, so nothing is ever raw. Understood: paragraphs (a line break stays one), headings (all as small headings), **bold**, *italic*,
/// `code`, fenced code blocks, bullet and numbered lists (one level), block quotes (lines with ">"), tables (a header line, a line of dashes, rows), links with an https address, and a bare http or https address in the text (made a link;
/// it opens in a new tab without giving the other page the window). Everything else is text, encoded as text: an HTML tag in the answer shows as the characters it is made of, a link with another scheme
/// (<c>javascript:</c>, <c>data:</c>) shows only its label, and a written link <c>[x](http://...)</c> must be https. Pure: the same text gives the same markup, and the work is linear (a closing mark is looked for within a short distance only).
/// // stopgap until base has a chat part (C-14): the base has no part that shows the answer of a model.
/// </summary>
public sealed class Markdown(string text) : IComponent
{
    private const int Reach = 1000;          // how far an inline mark looks for its closing mark: a mark that is never closed cannot make the work grow with the square of the text
    private const int MaxDepth = 4, MaxUrl = 2000;

    private const int MaxQuoteDepth = 3, MaxColumns = 12, MaxRows = 200;

    public void Write(ref Html h) => Blocks(ref h, text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), 0);

    private static void Blocks(ref Html h, string[] lines, int quoteDepth)
    {
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.AsSpan().Trim().Length == 0) { i++; continue; }
            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.StartsWith("```"))
            {
                h.Open(Tag.Pre); h.Open(Tag.Code);
                var first = true;
                for (i++; i < lines.Length && !lines[i].AsSpan().TrimStart().StartsWith("```"); i++)
                {
                    if (!first) h.Text("\n");
                    h.Text(lines[i]); first = false;
                }
                i++;          // the closing fence (a missing one ends at the end of the text)
                h.Close(Tag.Code); h.Close(Tag.Pre);
                continue;
            }
            if (trimmed.StartsWith(">") && quoteDepth < MaxQuoteDepth)
            {
                var inner = new List<string>();
                for (; i < lines.Length && lines[i].AsSpan().TrimStart().StartsWith(">"); i++)
                {
                    var t = lines[i].AsSpan().TrimStart()[1..];
                    inner.Add(t.StartsWith(" ") ? t[1..].ToString() : t.ToString());
                }
                h.Open(Tag.Div); h.Class("md-quote"u8);
                Blocks(ref h, [.. inner], quoteDepth + 1);
                h.Close(Tag.Div);
                continue;
            }
            if (TableAt(lines, i))
            {
                var head = Cells(line);
                h.Open(Tag.Div); h.Class("md-table"u8); h.Open(Tag.Table); h.Open(Tag.Thead); h.Open(Tag.Tr);
                foreach (var cell in head) { h.Open(Tag.Th); Inline(ref h, cell.AsSpan(), 0); h.Close(Tag.Th); }
                h.Close(Tag.Tr); h.Close(Tag.Thead); h.Open(Tag.Tbody);
                var rows = 0;
                for (i += 2; i < lines.Length && lines[i].Contains('|') && lines[i].AsSpan().Trim().Length > 0 && rows < MaxRows; i++, rows++)
                {
                    var cells = Cells(lines[i]);
                    h.Open(Tag.Tr);
                    for (var c = 0; c < head.Count; c++) { h.Open(Tag.Td); if (c < cells.Count) Inline(ref h, cells[c].AsSpan(), 0); h.Close(Tag.Td); }
                    h.Close(Tag.Tr);
                }
                h.Close(Tag.Tbody); h.Close(Tag.Table); h.Close(Tag.Div);
                continue;
            }
            if (Heading(trimmed) is { } level)
            {
                h.Open(Tag.H3); h.Class("md-h"u8); if (level > 2) h.Class("md-h-small"u8);
                Inline(ref h, trimmed[(level + 1)..].Trim(), 0);
                h.Close(Tag.H3);
                i++;
                continue;
            }
            if (ListItem(line) is { } first0)
            {
                var ordered = first0.Ordered;
                h.Open(ordered ? Tag.Ol : Tag.Ul);
                while (i < lines.Length && ListItem(lines[i]) is { } item && item.Ordered == ordered)
                {
                    h.Open(Tag.Li); Inline(ref h, lines[i].AsSpan(item.TextAt).Trim(), 0); h.Close(Tag.Li);
                    i++;
                }
                h.Close(ordered ? Tag.Ol : Tag.Ul);
                continue;
            }
            // a paragraph: lines until a blank line or the start of another block
            h.Open(Tag.P);
            var firstLine = true;
            while (i < lines.Length && lines[i].AsSpan().Trim().Length > 0 && (firstLine || !StartsBlock(lines, i)))
            {
                if (!firstLine) h.Open(Tag.Br);
                Inline(ref h, lines[i].AsSpan().Trim(), 0);
                firstLine = false; i++;
            }
            h.Close(Tag.P);
        }
    }

    /// <summary>The cells of a table line: split at "|", the outer bars dropped, each cell trimmed.</summary>
    private static List<string> Cells(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|')) t = t[..^1];
        return [.. t.Split('|').Select(c => c.Trim())];
    }

    /// <summary>The line under a table header: cells of dashes with optional colons ("---", ":--:").</summary>
    private static bool IsDelimiterRow(string line)
    {
        if (!line.Contains('-')) return false;
        var cells = Cells(line);
        return cells.Count > 0 && cells.All(c => c.Length >= 1 && c.Trim(':').Length > 0 && c.Trim(':').All(ch => ch == '-'));
    }

    /// <summary>A table starts at line i: a header line with bars, followed by a delimiter row with as many cells (at most <see cref="MaxColumns"/>).</summary>
    private static bool TableAt(string[] lines, int i)
        => i + 1 < lines.Length && lines[i].Contains('|') && IsDelimiterRow(lines[i + 1]) && Cells(lines[i]).Count is > 0 and <= MaxColumns && Cells(lines[i]).Count == Cells(lines[i + 1]).Count;

    private static bool StartsBlock(string[] lines, int i)
    {
        var line = lines[i];
        var t = line.AsSpan().TrimStart();
        return t.StartsWith("```") || t.StartsWith(">") || Heading(t) is not null || ListItem(line) is not null || TableAt(lines, i);
    }

    /// <summary>The level (1 to 6) of a heading line: hashes and a space.</summary>
    private static int? Heading(ReadOnlySpan<char> t)
    {
        var n = 0;
        while (n < t.Length && t[n] == '#') n++;
        return n is >= 1 and <= 6 && n < t.Length && t[n] == ' ' ? n : null;
    }

    private readonly record struct Item(bool Ordered, int TextAt);

    /// <summary>A line of a list: "- ", "* " or "+ " (bullet), or digits, a dot or bracket and a space (numbered); indented by up to three spaces or any (one level only).</summary>
    private static Item? ListItem(string line)
    {
        var i = 0;
        while (i < line.Length && line[i] == ' ') i++;
        if (i + 1 < line.Length && line[i] is '-' or '*' or '+' && line[i + 1] == ' ') return new Item(false, i + 2);
        var d = i;
        while (d < line.Length && d - i < 9 && char.IsAsciiDigit(line[d])) d++;
        return d > i && d + 1 < line.Length && line[d] is '.' or ')' && line[d + 1] == ' ' ? new Item(true, d + 2) : null;
    }

    private static void Inline(ref Html h, ReadOnlySpan<char> s, int depth, bool inLink = false)
    {
        var run = 0;          // the start of the plain text not written yet
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == 'h' && !inLink && (i == 0 || !char.IsLetterOrDigit(s[i - 1])) && BareUrlAt(s, i) is var length and > 0)
            {
                Flush(ref h, s, run, i);
                var url = s.Slice(i, length);
                h.Open(Tag.A); h.Set(Attr.Href, url.ToString()); h.NewTab(); h.Text(url); h.Close(Tag.A);
                i += length; run = i; continue;
            }
            if (c is not ('`' or '*' or '_' or '[' or '\\')) { i++; continue; }
            if (c == '\\' && i + 1 < s.Length && char.IsAsciiLetterOrDigit(s[i + 1]) == false && !char.IsWhiteSpace(s[i + 1]))
            {
                Flush(ref h, s, run, i); h.Text(s.Slice(i + 1, 1)); i += 2; run = i; continue;
            }
            if (c == '`')
            {
                var end = IndexOf(s, '`', i + 1);
                if (end > i + 1) { Flush(ref h, s, run, i); h.Open(Tag.Code); h.Text(s[(i + 1)..end]); h.Close(Tag.Code); i = end + 1; run = i; continue; }
            }
            else if (c is '*' or '_' && depth < MaxDepth)
            {
                var double_ = i + 1 < s.Length && s[i + 1] == c;
                var mark = double_ ? 2 : 1;
                var boundary = c == '*' || i == 0 || !char.IsLetterOrDigit(s[i - 1]);          // an underscore inside a word (snake_case) is no mark
                if (boundary && i + mark < s.Length && !char.IsWhiteSpace(s[i + mark]))
                {
                    var end = Closing(s, i + mark, c, mark);
                    if (end > 0)
                    {
                        Flush(ref h, s, run, i);
                        h.Open(double_ ? Tag.Strong : Tag.Em); Inline(ref h, s[(i + mark)..end], depth + 1); h.Close(double_ ? Tag.Strong : Tag.Em);
                        i = end + mark; run = i; continue;
                    }
                }
                if (double_) { i += 2; continue; }
            }
            else if (c == '[' && depth < MaxDepth)
            {
                var close = IndexOf(s, ']', i + 1);
                if (close > 0 && close + 1 < s.Length && s[close + 1] == '(')
                {
                    var end = IndexOf(s, ')', close + 2);
                    if (end > 0)
                    {
                        var label = s[(i + 1)..close]; var url = s[(close + 2)..end].Trim();
                        Flush(ref h, s, run, i);
                        if (SafeUrl(url))
                        {
                            h.Open(Tag.A); h.Set(Attr.Href, url.ToString()); h.NewTab(); Inline(ref h, label, depth + 1, inLink: true); h.Close(Tag.A);
                        }
                        else Inline(ref h, label, depth + 1);          // any other address is not a link: only its words are shown
                        i = end + 1; run = i; continue;
                    }
                }
            }
            i++;
        }
        Flush(ref h, s, run, s.Length);
    }

    /// <summary>The length of a bare web address that starts at <paramref name="at"/> (http:// or https://, up to a blank; closing punctuation after it is not part of it), or 0 when there is none or it is not a safe address.</summary>
    private static int BareUrlAt(ReadOnlySpan<char> s, int at)
    {
        var rest = s[at..];
        if (!rest.StartsWith("http://", StringComparison.Ordinal) && !rest.StartsWith("https://", StringComparison.Ordinal)) return 0;
        var end = 0;
        while (end < rest.Length && !char.IsWhiteSpace(rest[end]) && rest[end] is not ('<' or '>' or '"' or '\\' or '`') && end < MaxUrl) end++;
        while (end > 0 && rest[end - 1] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '\'' or '*') end--;
        return SafeWebUrl(rest[..end]) ? end : 0;
    }

    /// <summary>A bare address in the text: http or https, absolute, a host, no user part, no control character.</summary>
    private static bool SafeWebUrl(ReadOnlySpan<char> url)
    {
        if (url.Length < 9 || url.Length > MaxUrl) return false;
        foreach (var ch in url) if (char.IsControl(ch) || char.IsWhiteSpace(ch)) return false;
        return Uri.TryCreate(url.ToString(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Length > 0 && u.UserInfo.Length == 0;
    }

    private static void Flush(ref Html h, ReadOnlySpan<char> s, int from, int to)
    {
        if (to > from) h.Text(s[from..to]);
    }

    private static int IndexOf(ReadOnlySpan<char> s, char c, int from)
    {
        var limit = Math.Min(s.Length, from + Reach);
        for (var i = from; i < limit; i++) if (s[i] == c) return i;
        return -1;
    }

    /// <summary>The closing mark (one or two of <paramref name="c"/>) for a mark that opened before <paramref name="from"/>; not after a blank, and for an underscore not inside a word. -1: none within reach.</summary>
    private static int Closing(ReadOnlySpan<char> s, int from, char c, int mark)
    {
        var limit = Math.Min(s.Length - mark + 1, from + Reach);
        for (var i = from; i < limit; i++)
        {
            if (s[i] == '`') { var skip = IndexOf(s, '`', i + 1); if (skip > 0) i = skip; continue; }
            if (s[i] != c) continue;
            if (mark == 2 ? i + 1 < s.Length && s[i + 1] == c : !(i + 1 < s.Length && s[i + 1] == c))
            {
                if (char.IsWhiteSpace(s[i - 1])) continue;
                if (c == '_' && i + mark < s.Length && char.IsLetterOrDigit(s[i + mark])) continue;
                return i;
            }
            if (mark == 1 && i + 1 < s.Length && s[i + 1] == c) i++;          // "**" inside a single mark is not its end
        }
        return -1;
    }

    /// <summary>Only an https address: absolute, no blank or control character, not longer than 2000 characters.</summary>
    public static bool SafeUrl(ReadOnlySpan<char> url)
    {
        if (url.Length is < 9 or > MaxUrl || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var ch in url) if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch is '"' or '<' or '>' or '\\') return false;
        return Uri.TryCreate(url.ToString(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Length > 0 && u.UserInfo.Length == 0;
    }
}
