using System.Net;
using System.Text;
using Avalonia.Controls.Documents;

namespace tinypod.Views;

/// <summary>
/// Turns the HTML a feed carries in its notes into the inlines a
/// <see cref="HtmlTextBlock"/> shows.
///
/// Only the part of HTML that feeds use is understood: paragraphs, line breaks,
/// bold, italic, underlined links, headings and the items of a list. The other tags
/// are transparent, so their words are still there; an image, a script, a style and
/// an SVG have nothing to show and are dropped. A note that carries no markup at all
/// is shown as the text it is — its line breaks are kept.
///
/// The text is kept whole, so the control stays selectable and a word of the notes
/// can be looked up as a word of the transcript.
/// </summary>
internal static class HtmlInlines
{
    /// <summary>The inlines of an HTML note.</summary>
    public static InlineCollection Parse(string? html)
    {
        var text = html ?? string.Empty;

        // A note without a tag is text: its line breaks are the paragraphs of it.
        if (text.IndexOf('<') < 0)
        {
            return Plain(text);
        }

        var builder = new Builder();
        builder.Read(text);
        return builder.Build();
    }

    /// <summary>A text without markup, with its line breaks kept.</summary>
    public static InlineCollection Plain(string? text)
    {
        var inlines = new InlineCollection();

        if (!string.IsNullOrEmpty(text))
        {
            inlines.Add(new Run(WebUtility.HtmlDecode(text)));
        }

        return inlines;
    }

    /// <summary>Reads the note into a tree of inlines.</summary>
    private sealed class Builder
    {
        /// <summary>The tags whose content is of no use in a note.</summary>
        private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
        {
            "script", "style", "head", "title", "svg",
        };

        /// <summary>The tags that hold a paragraph of their own.</summary>
        private static readonly HashSet<string> Paragraphs = new(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "section", "article", "header", "footer", "main", "aside",
            "blockquote", "figure", "figcaption", "pre", "table", "thead", "tbody",
            "tfoot", "form", "fieldset", "address", "center", "dl",
        };

        private readonly InlineCollection _root = new();
        private readonly Stack<OpenTag> _spans = new();
        private readonly Stack<ListContext> _lists = new();
        private readonly StringBuilder _text = new();

        private bool _emitted;
        private bool _pendingSpace;
        private int _pendingBreak;
        private int _trailingBreaks;

        /// <summary>The collection the next inline goes into.</summary>
        private InlineCollection Current => _spans.Count > 0 ? _spans.Peek().Span.Inlines : _root;

        public void Read(string html)
        {
            var index = 0;

            while (index < html.Length)
            {
                var open = html.IndexOf('<', index);

                if (open < 0)
                {
                    AppendText(html[index..]);
                    break;
                }

                if (open > index)
                {
                    AppendText(html[index..open]);
                }

                // A comment, a doctype or a processing instruction.
                if (Starts(html, open, "<!--"))
                {
                    var end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                    index = end < 0 ? html.Length : end + 3;
                    continue;
                }

                if (open + 1 < html.Length && (html[open + 1] == '!' || html[open + 1] == '?'))
                {
                    var end = html.IndexOf('>', open + 1);
                    index = end < 0 ? html.Length : end + 1;
                    continue;
                }

                var close = TagEnd(html, open + 1);

                if (close < 0)
                {
                    // A '<' that does not open a tag is a character of the text.
                    AppendText("<");
                    index = open + 1;
                    continue;
                }

                var tag = html[(open + 1)..close];
                var name = TagName(tag);

                if (name.Length == 0)
                {
                    // Not a tag either ("a < b > c"): the whole thing is text.
                    AppendText(html[open..(close + 1)]);
                    index = close + 1;
                    continue;
                }

                index = close + 1;

                // The content of a script or a style has nothing to show in a note.
                if (Skipped.Contains(name) && !tag.TrimStart().StartsWith('/'))
                {
                    var end = html.IndexOf("</" + name, index, StringComparison.OrdinalIgnoreCase);
                    index = end < 0 ? html.Length : end;
                    continue;
                }

                Handle(tag, name);
            }

            Flush();
        }

        /// <summary>The inlines of the note, with its trailing breaks gone.</summary>
        public InlineCollection Build()
        {
            Flush();
            return _root;
        }

        private void Handle(string tag, string name)
        {
            var trimmed = tag.Trim();
            var closing = trimmed.StartsWith('/');
            var selfClosing = trimmed.EndsWith('/');

            switch (name)
            {
                case "br":
                    BreakLine();
                    return;

                case "hr":
                    BreakBlock();
                    return;

                case "wbr":
                case "img":
                case "input":
                case "meta":
                case "link":
                case "source":
                case "col":
                case "area":
                case "base":
                case "embed":
                case "param":
                case "track":
                    // A tag without text of its own.
                    return;

                case "ul":
                case "ol":
                    if (closing)
                    {
                        if (_lists.Count > 0)
                        {
                            _lists.Pop();
                        }

                        // The end of a list is a paragraph of its own; the end of a
                        // list inside an item is the next line of the item.
                        if (_lists.Count == 0)
                        {
                            BreakBlock();
                        }
                        else
                        {
                            BreakLine();
                        }
                    }
                    else
                    {
                        if (_lists.Count == 0)
                        {
                            BreakBlock();
                        }
                        else
                        {
                            BreakLine();
                        }

                        _lists.Push(new ListContext(name == "ol"));
                    }

                    return;

                case "li":
                    if (!closing)
                    {
                        // The items stand on lines of their own, without a blank line
                        // between them; the first one keeps the room the list took.
                        if (_pendingBreak == 0)
                        {
                            _pendingBreak = 1;
                        }

                        StartItem();
                    }

                    return;

                case "tr":
                    BreakLine();
                    return;

                case "td":
                case "th":
                    if (closing)
                    {
                        _pendingSpace = true;
                    }

                    return;

                case "dd":
                case "dt":
                    BreakLine();
                    return;

                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                    if (closing)
                    {
                        Flush();
                        CloseSpan(name);
                        BreakBlock();
                    }
                    else
                    {
                        BreakBlock();
                        OpenSpan(name, new Bold());
                    }

                    return;

                case "b":
                case "strong":
                case "i":
                case "em":
                case "u":
                case "ins":
                case "a":
                    if (closing)
                    {
                        Flush();
                        CloseSpan(name);
                    }
                    else if (!selfClosing)
                    {
                        OpenSpan(name, SpanFor(name));
                    }

                    return;

                default:
                    if (Paragraphs.Contains(name))
                    {
                        BreakBlock();
                    }

                    // Every other tag is transparent: its text stays.
                    return;
            }
        }

        /// <summary>The span a formatting tag opens.</summary>
        private static Span SpanFor(string name) => name switch
        {
            "b" or "strong" => new Bold(),
            "i" or "em" => new Italic(),
            _ => new Underline(),
        };

        /// <summary>The bullet and the room in front of an item of a list.</summary>
        private void StartItem()
        {
            EmitBreak();
            Flush();

            var depth = _lists.Count;
            var indent = depth > 1 ? new string(' ', (depth - 1) * 2) : string.Empty;
            var marker = "• ";

            if (depth > 0)
            {
                var list = _lists.Peek();

                if (list.Ordered)
                {
                    list.Counter++;
                    marker = $"{list.Counter}. ";
                }
            }

            Current.Add(new Run(indent + marker));
            _emitted = true;
            _trailingBreaks = 0;
        }

        /// <summary>Adds the text of a note, with its whitespace as HTML collapses it.</summary>
        private void AppendText(string raw)
        {
            var decoded = WebUtility.HtmlDecode(raw);

            foreach (var c in decoded)
            {
                if (char.IsWhiteSpace(c))
                {
                    _pendingSpace = true;
                    continue;
                }

                EmitBreak();

                if (_pendingSpace && _emitted && _trailingBreaks == 0)
                {
                    _text.Append(' ');
                }

                _pendingSpace = false;
                _text.Append(c);
                _emitted = true;
                _trailingBreaks = 0;
            }
        }

        /// <summary>A line break the text or the next item will use.</summary>
        private void BreakLine() => _pendingBreak = Math.Min(2, _pendingBreak + 1);

        /// <summary>The room a paragraph takes in front of the next one.</summary>
        private void BreakBlock() => _pendingBreak = 2;

        /// <summary>Adds the break that was asked for, once.</summary>
        private void EmitBreak()
        {
            if (_pendingBreak <= 0)
            {
                return;
            }

            Flush();

            var count = Math.Min(2, _pendingBreak);
            _pendingBreak = 0;
            _pendingSpace = false;

            if (!_emitted || count <= _trailingBreaks)
            {
                return;
            }

            Current.Add(new Run(new string('\n', count - _trailingBreaks)));
            _trailingBreaks = count;
        }

        private void Flush()
        {
            if (_text.Length == 0)
            {
                return;
            }

            Current.Add(new Run(_text.ToString()));
            _text.Clear();
        }

        private void OpenSpan(string name, Span span)
        {
            Flush();
            Current.Add(span);
            _spans.Push(new OpenTag(name, span));
        }

        private void CloseSpan(string name)
        {
            var found = false;

            foreach (var span in _spans)
            {
                if (span.Name == name)
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return;
            }

            while (_spans.Count > 0)
            {
                if (_spans.Pop().Name == name)
                {
                    // Every tag opened after this one is closed with it.
                    return;
                }
            }
        }

        /// <summary>The name of a tag — lower case, without the prefix of a namespace.</summary>
        private static string TagName(string tag)
        {
            var text = tag.TrimStart();

            if (text.StartsWith('/'))
            {
                text = text[1..];
            }

            // A name begins with a letter: "a < b" is text, not a tag called "b".
            if (text.Length == 0 || !char.IsLetter(text[0]))
            {
                return string.Empty;
            }

            var end = 0;

            while (end < text.Length &&
                   (char.IsLetterOrDigit(text[end]) || text[end] is '-' or '_' or ':'))
            {
                end++;
            }

            var name = text[..end].ToLowerInvariant();
            var colon = name.LastIndexOf(':');

            return colon >= 0 ? name[(colon + 1)..] : name;
        }

        /// <summary>Where the tag ends; a '&gt;' inside a quoted value does not end it.</summary>
        private static int TagEnd(string html, int start)
        {
            var quote = '\0';

            for (var i = start; i < html.Length; i++)
            {
                var c = html[i];

                if (quote != '\0')
                {
                    if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool Starts(string text, int index, string value) =>
            index + value.Length <= text.Length &&
            string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

        /// <summary>One formatting tag that is open.</summary>
        private sealed record OpenTag(string Name, Span Span);

        /// <summary>A list that is open, and the number of the next item.</summary>
        private sealed class ListContext
        {
            public ListContext(bool ordered)
            {
                Ordered = ordered;
            }

            public bool Ordered { get; }

            public int Counter { get; set; }
        }
    }
}
