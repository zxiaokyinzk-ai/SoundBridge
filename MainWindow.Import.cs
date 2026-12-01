using System.IO;
using System.Windows;
using AudioRouter.Audio;
using Microsoft.Win32;

namespace AudioRouter;

public partial class MainWindow
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma", ".aiff", ".aif" };

    private async Task ImportAudioAsync(IEnumerable<string> paths)
    {
        bool targetGroup = NavSpeakers.IsChecked == true;
        await RunActionAsync(async () =>
        {
            var result = await Task.Run(() => CollectAudioFiles(paths));
            var existing = _vm.Sources.Where(s => s.FilePath != null).Select(s => Path.GetFullPath(s.FilePath!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            SourceVm? first = null;
            int added = 0;
            foreach (var file in result.Files)
            {
                if (!existing.Add(file)) continue;
                var row = new SourceVm { Id = Guid.NewGuid().ToString("N"), Name = Path.GetFileName(file), Kind = SourceKind.File, FilePath = file, Loop = false, Status = "音频文件 · 选择输出设备后单次播放" };
                AddRow(row); first ??= row; added++;
            }
            RefreshVoiceChoices();
            if (first != null)
            {
                if (targetGroup) GroupSourcePicker.SelectedItem = first;
                else if (!_inputBound) ShareSourcePicker.SelectedItem = first;
            }
            _vm.StatusText = $"已导入 {added} 个音频文件 · 重复或不支持的文件已跳过" + (result.Skipped > 0 ? $" · {result.Skipped} 个路径无法读取" : "");
        });
    }

    internal static (List<string> Files, int Skipped) CollectAudioFiles(IEnumerable<string> paths)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(paths);
        int skipped = 0;
        while (pending.TryPop(out var path))
        {
            try
            {
                string full = Path.GetFullPath(path);
                if (Directory.Exists(full))
                {
                    if (!directories.Add(full) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (var entry in Directory.EnumerateFileSystemEntries(full)) pending.Push(entry);
                }
                else if (File.Exists(full) && AudioExtensions.Contains(Path.GetExtension(full))) files.Add(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { skipped++; }
        }
        return (files.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(), skipped);
    }

    private async void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "导入文件夹中的音频", Multiselect = true };
        if (dialog.ShowDialog(this) == true) await ImportAudioAsync(dialog.FolderNames);
    }
    private void AudioDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }
    private async void AudioDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) { e.Handled = true; await ImportAudioAsync(paths); }
    }
}
