using System.Runtime.InteropServices;

namespace LiteWebWallpaper;

internal static class StaticWallpaper
{
    public static void Set(string path, int monitorIndex)
    {
        var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!;
        var api = (IDesktopWallpaper)Activator.CreateInstance(type)!;
        try
        {
            if (monitorIndex == -2)
            {
                api.SetPosition(5); // DWPOS_SPAN
                api.SetWallpaper(null, path);
                return;
            }
            var bounds = DesktopHost.GetTargetMonitorBounds(monitorIndex);
            api.GetMonitorDevicePathCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                api.GetMonitorDevicePathAt(i, out string id);
                api.GetMonitorRECT(id, out NativeMethods.RECT rect);
                if (Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom) == bounds)
                { api.SetWallpaper(id, path); return; }
            }
            throw new InvalidOperationException("Выбранный монитор не найден в Windows Desktop Wallpaper API.");
        }
        finally { Marshal.ReleaseComObject(api); }
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out NativeMethods.RECT displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(int position);
    }
}
