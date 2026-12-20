using System.Diagnostics;

namespace WindowAnchor.Services;

internal enum StageTrigger { Delay, Playback, Started, Exited, Custom }

internal sealed record Stage(int Desktop, StageTrigger When, int Seconds, string Process = "", string? EventName = null)
{
    internal string Description => When switch
    {
        StageTrigger.Delay => $"{Seconds} 秒",
        StageTrigger.Playback => " Apple Music 开始播放",
        StageTrigger.Started => $" {Process} 运行",
        StageTrigger.Custom => $"事件「{EventName}」",
        _ => $" {Process} 退出"
    };

    internal bool Valid(int count) => Desktop >= 1 && Desktop <= count && Enum.IsDefined(When)
        && Seconds >= (When == StageTrigger.Delay ? 1 : 0) && Seconds <= 86400
        && (When is not (StageTrigger.Started or StageTrigger.Exited) ||
            (!string.IsNullOrWhiteSpace(Process) && Process.IndexOfAny(['\\','/',':','*','?']) < 0));
}

// 每条规则独立计时。在临时桌面得到确认前，不启动倒计时。
internal sealed class StageWait(Stage rule, Live window, long detected)
{
    internal Live Window => window;
    private long? started, playingSince;
    private bool seen;
    private Task<bool?>? probe;
    private long nextProbe;
    private readonly MusicFloat media = new();
    internal bool Arrived => started != null;
    internal bool ExpiredMove(long now) => started == null && now - detected >= 4000;

    internal string? Check(long now, EventWatch? custom = null)
    {
        if (rule.When == StageTrigger.Custom)
            return custom?.Fired == true ? $"事件「{rule.EventName}」已触发" : Update(now, null);
        bool? signal = null;
        if (probe?.IsCompletedSuccessfully == true)
        {
            signal = probe.Result;
            probe = null;
        }
        var result = Update(now, signal);
        if (result == null && rule.When != StageTrigger.Delay && probe == null && now >= nextProbe)
        {
            nextProbe = now + 400;
            probe = Task.Run(Observe);
        }
        return result;
    }

    private async Task<bool?> Observe()
    {
        try
        {
            if (rule.When == StageTrigger.Playback) return await media.Playing();
            using var current = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName(rule.Process);
            try { return processes.Any(p => p.SessionId == current.SessionId); }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        catch (Exception) { return null; }
    }

    internal string? Update(long now, bool? signal)
    {
        started ??= now;
        if (rule.When == StageTrigger.Playback)
        {
            if (signal == false) playingSince = null;
            if (signal == true)
            {
                playingSince ??= now;
                if (now - playingSince >= 800) return "已确认 Apple Music 播放";
            }
        }
        if (signal == true) seen = true;
        if (rule.When == StageTrigger.Started && seen) return "已检测到进程运行";
        if (rule.When == StageTrigger.Exited && seen && signal == false) return "进程已退出";
        if (rule.Seconds > 0 && now - started >= rule.Seconds * 1000L)
            return rule.When == StageTrigger.Delay ? "计时结束" : "达到规则等待上限";
        return null;
    }
}
