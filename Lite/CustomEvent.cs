using System.Diagnostics;
using Windows.Media.Control;

namespace WindowAnchor.Services;

internal enum EventKind { ProcessStarted, ProcessExited, Opened, Closed, Title, Playing }

internal sealed record CustomEvent(string Name, EventKind Kind, string Source, string Keyword = "")
{
    internal static readonly string[] Labels = ["进程运行", "进程退出", "窗口出现", "窗口消失", "标题包含关键词", "媒体开始播放"];
    internal bool Valid => !string.IsNullOrWhiteSpace(Name) && Name.Length <= 40 &&
        Enum.IsDefined(Kind) && Source != null && Keyword != null &&
        (Kind == EventKind.Playing || !string.IsNullOrWhiteSpace(Source) ||
            (Kind is EventKind.Title or EventKind.Opened or EventKind.Closed && !string.IsNullOrWhiteSpace(Keyword))) &&
        (Kind != EventKind.Title || !string.IsNullOrWhiteSpace(Keyword)) &&
        Source.IndexOfAny(['\\','/',':','*','?']) < 0;

    internal bool Matches(string process, string title) =>
        (Source.Length == 0 || process.Equals(Source, StringComparison.OrdinalIgnoreCase)) &&
        title.Contains(Keyword, StringComparison.OrdinalIgnoreCase);

    internal bool MediaMatches(string id)
    {
        static string Clean(string s) => string.Concat(s.Where(char.IsLetterOrDigit));
        if (Source.Length == 0) return true;
        string key = Clean(Source);
        return key.Length > 0 && Clean(id).Contains(key, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool ValidFor(Layout layout)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (layout.Events ?? []).All(e => e != null && e.Valid && names.Add(e.Name)) &&
            layout.Windows.All(w => w?.Stage is not { When: StageTrigger.Custom } stage ||
                stage.EventName != null && names.Contains(stage.EventName));
    }
}

// 同一轮恢复中的所有窗口共享一次检测结果。晚到的窗口也可使用已触发的事件。
internal sealed class EventWatch(CustomEvent definition)
{
    internal CustomEvent Definition => definition;
    internal bool Fired { get; private set; }
    private bool seen;
    private long? playingSince;
    private Task<bool?>? pending;
    private long next;
    private GlobalSystemMediaTransportControlsSessionManager? manager;

    internal void Accept(bool? present, long now)
    {
        if (Fired || present == null) return;
        if (present.Value) seen = true;
        if (definition.Kind == EventKind.Playing)
        {
            if (!present.Value) playingSince = null;
            else
            {
                playingSince ??= now;
                Fired = now - playingSince >= 800;
            }
        }
        else Fired = definition.Kind is EventKind.ProcessExited or EventKind.Closed
            ? seen && !present.Value : present.Value;
    }

    internal void Poll(long now)
    {
        if (pending?.IsCompletedSuccessfully == true)
        {
            Accept(pending.Result, now);
            pending = null;
        }
        if (Fired || pending != null || now < next) return;
        next = now + 300;
        pending = Task.Run(Observe);
    }

    private async Task<bool?> Observe()
    {
        try
        {
            switch (definition.Kind)
            {
                case EventKind.ProcessStarted:
                case EventKind.ProcessExited:
                    using (var current = Process.GetCurrentProcess())
                    {
                        var items = Process.GetProcessesByName(definition.Source);
                        try { return items.Any(p => p.SessionId == current.SessionId); }
                        finally { foreach (var item in items) item.Dispose(); }
                    }
                case EventKind.Playing:
                    manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                    foreach (var session in manager.GetSessions())
                    {
                        try
                        {
                            if (definition.MediaMatches(session.SourceAppUserModelId) &&
                                session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                                return true;
                        }
                        catch (System.Runtime.InteropServices.COMException) { }
                    }
                    return false;
                default:
                    var wanted = definition.Source.Length == 0 ? null :
                        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { definition.Source };
                    return new WindowInventory().EnumerateWindows(wanted).Any(w =>
                        WindowPolicyEvaluator.Includes(w) && definition.Matches(w.ProcessName, w.Title));
            }
        }
        catch (Exception) { manager = null; return null; }
    }
}
