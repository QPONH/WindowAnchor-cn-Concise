using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WindowAnchor.Services;

internal sealed record RestoreResult(int Total, int Matched, int Verified, bool OnSecond)
{
    public override string ToString()
    {
        string result = $"已恢复 {Verified}/{Total} 个窗口";
        if (Matched < Total) result += $"，跳过 {Total - Matched} 个未打开或匹配不明确的窗口";
        if (Matched > Verified) result += $"，{Matched - Verified} 个窗口未能验证";
        return result + (OnSecond ? "。当前为桌面 2。" : "。切换到桌面 2 失败。");
    }
}

internal static class Restore
{
    internal static bool CanRetry(Exception error, bool login, TimeSpan elapsed, int limit) =>
        login && elapsed.TotalSeconds < limit &&
        error is COMException or ShellNotReadyException or InvalidCastException;

    // 登录时只观察，不在自启动程序陆续创建窗口时争夺焦点。
    public static async Task<RestoreResult> Run(Layout layout, bool login)
    {
        LocalStore.Validate(layout);
        var timer = Stopwatch.StartNew();
        string? previous = null;
        var unchanged = TimeSpan.Zero;
        while (true)
        {
            try
            {
                var shell = new DesktopShell();
                var capture = Windows.Read(shell);
                var matched = Assignment.Match(layout.Windows, capture.Windows);
                if (login && timer.Elapsed.TotalSeconds < layout.WaitSeconds)
                {
                    var key = string.Join(";", Windows.Screens()) + "|" + string.Join(";",
                        matched.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value.Raw.Hwnd}"));
                    if (key != previous) { previous = key; unchanged = timer.Elapsed; }
                    if (matched.Count != layout.Windows.Length || timer.Elapsed.TotalSeconds < 6 ||
                        (timer.Elapsed - unchanged).TotalSeconds < 3)
                    {
                        await Task.Delay(1500);
                        continue;
                    }
                }
                // 缺少的桌面追加到末尾，保留用户自行新建的其他桌面。
                shell.EnsureCount(Math.Max(2, layout.Desktops.Length));
                matched = Assignment.Match(layout.Windows, Windows.Read(shell).Windows);
                int verified = await Arrange(shell, layout, matched);
                bool switched = await FinishOnSecond(shell);
                return new RestoreResult(layout.Windows.Length, matched.Count, verified, switched);
            }
            catch (Exception ex) when (CanRetry(ex, login, timer.Elapsed, layout.WaitSeconds))
            {
                previous = null;
                await Task.Delay(1500);
            }
        }
    }

    internal static async Task<bool> FinishOnSecond(DesktopShell shell)
    {
        // SetWindowPlacement may activate a background window asynchronously.
        // Let activation settle before doing the final switch, then verify the actual GUID.
        await Task.Delay(450);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            shell.SwitchToSecond();
            await Task.Delay(650);
            if (shell.Current == shell.Order[1]) return true;
        }
        return false;
    }

    internal static async Task<int> Arrange(DesktopShell shell, Layout layout, Dictionary<int, Live> matched)
    {
        var screens = Windows.Screens();
        var targets = matched.Select(kv => (
            Live: kv.Value,
            Desktop: shell.Order[layout.Windows[kv.Key].DeskIndex],
            Position: Windows.Adapt(layout.Windows[kv.Key].Position, screens))).ToArray();

        foreach (int delay in new[] { 400, 800, 1200 })
        {
            bool placed = false;
            foreach (var t in targets)
            {
                if (!Windows.Valid(t.Live)) continue;
                // Applying maximize after moving can pull the user across desktops.
                if (!Windows.Same(Windows.ReadPlacement(t.Live.Raw.Hwnd), t.Position))
                    placed |= Windows.Place(t.Live, t.Position);
            }
            if (placed) await Task.Delay(250);
            foreach (var t in targets)
            {
                if (!Windows.Valid(t.Live)) continue;
                var w = t.Live.Raw;
                try
                {
                    if (DesktopShell.HasOwner(w))
                    {
                        try { shell.Move(w.TaskProxyOwnerHwnd, t.Desktop); }
                        catch (COMException) { }
                        catch (InvalidOperationException) { }
                    }
                    if (shell.DesktopOf(w) != t.Desktop) shell.Move(w.Hwnd, t.Desktop);
                }
                catch (COMException) { }
                catch (InvalidOperationException) { }
            }
            if (targets.Length == 0) return 0;
            await Task.Delay(delay);
            int count = 0;
            foreach (var t in targets)
            {
                try
                {
                    if (Windows.Valid(t.Live) && shell.DesktopOf(t.Live.Raw) == t.Desktop &&
                        Windows.Same(Windows.ReadPlacement(t.Live.Raw.Hwnd), t.Position)) count++;
                }
                catch (COMException) { }
            }
            if (count == targets.Length || delay == 1200) return count;
        }
        return 0;
    }
}
