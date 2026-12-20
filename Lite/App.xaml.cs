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
    private bool finish;
    internal bool CanFinish { get; private set; }
    internal void FinishWaiting() { finish = true; CanFinish = false; }
    private string? notice;
    internal Preferences Options { get; private set; } = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool login = e.Args is ["--login"];
        try
        {
            showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WindowAnchorLite.Show");
            gate = new Mutex(true, @"Local\WindowAnchorLite.Layout", out bool first);
            if (!first)
            {
                if (!login) showRequest.Set();
                Shutdown();
                return;
            }
            LocalStore.StartupTrace(login ? "登录启动" : "手动启动", login, reset: true);
            try { Options = Preferences.Read(LocalStore.SettingsPath); }
            catch (Exception) { notice = "设置读取失败，已使用默认设置。请重新选择所需选项。"; }
            listener = ThreadPool.RegisterWaitForSingleObject(showRequest, (_, _) =>
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.InvokeAsync(ShowEditor);
            }, null, Timeout.Infinite, false);

            Layout? layout = null;
            try { layout = LocalStore.Load(); }
            catch (Exception ex) { notice = Describe(ex); LocalStore.Report(notice); }
            Task startup = layout != null
                ? RestoreLayout(layout, login, exitAfter: login)
                : OpenDesktopAtStartup(login);
            tray = new Tray(() => Dispatcher.InvokeAsync(ShowEditor), () => Dispatcher.InvokeAsync(() => Shutdown()));
            tray.SetDark(Options.Dark);
            tray.Busy(working);
            if (!login) LocalStore.UpgradeStartup();
            await startup;
            if (!Options.StartInTray && editor == null && !Dispatcher.HasShutdownStarted) ShowEditor();
        }
        catch (Exception ex)
        {
            string message = Describe(ex);
            if (login) LocalStore.Report(message);
            else MessageBox.Show(message, "WindowAnchor", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
        }
    }

    private async Task OpenDesktopAtStartup(bool login)
    {
        try
        {
            await Restore.OpenDesktopAtStartup(Options.StartupDesktop);
            LocalStore.StartupTrace($"已确认桌面 {Options.StartupDesktop}", login);
        }
        catch (Exception ex)
        {
            notice = Describe(ex);
            LocalStore.StartupTrace("切换失败 " + notice, login);
            LocalStore.Report(notice);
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
            Theme.Apply(Options.Dark);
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

    internal async Task RestoreLayout(Layout layout, bool login, bool exitAfter = true)
    {
        if (working) return;
        working = true;
        finish = false;
        CanFinish = (login || exitAfter) && layout.Windows.Any(w => w.Stage != null);
        notice = $"正在整理窗口，切到桌面 {Options.StartupDesktop} 前后都会归位。";
        editor?.DisplayState(true, notice);
        tray?.Busy(true);
        bool exit = false;
        try
        {
            var result = await Restore.Run(layout, login, Options.StartupDesktop,
                message =>
                {
                    LocalStore.StartupTrace(message, login);
                    if (message.Contains("分步归位") || message.Contains("最终归位"))
                    {
                        notice = message;
                        editor?.DisplayState(true, message);
                    }
                }, useStages: login || exitAfter, finish: () => finish);
            notice = result.ToString();
            exit = exitAfter && Options.ShouldExit(result.Switched);
        }
        catch (Exception ex) { notice = Describe(ex); }
        finally
        {
            LocalStore.StartupTrace(notice!, login);
            LocalStore.Report(notice!);
            working = false;
            CanFinish = false;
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
