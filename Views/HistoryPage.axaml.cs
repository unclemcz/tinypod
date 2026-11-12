using System;
using Avalonia;
using Avalonia.Controls;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class HistoryPage : UserControl
{
    private readonly HistoryViewModel _viewModel;

    public HistoryPage()
    {
        InitializeComponent();

        _viewModel = (App.Current as App)?.HistoryViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The numbers change while the app runs: the time that was heard grows,
        // and an episode can be downloaded or transcribed.
        _ = _viewModel.RefreshAsync();
    }
}
