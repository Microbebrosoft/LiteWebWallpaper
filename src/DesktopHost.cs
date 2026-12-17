using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiteWebWallpaper
{
    internal sealed class DesktopHost
    {
        public IntPtr ProgmanHwnd { get; private set; }
        public IntPtr DefViewOwnerHwnd { get; private set; }
        public IntPtr DefViewHwnd { get; private set; }
        public IntPtr SysListViewHwnd { get; private set; }
        public IntPtr WorkerWHwnd { get; private set; }
        public IntPtr TargetParentHwnd { get; private set; }
        public bool IsWin11ProgmanMode { get; private set; }

        public void SetLayerHandles(IntPtr progman, IntPtr worker, IntPtr defView, IntPtr listView)
        {
            ProgmanHwnd = progman;
            WorkerWHwnd = worker;
            DefViewHwnd = defView;
            SysListViewHwnd = listView;
        }

        public bool ResolveDesktopLayers()
        {
            ProgmanHwnd = NativeMethods.FindWindow("Progman", null);
            if (ProgmanHwnd == IntPtr.Zero)
                return false;

            // Reuse Explorer's current wallpaper layer when changing wallpapers.
            if (TryResolveExistingLayers()) return true;

            NativeMethods.SendMessageTimeout(
                ProgmanHwnd,
                0x052C,
                new IntPtr(0xD),
                new IntPtr(0x1),
                2, // SMTO_ABORTIFHUNG
                1000,
                out _);

            if (TryResolveExistingLayers()) return true;

            // Older Windows 10 builds sometimes require (0, 0) to spawn WorkerW
            NativeMethods.SendMessageTimeout(
                ProgmanHwnd,
                0x052C,
                IntPtr.Zero,
                IntPtr.Zero,
                2, // SMTO_ABORTIFHUNG
                1000,
                out _);
            return TryResolveExistingLayers(allowProgmanWithoutWorker: true);
        }

        private bool TryResolveExistingLayers(bool allowProgmanWithoutWorker = false)
        {
            FindDesktopWindows(out var foundDefViewOwner, out var foundDefView, out var foundWorkerW);

            if (foundDefView == IntPtr.Zero)
            {
                foundDefView = NativeMethods.FindWindowEx(ProgmanHwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (foundDefView != IntPtr.Zero)
                    foundDefViewOwner = ProgmanHwnd;
            }

            DefViewOwnerHwnd = foundDefViewOwner;
            DefViewHwnd = foundDefView;
            SysListViewHwnd = (DefViewHwnd != IntPtr.Zero)
                ? NativeMethods.FindWindowEx(DefViewHwnd, IntPtr.Zero, "SysListView32", "FolderView")
                : IntPtr.Zero;

            if (SysListViewHwnd == IntPtr.Zero && DefViewHwnd != IntPtr.Zero)
                SysListViewHwnd = NativeMethods.FindWindowEx(DefViewHwnd, IntPtr.Zero, "SysListView32", null);

            // Case A: Windows 10 & Windows 11 <= 23H2 (top-level sibling WorkerW)
            if (foundWorkerW != IntPtr.Zero)
            {
                WorkerWHwnd = foundWorkerW;
                TargetParentHwnd = foundWorkerW;
                IsWin11ProgmanMode = false;
                return true;
            }

            // Case B: Windows 11 24H2+ (SHELLDLL_DefView & WorkerW are children of Progman)
            WorkerWHwnd = NativeMethods.FindWindowEx(ProgmanHwnd, IntPtr.Zero, "WorkerW", null);
            if (DefViewHwnd == IntPtr.Zero || DefViewOwnerHwnd != ProgmanHwnd) return false;
            if (WorkerWHwnd == IntPtr.Zero && !allowProgmanWithoutWorker) return false;
            TargetParentHwnd = ProgmanHwnd;
            IsWin11ProgmanMode = true;
            return true;
        }

        private static void FindDesktopWindows(out IntPtr defViewOwner, out IntPtr defView, out IntPtr workerW)
        {
            IntPtr foundOwner = IntPtr.Zero;
            IntPtr foundDef = IntPtr.Zero;
            IntPtr foundWorker = IntPtr.Zero;

            NativeMethods.EnumWindows(delegate(IntPtr topHandle, IntPtr lParam)
            {
                IntPtr p = NativeMethods.FindWindowEx(topHandle, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (p != IntPtr.Zero)
                {
                    foundOwner = topHandle;
                    foundDef = p;
                    foundWorker = NativeMethods.FindWindowEx(IntPtr.Zero, topHandle, "WorkerW", null);
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            defViewOwner = foundOwner;
            defView = foundDef;
            workerW = foundWorker;
        }

        public bool AttachWindow(IntPtr childHwnd, Rectangle targetScreenBounds)
        {
            if (childHwnd == IntPtr.Zero || !NativeMethods.IsWindow(childHwnd))
                return false;

            if (!ResolveDesktopLayers() || TargetParentHwnd == IntPtr.Zero)
                return false;

            NativeMethods.ShowWindow(childHwnd, NativeMethods.SW_HIDE);

            long style = NativeMethods.GetWindowLongPtr(childHwnd, NativeMethods.GWL_STYLE).ToInt64();
            style &= ~(long)(NativeMethods.WS_POPUP | NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME |
                             NativeMethods.WS_BORDER | NativeMethods.WS_SYSMENU |
                             NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX | NativeMethods.WS_VISIBLE);
            style |= NativeMethods.WS_CHILD;
            NativeMethods.SetWindowLongPtr(childHwnd, NativeMethods.GWL_STYLE, new IntPtr(style));

            long exStyle = NativeMethods.GetWindowLongPtr(childHwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle &= ~(long)(NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_APPWINDOW);
            exStyle |= (long)(NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
            NativeMethods.SetWindowLongPtr(childHwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

            NativeMethods.SetParent(childHwnd, TargetParentHwnd);
            if (NativeMethods.GetParent(childHwnd) != TargetParentHwnd)
                return false;
            if (!PositionWindow(childHwnd, targetScreenBounds)) return false;
            NativeMethods.ShowWindow(childHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            return true;
        }

        public bool PositionWindow(IntPtr childHwnd, Rectangle targetScreenBounds)
        {
            if (childHwnd == IntPtr.Zero || TargetParentHwnd == IntPtr.Zero)
                return false;

            NativeMethods.POINT pt = new NativeMethods.POINT();
            pt.X = targetScreenBounds.Left;
            pt.Y = targetScreenBounds.Top;
            NativeMethods.ScreenToClient(TargetParentHwnd, ref pt);

            IntPtr insertAfter = IsWin11ProgmanMode && DefViewHwnd != IntPtr.Zero
                ? DefViewHwnd
                : NativeMethods.HWND_BOTTOM;

            return NativeMethods.SetWindowPos(
                childHwnd,
                insertAfter,
                pt.X,
                pt.Y,
                targetScreenBounds.Width,
                targetScreenBounds.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED | NativeMethods.SWP_SHOWWINDOW);
        }

        public static Rectangle GetTargetMonitorBounds(int monitorIndex)
        {
            Screen[] screens = Screen.AllScreens;
            if (screens == null || screens.Length == 0)
                return new Rectangle(0, 0, 1920, 1080);

            if (monitorIndex == -2)
                return SystemInformation.VirtualScreen;

            if (monitorIndex >= 0 && monitorIndex < screens.Length)
                return screens[monitorIndex].Bounds;

            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : screens[0].Bounds;
        }

        public void RefreshDesktop()
        {
            try
            {
                if (WorkerWHwnd != IntPtr.Zero && NativeMethods.IsWindow(WorkerWHwnd))
                {
                    NativeMethods.RedrawWindow(
                        WorkerWHwnd, IntPtr.Zero, IntPtr.Zero,
                        NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_ALLCHILDREN);
                }

                if (ProgmanHwnd != IntPtr.Zero && NativeMethods.IsWindow(ProgmanHwnd))
                {
                    NativeMethods.RedrawWindow(
                        ProgmanHwnd, IntPtr.Zero, IntPtr.Zero,
                        NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_ALLCHILDREN);
                }

            }
            catch
            {
            }
        }
    }
}
