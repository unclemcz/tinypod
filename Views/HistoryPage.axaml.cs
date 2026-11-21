using System;
using System.Collections.Specialized;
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

        // The dates under the bars are placed on the width of the plot, so
        // they are rebuilt when the bars change and when the page is resized.
        _viewModel.Bars.CollectionChanged += OnBarsChanged;
        AxisLabels.SizeChanged += (_, _) => RebuildAxisLabels();
    }

    private void OnBarsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildAxisLabels();

    /// <summary>
    /// Puts the dates under the bars: each one on the middle of the bar it
    /// names, and the first and the last kept inside the plot. A date of the
    /// month view is wider than the bar under it, so a cell of its own cuts
    /// it — the labels are placed on the width of the plot instead.
    /// </summary>
    private void RebuildAxisLabels()
    {
        AxisLabels.Children.Clear();

        var bars = _viewModel.Bars;
        var width = AxisLabels.Bounds.Width;

        if (bars.Count == 0 || width <= 0)
        {
            return;
        }

        for (var i = 0; i < bars.Count; i++)
        {
            var text = bars[i].AxisLabel;

            if (text.Length == 0)
            {
                continue;
            }

            // The font of the window is set on the label before it is measured:
            // a label that is not in the tree yet would be measured with another
            // one, and the first and the last are placed by their width.
            var label = new TextBlock { Text = text, FontSize = 10.5, FontFamily = FontFamily };
            label.Classes.Add("faint");
            label.Measure(Size.Infinity);

            var x = (i + 0.5) / bars.Count * width - label.DesiredSize.Width / 2;
            x = Math.Clamp(x, 0, Math.Max(0, width - label.DesiredSize.Width));

            Canvas.SetLeft(label, x);
            AxisLabels.Children.Add(label);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The numbers change while the app runs: the time that was heard grows,
        // and an episode can be downloaded or transcribed.
        _ = _viewModel.RefreshAsync();
    }
}
