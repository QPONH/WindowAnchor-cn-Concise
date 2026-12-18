using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace WindowAnchor.Shell;

internal static class Theme
{
    internal static void Apply(bool dark)
    {
        var resources = Application.Current.Resources;
        void Set(string key, string light, string muted)
        {
            var color = (Color)ColorConverter.ConvertFromString(dark ? muted : light);
            resources[key] = new SolidColorBrush(color);
        }
        Set("Canvas", "#F4F7FA", "#101923");
        Set("Card", "#FFFFFF", "#1B2836");
        Set("Border", "#D7E2E9", "#34485A");
        Set("Ink", "#14283D", "#EDF5FB");
        Set("Dim", "#506579", "#B0C4D4");
        Set("Accent", "#086962", "#72E1D2");
        Set("Primary", "#086962", "#73E1D3");
        Set("OnPrimary", "#FFFFFF", "#0B2B2D");
        Set("Band", "#EDF5F6", "#203D42");
        Set("Highlight", "#D9EFEB", "#305355");
        Set("Track", "#A5B4C2", "#53697B");
        Set("Hover", "#0E9286", "#A1FFF1");
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    internal static void Title(Window window, bool dark)
    {
        int value = dark ? 1 : 0;
        var h = new WindowInteropHelper(window).Handle;
        if (h != 0 && DwmSetWindowAttribute(h, 20, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(h, 19, ref value, sizeof(int));
    }
}
