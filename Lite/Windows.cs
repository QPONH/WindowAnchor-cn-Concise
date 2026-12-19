using System.Runtime.InteropServices;
using static WindowAnchor.Native.NativeMethodsWindow;

namespace WindowAnchor.Services;

internal static class Windows
{
    public static Capture Read(DesktopShell shell)
    {
        var metadata = VirtualDesktopCatalog.Read().ToDictionary(d => d.Id);
        var desktops = shell.Order.Select((id, i) => new Desk(id,
            metadata.TryGetValue(id, out var d) ? d.Name : $"桌面 {i + 1}")).ToArray();
        return new Capture(desktops, Find(shell));
    }

    internal static Live[] Find(DesktopShell shell, HashSet<string>? wanted = null)
    {
        var windows = new List<Live>();
        foreach (var w in new WindowInventory().EnumerateWindows(wanted).Where(WindowPolicyEvaluator.Includes))
        {
            try
            {
                var desktop = shell.DesktopOf(w);
                int slot = shell.Order.IndexOf(desktop);
                if (slot < 0 || (w.IsCloaked && desktop == shell.Current)) continue;
                if (w.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase) &&
                    w.ClassName is not ("CabinetWClass" or "ExploreWClass")) continue;
                if (w.ProcessName is "SearchApp" or "StartMenuExperienceHost" or "ShellExperienceHost" ||
                    w.Title == "Program Manager" || w.ClassName == "#32770") continue;
                var pos = ReadPlacement(w.Hwnd);
                // A minimized task can have a tiny on-screen rectangle. Use the restore bounds.
                if (pos == null || pos.Width < 90 || pos.Height < 60) continue;
                var identity = new Identity(w.ProcessName, w.ExecutablePath, w.ClassName, w.AppUserModelId, w.Title);
                windows.Add(new Live(w, new SavedWindow(identity, slot, pos)));
            }
            catch (COMException) { /* The surface disappeared while inventory was running. */ }
        }
        return windows.OrderBy(w => w.Item.DeskIndex)
            .ThenBy(w => w.Item.App.Process).DistinctBy(w => w.Raw.Hwnd).ToArray();
    }

    static Area? Monitor(nint handle)
    {
        var info = new MonitorInfoEx { cbSize = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(handle, ref info)) return null;
        // WINDOWPLACEMENT uses workspace coordinates, including the offset of non-primary displays.
        return new Area(info.szDevice, info.rcMonitor.Left, info.rcMonitor.Top,
            info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
    }
    public static List<Area> Screens()
    {
        var screens = new List<Area>();
        bool Visit(nint h, nint dc, ref Rect r, nint data)
        {
            if (Monitor(h) is { } screen) screens.Add(screen);
            return true;
        }
        EnumDisplayMonitors(0, 0, Visit, 0);
        if (screens.Count == 0) throw new ShellNotReadyException("显示器尚未就绪。");
        return screens;
    }

    public static Placement? ReadPlacement(nint hwnd)
    {
        var wp = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(hwnd, ref wp) ||
            Monitor(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)) is not { } area) return null;
        var r = wp.RcNormalPosition;
        int show = wp.ShowCmd switch { 2 or 6 or 7 or 11 => 2, 3 => 3, _ => 1 };
        return new Placement(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, show,
            show == 2 && (wp.Flags & 2) != 0, area);
    }

    public static Placement Adapt(Placement saved, IReadOnlyList<Area> screens)
    {
        var src = saved.Screen;
        var dst = screens.FirstOrDefault(s => s.Device == src.Device)
            ?? screens.FirstOrDefault(s => s.X == 0 && s.Y == 0) ?? screens[0];
        if (src == dst) return saved;
        int Scale(int value, int oldSize, int newSize) => (int)Math.Round(value * (double)newSize / oldSize);
        int width = Math.Clamp(Scale(saved.Width, src.Width, dst.Width), 1, dst.Width);
        int height = Math.Clamp(Scale(saved.Height, src.Height, dst.Height), 1, dst.Height);
        int x = Math.Clamp(Scale(saved.X - src.X, src.Width, dst.Width), 0, dst.Width - width);
        int y = Math.Clamp(Scale(saved.Y - src.Y, src.Height, dst.Height), 0, dst.Height - height);
        return saved with { X = dst.X + x, Y = dst.Y + y, Width = width, Height = height, Screen = dst };
    }
    public static bool Same(Placement? actual, Placement target) =>
        actual != null && actual.Show == target.Show && actual.RestoreMaximized == target.RestoreMaximized &&
        Math.Abs((long)actual.X - target.X) <= 8 && Math.Abs((long)actual.Y - target.Y) <= 8 &&
        Math.Abs(actual.Width - target.Width) <= 8 && Math.Abs(actual.Height - target.Height) <= 8;

    internal static bool Exists(Live w) => IsWindow(w.Raw.Hwnd) &&
        GetWindowThreadProcessId(w.Raw.Hwnd, out uint pid) != 0 && pid == w.Raw.ProcessId;

    public static bool Visible(Live w) => Exists(w) && IsWindowVisible(w.Raw.Hwnd);
    public static bool Valid(Live w) => Visible(w) && !IsHungAppWindow(w.Raw.Hwnd);

    public static bool Place(Live w, Placement target)
    {
        if (!Valid(w)) return false;
        var wp = new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(w.Raw.Hwnd, ref wp)) return false;
        // 普通及最小化窗口用无激活的状态，避免整理后台桌面时抢焦点。
        wp.ShowCmd = target.Show switch { 1 => 4, 2 => 7, _ => target.Show };
        wp.Flags = 4 | (target.RestoreMaximized ? 2 : 0); // WPF_ASYNCWINDOWPLACEMENT
        wp.RcNormalPosition = new Rect
        {
            Left = target.X,
            Top = target.Y,
            Right = target.X + target.Width,
            Bottom = target.Y + target.Height
        };
        return SetWindowPlacement(w.Raw.Hwnd, ref wp);
    }
}
