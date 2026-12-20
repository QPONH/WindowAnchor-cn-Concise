using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WindowAnchor.Services;

internal record Desk(Guid Id, string Name);
internal record Area(string Device, int X, int Y, int Width, int Height);
internal record Placement(int X, int Y, int Width, int Height, int Show, bool RestoreMaximized, Area Screen);
internal record Identity(string Process, string File, string Class, string AppId, string Title);
internal record SavedWindow(Identity App, int DeskIndex, Placement Position, Stage? Stage = null);
internal record Live(ObservedWindow Raw, SavedWindow Item);
internal record Layout(DateTime SavedAt, Desk[] Desktops, SavedWindow[] Windows, int WaitSeconds, CustomEvent[]? Events = null);
internal record Capture(Desk[] Desktops, Live[] Windows);

internal static class LocalStore
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowAnchorLite");
    internal static readonly string SettingsPath = Path.Combine(Folder, "settings.json");
    private static readonly string JsonPath = Path.Combine(Folder, "layout.json");
    private static readonly string ReportPath = Path.Combine(Folder, "last.txt");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WindowAnchorLite";
    private static string Command => $"\"{Environment.ProcessPath}\" --login";

    internal static bool RunEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    // 仅在用户手动运行同一路径的新版时迁移已启用的旧启动项。
    public static void UpgradeStartup()
    {
        try
        {
            if (!RunEnabled()) return;
            using var approved = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
            if (approved?.GetValue(ValueName) is byte[] flags && (flags.Length == 0 || flags[0] != 2)) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key != null && LoginTask.TryEnable(migration: true)) key.DeleteValue(ValueName, false);
        }
        catch (Exception) { /* 无法迁移时保留原有自启动。 */ }
    }

    public static bool Register(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (!on)
        {
            bool old = RunEnabled();
            try { LoginTask.Remove(); }
            catch (Exception) when (old) { /* 旧启动项不依赖任务计划服务。 */ }
            key.DeleteValue(ValueName, false);
            return false;
        }
        if (LoginTask.TryEnable())
        {
            key.DeleteValue(ValueName, false);
            return true;
        }
        if (Command.Length >= 260) throw new IOException("程序路径过长，请移到较短的固定目录后重试。");
        key.SetValue(ValueName, Command);
        return false;
    }

    public static void Validate(Layout l)
    {
        if (l.Desktops is not { Length: > 0 and <= 64 } || l.Windows is not { Length: > 0 and <= 1024 } ||
            !CustomEvent.ValidFor(l) || l.WaitSeconds is < 5 or > 180 ||
            l.Desktops.Any(d => d == null || d.Id == Guid.Empty) ||
            l.Desktops.Select(d => d.Id).Distinct().Count() != l.Desktops.Length ||
            l.Windows.Any(w => w?.App == null || w.Stage?.Valid(l.Desktops.Length) == false || w.DeskIndex < 0 || w.DeskIndex >= l.Desktops.Length ||
                string.IsNullOrWhiteSpace(w.App.Process) || string.IsNullOrWhiteSpace(w.App.Title) ||
                w.App.File == null || w.App.Class == null || w.App.AppId == null ||
                w.Position is not
                {
                    Width: > 0 and < 200000, Height: > 0 and < 200000,
                    Show: 1 or 2 or 3, Screen: { Width: > 0, Height: > 0 }
                }))
            throw new InvalidDataException("布局数据无效，请重新保存。");
    }

    public static Layout? Load()
    {
        if (!File.Exists(JsonPath)) return null;
        var l = JsonSerializer.Deserialize<Layout>(File.ReadAllBytes(JsonPath))
            ?? throw new InvalidDataException("布局文件为空。");
        Validate(l);
        return l;
    }

    public static void Save(Layout l)
    {
        Validate(l);
        Directory.CreateDirectory(Folder);
        string temp = JsonPath + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(l, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, JsonPath, true);
    }

    public static string Last()
    {
        try { return File.Exists(ReportPath) ? File.ReadAllText(ReportPath) : ""; }
        catch { return ""; }
    }
    // 手动查看设置时保留上一次登录的逐窗口结果。
    internal static void StartupTrace(string message, bool login, bool reset = false)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, login ? "startup.txt" : "manual.txt");
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}";
            if (reset) File.WriteAllText(path, line);
            else File.AppendAllText(path, line);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void Report(string message)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(ReportPath, $"{DateTime.Now:MM-dd HH:mm}  {message}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal static class Assignment
{
    // Win+Tab 的位置就是目标。重新创建的桌面有新的 GUID，按序号定位。
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string NormalizeTitle(string title) =>
        Regex.Replace(title.Trim(), @"^(?:\(\d+\)|（\d+）|\[\d+\]|\d+ 条新消息)\s*", "").TrimStart('*', ' ');
    // 保留旧布局中的原始类名。只在比较时忽略框架生成的实例标识。
    private static string StableClass(string name)
    {
        const string prefix = "HwndWrapper[";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(']'))
        {
            int start = name.LastIndexOf(';') + 1;
            if (start > prefix.Length && Guid.TryParseExact(name.AsSpan(start..^1), "D", out _))
                return name[..start] + "#]";
        }
        if (name.StartsWith("WindowsForms10.Window.", StringComparison.OrdinalIgnoreCase))
            return Regex.Replace(name, @"(?i)\.app\.0\.[0-9a-f]+(?:_r\d+)?(?:_ad\d+)?\z", ".app.#");
        return name;
    }

    private static bool Compatible(Identity a, Identity b)
    {
        if (!Same(a.Process, b.Process)) return false;
        if (!Same(a.Class, b.Class) && !Same(StableClass(a.Class), StableClass(b.Class))) return false;
        if (a.AppId.Length > 0 && b.AppId.Length > 0) return Same(a.AppId, b.AppId);
        if (Same(a.Process, "ApplicationFrameHost") || a.AppId.Contains("_crx_") || b.AppId.Contains("_crx_"))
            return Same(a.AppId, b.AppId) && Same(a.Title, b.Title);
        return a.File.Length == 0 || b.File.Length == 0 || Same(a.File, b.File) ||
            Same(StablePath(a.File), StablePath(b.File));
    }

    private static string StablePath(string path) =>
        Regex.Replace(path, @"(?i)\\app-\d+(?:\.\d+)+\\", @"\app-#\");

    internal static bool SameTitle(Identity a, Identity b) =>
        Same(NormalizeTitle(a.Title), NormalizeTitle(b.Title));

    // 仅分配双方都唯一的最佳匹配，避免一个窗口占用多个槽位或同名窗口互换。
    public static Dictionary<int, Live> Match(SavedWindow[] saved, Live[] windows, IReadOnlyDictionary<int, Live>? completed = null, bool requireTitle = false)
    {
        var result = new Dictionary<int, Live>();
        var left = new HashSet<int>(Enumerable.Range(0, saved.Length));
        var right = windows.DistinctBy(w => w.Raw.Hwnd).ToDictionary(w => w.Raw.Hwnd);
        if (completed != null)
        {
            foreach (var (slot, live) in completed)
            {
                left.Remove(slot);
                right.Remove(live.Raw.Hwnd);
            }
        }
        foreach (bool exact in new[] { true, false })
        {
            if (requireTitle && !exact) break;
            bool Accept(int index, Live w)
            {
                if (!Compatible(saved[index].App, w.Item.App)) return false;
                if (exact) return SameTitle(saved[index].App, w.Item.App);

                // 标题变化时，只尝试身份明确且在整个布局中唯一的主窗口。
                // 文件夹、浏览器标签页等使用同一个宿主，仍需标题匹配。
                var app = saved[index].App;
                if (app.Process.ToLowerInvariant() is "explorer" or "applicationframehost" or
                    "msedge" or "chrome" or "firefox" or "brave" or "opera" or "vivaldi" ||
                    app.AppId.Contains("_crx_", StringComparison.OrdinalIgnoreCase)) return false;
                bool identified = app.AppId.Length > 0 && Same(app.AppId, w.Item.App.AppId) ||
                    app.File.Length > 0 && Same(StablePath(app.File), StablePath(w.Item.App.File));
                return identified && saved.Count(other => Compatible(other.App, w.Item.App)) == 1;
            }
            foreach (int index in left.Order().ToArray())
            {
                Live[] possible = right.Values.Where(w => Accept(index, w)).Take(2).ToArray();
                if (possible.Length != 1 || left.Any(j => j != index && Accept(j, possible[0]))) continue;
                var hit = possible[0];
                result[index] = hit;
                right.Remove(hit.Raw.Hwnd);
                left.Remove(index);
            }
        }
        return result;
    }
}
