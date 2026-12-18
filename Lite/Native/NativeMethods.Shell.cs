using System;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowAnchor.Native;

/// <summary>
/// P/Invoke and COM declarations for the Windows Shell property system.
/// <para>
/// Used to read the <c>AppUserModelID</c> (AUMID) of a window and of a
/// <c>.lnk</c> shortcut.  This is the only reliable way to tell a Chrome/Brave/Edge
/// <em>web-app window</em> (an installed PWA such as Insilico Terminal or aggr.trade)
/// apart from an ordinary browser window: both live in the same
/// <c>chrome.exe</c>/<c>brave.exe</c> process and use the same window class
/// (<c>Chrome_WidgetWin_1</c>), but Chromium assigns every installed web app its own
/// per-window AUMID so it gets its own taskbar group.
/// </para>
/// </summary>
public static class NativeMethodsShell
{
    // ── Property system ───────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;

        public PropertyKey(Guid formatId, uint propertyId)
        {
            FormatId = formatId;
            PropertyId = propertyId;
        }
    }

    /// <summary>PKEY_AppUserModel_ID — {9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3}, 5.</summary>
    public static readonly PropertyKey PKEY_AppUserModel_ID =
        new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

    /// <summary>
    /// Minimal PROPVARIANT wrapper. Only VT_LPWSTR / VT_BSTR values are read,
    /// which is all PKEY_AppUserModel_ID ever contains.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public sealed class PropVariant : IDisposable
    {
        private ushort _vt;
        private ushort _reserved1;
        private ushort _reserved2;
        private ushort _reserved3;
        private IntPtr _pointer;
        private IntPtr _pointer2;

        private const ushort VT_EMPTY = 0;
        private const ushort VT_BSTR = 8;
        private const ushort VT_LPWSTR = 31;

        /// <summary>Returns the string value, or <c>null</c> when the variant holds something else.</summary>
        public string? AsString()
        {
            if (_vt is VT_LPWSTR or VT_BSTR)
                return Marshal.PtrToStringUni(_pointer);
            return null;
        }

        public bool IsEmpty => _vt == VT_EMPTY;

        public void Dispose()
        {
            try
            {
                int clearResult = PropVariantClear(this);
                // Cleanup is best effort because the native variant may already be empty.
                _ = clearResult;
            }
            catch { /* best effort */ }
            _vt = VT_EMPTY;
            GC.SuppressFinalize(this);
        }

        ~PropVariant() => Dispose();
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear([In, Out] PropVariant pvar);

    [ComImport]
    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, [In, Out] PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, [In] PropVariant pv);
        [PreserveSig] int Commit();
    }

    /// <summary>Returns the property store of a window (contains its AppUserModelID, if set).</summary>
    [DllImport("shell32.dll", SetLastError = true)]
    public static extern int SHGetPropertyStoreForWindow(
        IntPtr hwnd,
        ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore propertyStore);

    public static readonly Guid IID_IPropertyStore =
        new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    /// <summary>Minimal access right needed to query a process's package identity.</summary>
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(
        IntPtr hProcess, uint flags, StringBuilder executablePath, ref uint size);

    /// <summary>Returned by GetApplicationUserModelId when the process is not packaged.</summary>
    public const int APPMODEL_ERROR_NO_APPLICATION = 15703;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetApplicationUserModelId(
        IntPtr hProcess, ref uint applicationUserModelIdLength, [Out] char[]? applicationUserModelId);

    public const int ERROR_INSUFFICIENT_BUFFER = 122;
}
