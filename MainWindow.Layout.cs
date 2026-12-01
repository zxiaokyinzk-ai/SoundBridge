using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.IO;

namespace AudioRouter;

public partial class MainWindow
{
    private bool _layoutReady;
    private SourceVm? _removedFile;

    private void VoiceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_layoutReady) UpdateVoiceButtons();
    }

    private void GroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_layoutReady) UpdateGroupAction();
    }

    private void UpdateGroupAction()
    {
        int count = _vm.Outputs.Count(p => p.IsPhysical && p.InGroup);
        var hasSource = GroupSourcePicker.SelectedItem is SourceVm;
        ConnectGroupButton.IsEnabled = hasSource && count > 0;
        ConnectGroupButton.Content = count > 0 ? $"连接 {count} 台设备" : "选择输出设备";
        GroupHint.Text = !hasSource ? "先选一个声音来源，再勾选下方设备。" : count == 0 ? "勾选下方的耳机或音响，即可同时播放。" : $"已选 {count} 台设备 · 连接时保留该来源已有的输出。";
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) { SourceSearch.Clear(); SourceSearch.Focus(); }

    private async void ReleaseSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SourceVm row } && row.CanRelease)
            await RunActionAsync(() => ReleaseRowAsync(row));
    }

    private void UndoRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_removedFile == null || _vm.IsBusy) return;
        var removed = _removedFile;
        _removedFile = null; _vm.CanUndoRemove = false;
        if (_vm.Sources.Any(s => s.FilePath != null && string.Equals(Path.GetFullPath(s.FilePath), Path.GetFullPath(removed.FilePath!), StringComparison.OrdinalIgnoreCase)))
        { _vm.StatusText = "这个文件已在列表中，无需重复恢复。"; return; }
        AddRow(new SourceVm { Id = removed.Id, Name = removed.Name, Kind = removed.Kind, FilePath = removed.FilePath,
            Gain = removed.Gain, Muted = removed.Muted, Loop = removed.Loop, Status = "已恢复文件 · 选择输出设备后播放" });
        RefreshVoiceChoices();
        _vm.StatusText = "已恢复文件「" + removed.Name + "」，选择输出后再播放。";
    }

    private void DelayStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OutputPort port, Tag: string step } && int.TryParse(step, out int amount))
            port.DelayMs = Math.Clamp(port.DelayMs + amount, 0, 500);
    }

    private void DelayInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox input) return;
        input.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (!Validation.GetHasError(input)) Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void UseForSharing_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SourceVm source } || source.Kind == Audio.SourceKind.Microphone) return;
        if (_inputBound || _quickRoutes.Count != 0)
        { _vm.StatusText = "正在分享其他来源，请先断开游戏麦，再选择新的声音。"; return; }
        RefreshVoiceChoices();
        ShareSourcePicker.SelectedItem = source;
        NavVoice.IsChecked = true;
        VoicePage.ScrollToTop();
        _vm.StatusText = "已选择「" + source.Name + "」，确认麦克风和收听设备后即可连接。";
    }

    private int _sourceKindFilter;
    private void FilterSources(object sender, FilterEventArgs e) => e.Accepted =
        e.Item is SourceVm source && source.Name.Contains(SourceSearch?.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase) &&
        (_sourceKindFilter == 0 || source.Kind == (_sourceKindFilter switch { 1 => Audio.SourceKind.Process, 2 => Audio.SourceKind.File, _ => Audio.SourceKind.Microphone }));

    private void SourceKindFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_layoutReady) return;
        _sourceKindFilter = SourceKindFilter.SelectedIndex;
        if (Resources["SourceView"] is CollectionViewSource view) view.View?.Refresh();
    }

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
