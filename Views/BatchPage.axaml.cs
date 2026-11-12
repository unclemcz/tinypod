using System;
using Avalonia;
using Avalonia.Controls;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class BatchPage : UserControl
{
    private readonly BatchViewModel _viewModel;

    public BatchPage()
    {
        InitializeComponent();

        _viewModel = (App.Current as App)?.BatchViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // A download that finished in the meantime belongs in the list.
        _ = _viewModel.InitialiseAsync();
    }

    /// <summary>Remembers how wide the progress bar is, so the fill can be sized in pixels.</summary>
    private void OnProgressTrackSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _viewModel.ProgressTrackWidth = e.NewSize.Width;
    }
}
