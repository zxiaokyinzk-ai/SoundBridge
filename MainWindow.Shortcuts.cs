using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AudioRouter;

public partial class MainWindow
{
    private HwndSource? _shortcutSource;
    private readonly List<int> _registeredShortcuts = [];
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private void InitializeShortcuts()
    {
        _shortcutSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _shortcutSource!.AddHook(ShortcutMessage);
        var failures = new List<string>();
        foreach (var shortcut in new[] { (Id: 7101, Key: 0x20u, Label: "Ctrl+Alt+空格"), (Id: 7102, Key: 0x4Du, Label: "Ctrl+Alt+M") })
        {
            if (RegisterHotKey(_shortcutSource.Handle, shortcut.Id, 0x4003, shortcut.Key)) _registeredShortcuts.Add(shortcut.Id);
            else failures.Add(shortcut.Label);
        }
        ShortcutStatus.Text = failures.Count == 0 ? "Ctrl+Alt+空格：显示 / 隐藏窗口　 ·　Ctrl+Alt+M：静音 / 恢复分享音乐" :
            "未能注册快捷键：" + string.Join("、", failures) + "。可能已被其他程序占用，仍可使用按钮或托盘菜单。";
    }

    private IntPtr ShortcutMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0312 || !_registeredShortcuts.Contains(wParam.ToInt32())) return IntPtr.Zero;
        handled = true;
        if (wParam.ToInt32() == 7101)
        {
            if (IsVisible && WindowState != WindowState.Minimized) Hide();
            else ((App)Application.Current).RestoreMainWindow();
        }
        else ToggleSharedMusic();
        return IntPtr.Zero;
    }

    private void DisposeShortcuts()
    {
        if (_shortcutSource == null) return;
        foreach (var id in _registeredShortcuts) UnregisterHotKey(_shortcutSource.Handle, id);
        _registeredShortcuts.Clear();
        _shortcutSource.RemoveHook(ShortcutMessage);
    }

    private bool _sharedMusicMuted;
    internal void ToggleSharedMusic()
    {
        if (_closing || _vm.IsBusy) return;
        if (!_inputBound || _sendMusicId == null || _sendCableId == null)
        { _vm.StatusText = "请先连接游戏麦，再切换分享音乐静音。"; return; }
        if (!_vm.Sources.Any(s => s.Id == _sendMusicId))
        { _vm.StatusText = "音乐来源已退出，可断开游戏麦后重新选择来源。"; return; }
        _sharedMusicMuted = !_sharedMusicMuted;
        _router.Engine.SetRouteGain(_sendMusicId, _sendCableId, _sharedMusicMuted ? 0 : (float)MusicSendVolume.Value / 100);
        UpdateVoiceButtons();
        _vm.StatusText = _sharedMusicMuted ? "分享音乐已静音，人声和本地收听保持不变。" : "已恢复分享音乐。";
    }
    private void ToggleSharedMusic_Click(object sender, RoutedEventArgs e) => ToggleSharedMusic();
}
