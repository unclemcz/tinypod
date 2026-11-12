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

        // The shortcuts are taken while the key is on its way down to the control
        // that has the focus, so a button does not swallow the space bar first.
        AddHandler(InputElement.KeyDownEvent, OnShortcutKey, RoutingStrategies.Tunnel);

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
    /// True when the focus is in a field the user types in: a text box, a combo box
    /// or a number field.
    /// </summary>
    private bool IsTyping()
    {
        var focused = FocusManager?.GetFocusedElement() as Visual;

        for (var element = focused; element is not null; element = element.GetVisualParent())
        {
            if (element is TextBox or MaskedTextBox or AutoCompleteBox or NumericUpDown or ComboBox)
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
