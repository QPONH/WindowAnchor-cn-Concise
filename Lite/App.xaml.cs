using System.Windows;
using System.Windows.Interop;
using WindowAnchor.Services;
using WindowAnchor.Shell;

namespace WindowAnchor;

public partial class App : Application
{
    private Mutex? gate;
    private EventWaitHandle? showRequest;
    private RegisteredWaitHandle? listener;
    private Tray? tray;
    private MainWindow? editor;
    private bool working;
    private string? notice;
    internal Preferences Options { get; private set; } = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool login = e.Args is ["--login"];
        try
        {
            if (login && !LocalStore.Registered()) { Shutdown(); return; }
            showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WindowAnchorLite.Show");
            gate = new Mutex(true, @"Local\WindowAnchorLite.Layout", out bool first);
            if (!first)
            {
                if (!login) showRequest.Set();
                Shutdown();
                return;
            }
            try { Options = Preferences.Read(LocalStore.SettingsPath); }
            catch (Exception) { notice = "设置读取失败，已使用默认设置。请重新选择所需选项。"; }
            Theme.Apply(Options.Dark);
            tray = new Tray(() => Dispatcher.InvokeAsync(ShowEditor), () => Dispatcher.InvokeAsync(() => Shutdown()));
            tray.SetDark(Options.Dark);
            listener = ThreadPool.RegisterWaitForSingleObject(showRequest, (_, _) =>
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(ShowEditor);
            }, null, Timeout.Infinite, false);

            Layout? layout = null;
            if (login)
            {
                try { layout = LocalStore.Load(); }
                catch (Exception ex) { notice = Describe(ex); LocalStore.Report(notice); }
            }
            if (!Options.StartInTray) ShowEditor();
            if (layout != null) await RestoreLayout(layout, true);
        }
        catch (Exception ex)
        {
            string message = Describe(ex);
            if (login) LocalStore.Report(message);
            else MessageBox.Show(message, "WindowAnchor", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    internal void SetOptions(Preferences updated)
    {
        updated.Write(LocalStore.SettingsPath);
        Options = updated;
        Theme.Apply(updated.Dark);
        tray?.SetDark(updated.Dark);
        if (editor != null) Theme.Title(editor, updated.Dark);
    }

    private void ShowEditor()
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (editor == null)
        {
            editor = new MainWindow();
            MainWindow = editor;
            editor.Closed += (_, _) => Shutdown();
        }
        // Bring our own window to the user's active desktop, never switch back to its old desktop.
        try
        {
            var h = new WindowInteropHelper(editor).Handle;
            if (h != 0)
            {
                var shell = new DesktopShell();
                if (shell.DesktopOf(h) != shell.Current) shell.Move(h, shell.Current);
            }
        }
        catch (Exception) { /* Explorer may still be starting. */ }
        bool hidden = !editor.IsVisible;
        editor.WindowState = WindowState.Normal;
        editor.Show();
        editor.Activate();
        if (hidden && !working) editor.RefreshList();
        editor.DisplayState(working, notice);
        if (!working) notice = null;
    }

    internal async Task RestoreLayout(Layout layout, bool login)
    {
        if (working) return;
        working = true;
        notice = login ? "正在等待自启动应用，随后将整理窗口并切到桌面 2。" : "正在整理窗口，完成后将切到桌面 2。";
        editor?.DisplayState(true, notice);
        tray?.Busy(true);
        bool exit = false;
        try
        {
            var result = await Restore.Run(layout, login);
            notice = result.ToString();
            exit = Options.ShouldExit(result.OnSecond);
        }
        catch (Exception ex) { notice = Describe(ex); }
        finally
        {
            LocalStore.Report(notice!);
            working = false;
            tray?.Busy(false);
        }
        if (exit) { Shutdown(); return; }
        if (editor?.IsVisible == true) editor.RefreshList();
        editor?.DisplayState(false, notice);
        if (editor?.IsVisible == true) notice = null;
    }

    internal static string Describe(Exception ex) => ex switch
    {
        System.Runtime.InteropServices.COMException => $"无法连接 Windows 虚拟桌面服务，请等待资源管理器就绪后重试。（0x{ex.HResult:X8}）",
        System.Text.Json.JsonException => "无法读取已保存的布局。请重新保存。",
        UnauthorizedAccessException => "没有权限写入设置，请检查当前账户的访问权限。",
        _ => ex.Message
    };

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        showRequest?.Dispose();
        tray?.Dispose();
        gate?.Dispose();
        base.OnExit(e);
    }
}
