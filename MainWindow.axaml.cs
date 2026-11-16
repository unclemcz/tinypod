using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using tinypod.Views;

namespace tinypod;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, UserControl> _pages = new();

    /// <summary>True while the seek bar is being dragged.</summary>
    private bool _scrubbing;

    public MainWindow()
    {
        InitializeComponent();

        // The window binds to the composition root: the player bar and the sidebar read
        // from it, while every page brings its own view model.
        DataContext = Application.Current as App;

        // The popup of the timeline opens against the button that opens it, and it
        // opens upward — the player bar is at the bottom of the window.
        TimelinePopup.PlacementTarget = TimelineButton;

        // A line of the timeline that is picked closes the popup.
        if (DataContext is App app)
        {
            app.PlayerViewModel.ChapterPicked += (_, _) => TimelinePopup.IsOpen = false;
        }

        // The shortcuts are taken while the key is on its way down to the control
        // that has the focus, so a button does not swallow the space bar first.
        AddHandler(InputElement.KeyDownEvent, OnShortcutKey, RoutingStrategies.Tunnel);

        // The space bar is taken back when it is let go: a button clicks on the
        // release of the space bar, not on the press (see OnShortcutReleased).
        AddHandler(InputElement.KeyUpEvent, OnShortcutReleased, RoutingStrategies.Tunnel);

        Navigate("subscriptions");
    }

    /// <summary>
    /// The keyboard of the player bar: the space bar plays and pauses, the arrow keys
    /// to the left and to the right move the playback.
    ///
    /// The keys are the ones of the buttons next to the play button, so they do what
    /// those buttons do — the same commands are called.
    /// </summary>
    private void OnShortcutKey(object? sender, KeyEventArgs e)
    {
        // A key that was handled already belongs to a control above the window.
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || DataContext is not App app)
        {
            return;
        }

        if (IsTyping())
        {
            // In a field the user types in, the space is a space and the arrow keys
            // move the caret.
            return;
        }

        if (TimelinePopup.IsOpen && e.Key is Key.Left or Key.Right)
        {
            // The popup of the timeline is open: the arrow keys belong to the list
            // of the lines in it, not to the playback.
            return;
        }

        switch (e.Key)
        {
            case Key.Space:
                app.PlayerViewModel.TogglePlayPauseCommand.Execute(null);
                break;
            case Key.Left:
                app.PlayerViewModel.BackCommand.Execute(null);
                break;
            case Key.Right:
                app.PlayerViewModel.ForwardCommand.Execute(null);
                break;
            default:
                return;
        }

        // The control that has the focus does not get the key any more: the space
        // bar of a button would open the button.
        e.Handled = true;
    }

    /// <summary>
    /// Takes the space bar back when it is let go.
    ///
    /// The press alone is not enough: a Button clicks on the *release* of the
    /// space bar (its default ClickMode is Release). Its OnKeyUp asks nothing of
    /// the key but that the button has the focus — it does not look at the press
    /// that sets IsPressed, and that press never ran, because OnShortcutKey had
    /// marked it handled. So a focused button would be clicked on every space,
    /// right after the playback had been toggled: the space bar of the 快进 button
    /// moved the playback on *and* toggled it, and the one of the play button
    /// toggled it twice — which is no change at all.
    ///
    /// The work is done when the key goes down, so nothing is done here but
    /// swallowing the key. The guards are the ones of OnShortcutKey: a key the
    /// user types belongs to the field (a space in the search box is a space),
    /// and a modifier means the key is somebody else's.
    /// </summary>
    private void OnShortcutReleased(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Space || e.KeyModifiers != KeyModifiers.None || IsTyping())
        {
            return;
        }

        e.Handled = true;
    }

    /// <summary>
    /// True when the focus is in a field the user types in: a text box or a
    /// number field — the controls whose space is a space of text.
    /// </summary>
    /// <remarks>
    /// The space bar belongs to the player wherever the focus is; a text field
    /// is the one exception, and it has to be, because its space does not come
    /// from the key at all: the character arrives through the text input
    /// (TextInput), which the key handler cannot stop. Taking the key there
    /// would toggle the playback *and* still type the space.
    ///
    /// Every other control leaves the key to the player: a button, a list item,
    /// a combo box and the items of its open dropdown do not answer to the space
    /// bar any more. A combo box is still opened with Enter or the mouse; its
    /// dropdown does not open on space. An editable combo box carries a text box
    /// and is covered by the rule above.
    /// </remarks>
    private bool IsTyping()
    {
        var focused = FocusManager?.GetFocusedElement() as Visual;

        for (var element = focused; element is not null; element = element.GetVisualParent())
        {
            if (element is TextBox or MaskedTextBox or AutoCompleteBox or NumericUpDown)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Switches the content area to the requested page.</summary>
    private void Navigate(string key)
    {
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "subscriptions" => new SubscriptionsPage(),
                "manage" => new ManagePage(),
                "history" => new HistoryPage(),
                "batch" => new BatchPage(),
                "settings" => new SettingsPage(),
                "transcript" => new TranscriptPage(),
                _ => new SubscriptionsPage(),
            };

            if (page is TranscriptPage transcript)
            {
                transcript.BackRequested += (_, _) => Navigate("subscriptions");
            }

            if (page is SubscriptionsPage subscriptions)
            {
                // "添加订阅" sends the user to the subscription management page.
                subscriptions.AddSubscriptionRequested += (_, _) => Navigate("manage");
            }

            _pages[key] = page;
        }

        PageHost.Content = page;

        foreach (var nav in new[] { NavSubscriptions, NavManage, NavHistory, NavSettings, NavBatch, NavTranscript })
        {
            nav.IsChecked = nav.Tag as string == key;
        }
    }

    private void OnNavClick(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string key })
        {
            Navigate(key);
        }
    }

    /// <summary>
    /// Opens and closes the popup of the timeline.
    ///
    /// The button cannot be opened with the space bar: the space bar belongs to the
    /// player everywhere but in a field, so the popup is opened with the mouse or
    /// with Enter.
    /// </summary>
    private void OnTimelineClick(object? sender, RoutedEventArgs e)
    {
        TimelinePopup.IsOpen = !TimelinePopup.IsOpen;
    }

    /// <summary>
    /// Shows the transcript of the episode that is playing. The button is only there
    /// when an episode is loaded, so there always is one.
    /// </summary>
    private void OnOpenTranscript(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not App app)
        {
            return;
        }

        app.TranscriptViewModel.ShowEpisode(app.PlayerViewModel.CurrentEpisode);

        Navigate("transcript");
    }

    /// <summary>Remembers how wide the seek bar is, so the fill can be sized in pixels.</summary>
    private void OnSeekTrackSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is App app)
        {
            app.PlayerViewModel.TrackWidth = e.NewSize.Width;
        }
    }

    /// <summary>
    /// Starts a drag on the seek bar. The bar follows the pointer from now on, and the
    /// playback jumps to the point it is released at.
    /// </summary>
    private void OnSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not App app || sender is not Control track)
        {
            return;
        }

        if (!e.GetCurrentPoint(track).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (app.PlayerViewModel.Duration <= TimeSpan.Zero)
        {
            // Nothing is loaded, so there is nowhere to jump to.
            return;
        }

        var position = PositionAt(e, track);

        _scrubbing = true;
        e.Pointer.Capture(track);
        app.PlayerViewModel.BeginScrub(position);
    }

    /// <summary>Follows the pointer while the seek bar is dragged.</summary>
    private void OnSeekMoved(object? sender, PointerEventArgs e)
    {
        if (!_scrubbing || DataContext is not App app || sender is not Control track)
        {
            return;
        }

        app.PlayerViewModel.UpdateScrub(PositionAt(e, track));
    }

    /// <summary>Ends the drag on the seek bar and jumps to the point it was released at.</summary>
    private void OnSeekReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_scrubbing || DataContext is not App app || sender is not Control track)
        {
            return;
        }

        _scrubbing = false;
        e.Pointer.Capture(null);
        app.PlayerViewModel.EndScrub(PositionAt(e, track));
    }

    /// <summary>The point of the file the pointer is over on the seek bar.</summary>
    private TimeSpan PositionAt(PointerEventArgs e, Control track)
    {
        if (DataContext is not App app)
        {
            return TimeSpan.Zero;
        }

        var duration = app.PlayerViewModel.Duration;
        var width = track.Bounds.Width;
        if (duration <= TimeSpan.Zero || width <= 0)
        {
            return TimeSpan.Zero;
        }

        var ratio = Math.Clamp(e.GetPosition(track).X / width, 0, 1);
        return duration * ratio;
    }
}
