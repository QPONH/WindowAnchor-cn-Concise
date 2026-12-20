using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WindowAnchor.Services;

internal sealed record RestoreResult(int Total, int Matched, int Verified, bool Switched, int TargetDesktop)
{
    public override string ToString()
    {
        string result = $"已恢复 {Verified}/{Total} 个窗口";
        if (Matched < Total) result += $"，跳过 {Total - Matched} 个未打开或匹配不明确的窗口";
        if (Matched > Verified) result += $"，{Matched - Verified} 个窗口未能验证";
        return result + (Switched ? $"。已切到桌面 {TargetDesktop}。" : $"。切换到桌面 {TargetDesktop} 失败。");
    }
}

internal static class Restore
{
    internal static bool CanRetry(Exception error, bool login, TimeSpan elapsed, int limit) =>
        login && elapsed.TotalSeconds < limit &&
        error is COMException or ShellNotReadyException or InvalidCastException;

    public static async Task<RestoreResult> Run(Layout layout, bool login, int targetDesktop,
        Action<string>? trace = null, bool useStages = true, Func<bool>? finish = null)
    {
        LocalStore.Validate(layout);
        var startup = Stopwatch.StartNew();
        var batch = new LoginBatch(layout.Windows);
        var active = new Dictionary<int, StageWait>();
        var completed = new HashSet<int>();
        Stage? Rule(int slot) => useStages ? layout.Windows[slot].Stage : null;
        var watches = (layout.Events ?? []).Where(e => useStages && layout.Windows.Any(w =>
            w.Stage?.When == StageTrigger.Custom && string.Equals(w.Stage.EventName,e.Name,StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(e => e.Name, e => new EventWatch(e), StringComparer.OrdinalIgnoreCase);
        foreach (var watch in watches.Values) watch.Poll(0);
        using var arrival = login ? new WindowArrival() : null;
        bool switched;
        while (true)
        {
            try
            {
                var shell = new DesktopShell();
                shell.EnsureCount(Math.Max(layout.Desktops.Length, targetDesktop));
                // 第一轮只转移已有窗口。跳过启动画面，不等应用到齐，也不激活窗口。
                var first = Assignment.Match(layout.Windows, Windows.Find(shell, batch.Wanted()), requireTitle: true);
                foreach (var (slot, live) in first)
                {
                    int desk = Rule(slot)?.Desktop - 1 ?? layout.Windows[slot].DeskIndex;
                    MoveTo(shell, live, shell.Order[desk]);
                }
                trace?.Invoke($"切换前匹配 {first.Count}/{layout.Windows.Length} 个窗口，目标桌面 {targetDesktop}");
                switched = await SwitchToDesktop(shell, targetDesktop);
                if (!switched && login && startup.Elapsed.TotalSeconds < 30)
                    throw new ShellNotReadyException("正在等待桌面切换。");
                break;
            }
            catch (Exception ex) when (CanRetry(ex, login, startup.Elapsed, 30))
            {
                await Task.Delay(250);
            }
        }

        trace?.Invoke(switched ? $"已切到桌面 {targetDesktop}，开始第二轮" : "未能确认切换，继续归位");
        // 切换后所有槽位重新匹配。后台等待从这里计时，Explorer 初始化不占用等待时间。
        var timer = Stopwatch.StartNew();
        int limit = login ? layout.WaitSeconds * 1000 : 1200;
        bool closed = false;
        var lastStatus = new string?[layout.Windows.Length];
        void Report(int slot, string state)
        {
            if (lastStatus[slot] == state) return;
            lastStatus[slot] = state;
            var saved = layout.Windows[slot];
            trace?.Invoke($"{saved.App.Process} → 桌面 {saved.DeskIndex + 1}  {state}");
        }

        while (true)
        {
            try
            {
                var shell = new DesktopShell();
                shell.EnsureCount(Math.Max(layout.Desktops.Length, targetDesktop));
                foreach (var watch in watches.Values)
                    if (!watch.Fired) watch.Poll(startup.ElapsedMilliseconds);
                bool skip = finish?.Invoke() == true;
                bool final = skip || timer.ElapsedMilliseconds >= limit;
                var destinations = ResolveDesktops(layout.Desktops, shell.Order);
                batch.Recheck(timer.ElapsedMilliseconds, (slot, live) =>
                    shell.DesktopOf(live.Raw) == destinations[layout.Windows[slot].DeskIndex]);

                var found = batch.Done.Count == layout.Windows.Length ? [] : Windows.Find(shell, batch.Wanted());
                foreach (var (slot, wait) in active.ToArray())
                {
                    if (Windows.Exists(wait.Window)) continue;
                    active.Remove(slot);
                    Report(slot, "等待中的窗口已关闭");
                }
                var next = batch.Select(found, timer.ElapsedMilliseconds, final, active);
                if (closed) next = next.Where(p => active.ContainsKey(p.Key)).ToDictionary();
                foreach (var (slot, live) in next.ToArray())
                {
                    if (skip)
                    {
                        active.Remove(slot);
                        completed.Add(slot);
                        continue;
                    }
                    if (Rule(slot) is not { } rule || completed.Contains(slot)) continue;
                    var custom = rule.When == StageTrigger.Custom ? watches[rule.EventName!] : null;
                    long now = timer.ElapsedMilliseconds;
                    if (!active.TryGetValue(slot, out var wait))
                    {
                        active[slot] = wait = new StageWait(rule, live, now);
                        Report(slot, $"分步归位，先到桌面 {rule.Desktop}，等待{rule.Description}");
                        if (login && MusicFloat.IsApple(live.Item.App.Process) &&
                            (rule.When == StageTrigger.Playback || custom?.Definition.Kind == EventKind.Playing &&
                             custom.Definition.MediaMatches("AppleMusic")))
                            _ = Task.Run(() => MusicFloat.Prepare(live));
                    }
                    var interim = shell.Order[rule.Desktop - 1];
                    if (!wait.Arrived && shell.DesktopOf(live.Raw) != interim) MoveTo(shell, live, interim);
                    string? reason = wait.Arrived || shell.DesktopOf(live.Raw) == interim ? wait.Check(now, custom) :
                        wait.ExpiredMove(now) ? "临时桌面移动失败" : null;
                    if (reason == null)
                    {
                        next.Remove(slot);
                        continue;
                    }
                    Report(slot, reason + "，开始最终归位");
                    active.Remove(slot);
                    completed.Add(slot);
                }
                closed |= final;
                bool holding = active.Count > 0;
                if (next.Count != 0)
                {
                    var verified = new HashSet<int>();
                    var previous = shell.Current;
                    await Arrange(shell, layout, next, verified, quick: !(final && next.Keys.Any(completed.Contains)));
                    var misplaced = next.Where(p => !verified.Contains(p.Key) &&
                        shell.DesktopOf(p.Value.Raw) != destinations[layout.Windows[p.Key].DeskIndex])
                        .Select(p => p.Key).ToHashSet();
                    batch.Record(next, verified, final, timer.ElapsedMilliseconds, misplaced);
                    foreach (var (slot, live) in next)
                    {
                        if (verified.Contains(slot))
                        {
                            Report(slot, Assignment.SameTitle(layout.Windows[slot].App, live.Item.App)
                                ? "已验证桌面、位置和状态" : "唯一窗口匹配，已验证桌面、位置和状态");
                        }
                        else if (!Windows.Visible(live)) Report(slot, "窗口已关闭或隐藏");
                        else if (shell.DesktopOf(live.Raw) == destinations[layout.Windows[slot].DeskIndex])
                            Report(slot, "桌面正确，位置或状态未确认");
                        else Report(slot, "移动未生效");
                    }

                    // 仅纠正本轮操作触发的跳转，避免后台等待时把用户切回去。
                    if (switched && previous == shell.Order[targetDesktop - 1] && shell.Current != previous &&
                        next.Values.Any(w => w.Raw.Hwnd == WindowAnchor.Native.NativeMethodsWindow.GetForegroundWindow()))
                        switched = await SwitchToDesktop(shell, targetDesktop);
                }

                if ((final && !holding) || (batch.Done.Count == layout.Windows.Length && (!login || batch.Settled)))
                {
                    for (int i = 0; i < layout.Windows.Length; i++)
                    {
                        if (batch.Done.ContainsKey(i)) continue;
                        bool seen = found.Any(w => string.Equals(w.Item.App.Process, layout.Windows[i].App.Process,
                            StringComparison.OrdinalIgnoreCase));
                        Report(i, seen ? "没有可唯一匹配的窗口" : "等待结束，未检测到可用窗口");
                    }
                    return new RestoreResult(layout.Windows.Length, batch.Done.Count, batch.Verified, switched, targetDesktop);
                }

                int interval = holding ? 220 : login && batch.Settled ? 450 : 180;
                int delay = final && holding ? interval : (int)Math.Clamp(limit - timer.ElapsedMilliseconds, 0, interval);
                if (arrival != null) await arrival.Wait(delay);
                else await Task.Delay(delay);
            }
            catch (Exception ex) when (CanRetry(ex, login, timer.Elapsed, layout.WaitSeconds) ||
                (active.Count > 0 && ex is COMException or ShellNotReadyException))
            {
                await Task.Delay(200);
            }
        }
    }

    internal static async Task<bool> SwitchToDesktop(DesktopShell shell, int targetDesktop)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            shell.SwitchTo(targetDesktop);
            foreach (int delay in new[] { 120, 200, 350 })
            {
                await Task.Delay(delay);
                if (shell.Current == shell.Order[targetDesktop - 1]) return true;
            }
        }
        return false;
    }

    // 桌面序号对应 Win + Tab 的顺序。Windows 重新创建或调整桌面时 GUID 可能变化。
    internal static Guid[] ResolveDesktops(Desk[] saved, IReadOnlyList<Guid> order)
    {
        if (order.Count < saved.Length)
            throw new ShellNotReadyException("桌面数量尚未补齐。");
        return order.Take(saved.Length).ToArray();
    }

    internal static async Task OpenDesktopAtStartup(int targetDesktop)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var shell = new DesktopShell();
                if (await SwitchToDesktop(shell, targetDesktop)) return;
                throw new ShellNotReadyException($"暂时无法切到桌面 {targetDesktop}。");
            }
            catch (Exception ex) when (CanRetry(ex, true, timer.Elapsed, 30))
            {
                await Task.Delay(300);
            }
        }
    }

    private static void MoveTo(DesktopShell shell, Live live, Guid desktop)
    {
        if (!Windows.Valid(live)) return;
        var w = live.Raw;
        if (DesktopShell.HasOwner(w))
        {
            try { shell.Move(w.TaskProxyOwnerHwnd, desktop); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException) { }
        }
        try
        {
            if (shell.DesktopOf(w) != desktop) shell.Move(w.Hwnd, desktop);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // 应用启动中可能尚未注册视图，由归属回读判断是否重试。
        }
    }

    internal static async Task<int> Arrange(DesktopShell shell, Layout layout, Dictionary<int, Live> matched,
        HashSet<int>? verified = null, bool quick = false)
    {
        var screens = Windows.Screens();
        var desktops = ResolveDesktops(layout.Desktops, shell.Order);
        var targets = matched.Select(kv => (
            Slot: kv.Key, Live: kv.Value,
            Desktop: desktops[layout.Windows[kv.Key].DeskIndex],
            Position: Windows.Adapt(layout.Windows[kv.Key].Position, screens))).ToArray();

        foreach (int delay in quick ? new[] { 120 } : new[] { 120, 350, 800 })
        {
            bool placed = false;
            foreach (var t in targets)
            {
                if (!Windows.Valid(t.Live)) continue;
                // 非激活方式调整窗口时，先移走再设位置，减少窗口在默认桌面停留的时间。
                // 最大化可能激活窗口，先应用状态再将其送往目标桌面。
                if (t.Position.Show != 3) MoveTo(shell, t.Live, t.Desktop);
                if (!Windows.Same(Windows.ReadPlacement(t.Live.Raw.Hwnd), t.Position))
                    placed |= Windows.Place(t.Live, t.Position);
            }
            if (placed) await Task.Delay(120);
            foreach (var t in targets)
            {
                MoveTo(shell, t.Live, t.Desktop);
            }
            if (targets.Length == 0) return 0;
            await Task.Delay(delay);
            verified?.Clear();
            int count = 0;
            foreach (var t in targets)
            {
                try
                {
                    if (Windows.Valid(t.Live) && shell.DesktopOf(t.Live.Raw) == t.Desktop &&
                        Windows.Same(Windows.ReadPlacement(t.Live.Raw.Hwnd), t.Position))
                    {
                        verified?.Add(t.Slot);
                        count++;
                    }
                }
                catch (COMException) { }
            }
            if (quick || count == targets.Length || delay == 800) return count;
        }
        return 0;
    }
}
