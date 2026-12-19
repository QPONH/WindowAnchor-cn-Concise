using System.Runtime.InteropServices;

namespace WindowAnchor.Services;

// 登录时 Explorer 可能已启动，但尚未返回有效的桌面或显示器列表。
internal sealed class ShellNotReadyException(string message) : InvalidOperationException(message);

// 对应 Win10 22H2 的 Explorer 接口。自定义接口没有稳定的跨版本 ABI。
// 所有对象只在同一 STA 上短期使用，Explorer 重启时创建新会话。
internal sealed class DesktopShell
{
    private static Guid managerClass = new("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
    private static Guid managerId = typeof(IManager10).GUID;
    private static Guid viewsId = typeof(IViews).GUID;
    private readonly IPublicDesktop api;
    private readonly IManager10 manager;
    private readonly IViews views;
    private readonly Dictionary<Guid, IDesktop> objects = new();
    public List<Guid> Order { get; } = new();
    public Guid Current => manager.GetCurrentDesktop().GetId();

    public DesktopShell()
    {
        int build = Environment.OSVersion.Version.Build;
        if (build is < 19041 or > 19045)
            throw new PlatformNotSupportedException($"此精简版适用于 Windows 10 版本 19041–19045，当前系统版本为 {build}。");
        api = (IPublicDesktop)Create("AA509086-5CA9-4C25-8F95-589D3C07B48A");
        var provider = (IProvider)Create("C2F03A33-21F5-47FA-B4BB-156362A2F239");
        manager = (IManager10)provider.QueryService(ref managerClass, ref managerId);
        views = (IViews)provider.QueryService(ref viewsId, ref viewsId);
        Refresh();
    }

    private static object Create(string id) =>
        Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id), true)!)!;

    private void Refresh()
    {
        manager.GetDesktops(out var array);
        try
        {
            array.GetCount(out int n);
            if (n <= 0 || n > 1024) throw new ShellNotReadyException("桌面列表暂不可用。");
            Guid iid = typeof(IDesktop).GUID;
            Order.Clear();
            objects.Clear();
            for (int i = 0; i < n; i++)
            {
                array.GetAt(i, ref iid, out object obj);
                var desk = (IDesktop)obj;
                Guid id = desk.GetId();
                if (id == Guid.Empty || !objects.TryAdd(id, desk))
                    throw new ShellNotReadyException("虚拟桌面标识无效。");
                Order.Add(id);
            }
        }
        finally { Marshal.ReleaseComObject(array); }
    }

    public void EnsureCount(int requested)
    {
        while (Order.Count < requested)
        {
            int before = Order.Count;
            manager.CreateDesktop();
            Refresh();
            if (Order.Count <= before) throw new InvalidOperationException("未能创建缺少的虚拟桌面。");
        }
    }

    public Guid DesktopOf(nint hwnd)
        => api.GetWindowDesktopId(hwnd, out var id) >= 0 ? id : Guid.Empty;

    public static bool HasOwner(ObservedWindow w) =>
        w.TaskProxyOwnerHwnd != 0 &&
        Native.NativeMethodsWindow.GetWindowThreadProcessId(w.TaskProxyOwnerHwnd, out uint pid) != 0 &&
        pid == w.ProcessId;

    public Guid DesktopOf(ObservedWindow w)
    {
        var id = DesktopOf(w.Hwnd);
        return id == Guid.Empty && HasOwner(w) ? DesktopOf(w.TaskProxyOwnerHwnd) : id;
    }

    public bool CanMove(nint hwnd) =>
        views.GetViewForHwnd(hwnd, out var view) >= 0 && view != null && manager.CanViewMoveDesktops(view);

    public void Move(nint hwnd, Guid destination)
    {
        if (DesktopOf(hwnd) == destination) return;
        Marshal.ThrowExceptionForHR(views.GetViewForHwnd(hwnd, out var view));
        if (view == null || !manager.CanViewMoveDesktops(view))
            throw new InvalidOperationException("系统不允许移动此窗口。");
        manager.MoveViewToDesktop(view, objects[destination]);
    }

    public void SwitchTo(int number)
    {
        if (number is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(number));
        EnsureCount(number);
        Refresh();
        if (Current != Order[number - 1]) manager.SwitchDesktop(objects[Order[number - 1]]);
    }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPublicDesktop
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint hwnd, out bool current);
        [PreserveSig] int GetWindowDesktopId(nint hwnd, out Guid id);
    }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProvider
    {
        [return: MarshalAs(UnmanagedType.IUnknown)]
        object QueryService(ref Guid service, ref Guid iid);
    }
    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IArray
    {
        void GetCount(out int count);
        void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object value);
    }
    [ComImport, Guid("FF72FFDD-BE7E-43FC-9C03-AD81681E88E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktop
    {
        bool IsViewVisible(IView view);
        Guid GetId();
    }
    [ComImport, Guid("F31574D6-B682-4CDC-BD56-1827860ABEC6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager10
    {
        int GetCount();
        void MoveViewToDesktop(IView view, IDesktop desktop);
        [return: MarshalAs(UnmanagedType.Bool)] bool CanViewMoveDesktops(IView view);
        IDesktop GetCurrentDesktop();
        void GetDesktops(out IArray array);
        [PreserveSig] int GetAdjacentDesktop(IDesktop desktop, int direction, out IDesktop other);
        void SwitchDesktop(IDesktop desktop);
        IDesktop CreateDesktop();
    }
    [ComImport, Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IView { }
    [ComImport, Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IViews
    {
        [PreserveSig] int GetViews(out IArray array);
        [PreserveSig] int GetViewsByZOrder(out IArray array);
        [PreserveSig] int GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id, out IArray array);
        [PreserveSig] int GetViewForHwnd(nint hwnd, out IView view);
    }
}
