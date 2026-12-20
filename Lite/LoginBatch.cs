namespace WindowAnchor.Services;

// 每个布局槽位只接收一个窗口。已归位的窗口不再参与匹配，避免覆盖用户后续的移动。
internal sealed class LoginBatch(SavedWindow[] saved)
{
    private readonly Dictionary<int, (nint Handle, uint Pid, long Since, int Attempts, long NextTry)> pending = new();
    private readonly HashSet<int> failed = new();
    private readonly Dictionary<int, long> settling = new();
    private const int SettleMilliseconds = 2000;

    internal Dictionary<int, Live> Done { get; } = new();
    internal int Verified => Done.Keys.Count(slot => !failed.Contains(slot));

    internal HashSet<string> Wanted() => saved.Where((_, slot) => !Done.ContainsKey(slot))
        .Select(w => w.App.Process).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<int, Live> Select(Live[] windows, long elapsedMs, bool final,
        Dictionary<int, StageWait>? active = null)
    {
        var reserved = new Dictionary<int, Live>(Done);
        if (active != null)
            foreach (var (slot, wait) in active) reserved[slot] = wait.Window;
        var matches = Assignment.Match(saved, windows, reserved);
        if (active != null)
            foreach (var (slot, wait) in active) matches[slot] = wait.Window;
        foreach (int key in pending.Keys.Except(matches.Keys).ToArray()) pending.Remove(key);
        foreach (var (slot, live) in matches.ToArray())
        {
            var w = live.Raw;
            if (!pending.TryGetValue(slot, out var state) || state.Handle != w.Hwnd || state.Pid != w.ProcessId)
                pending[slot] = state = (w.Hwnd, w.ProcessId, elapsedMs, 0, 0);

            // 精确匹配直接处理。标题不同可能是启动画面，先确认窗口持续存在。
            bool provisional = !Assignment.SameTitle(saved[slot].App, live.Item.App) && elapsedMs - state.Since < 600;
            if (!final && (provisional || elapsedMs < state.NextTry)) matches.Remove(slot);
        }
        return matches;
    }

    // 应用启动时可能在第一次归位后再次调整桌面。仅在刚归位的短时间内复核。
    internal void Recheck(long elapsedMs, Func<int, Live, bool> atDestination, Func<Live, bool>? exists = null)
    {
        foreach (var (slot, live) in Done.ToArray())
        {
            if (!(exists ?? Windows.Visible)(live))
            {
                Done.Remove(slot);
                settling.Remove(slot);
                failed.Remove(slot);
                continue;
            }
            if (!settling.TryGetValue(slot, out long since)) continue;
            if (!atDestination(slot, live))
            {
                Done.Remove(slot);
                settling.Remove(slot);
                failed.Remove(slot);
            }
            else if (elapsedMs - since >= SettleMilliseconds) settling.Remove(slot);
        }
    }

    internal bool Settled => settling.Count == 0;

    internal void Record(Dictionary<int, Live> matches, HashSet<int> verified, bool final, long elapsedMs = 0, HashSet<int>? wrongDesktop = null)
    {
        foreach (var (slot, live) in matches)
        {
            var state = pending[slot];
            if (!verified.Contains(slot))
            {
                state.Attempts++;
                state.NextTry = elapsedMs + Math.Min(2500, 150 * state.Attempts * state.Attempts);
                pending[slot] = state;
                if (!final && (state.Attempts < 3 || wrongDesktop?.Contains(slot) == true)) continue;
                failed.Add(slot);
            }
            else
            {
                failed.Remove(slot);
                if (!final) settling[slot] = elapsedMs;
            }
            Done[slot] = live;
            pending.Remove(slot);
        }
    }
}
