using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace WindowAnchor.Services;

// Alt、L、Q 切换队列的展开状态。只有刚启动的 Apple Music 仍处于
// MusicFloat 的准备时间内，才允许收起上次遗留的队列面板。
internal static class AppleMusicQueue
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);

    internal static bool Early(TimeSpan age, int waitSeconds) =>
        age >= TimeSpan.Zero && age.TotalSeconds < Math.Min(6, waitSeconds - 2);

    internal static bool Prepare(Live live, int waitSeconds)
    {
        try
        {
            using var app = Process.GetProcessById((int)live.Raw.ProcessId);
            var started = app.StartTime.ToUniversalTime();
            if (!Early(DateTime.UtcNow - started, waitSeconds) || !Windows.Valid(live)) return false;
            var bridge = FindWindowEx(live.Raw.Hwnd, 0, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (bridge == 0) return false;
            var root = AutomationElement.FromHandle(bridge);
            var button = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "PlayQueueToggleButton"));
            if (button == null || button.Current.ProcessId != app.Id || button.Current.ControlType != ControlType.Button ||
                !button.Current.IsEnabled || !button.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern))
                return false;
            var queue = (TogglePattern)pattern;
            if (queue.Current.ToggleState != ToggleState.On || !Windows.Valid(live) ||
                !Early(DateTime.UtcNow - started, waitSeconds)) return false;
            queue.Toggle();
            return true;
        }
        catch (Exception) { return false; } // 控件不可用时只等播放，不尝试模拟点击。
    }
}
