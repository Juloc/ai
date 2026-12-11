using Base.Ui;

namespace Ai;

/// <summary>
/// The answer of a model as markup (SEC-02, SEC-05): a small Markdown subset written through the base's HTML writer, so nothing is ever raw. Understood: paragraphs (a line break stays one), headings (all as small headings), **bold**, *italic*,
/// `code`, fenced code blocks, bullet and numbered lists (one level), and links with an https address. Everything else is text, encoded as text: an HTML tag in the answer shows as the characters it is made of, a link with another scheme
/// (<c>javascript:</c>, <c>http:</c>, <c>data:</c>) shows only its label. Pure: the same text gives the same markup, and the work is linear (a closing mark is looked for within a short distance only).
/// // stopgap until base has a chat part (C-14): the base has no part that shows the answer of a model.
/// </summary>
public sealed class Markdown(string text) : IComponent
{
    private const int Reach = 1000;          // how far an inline mark looks for its closing mark: a mark that is never closed cannot make the work grow with the square of the text
    private const int MaxDepth = 4, MaxUrl = 2000;

    public void Write(ref Html h)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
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
            while (i < lines.Length && lines[i].AsSpan().Trim().Length > 0 && (firstLine || !StartsBlock(lines[i])))
            {
                if (!firstLine) h.Open(Tag.Br);
                Inline(ref h, lines[i].AsSpan().Trim(), 0);
                firstLine = false; i++;
            }
            h.Close(Tag.P);
        }
    }

    private static bool StartsBlock(string line)
    {
        var t = line.AsSpan().TrimStart();
        return t.StartsWith("```") || Heading(t) is not null || ListItem(line) is not null;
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

    private static void Inline(ref Html h, ReadOnlySpan<char> s, int depth)
    {
        var run = 0;          // the start of the plain text not written yet
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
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
                            h.Open(Tag.A); h.Set(Attr.Href, url.ToString()); h.NewTab(); Inline(ref h, label, depth + 1); h.Close(Tag.A);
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
