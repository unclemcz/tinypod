using Avalonia.Controls;
using Avalonia.Input;
using Avalonia;
using tinypod.ViewModels;

namespace tinypod.Views;

public partial class ManagePage : UserControl
{
    private readonly ManageViewModel _viewModel;

    public ManagePage()
    {
        InitializeComponent();

        _viewModel = (App.Current as App)?.ManageViewModel
                     ?? throw new InvalidOperationException("The application is not running.");
        DataContext = _viewModel;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // Loading is idempotent, so this only fetches the feed list the first time.
        _ = _viewModel.InitialiseAsync();
    }

    /// <summary>Runs the iTunes search when Enter is pressed in the search box.</summary>
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        _viewModel.SearchCommand.Execute(null);
    }
}
