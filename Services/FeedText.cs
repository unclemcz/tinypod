using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace tinypod.Services;

/// <summary>
/// Cleans up the text a feed carries. Descriptions are usually written in HTML, which
/// would show up as markup in the user interface.
/// </summary>
public static class FeedText
{
    /// <summary>Matches a tag, including the ones that are never closed.</summary>
    private static readonly Regex Tags = new(
        "<[^>]+>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    /// <summary>Matches the line breaks a feed uses to lay out its text.</summary>
    private static readonly Regex Whitespace = new(
        @"\s+",
        RegexOptions.Compiled);

    /// <summary>
    /// Matches the tags that end a line of the notes of an episode. The end of an
    /// item of a list is not among them: the next item starts its own line.
    /// </summary>
    private static readonly Regex Break = new(
        @"<\s*(?:br|/p|/div|/h[1-6]|/blockquote|/tr|/ul|/ol|/dd|/dt)\s*/?\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>Matches the start of an item of a list.</summary>
    private static readonly Regex Bullet = new(
        @"<\s*li[^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Matches the spaces of a line, and the ones that are not breaking.</summary>
    private static readonly Regex Spaces = new(
        @"[ \t\u00A0]+",
        RegexOptions.Compiled);

    /// <summary>Matches the spaces around a line break.</summary>
    private static readonly Regex AroundBreak = new(
        @" *\n *",
        RegexOptions.Compiled);

    /// <summary>Matches the empty lines of a text.</summary>
    private static readonly Regex EmptyLines = new(
        @"\n{3,}",
        RegexOptions.Compiled);

    /// <summary>Turns the markup of a feed description into plain text.</summary>
    public static string Plain(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = Tags.Replace(html, " ");
        text = WebUtility.HtmlDecode(text);
        text = Whitespace.Replace(text, " ");

        return text.Trim();
    }

    /// <summary>
    /// Turns the notes of an episode into text that is easy to read: the markup is
    /// gone, the paragraphs are kept, and the items of a list become bullets.
    /// </summary>
    public static string Shownote(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        // The items of a list are marked before the other tags are gone, so that
        // they keep their bullet.
        var text = Bullet.Replace(html, "\n• ");
        text = Break.Replace(text, "\n");
        text = Tags.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = Spaces.Replace(text, " ");
        text = AroundBreak.Replace(text, "\n");
        text = EmptyLines.Replace(text, "\n\n");

        return text.Trim();
    }

    /// <summary>
    /// Breaks the lines of a text so that they are not too long: the width of a
    /// line is counted in columns, and a character of a wide script takes two of
    /// them.
    /// </summary>
    public static string Wrap(string text, int columns)
    {
        if (columns <= 0 || text.Length == 0)
        {
            return text;
        }

        var lines = new List<string>();

        foreach (var paragraph in text.Split('\n'))
        {
            // An empty line is a paragraph of its own: it keeps the paragraphs
            // apart.
            if (paragraph.Length == 0)
            {
                lines.Add(string.Empty);
                continue;
            }

            lines.AddRange(WrapLine(paragraph, columns));
        }

        return string.Join('\n', lines);
    }

    /// <summary>Breaks one line of a text into lines that are not too long.</summary>
    private static IEnumerable<string> WrapLine(string line, int columns)
    {
        var current = new StringBuilder();
        var width = 0;

        foreach (var word in Words(line))
        {
            var wordWidth = Columns(word);

            if (width > 0 && width + wordWidth > columns)
            {
                yield return current.ToString().TrimEnd();
                current.Clear();
                width = 0;
            }

            current.Append(word);
            width += wordWidth;
        }

        if (current.Length > 0)
        {
            yield return current.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// The pieces a line is made of: a word, a space or a character of a wide
    /// script — which stands on its own.
    /// </summary>
    private static IEnumerable<string> Words(string line)
    {
        var word = new StringBuilder();

        foreach (var c in line)
        {
            if (c == ' ')
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                yield return " ";
            }
            else if (IsWide(c))
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }

                yield return c.ToString();
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    /// <summary>How wide a piece of text is.</summary>
    private static int Columns(string text)
    {
        var width = 0;

        foreach (var c in text)
        {
            width += IsWide(c) ? 2 : 1;
        }

        return width;
    }

    /// <summary>True when the character stands on two columns.</summary>
    private static bool IsWide(char c) =>
        (c >= 0x1100 && c <= 0x115F) ||   // Hangul Jamo
        (c >= 0x2E80 && c <= 0xA4CF) ||   // the radicals of CJK and Yi
        (c >= 0xAC00 && c <= 0xD7A3) ||   // Hangul syllables
        (c >= 0xF900 && c <= 0xFAFF) ||   // the ideographs of CJK
        (c >= 0xFE30 && c <= 0xFE6F) ||   // the forms of CJK
        (c >= 0xFF00 && c <= 0xFF60) ||   // the forms that are full width
        (c >= 0xFFE0 && c <= 0xFFE6);     // the signs that are full width
}
