using System.IO;
using System.Text.Json;
using System.Windows;
using AudioRouter.Audio;
using AudioRouter.Windows;

namespace AudioRouter;

public partial class App : Application
{
    private EventWaitHandle? _activateWindow;
    private RegisteredWaitHandle? _activationListener;
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 2 && e.Args[0] is "--hardware-test" or "--test-source")
        {
            ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var directory=Path.GetFullPath(e.Args[1]);
            try
            {
                if(e.Args[0]=="--test-source") await Task.Run(()=>AudioHardwareTest.RunSourceAsync(directory));
                else
                {
                    var tests=await Task.Run(()=>AudioHardwareTest.RunAsync(directory));
                    File.WriteAllText(Path.Combine(directory,"result.json"),JsonSerializer.Serialize(new { Success=true,Tests=tests },new JsonSerializerOptions { WriteIndented=true }));
                }
                Shutdown(0);
            }
            catch(Exception ex)
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory,e.Args[0]=="--test-source"?"child-error.txt":"result.json"),JsonSerializer.Serialize(new { Success=false,Error=ex.ToString() },new JsonSerializerOptions { WriteIndented=true }));
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length > 0 && e.Args[0] is "--self-test" or "--diagnostics")
        {
            var path = e.Args.Length > 1 ? e.Args[1] : Path.Combine(AppContext.BaseDirectory, "diagnostics.json");
            try
            {
                object result = e.Args[0] == "--self-test"
                    ? new { Success = true, Tests = AudioEngineSelfTest.Run().Concat(await FilePlaybackTransportSelfTest.RunAsync()).Concat(VoiceDuckingSelfTest.Run()).Concat(SceneStoreSelfTest.Run()).ToList() }
                    : new { Success = true, Windows = Environment.OSVersion.Version.ToString(), Devices = AudioDeviceService.GetDevices(), Applications = AudioDeviceService.GetApplications(), GameMicrophone = GameMicrophoneCheck.Read() };
                File.WriteAllText(path, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                Shutdown(0);
            }
            catch (Exception ex)
            {
                File.WriteAllText(path, JsonSerializer.Serialize(new { Success = false, Error = ex.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
                Shutdown(1);
            }
            return;
        }
        base.OnStartup(e);
        _activateWindow = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundBridge.ActivateWindow", out var first);
        if (!first)
        {
            _activateWindow.Set();
            Shutdown();
            return;
        }
        _activationListener = ThreadPool.RegisterWaitForSingleObject(_activateWindow, (_, _) =>
            Dispatcher.BeginInvoke(RestoreMainWindow), null, Timeout.Infinite, false);
        SoundBridgeTheme.Apply(SoundBridgeTheme.Load());
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        // Older shortcuts may still pass --launcher; all normal launches now open the workspace.
        MainWindow = new MainWindow();
        CreateTray();
        MainWindow.Show();
    }

    internal void RestoreMainWindow()
    {
        if (MainWindow is not { } window) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void CreateTray()
    {
        _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
            ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("打开 Hushen工具箱", null, (_, _) => Dispatcher.BeginInvoke(RestoreMainWindow));
        menu.Items.Add("静音 / 恢复分享音乐", null, (_, _) => Dispatcher.BeginInvoke(() =>
        { if (MainWindow is MainWindow window) window.ToggleSharedMusic(); }));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            RestoreMainWindow();
            if (MainWindow is MainWindow window) window.RequestExit();
        }));
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = _trayIcon, Text = "Hushen工具箱 · 后台音频服务", ContextMenuStrip = menu, Visible = true
        };
        _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(RestoreMainWindow);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
        }
        _trayIcon?.Dispose();
        _activationListener?.Unregister(null);
        _activateWindow?.Dispose();
        base.OnExit(e);
    }
}
