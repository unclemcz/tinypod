using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class SubscriptionsPage : UserControl
{
    private readonly SubscriptionsViewModel _viewModel;

    public SubscriptionsPage()
    {
        InitializeComponent();

        _viewModel = (App.Current as App)?.SubscriptionsViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;

        // The window listens for this and shows the subscription management page.
        _viewModel.AddSubscriptionRequested += OnAddSubscriptionRequested;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Loading is idempotent, so this only reads the feed list the first time.
        _ = _viewModel.InitialiseAsync();
    }

    /// <summary>Shows the episodes of the podcast that was clicked.</summary>
    private void OnPodcastPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            sender is Border { DataContext: PodcastListItemViewModel podcast })
        {
            _viewModel.SelectPodcastCommand.Execute(podcast);
        }
    }

    /// <summary>Opens the menu of the button that was clicked.</summary>
    private void OnMoreClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu })
        {
            menu.Open((Button)sender);
        }
    }

    /// <summary>Lets the window know that the user wants to add a subscription.</summary>
    private void OnAddSubscriptionRequested(object? sender, EventArgs e) =>
        AddSubscriptionRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised when the user asks to add a subscription.</summary>
    public event EventHandler? AddSubscriptionRequested;
}
