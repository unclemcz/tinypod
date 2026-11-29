using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;

namespace tinypod.Views;

/// <summary>
/// Finds the word under the pointer in a <see cref="SelectableTextBlock"/>: the
/// selected text when the user has selected some, the word the pointer is on
/// otherwise.
///
/// The text is a block of its own, not a control per word: the word comes from the
/// text layout the block renders with (<see cref="TextPresenter.TextLayout"/> and
/// its <c>HitTestPoint</c>), so a transcript of thousands of lines stays cheap.
/// </summary>
internal static class WordPicker
{
    /// <summary>
    /// The longest text that is looked up. A selection longer than this is a
    /// passage, not a word: sending it to a dictionary would only be noise.
    /// </summary>
    private const int MaxLength = 64;

    /// <summary>
    /// The word under the release of the pointer, or the selected text when there
    /// is a selection. Empty when there is no word there.
    /// </summary>
    public static string Pick(SelectableTextBlock block, PointerReleasedEventArgs e)
    {
        var selected = Clean(block.SelectedText);
        if (selected.Length > 0)
        {
            return selected;
        }

        var presenter = block.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var layout = presenter?.TextLayout;

        if (presenter is null || layout is null)
        {
            return string.Empty;
        }

        var text = TextOf(block, layout);

        if (text.Length == 0)
        {
            return string.Empty;
        }

        // HitTestPoint answers with the index of the hit character.
        var hit = layout.HitTestPoint(e.GetPosition(presenter));

        return WordAt(text, hit.TextPosition, hit.IsTrailing);
    }

    /// <summary>
    /// The text the layout was made of.
    ///
    /// A block whose content is a set of inlines — the notes of an episode, which
    /// carry bold, italics and line breaks — has no <see cref="TextBlock.Text"/>:
    /// the runs of the layout are the text, in the order the hit test counts them.
    /// </summary>
    private static string TextOf(SelectableTextBlock block, TextLayout layout)
    {
        var text = block.Text;

        if (!string.IsNullOrEmpty(text))
        {
            return text;
        }

        var builder = new StringBuilder();

        foreach (var line in layout.TextLines)
        {
            foreach (var run in line.TextRuns)
            {
                builder.Append(run.Text);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// The word the character at <paramref name="index"/> is part of. A click that
    /// lands on a space or a comma belongs to the word beside it:
    /// <paramref name="trailing"/> says which side of the character was hit.
    /// </summary>
    internal static string WordAt(string text, int index, bool trailing)
    {
        if (text.Length == 0)
        {
            return string.Empty;
        }

        index = Math.Clamp(index, 0, text.Length - 1);

        if (!IsWordChar(text[index]))
        {
            if (trailing && index + 1 < text.Length && IsWordChar(text[index + 1]))
            {
                index++;
            }
            else if (index > 0 && IsWordChar(text[index - 1]))
            {
                index--;
            }
            else if (index + 1 < text.Length && IsWordChar(text[index + 1]))
            {
                index++;
            }
            else
            {
                return string.Empty;
            }
        }

        var start = index;
        while (start > 0 && IsWordChar(text[start - 1]))
        {
            start--;
        }

        var end = index + 1;
        while (end < text.Length && IsWordChar(text[end]))
        {
            end++;
        }

        return Clean(text[start..end]);
    }

    /// <summary>
    /// A letter, a digit or the apostrophe inside "don't". The hyphen is not part
    /// of a word: "well-known" is looked up as its two words, which a dictionary
    /// is more likely to know.
    /// </summary>
    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || c is '\'' or '’';

    /// <summary>
    /// Trims the punctuation around the word — a click on `"hello,"` asks about
    /// `hello` — and drops text that is longer than a word.
    /// </summary>
    private static string Clean(string? value)
    {
        var text = value?.Trim() ?? string.Empty;

        var start = 0;
        var end = text.Length;

        while (start < end && IsEdgePunctuation(text[start]))
        {
            start++;
        }

        while (end > start && IsEdgePunctuation(text[end - 1]))
        {
            end--;
        }

        var word = text[start..end].Trim();

        return word.Length is > 0 and <= MaxLength ? word : string.Empty;
    }

    private static bool IsEdgePunctuation(char c) =>
        char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c);
}
