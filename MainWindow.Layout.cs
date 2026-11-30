using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace AudioRouter;

public partial class MainWindow
{
    private void FilterSources(object sender, FilterEventArgs e) => e.Accepted =
        e.Item is SourceVm source && source.Name.Contains(SourceSearch?.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);

    private void SourceSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (Resources["SourceView"] is CollectionViewSource view) view.View?.Refresh();
    }

    internal void ShowConnectionCheck()
    {
        NavSettings.IsChecked = true;
        GameMicPanel.IsExpanded = true;
    }

    private void ShowCheck_Click(object sender, RoutedEventArgs e) => ShowConnectionCheck();
}
