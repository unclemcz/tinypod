using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class TranscriptPage : UserControl
{
    private readonly TranscriptViewModel _viewModel;

    /// <summary>
    /// The offset the page put the pane at. A scroll that lands somewhere else
    /// was made by the user. <see cref="double.NaN"/> means that the page has
    /// not moved the pane yet.
    /// </summary>
    private double _originalOffset = double.NaN;

    /// <summary>The same for the pane with the translation.</summary>
    private double _translationOffset = double.NaN;

    /// <summary>True while the user has taken the pane over from the playback.</summary>
    private bool _originalTakenOver;

    /// <summary>The same for the pane with the translation.</summary>
    private bool _translationTakenOver;

    /// <summary>
    /// True while the page moves a pane itself. A scroll that happens in that
    /// moment is not one of the user, whatever the event says about it.
    /// </summary>
    private bool _pageScroll;

    public TranscriptPage()
    {
        InitializeComponent();

        _viewModel = (App.Current as App)?.TranscriptViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;

        // The panes take the room they need: one pane when only one is shown.
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TranscriptViewModel.ViewMode))
            {
                ApplyViewMode();
            }
            else if (e.PropertyName == nameof(TranscriptViewModel.SelectedEpisode))
            {
                // Another transcript is shown: the panes belong to the playback
                // again, and they start at the top of it.
                _originalTakenOver = false;
                _translationTakenOver = false;
                _originalOffset = double.NaN;
                _translationOffset = double.NaN;
            }
            else if (e.PropertyName == nameof(TranscriptViewModel.FontSize))
            {
                // The text is bigger or smaller now, so the lines stand
                // somewhere else: the panes are put back on the line of the
                // playback once the new size is measured.
                LayoutUpdated += OnFontSizeChanged;
            }
            else if (e.PropertyName == nameof(TranscriptViewModel.AutoScroll))
            {
                OnAutoScrollChanged();
            }
        };

        // The playback moved on: the panes follow it.
        _viewModel.SegmentChanged += (_, segment) => ScrollToSegment(segment);

        // A scroll of the user takes the pane over: the page follows the
        // playback again as soon as the pane is scrolled back to the end.
        OriginalScroll.ScrollChanged += (_, e) =>
            OnUserScroll(OriginalScroll, e, ref _originalOffset, ref _originalTakenOver);

        TranslationScroll.ScrollChanged += (_, e) =>
            OnUserScroll(TranslationScroll, e, ref _translationOffset, ref _translationTakenOver);

        ApplyViewMode();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The list of episodes is read every time the page is shown: a download that
        // finished in the meantime belongs in it.
        _ = _viewModel.InitialiseAsync();

        // The panes have no height until the page is laid out, so the first scroll
        // has to wait for that: the page would otherwise open at the top of the
        // transcript, even when the playback is already in the middle of it.
        LayoutUpdated += OnFirstLayout;
    }

    /// <summary>
    /// Scrolls the panes to the segment the playback is at, as soon as they have
    /// a height. It runs once: after that the playback itself moves them.
    /// </summary>
    private void OnFirstLayout(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnFirstLayout;

        // The page was shown again: the panes are put back on the line of the
        // playback. The layout that came with it moved them (the transcript was
        // loaded again, so the content changed and the panes went back to the top),
        // and that looks like a scroll of the user — which would take the panes
        // over and the playback would not move them any more.
        _originalTakenOver = false;
        _translationTakenOver = false;
        _originalOffset = double.NaN;
        _translationOffset = double.NaN;

        // The panes follow the playback only when the follow is on: the user
        // may have taken them over with a scroll of their own.
        if (_viewModel.AutoScroll && _viewModel.CurrentSegment is { } segment)
        {
            ScrollToSegment(segment);
        }
    }

    /// <summary>
    /// The follow of the playback was put on again — the checkbox was ticked.
    ///
    /// The panes are not taken over by the user any more, and they jump to the
    /// line of the playback: the place the user put them is given up, because
    /// the transcript itself may have moved on since.
    /// </summary>
    private void OnAutoScrollChanged()
    {
        if (!_viewModel.AutoScroll)
        {
            return;
        }

        _originalTakenOver = false;
        _translationTakenOver = false;
        _originalOffset = double.NaN;
        _translationOffset = double.NaN;

        if (_viewModel.CurrentSegment is { } segment)
        {
            ScrollToSegment(segment);
        }
    }

    /// <summary>
    /// Puts the panes back on the line of the playback, after the size of the
    /// text has changed the height of the lines.
    /// </summary>
    private void OnFontSizeChanged(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnFontSizeChanged;

        if (_viewModel.CurrentSegment is { } segment)
        {
            ScrollToSegment(segment);
        }
    }

    /// <summary>Raised when the user asks to leave the transcript view.</summary>
    public event EventHandler? BackRequested;

    private void OnBackClick(object? sender, RoutedEventArgs e)
    {
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Remembers how wide the progress bar is, so the fill can be sized in pixels.</summary>
    private void OnProgressTrackSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _viewModel.SetProgressTrackWidth(e.NewSize.Width);
    }

    /// <summary>Gives the room of the panes to the one that is shown.</summary>
    private void ApplyViewMode()
    {
        BodyGrid.ColumnDefinitions = _viewModel.ViewMode switch
        {
            TranscriptViewMode.Original => new ColumnDefinitions("*,0,0"),
            TranscriptViewMode.Translation => new ColumnDefinitions("0,0,*"),
            _ => new ColumnDefinitions("13*,4,10*"),
        };
    }

    /// <summary>
    /// Scrolls both panes to the segment the playback is at. The line is kept a
    /// fifth down the pane, so the text moves on with the speech and the lines
    /// around it stay in sight.
    ///
    /// The pane with the original decides where the line stands; the pane with
    /// the translation is put at the same height, so the two lines of the
    /// segment that is being spoken stand side by side.
    /// </summary>
    private void ScrollToSegment(TranscriptSegmentViewModel segment)
    {
        var height = ScrollPaneTo(
            OriginalList, OriginalScroll, segment, ref _originalOffset, ref _originalTakenOver, null);

        ScrollPaneTo(
            TranslationList, TranslationScroll, segment, ref _translationOffset, ref _translationTakenOver, height);
    }

    /// <summary>
    /// Scrolls one pane so that the given segment sits a fifth down the pane, or
    /// at the given height when one is given.
    ///
    /// The offset is computed from the place of the row in the content, so the
    /// text moves with the speech instead of jumping from line to line. A pane
    /// the user has taken over is left where the user put it.
    ///
    /// Returns the height of the line in the pane, or null when the pane was not
    /// scrolled — it is not shown, it has no height yet, or the user has taken
    /// it over.
    /// </summary>
    private double? ScrollPaneTo(
        ItemsControl list,
        ScrollViewer viewer,
        TranscriptSegmentViewModel segment,
        ref double offset,
        ref bool takenOver,
        double? height)
    {
        if (takenOver || !_viewModel.AutoScroll)
        {
            // The user is reading the pane on their own.
            return null;
        }

        var index = list.Items.IndexOf(segment);

        if (index < 0)
        {
            return null;
        }

        var viewport = viewer.Viewport.Height;

        if (viewport <= 0)
        {
            // The pane is not shown (it has no height yet).
            return null;
        }

        if (list.ContainerFromIndex(index) is not { } container)
        {
            // The row is not in the tree: the list has to bring it there first.
            list.ScrollIntoView(index);
            return null;
        }

        // Where the line is, seen from the pane.
        var position = container.TranslatePoint(new Point(0, 0), viewer);

        if (position is null)
        {
            return null;
        }

        // The height the line stands at: a fifth down the pane, or the height
        // the line of the other pane stands at.
        var anchor = height ?? viewport * 0.2;

        // The place of the line in the content, and the offset that puts it at
        // that height.
        var target = Math.Clamp(
            position.Value.Y + viewer.Offset.Y - anchor, 0, Math.Max(0, viewer.ScrollBarMaximum.Y));

        var before = viewer.Offset.Y;

        // The page made this scroll, so it is not one of the user. The offset
        // is remembered before the pane is moved: the event of the scroll may
        // come right away.
        offset = target;

        _pageScroll = true;

        try
        {
            viewer.Offset = new Vector(viewer.Offset.X, target);
        }
        finally
        {
            _pageScroll = false;
        }

        // The pane may have clamped the offset.
        offset = viewer.Offset.Y;

        // Where the line stands now.
        return position.Value.Y - (viewer.Offset.Y - before);
    }

    /// <summary>
    /// A scroll that is not the one of the page was made by the user. The pane
    /// is then left where the user put it — until it is scrolled back to the
    /// end, which hands the pane to the playback again.
    ///
    /// The follow of the playback is put off with it: the checkbox says so, and
    /// ticking it again gives the panes back to the playback.
    ///
    /// The event also fires when the content changes (a transcript is loaded,
    /// the extent grows), and then the pane is moved as well — the layout puts it
    /// back at the top, because there was nothing to scroll. That is not a scroll
    /// of the user: the content changed and the pane is at the top.
    /// </summary>
    private void OnUserScroll(
        ScrollViewer viewer, ScrollChangedEventArgs e, ref double offset, ref bool takenOver)
    {
        if (_pageScroll)
        {
            // The page moved the pane itself.
            return;
        }

        var extentChanged = Math.Abs(e.ExtentDelta.Y) > 0.5 || Math.Abs(e.ExtentDelta.X) > 0.5;

        if (extentChanged && Math.Abs(viewer.Offset.Y) < 0.5)
        {
            // The content was replaced and the layout put the pane back at the top:
            // the page keeps the right of scrolling it.
            return;
        }

        if (Math.Abs(e.OffsetDelta.Y) < 0.5 && Math.Abs(e.OffsetDelta.X) < 0.5)
        {
            // The content changed, not the place of the pane: the page keeps
            // the right of scrolling it.
            return;
        }

        // The offset moved. It is the one of the page when it lands where the
        // page put it — the pane was moved by the playback.
        if (!double.IsNaN(offset) && Math.Abs(viewer.Offset.Y - offset) < 1)
        {
            return;
        }

        offset = viewer.Offset.Y;

        // At the end of the transcript the playback takes the pane back.
        takenOver = viewer.Offset.Y < viewer.ScrollBarMaximum.Y - 1;

        // The user has taken a pane over: the follow of the playback is put off
        // with it, so that the checkbox says what happens.
        _viewModel.NotifyUserScroll(_originalTakenOver || _translationTakenOver);
    }
}
