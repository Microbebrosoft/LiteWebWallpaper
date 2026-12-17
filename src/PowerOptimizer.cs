using System;
using System.Drawing;

namespace LiteWebWallpaper
{
    internal static class PowerOptimizer
    {
        public static bool ShouldPause(
            Rectangle wallpaperBounds,
            bool pauseFullscreen,
            bool pauseMaximized,
            IntPtr browserHwnd)
        {
            if (!pauseFullscreen && !pauseMaximized)
                return false;

            bool screensaverRunning = false;
            try
            {
                if (NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETSCREENSAVERRUNNING, 0, ref screensaverRunning, 0) && screensaverRunning)
                    return true;
            }
            catch
            {
            }

            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == browserHwnd)
                return false;

            if (!NativeMethods.IsWindowVisible(fg) || NativeMethods.IsIconic(fg))
                return false;

            int cloaked = 0;
            try
            {
                if (NativeMethods.DwmGetWindowAttribute(fg, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return false;
            }
            catch
            {
            }

            string cls = NativeMethods.GetClassNameString(fg);
            if (cls == "Progman" ||
                cls == "WorkerW" ||
                cls == "Shell_TrayWnd" ||
                cls == "Shell_SecondaryTrayWnd" ||
                cls == "NotifyIconOverflowWindow" ||
                cls == "SysListView32" ||
                cls == "SHELLDLL_DefView")
            {
                return false;
            }

            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(fg, out r))
                return false;

            if (r.Width <= 0 || r.Height <= 0)
                return false;

            Rectangle fgRect = new Rectangle(r.Left, r.Top, r.Width, r.Height);
            Rectangle overlap = Rectangle.Intersect(fgRect, wallpaperBounds);
            if (overlap.Width <= 0 || overlap.Height <= 0)
                return false;

            // For a spanning wallpaper, evaluate the foreground monitor rather than the whole virtual desktop.
            Rectangle monitor = Screen.FromHandle(fg).Bounds;
            Rectangle relevant = Rectangle.Intersect(monitor, wallpaperBounds);
            overlap = Rectangle.Intersect(fgRect, relevant);
            double monitorArea = (double)relevant.Width * relevant.Height;
            if (monitorArea <= 0) return false;
            double coverage = ((double)overlap.Width * (double)overlap.Height) / monitorArea;

            if (pauseFullscreen && coverage >= 0.96)
                return true;

            if (pauseMaximized && NativeMethods.IsZoomed(fg) && coverage >= 0.80)
                return true;

            return false;
        }
    }
}
