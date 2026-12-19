using System.Runtime.InteropServices;

namespace WindowAnchor.Services;

// 只在登录等待期间监听顶层窗口显示。事件只唤醒扫描，窗口归属由正常匹配逻辑决定。
internal sealed class WindowArrival : IDisposable
{
    private const uint ObjectShow = 0x8002;
    private const uint SkipOwnProcess = 2;
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly Notify callback;
    private readonly nint hook;
    private bool disposed;

    internal WindowArrival()
    {
        callback = OnShow;
        hook = SetWinEventHook(ObjectShow, ObjectShow, 0, callback, 0, 0, SkipOwnProcess);
    }

    private void OnShow(nint handle, uint kind, nint window, int obj, int child, uint thread, uint time)
    {
        if (disposed || window == 0 || obj != 0 || child != 0 || signal.CurrentCount != 0) return;
        if (Native.NativeMethodsWindow.GetAncestor(window, 2) == window) signal.Release();
    }

    internal async Task Wait(int milliseconds)
    {
        // 刚显示时标题、桌面 ID 可能尚未就绪，合并同一批通知，超时也会重新扫描。
        if (await signal.WaitAsync(milliseconds)) await Task.Delay(Math.Min(60, milliseconds));
    }

    public void Dispose()
    {
        disposed = true;
        if (hook != 0) UnhookWinEvent(hook);
        GC.KeepAlive(callback);
        signal.Dispose();
    }

    private delegate void Notify(nint hook, uint kind, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, Notify callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
}
