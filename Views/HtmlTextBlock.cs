using Avalonia;
using Avalonia.Controls;

namespace tinypod.Views;

/// <summary>
/// A selectable text made of the HTML a feed carries in its notes.
///
/// The markup becomes inlines — paragraphs, line breaks, bold, italic, underlined
/// links and the items of a list — instead of being shown as markup or flattened
/// into plain text. The words remain selectable, so they can be looked up in the
/// dictionary as the words of the transcript are. <see cref="PlainText"/> is shown
/// when there is no HTML to show: the notes of an episode that was kept before the
/// markup was kept.
/// </summary>
public class HtmlTextBlock : SelectableTextBlock
{
    /// <summary>The notes as the feed wrote them, markup and all.</summary>
    public static readonly StyledProperty<string> HtmlProperty =
        AvaloniaProperty.Register<HtmlTextBlock, string>(nameof(Html), string.Empty);

    /// <summary>The notes as plain text, for when there is no HTML.</summary>
    public static readonly StyledProperty<string> PlainTextProperty =
        AvaloniaProperty.Register<HtmlTextBlock, string>(nameof(PlainText), string.Empty);

    static HtmlTextBlock()
    {
        HtmlProperty.Changed.AddClassHandler<HtmlTextBlock>((block, _) => block.Rebuild());
        PlainTextProperty.Changed.AddClassHandler<HtmlTextBlock>((block, _) => block.Rebuild());
    }

    /// <summary>
    /// The theme of a text that can be selected is the one of
    /// <see cref="SelectableTextBlock"/>: a control of its own type looks for a theme
    /// of that type, does not find one, and is left without the brushes of the
    /// selection — the words of the notes were selected, but nothing showed it.
    /// </summary>
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    /// <summary>The notes as the feed wrote them, markup and all.</summary>
    public string Html
    {
        get => GetValue(HtmlProperty);
        set => SetValue(HtmlProperty, value);
    }

    /// <summary>The notes as plain text, for when there is no HTML.</summary>
    public string PlainText
    {
        get => GetValue(PlainTextProperty);
        set => SetValue(PlainTextProperty, value);
    }

    /// <summary>Builds the inlines of the note again.</summary>
    private void Rebuild()
    {
        var html = Html;

        if (!string.IsNullOrWhiteSpace(html))
        {
            // The text of a block made of inlines is the inlines: Text is cleared,
            // or the layout would keep the one it had.
            Text = null;
            Inlines = HtmlInlines.Parse(html);
        }
        else
        {
            // Setting the text clears the inlines.
            Text = PlainText ?? string.Empty;
        }
    }
}
