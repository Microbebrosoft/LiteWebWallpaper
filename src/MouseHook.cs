using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiteWebWallpaper
{
    internal sealed class DesktopMouseHook : IDisposable
    {
        private IntPtr _hookId = IntPtr.Zero;
        private NativeMethods.LowLevelMouseProc _hookCallback;

        private IntPtr _renderHwnd;
        private IntPtr _browserHwnd;
        private IntPtr _sysListViewHwnd;
        private IntPtr _defViewHwnd;
        private IntPtr _workerWHwnd;
        private IntPtr _progmanHwnd;

        private bool _leftDown;
        private bool _rightDown;
        private bool _middleDown;

        public volatile bool Enabled = true;
        public volatile bool IsPaused = false;

        public void UpdateTargets(DesktopHost host, BrowserController browser)
        {
            _progmanHwnd = host != null ? host.ProgmanHwnd : IntPtr.Zero;
            _workerWHwnd = host != null ? host.WorkerWHwnd : IntPtr.Zero;
            _defViewHwnd = host != null ? host.DefViewHwnd : IntPtr.Zero;
            _sysListViewHwnd = host != null ? host.SysListViewHwnd : IntPtr.Zero;
            _browserHwnd = browser != null ? browser.BrowserHwnd : IntPtr.Zero;
            _renderHwnd = browser != null ? browser.RenderHwnd : IntPtr.Zero;
        }

        public void Start()
        {
            if (_hookId != IntPtr.Zero) return;
            _hookCallback = HookProc;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = NativeMethods.GetModuleHandle(curModule.ModuleName);
                _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookCallback, hMod, 0);
            }
        }

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Enabled && !IsPaused && _renderHwnd != IntPtr.Zero)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_MOUSEMOVE ||
                    msg == NativeMethods.WM_LBUTTONDOWN ||
                    msg == NativeMethods.WM_LBUTTONUP ||
                    msg == NativeMethods.WM_RBUTTONDOWN ||
                    msg == NativeMethods.WM_RBUTTONUP ||
                    msg == NativeMethods.WM_MBUTTONDOWN ||
                    msg == NativeMethods.WM_MBUTTONUP ||
                    msg == NativeMethods.WM_MOUSEWHEEL)
                {
                    NativeMethods.MSLLHOOKSTRUCT info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));

                    if (msg == NativeMethods.WM_LBUTTONDOWN) _leftDown = true;
                    else if (msg == NativeMethods.WM_LBUTTONUP) _leftDown = false;
                    else if (msg == NativeMethods.WM_RBUTTONDOWN) _rightDown = true;
                    else if (msg == NativeMethods.WM_RBUTTONUP) _rightDown = false;
                    else if (msg == NativeMethods.WM_MBUTTONDOWN) _middleDown = true;
                    else if (msg == NativeMethods.WM_MBUTTONUP) _middleDown = false;

                    IntPtr under = NativeMethods.WindowFromPoint(info.pt);
                    // Never forward events outside the wallpaper's actual monitor, or duplicate native delivery.
                    if (under != _renderHwnd && under != _browserHwnd && IsDesktopSurface(under) &&
                        NativeMethods.GetWindowRect(_browserHwnd, out var r) &&
                        info.pt.X >= r.Left && info.pt.X < r.Right && info.pt.Y >= r.Top && info.pt.Y < r.Bottom)
                    {
                        ForwardToWallpaper(msg, info);
                    }
                }
            }

            return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        private bool IsDesktopSurface(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            return hWnd == _sysListViewHwnd
                || hWnd == _defViewHwnd
                || hWnd == _workerWHwnd
                || hWnd == _progmanHwnd
                || hWnd == _renderHwnd
                || hWnd == _browserHwnd;
        }

        private void ForwardToWallpaper(int msg, NativeMethods.MSLLHOOKSTRUCT info)
        {
            IntPtr target = _renderHwnd;
            if (target == IntPtr.Zero) return;

            if (msg == NativeMethods.WM_MOUSEWHEEL)
            {
                int wheelDelta = (short)((info.mouseData >> 16) & 0xFFFF);
                int wFlags = GetButtonFlags();
                IntPtr wp = new IntPtr((wheelDelta << 16) | (wFlags & 0xFFFF));
                IntPtr lp = MakeLParam(info.pt.X, info.pt.Y);
                NativeMethods.PostMessage(target, (uint)msg, wp, lp);
                return;
            }

            NativeMethods.POINT pt = info.pt;
            if (!NativeMethods.ScreenToClient(target, ref pt))
                return;

            IntPtr lParam = MakeLParam(pt.X, pt.Y);
            IntPtr wParam = new IntPtr(GetButtonFlags());
            NativeMethods.PostMessage(target, (uint)msg, wParam, lParam);
        }

        private int GetButtonFlags()
        {
            int flags = 0;
            if (_leftDown) flags |= NativeMethods.MK_LBUTTON;
            if (_rightDown) flags |= NativeMethods.MK_RBUTTON;
            if (_middleDown) flags |= NativeMethods.MK_MBUTTON;
            return flags;
        }

        private static IntPtr MakeLParam(int x, int y)
        {
            return new IntPtr(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        }

        public void Dispose()
        {
            if (_hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }
    }
}
