using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using WindowAnchor.Native;

namespace WindowAnchor.Services;

/// <summary>Policy-free bounds observed for a native top-level window.</summary>
public readonly record struct WindowBounds(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Temporary HWND and process data are never written to the saved layout.</summary>
public sealed record ObservedWindow(
    IntPtr Hwnd,
    uint ProcessId,
    IntPtr OwnerHwnd,
    bool IsVisible,
    string ClassName,
    string Title,
    WindowBounds? Bounds,
    string ExecutablePath,
    string ProcessName,
    string AppUserModelId,
    long ExtendedStyle = 0,
    bool IsCloaked = false,
    IntPtr RootOwnerHwnd = default,
    IntPtr TaskSwitcherRepresentativeHwnd = default,
    WindowBounds? VisibleBounds = null,
    uint CloakState = 0,
    IntPtr TaskProxyOwnerHwnd = default);

internal sealed class WindowInventory
{
    public IReadOnlyList<ObservedWindow> EnumerateWindows(HashSet<string>? wanted = null)
    {
        // 同一轮扫描中，每个进程只查询一次路径。仍保留目标进程的隐藏所有者。
        var paths = new Dictionary<uint, string>();
        var windows = new List<ObservedWindow>();

        NativeMethodsWindow.EnumWindows((hWnd, _) =>
        {
            if (NativeMethodsWindow.GetWindowThreadProcessId(hWnd, out var pid) == 0 ||
                pid == Environment.ProcessId) return true;
            try
            {
                if (!paths.TryGetValue(pid, out var path)) paths[pid] = path = QueryExecutablePath(pid);
                if (wanted != null && path.Length > 0 && !wanted.Contains(Path.GetFileNameWithoutExtension(path)))
                    return true;
                var window = ObserveWindow(hWnd, path);
                if (window.ProcessId == pid) windows.Add(window);
            }
            catch (Exception) { /* The process may disappear during enumeration. */ }
            return true;
        }, IntPtr.Zero);

        return ResolveTaskProxyWindows(windows);
    }

    // Some frameworks put the taskbar/desktop identity on an invisible or zero-area owner,
    // while the real application UI is its owned popup. Never substitute a popup for an
    // ordinary, independently capturable root (e.g. an editor's temporary Save dialog).
    internal static IReadOnlyList<ObservedWindow> ResolveTaskProxyWindows(IReadOnlyList<ObservedWindow> windows)
    {
        var byHandle = windows.DistinctBy(window => window.Hwnd).ToDictionary(window => window.Hwnd);
        return windows.Select(window =>
        {
            if (window.OwnerHwnd == IntPtr.Zero || window.RootOwnerHwnd == window.Hwnd ||
                window.TaskSwitcherRepresentativeHwnd != window.Hwnd ||
                !byHandle.TryGetValue(window.RootOwnerHwnd, out var root) ||
                root.ProcessId == 0 || root.ProcessId != window.ProcessId ||
                root.OwnerHwnd != IntPtr.Zero ||
                root.TaskSwitcherRepresentativeHwnd != window.Hwnd ||
                (root.IsVisible && root.Bounds is not { Width: <= 0 } and not { Height: <= 0 }) ||
                !WindowPolicyEvaluator.IsPrimaryTaskWindow(root with { IsVisible = true, IsCloaked = false }))
                return window;

            return window with { TaskProxyOwnerHwnd = root.Hwnd };
        }).ToArray();
    }


    private static ObservedWindow ObserveWindow(IntPtr hWnd, string executablePath)
    {
        bool isVisible = NativeMethodsWindow.IsWindowVisible(hWnd);
        IntPtr ownerHwnd = NativeMethodsWindow.GetWindow(hWnd, NativeMethodsWindow.GW_OWNER);
        long extendedStyle = NativeMethodsWindow
            .GetWindowLongPtr(hWnd, NativeMethodsWindow.GWL_EXSTYLE)
            .ToInt64();
        IntPtr rootOwnerHwnd = NativeMethodsWindow.GetAncestor(
            hWnd,
            NativeMethodsWindow.GA_ROOTOWNER);
        if (rootOwnerHwnd == IntPtr.Zero)
            rootOwnerHwnd = hWnd;
        IntPtr taskSwitcherRepresentativeHwnd = FindTaskSwitcherRepresentative(rootOwnerHwnd);
        bool isCloaked = NativeMethodsWindow.DwmGetWindowAttribute(
                hWnd,
                NativeMethodsWindow.DWMWA_CLOAKED,
                out uint cloakState,
                sizeof(uint)) == 0 &&
            cloakState != 0;

        var className = new StringBuilder(256);
        int classNameLength = NativeMethodsWindow.GetClassName(hWnd, className, className.Capacity);
        string observedClassName = classNameLength > 0 ? className.ToString() : "";

        var title = new StringBuilder(256);
        int titleLength = NativeMethodsWindow.GetWindowText(hWnd, title, title.Capacity);
        // A zero title length is valid for untitled top-level windows and is not logged as failure.
        string observedTitle = titleLength > 0 ? title.ToString() : "";

        WindowBounds? bounds = null;
        if (NativeMethodsWindow.GetWindowRect(hWnd, out var rect))
            bounds = new WindowBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
        WindowBounds? visibleBounds = null;
        if (NativeMethodsWindow.DwmGetWindowAttribute(
                hWnd,
                NativeMethodsWindow.DWMWA_EXTENDED_FRAME_BOUNDS,
                out NativeMethodsWindow.Rect visibleRect,
                Marshal.SizeOf<NativeMethodsWindow.Rect>()) == 0 &&
            visibleRect.Right > visibleRect.Left &&
            visibleRect.Bottom > visibleRect.Top)
        {
            visibleBounds = new WindowBounds(
                visibleRect.Left,
                visibleRect.Top,
                visibleRect.Right,
                visibleRect.Bottom);
        }

        uint threadId = NativeMethodsWindow.GetWindowThreadProcessId(hWnd, out uint processId);
        // A zero result means the process could not be identified; retain the raw window with
        // PID 0 so policy evaluation can still use its other facts.
        if (threadId == 0)
            processId = 0;
        string processName = Path.GetFileNameWithoutExtension(executablePath);
        if (processName.Length == 0 && isVisible)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
            }
            catch { }
        }
        string appUserModelId = isVisible && observedTitle.Length > 0
            ? GetWindowAppUserModelId(hWnd) : "";
        if (string.IsNullOrEmpty(appUserModelId) &&
            executablePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            appUserModelId = GetProcessAppUserModelId(processId);

        return new ObservedWindow(
            hWnd,
            processId,
            ownerHwnd,
            isVisible,
            observedClassName,
            observedTitle,
            bounds,
            executablePath,
            processName,
            appUserModelId,
            extendedStyle,
            isCloaked,
            rootOwnerHwnd,
            taskSwitcherRepresentativeHwnd,
            visibleBounds,
            cloakState);
    }

    public static string GetProcessAppUserModelId(uint processId)
    {
        IntPtr hProcess = NativeMethodsShell.OpenProcess(
            NativeMethodsShell.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (hProcess == IntPtr.Zero) return "";

        try
        {
            uint length = 0;
            // First call: probe the required buffer length (expected ERROR_INSUFFICIENT_BUFFER).
            int probeResult = NativeMethodsShell.GetApplicationUserModelId(hProcess, ref length, null);
            if (probeResult != NativeMethodsShell.ERROR_INSUFFICIENT_BUFFER || length == 0)
                return "";

            var buffer = new char[length];
            int rc = NativeMethodsShell.GetApplicationUserModelId(hProcess, ref length, buffer);
            if (rc != 0) return "";   // non-zero incl. APPMODEL_ERROR_NO_APPLICATION → not packaged

            return new string(buffer, 0, (int)length).TrimEnd('\0');
        }
        catch (Exception) { return ""; }
        finally
        {
            NativeMethodsShell.CloseHandle(hProcess);
        }
    }

    public static string GetWindowAppUserModelId(IntPtr hWnd)
    {
        NativeMethodsShell.IPropertyStore? store = null;
        try
        {
            var iid = NativeMethodsShell.IID_IPropertyStore;
            int hr = NativeMethodsShell.SHGetPropertyStoreForWindow(hWnd, ref iid, out store);
            if (hr != 0 || store == null) return "";

            using var pv = new NativeMethodsShell.PropVariant();
            var key = NativeMethodsShell.PKEY_AppUserModel_ID;
            if (store.GetValue(ref key, pv) != 0) return "";

            return pv.AsString() ?? "";
        }
        catch (Exception) { return ""; }
        finally
        {
            if (store is not null && Marshal.IsComObject(store))
                Marshal.ReleaseComObject(store);
        }
    }

    private static string QueryExecutablePath(uint processId)
    {
        IntPtr process = NativeMethodsShell.OpenProcess(
            NativeMethodsShell.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return "";
        try
        {
            var path = new StringBuilder(512);
            uint size = (uint)path.Capacity;
            if (NativeMethodsShell.QueryFullProcessImageName(process, 0, path, ref size)) return path.ToString();
            if (Marshal.GetLastWin32Error() != 122) return "";
            path.EnsureCapacity(32768);
            size = (uint)path.Capacity;
            return NativeMethodsShell.QueryFullProcessImageName(process, 0, path, ref size) ? path.ToString() : "";
        }
        finally { NativeMethodsShell.CloseHandle(process); }
    }

    private static IntPtr FindTaskSwitcherRepresentative(IntPtr rootOwnerHwnd)
    {
        IntPtr current = rootOwnerHwnd;
        for (int depth = 0; current != IntPtr.Zero && depth < 32; depth++)
        {
            IntPtr popup = NativeMethodsWindow.GetLastActivePopup(current);
            if (popup == IntPtr.Zero || popup == current)
                break;
            if (NativeMethodsWindow.IsWindowVisible(popup))
                return popup;
            current = popup;
        }

        return current;
    }
}

/// <summary>Pure, testable named policies for selecting raw observed windows.</summary>
public static class WindowPolicyEvaluator
{
    internal const uint DwmCloakedByShell = 0x00000002;
    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "DV2ControlHost", "MsgrIMEWindowClass",
        "SysShadow", "Button", "Windows.UI.Core.CoreWindow",
        "Progman", "WorkerW",
        "NotifyIconOverflowWindow", "TrayClockWClass", "MSTaskListWClass",
        "MSTaskSwWClass", "ReBarWindow32", "TopLevelWindowForOverflowXamlIsland"
    };

    public static bool Includes(ObservedWindow window)
    {
        if (window.ProcessId == 0 || window.ProcessId == Environment.ProcessId ||
            string.IsNullOrEmpty(window.ProcessName) || string.IsNullOrWhiteSpace(window.Title) ||
            ShellWindowClasses.Contains(window.ClassName) ||
            (window.IsCloaked && window.CloakState != DwmCloakedByShell)) return false;

        var candidate = window with { IsCloaked = false };
        if (candidate.TaskProxyOwnerHwnd != 0) candidate = candidate with { OwnerHwnd = 0 };
        return IsPrimaryTaskWindow(candidate);
    }

    internal static bool IsPrimaryTaskWindow(ObservedWindow window, bool isShellChrome = false)
    {
        if (!window.IsVisible || window.IsCloaked || isShellChrome)
            return false;

        bool isAppWindow = HasExtendedStyle(window, NativeMethodsWindow.WS_EX_APPWINDOW);
        if (HasExtendedStyle(window, NativeMethodsWindow.WS_EX_TOOLWINDOW))
            return false;
        if (HasExtendedStyle(window, NativeMethodsWindow.WS_EX_NOACTIVATE) && !isAppWindow)
            return false;

        // WS_EX_APPWINDOW explicitly opts a visible top-level window into taskbar behavior even
        // when it has an owner. Otherwise, only independently owned root windows are restorable.
        if (!isAppWindow && window.OwnerHwnd != IntPtr.Zero)
            return false;

        // The exact Alt+Tab representative algorithm is a Windows implementation detail. Keep
        // its raw result available for diagnostics, but persist the independent root task so a
        // temporary modal popup cannot make the owning application disappear from a snapshot.
        return true;
    }

    private static bool HasExtendedStyle(ObservedWindow window, long style) =>
        (window.ExtendedStyle & style) != 0;
}
