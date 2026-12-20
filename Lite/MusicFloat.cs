using System.IO;
using System.Text.Json;
using Windows.Media.Control;

namespace WindowAnchor.Services;

// MusicFloat 14.84 要求 Apple Music 在当前桌面接收键盘和鼠标输入。
// 不写入 MusicFloat 设置，不启动应用，不模拟鼠标和键盘。
internal sealed class MusicFloat
{
    private sealed record Settings(bool StartupPlaybackRecovery = false, bool StartWithWindows = false,
        int RecoveryWaitSeconds = 2, string RecoveryQueueMethod = "Keyboard");

    internal static bool IsApple(string process) =>
        process.Equals("AppleMusic", StringComparison.OrdinalIgnoreCase) ||
        process.Equals("Apple Music", StringComparison.OrdinalIgnoreCase);

    internal static bool Running()
    {
        try
        {
            if (!Mutex.TryOpenExisting(@"Local\MusicFloatAppleMusicHotkeys_SingleInstance", out var instance))
                return false;
            instance.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
    }

    internal static async Task Prepare(Live live)
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AppleMusicOverlay", "settings.json");
            if (!File.Exists(path) || !Running()) return;
            var options = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
            if (options is { StartupPlaybackRecovery: true, RecoveryQueueMethod: "Keyboard" } &&
                !await new MusicFloat().Playing())
                AppleMusicQueue.Prepare(live, options.RecoveryWaitSeconds);
        }
        catch (Exception) { } // 辅助操作失败不影响播放检测
    }

    private GlobalSystemMediaTransportControlsSessionManager? manager;
    internal async Task<bool> Playing()
    {
        manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        foreach (var session in manager.GetSessions())
        {
            try
            {
                var id = session.SourceAppUserModelId;
                if ((id.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) ||
                     id.Contains("Apple Music", StringComparison.OrdinalIgnoreCase) ||
                     id.Contains("Apple.Music", StringComparison.OrdinalIgnoreCase)) &&
                    session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    return true;
            }
            catch (System.Runtime.InteropServices.COMException) { } // 会话在枚举期间关闭
        }
        return false;
    }

}
