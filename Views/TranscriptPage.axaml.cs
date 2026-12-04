using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    /// <summary>
    /// When a scroll of the page was last asked for, in the ticks of
    /// <see cref="Environment.TickCount64"/>; the scrolls that follow it are the
    /// page's own for a short while.
    ///
    /// The panes are virtualized, so a scroll of the page makes the rows around
    /// the new place — and the offset the scroll viewer settles on is not the one
    /// the page asked for, and it arrives a layout or two later (`ScrollIntoView`
    /// scrolls when the row is made, not when it is asked for). The scrolls of
    /// that moment belong to the page; without the window the playback would put
    /// the follow off with its own scrolling.
    /// </summary>
    private long _pageScrollUntil;

    /// <summary>
    /// How long the scrolls that follow a scroll of the page are taken for the
    /// page's own. Long enough for the rows of a virtualized list to be made and
    /// for the offset to settle; short enough that a wheel of the user is not
    /// missed — the playback scrolls once every few seconds.
    /// </summary>
    private const long PageScrollGrace = 300;

    /// <summary>
    /// The line the page will put in place once the layout has made its row.
    /// <see cref="ScrollIntoView"/> makes the row and leaves it at the edge of the
    /// pane; where it stands is only known after the layout.
    /// </summary>
    private TranscriptSegmentViewModel? _deferredSegment;

    /// <summary>True while the handler that finishes a deferred scroll waits.</summary>
    private bool _deferredScrollPending;

    /// <summary>
    /// True while the layout is putting the panes in place: the page was shown
    /// again, another episode was loaded, the content was rebuilt. The scroll
    /// events of that moment are the layout's, not the user's.
    ///
    /// A page that comes back puts the panes back at the top — the items are
    /// made again, and the scroll viewer starts at the beginning. That scroll
    /// carries no extent change (the content is as long as it was), so the
    /// guards below do not know it, and it used to be taken for a scroll of the
    /// user: the follow was put off and the checkbox was found unchecked every
    /// time the page was shown again.
    /// </summary>
    private bool _settling;

    /// <summary>True while the layout update that ends the settle waits.</summary>
    private bool _settlePending;

    /// <summary>True when the settle ends by putting the panes on the playback.</summary>
    private bool _scrollWhenSettled;

    /// <summary>True while the page is not on screen: nothing it does is the user's.</summary>
    private bool _detached;

    /// <summary>How long a pane takes to glide to a line of the transcript.</summary>
    private static readonly TimeSpan ScrollDuration = TimeSpan.FromMilliseconds(250);

    /// <summary>The panes that are on their way to an offset, and where each started.</summary>
    private readonly Dictionary<ScrollViewer, ScrollAnimation> _scrollAnimations = new();

    /// <summary>Moves the panes of a scroll of the page, one frame at a time.</summary>
    private DispatcherTimer? _scrollTimer;

    /// <summary>One pane on its way to an offset: where it started, where it goes.</summary>
    private sealed class ScrollAnimation
    {
        public ScrollAnimation(double from, double to, long startedAt)
        {
            From = from;
            To = to;
            StartedAt = startedAt;
        }

        public double From { get; }

        public double To { get; }

        /// <summary>The tick the glide started at, in <see cref="Environment.TickCount64"/>.</summary>
        public long StartedAt { get; }
    }

    /// <summary>Where the card of the word lookup stands: the place of the click.</summary>
    private Point _lookupAnchor;

    /// <summary>True while a layout pass will put the card in place.</summary>
    private bool _lookupPlacePending;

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
                // The card belongs to the original text, and that pane may be
                // gone now.
                _viewModel.Lookup.Dismiss();
                ApplyViewMode();
            }
            else if (e.PropertyName == nameof(TranscriptViewModel.SelectedEpisode))
            {
                // Another transcript is shown: the content is made again, so the
                // layout moves the panes. That is not a scroll of the user — the
                // panes belong to the playback again once the layout is done.
                Settle(scrollToPlayback: false);
            }
            else if (e.PropertyName == nameof(TranscriptViewModel.FontSize))
            {
                // The text is bigger or smaller now, so the lines stand
                // somewhere else: the panes are put back on the line of the
                // playback once the new size is measured. The card of a word
                // would stand beside a word that moved away.
                _viewModel.Lookup.Dismiss();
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

        // A word of the text that can be looked up — the original text or the notes
        // of the episode — is looked up when the pointer is let go. The block
        // handles the release itself, so the handler is asked for the events that
        // were handled as well. Both texts go through the same picker.
        OriginalList.AddHandler(
            InputElement.PointerReleasedEvent,
            OnLookupPointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        ShownotesText.AddHandler(
            InputElement.PointerReleasedEvent,
            OnLookupPointerReleased,
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        // A scroll of the notes moves the word away from under the card, as a
        // scroll of the transcript panes does.
        ShownotesScroll.ScrollChanged += (_, _) =>
        {
            if (_viewModel.ShowShownotesPane)
            {
                _viewModel.Lookup.Dismiss();
            }
        };

        // A press outside the card closes it. The click is not marked handled: the
        // word under it is still looked up.
        AddHandler(InputElement.PointerPressedEvent, OnPagePointerPressed, RoutingStrategies.Tunnel);

        // The card has to stand beside the word when the window is resized, and the
        // answer is oftentimes taller than the line with the word on it.
        LookupLayer.SizeChanged += (_, _) => PlaceLookupCardSoon();

        _viewModel.Lookup.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WordLookupViewModel.IsOpen)
                or nameof(WordLookupViewModel.IsLoading)
                or nameof(WordLookupViewModel.HasEntries)
                or nameof(WordLookupViewModel.IsNotFound)
                or nameof(WordLookupViewModel.HasError))
            {
                PlaceLookupCardSoon();
            }
        };

        ApplyViewMode();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _detached = false;

        // The list of episodes is read every time the page is shown: a download that
        // finished in the meantime belongs in it.
        _ = _viewModel.InitialiseAsync();

        // The content is built again and the panes are put back at the top, and
        // they have no height until the page is laid out. The scrolls of that
        // moment are the layout's; the panes are put on the playback afterwards,
        // or the page would open at the top of the transcript even when the
        // playback is already in the middle of it.
        Settle(scrollToPlayback: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // The page is being taken apart: a scroll of that moment is not the user's
        // and must not take the follow of the playback away while the page is gone.
        _detached = true;

        // A glide of the panes belongs to the page: it does not go on when the
        // page is taken apart.
        StopScrollAnimations();

        // The card does not outlive the page it belongs to, and neither does the
        // question of the summary.
        _viewModel.Lookup.Dismiss();
        _viewModel.CloseSummaryPrompt();
    }

    /// <summary>
    /// Holds the scrolls of the page back until the layout has put the panes in
    /// place, then hands them to the playback again.
    ///
    /// The settle ends with the layout update that follows it — the one that
    /// carries the new content. The offset of a pane is not known while the
    /// content is made again: a scroll of that moment cannot be told from the
    /// user's by where it lands, so it is simply not the user's.
    /// </summary>
    private void Settle(bool scrollToPlayback)
    {
        _settling = true;
        _scrollWhenSettled |= scrollToPlayback;

        if (_settlePending)
        {
            // A settle is on its way already; the request is part of it.
            return;
        }

        _settlePending = true;
        LayoutUpdated += OnSettled;
    }

    /// <summary>
    /// The layout is done: the page is the user's again, and the panes are put
    /// on the line of the playback.
    /// </summary>
    private void OnSettled(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnSettled;
        _settlePending = false;
        _settling = false;

        var scrollToPlayback = _scrollWhenSettled;
        _scrollWhenSettled = false;

        _originalTakenOver = false;
        _translationTakenOver = false;
        _originalOffset = double.NaN;
        _translationOffset = double.NaN;

        // The panes follow the playback only when the follow is on: the user
        // may have taken them over with a scroll of their own.
        if (scrollToPlayback && _viewModel.AutoScroll && _viewModel.CurrentSegment is { } segment)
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
            TranscriptViewMode.Shownotes or TranscriptViewMode.Summary => new ColumnDefinitions("*,0,0"),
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
    private void ScrollToSegment(TranscriptSegmentViewModel segment) =>
        ScrollToSegmentCore(segment, allowDefer: true);

    /// <summary>
    /// Scrolls both panes to the segment, and brings the rows into the lists first
    /// when they are not made yet.
    ///
    /// <paramref name="allowDefer"/> is false in the pass that comes after the
    /// layout made the rows: there is nothing more to wait for, and a pass that
    /// cannot scroll then gives up instead of asking for another one.
    /// </summary>
    private void ScrollToSegmentCore(TranscriptSegmentViewModel segment, bool allowDefer)
    {
        // A fresh request replaces the line the page was waiting for.
        _deferredSegment = null;

        var height = ScrollPaneTo(
            OriginalList, OriginalScroll, segment, ref _originalOffset, ref _originalTakenOver, null, allowDefer);

        ScrollPaneTo(
            TranslationList, TranslationScroll, segment, ref _translationOffset, ref _translationTakenOver,
            height, allowDefer);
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
        double? height,
        bool allowDefer)
    {
        if (takenOver || !_viewModel.AutoScroll)
        {
            // The user is reading the pane on their own.
            StopScrollAnimation(viewer);
            return null;
        }

        var index = list.Items.IndexOf(segment);

        if (index < 0)
        {
            StopScrollAnimation(viewer);
            return null;
        }

        var viewport = viewer.Viewport.Height;

        if (viewport <= 0)
        {
            // The pane is not shown (it has no height yet).
            StopScrollAnimation(viewer);
            return null;
        }

        if (list.ContainerFromIndex(index) is not { } container)
        {
            // The row is not in the tree: the list has to bring it there first.
            // The list of the rows is virtualized, so a row in the middle of the
            // transcript is not made until it is asked for. ScrollIntoView makes
            // it and scrolls it into sight — at the edge of the pane, not a fifth
            // down, and where it stands is only known once the layout has put it
            // somewhere. The scroll is finished there; without that the line of a
            // forward seek stayed at the bottom of the pane, and the row below it
            // — the next segment — was outside the view again, so every step of
            // the playback found it unmade and left it at the bottom as well.
            StopScrollAnimation(viewer);
            NotePageScroll();
            list.ScrollIntoView(index);

            if (allowDefer)
            {
                DeferScroll(segment);
            }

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
        // come right away. The layout that follows moves the pane as well — a
        // virtualized list settles over the rows it made — so the scroll stays
        // the page's until that layout is done.
        offset = target;

        // The pane glides to the line instead of jumping there: the text moves
        // with the speech, and the eye can follow it.
        AnimateOffset(viewer, target);

        // Where the line will stand once the pane is there, seen from the pane:
        // the height the line of the other pane is put at.
        return position.Value.Y - (target - before);
    }

    /// <summary>
    /// Marks the scrolls that follow as the page's own, and keeps the place the
    /// panes end up at as the starting point of the next comparison.
    /// </summary>
    private void NotePageScroll() =>
        _pageScrollUntil = Environment.TickCount64 + PageScrollGrace;

    /// <summary>
    /// Glides a pane to an offset over a short stretch of time, so the text moves
    /// on with the speech instead of jumping from line to line.
    ///
    /// Every frame is set as the page's own scroll (see <see cref="SetPaneOffset"/>),
    /// so none of them is taken for a scroll of the user. A request that comes
    /// while a glide is running — the playback has moved on to the next line —
    /// replaces it, and the pane goes on from where it stands at that moment.
    /// </summary>
    private void AnimateOffset(ScrollViewer viewer, double target)
    {
        var from = viewer.Offset.Y;

        if (Math.Abs(target - from) < 0.5)
        {
            StopScrollAnimation(viewer);
            SetPaneOffset(viewer, target);
            return;
        }

        _scrollAnimations[viewer] = new ScrollAnimation(from, target, Environment.TickCount64);

        if (_scrollTimer is null)
        {
            _scrollTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(15),
            };

            _scrollTimer.Tick += OnScrollAnimationTick;
        }

        if (!_scrollTimer.IsEnabled)
        {
            _scrollTimer.Start();
        }
    }

    /// <summary>Leaves the pane where it stands: the page does not move it any more.</summary>
    private void StopScrollAnimation(ScrollViewer viewer) => _scrollAnimations.Remove(viewer);

    /// <summary>Leaves both panes where they stand.</summary>
    private void StopScrollAnimations()
    {
        _scrollAnimations.Clear();
        _scrollTimer?.Stop();
    }

    /// <summary>Moves every pane on its way one frame closer to where it goes.</summary>
    private void OnScrollAnimationTick(object? sender, EventArgs e)
    {
        if (_scrollAnimations.Count == 0)
        {
            _scrollTimer?.Stop();
            return;
        }

        var now = Environment.TickCount64;
        var done = new List<ScrollViewer>(2);

        foreach (var (viewer, animation) in _scrollAnimations.ToList())
        {
            var progress = (now - animation.StartedAt) / ScrollDuration.TotalMilliseconds;

            if (progress >= 1)
            {
                done.Add(viewer);
                continue;
            }

            // Ease out: the pane leaves quickly and settles on the line, which
            // reads as the text coming to a stop with the speech.
            var eased = 1 - Math.Pow(1 - progress, 3);
            SetPaneOffset(viewer, animation.From + (animation.To - animation.From) * eased);
        }

        foreach (var viewer in done)
        {
            var target = _scrollAnimations[viewer].To;
            _scrollAnimations.Remove(viewer);
            SetPaneOffset(viewer, target);
        }

        if (_scrollAnimations.Count == 0)
        {
            _scrollTimer?.Stop();
        }
    }

    /// <summary>
    /// Puts a pane at an offset as the page's own scroll: the flag says so, and
    /// the place is kept as the one a scroll of the user is compared against.
    /// </summary>
    private void SetPaneOffset(ScrollViewer viewer, double offset)
    {
        NotePageScroll();
        _pageScroll = true;

        try
        {
            viewer.Offset = new Vector(viewer.Offset.X, offset);
        }
        finally
        {
            _pageScroll = false;
        }

        RememberPaneOffset(viewer, viewer.Offset.Y);
    }

    /// <summary>Keeps the place the page put a pane at, for the comparison of the user's scroll.</summary>
    private void RememberPaneOffset(ScrollViewer viewer, double offset)
    {
        if (ReferenceEquals(viewer, OriginalScroll))
        {
            _originalOffset = offset;
        }
        else if (ReferenceEquals(viewer, TranslationScroll))
        {
            _translationOffset = offset;
        }
    }

    /// <summary>
    /// Finishes a scroll once the layout has made the row it goes to.
    ///
    /// A line that is not in the list yet is brought in with `ScrollIntoView`,
    /// which leaves it at the edge of the pane. The offset that puts it a fifth
    /// down cannot be worked out before the row is made and arranged, so the
    /// page asks again from the layout.
    /// </summary>
    private void DeferScroll(TranscriptSegmentViewModel segment)
    {
        _deferredSegment = segment;

        if (_deferredScrollPending)
        {
            return;
        }

        _deferredScrollPending = true;
        LayoutUpdated += OnDeferredScroll;
    }

    /// <summary>The row of the deferred line is made and arranged: the scroll is finished.</summary>
    private void OnDeferredScroll(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnDeferredScroll;
        _deferredScrollPending = false;

        if (_deferredSegment is not { } segment || !_viewModel.AutoScroll)
        {
            return;
        }

        // Nothing is deferred from here on: if a pane still cannot scroll, it
        // stays where the list left it rather than asking for another layout.
        ScrollToSegmentCore(segment, allowDefer: false);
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

        if (_detached || _settling)
        {
            // The page is being taken apart or built: the layout moves the panes,
            // and the user cannot have asked for anything in that moment.
            return;
        }

        if (Environment.TickCount64 < _pageScrollUntil)
        {
            // A scroll of the page, or the layout that settles it. Where the pane
            // stands now is where the page put it, and that is the place the next
            // scroll is compared against.
            offset = viewer.Offset.Y;
            return;
        }

        if (double.IsNaN(offset))
        {
            // The page has not put this pane anywhere since the content was made
            // again, so there is nothing the scroll could be measured against:
            // the layout put the pane where it stands. The place is kept as the
            // starting point, so the next scroll is the user's.
            offset = viewer.Offset.Y;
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

        // The user has the pane: a glide the page was still making is left off
        // where it stands, and the panes stay where the user puts them.
        StopScrollAnimations();

        // The user has taken a pane over: the follow of the playback is put off
        // with it, so that the checkbox says what happens.
        _viewModel.NotifyUserScroll(_originalTakenOver || _translationTakenOver);

        // The text the card belongs to has moved away from under it.
        _viewModel.Lookup.Dismiss();
    }

    // ------------------------------------------------------------ word lookup

    /// <summary>
    /// A word of the original text or of the notes of the episode was clicked or
    /// selected: the card is opened on it.
    /// </summary>
    private void OnLookupPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || e.Source is not Visual source)
        {
            return;
        }

        // The event may come from the text presenter inside the block.
        var block = source as SelectableTextBlock
                    ?? source.GetVisualAncestors().OfType<SelectableTextBlock>().FirstOrDefault();

        if (block is null)
        {
            return;
        }

        var word = WordPicker.Pick(block, e);

        if (word.Length == 0)
        {
            return;
        }

        _lookupAnchor = e.GetPosition(LookupLayer);
        _ = _viewModel.Lookup.LookupAsync(word);
        PlaceLookupCardSoon();
    }

    /// <summary>
    /// A press outside the card closes it. The close button and the text inside the
    /// card are left alone.
    /// </summary>
    private void OnPagePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel.Lookup.IsOpen && !LookupCard.IsPointerOver)
        {
            _viewModel.Lookup.Dismiss();
        }
    }

    /// <summary>
    /// Puts the card where it can stand now, and again after the layout that
    /// measures what its answer made of it.
    /// </summary>
    private void PlaceLookupCardSoon()
    {
        if (!_viewModel.Lookup.IsOpen)
        {
            return;
        }

        PlaceLookupCard();

        if (_lookupPlacePending)
        {
            return;
        }

        _lookupPlacePending = true;
        LayoutUpdated += OnLookupLayoutUpdated;
    }

    private void OnLookupLayoutUpdated(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnLookupLayoutUpdated;
        _lookupPlacePending = false;
        PlaceLookupCard();
    }

    /// <summary>
    /// Puts the card beside the word that was clicked: to its right and below it,
    /// and on the other side when the page has no room there. The card is kept
    /// inside the page.
    /// </summary>
    private void PlaceLookupCard()
    {
        if (!_viewModel.Lookup.IsOpen)
        {
            return;
        }

        var layer = LookupLayer.Bounds;

        if (layer.Width <= 0 || layer.Height <= 0)
        {
            return;
        }

        const double gap = 12;
        const double margin = 8;
        const double preferredWidth = 360;

        // The page may be narrower than the card, and the card must not hang out
        // of it.
        var width = Math.Clamp(preferredWidth, 200, Math.Max(200, layer.Width - margin * 2));

        if (Math.Abs(LookupCard.Width - width) > 0.5)
        {
            LookupCard.Width = width;
        }

        LookupCard.MaxHeight = Math.Max(120, layer.Height - margin * 2);
        LookupCard.Measure(new Size(width, LookupCard.MaxHeight));

        var size = LookupCard.DesiredSize;

        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        var x = _lookupAnchor.X + gap;

        if (x + size.Width > layer.Width - margin)
        {
            x = _lookupAnchor.X - size.Width - gap;
        }

        x = Math.Clamp(x, margin, Math.Max(margin, layer.Width - size.Width - margin));

        var y = _lookupAnchor.Y + 18;

        if (y + size.Height > layer.Height - margin)
        {
            y = _lookupAnchor.Y - size.Height - gap;
        }

        y = Math.Clamp(y, margin, Math.Max(margin, layer.Height - size.Height - margin));

        Canvas.SetLeft(LookupCard, x);
        Canvas.SetTop(LookupCard, y);
    }
}
