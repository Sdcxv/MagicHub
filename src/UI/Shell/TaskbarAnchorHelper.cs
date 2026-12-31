using System;
using System.Runtime.InteropServices;

namespace HwCharge
{
    internal enum TaskbarEdge
    {
        Bottom = 0,
        Top = 1,
        Left = 2,
        Right = 3
    }

    internal struct MonitorAnchorInfo
    {
        public IntPtr HMonitor;
        public int MonLeft, MonTop, MonRight, MonBottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public double DpiScale;
        public TaskbarEdge Edge;
        public bool AutoHide;
        public int AutoHideReservePx;

        public int EffectiveWorkLeft   { get { return WorkLeft   + ((AutoHide && Edge == TaskbarEdge.Left)   ? AutoHideReservePx : 0); } }
        public int EffectiveWorkTop    { get { return WorkTop    + ((AutoHide && Edge == TaskbarEdge.Top)    ? AutoHideReservePx : 0); } }
        public int EffectiveWorkRight  { get { return WorkRight  - ((AutoHide && Edge == TaskbarEdge.Right)  ? AutoHideReservePx : 0); } }
        public int EffectiveWorkBottom { get { return WorkBottom - ((AutoHide && Edge == TaskbarEdge.Bottom) ? AutoHideReservePx : 0); } }
        public int EffectiveWorkHeight { get { return Math.Max(200, EffectiveWorkBottom - EffectiveWorkTop); } }
    }

    /// <summary>
    /// 参考 EarTrumpet / Win11 原生 Flyout 的纯 Win32 物理像素窗口定位引擎：
    /// - 全程以真实物理像素（GetWindowRect / GetMonitorInfoW / GetDpiForMonitor / GetDpiForWindow）计算，
    ///   彻底杜绝混合 DPI 多屏下 WPF DIP 与物理屏坐标混用导致的错位；
    /// - 通过 SHAppBarMessage 精确识别任务栏停靠边（底/顶/左/右）与自动隐藏状态；
    /// - 支持小屏/高缩放自动钳位窗口最大高度，防止顶出工作区。
    /// </summary>
    internal static class TaskbarAnchorHelper
    {
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint ABM_GETSTATE = 0x00000004;
        private const uint ABM_GETTASKBARPOS = 0x00000005;
        private const int ABS_AUTOHIDE = 0x0000001;
        private const uint ABE_LEFT = 0;
        private const uint ABE_TOP = 1;
        private const uint ABE_RIGHT = 2;
        private const uint ABE_BOTTOM = 3;

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("shell32.dll")]
        private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        public static POINT GetPhysicalCursorPos()
        {
            POINT pt;
            if (!GetCursorPos(out pt))
            {
                pt.X = 0;
                pt.Y = 0;
            }
            return pt;
        }

        public static bool TryGetWindowRect(IntPtr hwnd, out RECT rect)
        {
            rect = new RECT();
            if (hwnd == IntPtr.Zero) return false;
            try { return GetWindowRect(hwnd, out rect); }
            catch { return false; }
        }

        public static double GetWindowDpiScale(IntPtr hwnd, double fallbackScale)
        {
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    uint dpi = GetDpiForWindow(hwnd);
                    if (dpi >= 96) return dpi / 96.0;
                }
                catch { }
            }
            return fallbackScale > 0.5 ? fallbackScale : 1.0;
        }

        public static double GetMonitorDpiScale(IntPtr hMonitor)
        {
            if (hMonitor != IntPtr.Zero)
            {
                try
                {
                    uint dx, dy;
                    if (GetDpiForMonitor(hMonitor, 0, out dx, out dy) == 0 && dx >= 96)
                        return dx / 96.0;
                }
                catch { }
            }
            return 1.0;
        }

        public static MonitorAnchorInfo GetAnchorForPoint(POINT pt)
        {
            IntPtr hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            return BuildAnchorInfo(hMon);
        }

        public static MonitorAnchorInfo GetAnchorForWindow(IntPtr hwnd)
        {
            IntPtr hMon = (hwnd != IntPtr.Zero)
                ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
                : MonitorFromPoint(GetPhysicalCursorPos(), MONITOR_DEFAULTTONEAREST);
            return BuildAnchorInfo(hMon);
        }

        private static MonitorAnchorInfo BuildAnchorInfo(IntPtr hMon)
        {
            MonitorAnchorInfo info = new MonitorAnchorInfo();
            info.HMonitor = hMon;
            info.DpiScale = GetMonitorDpiScale(hMon);
            info.Edge = TaskbarEdge.Bottom;

            MONITORINFO mi = new MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (hMon != IntPtr.Zero && GetMonitorInfo(hMon, ref mi))
            {
                info.MonLeft   = mi.rcMonitor.Left;
                info.MonTop    = mi.rcMonitor.Top;
                info.MonRight  = mi.rcMonitor.Right;
                info.MonBottom = mi.rcMonitor.Bottom;
                info.WorkLeft   = mi.rcWork.Left;
                info.WorkTop    = mi.rcWork.Top;
                info.WorkRight  = mi.rcWork.Right;
                info.WorkBottom = mi.rcWork.Bottom;
            }
            else
            {
                info.MonRight = info.WorkRight = 1920;
                info.MonBottom = info.WorkBottom = 1080;
            }

            // 优先通过工作区与屏幕边界差值判定当前屏任务栏边；若相等（自动隐藏或副屏无栏），回退 SHAppBarMessage
            if (info.WorkTop > info.MonTop)
            {
                info.Edge = TaskbarEdge.Top;
            }
            else if (info.WorkLeft > info.MonLeft)
            {
                info.Edge = TaskbarEdge.Left;
            }
            else if (info.WorkRight < info.MonRight)
            {
                info.Edge = TaskbarEdge.Right;
            }
            else if (info.WorkBottom < info.MonBottom)
            {
                info.Edge = TaskbarEdge.Bottom;
            }
            else
            {
                QueryAppBarState(ref info);
            }

            return info;
        }

        private static void QueryAppBarState(ref MonitorAnchorInfo info)
        {
            try
            {
                APPBARDATA abd = new APPBARDATA();
                abd.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                int state = SHAppBarMessage(ABM_GETSTATE, ref abd).ToInt32();
                info.AutoHide = (state & ABS_AUTOHIDE) != 0;

                APPBARDATA pos = new APPBARDATA();
                pos.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
                if (SHAppBarMessage(ABM_GETTASKBARPOS, ref pos) != IntPtr.Zero)
                {
                    if (pos.uEdge == ABE_TOP) info.Edge = TaskbarEdge.Top;
                    else if (pos.uEdge == ABE_LEFT) info.Edge = TaskbarEdge.Left;
                    else if (pos.uEdge == ABE_RIGHT) info.Edge = TaskbarEdge.Right;
                    else info.Edge = TaskbarEdge.Bottom;

                    if (info.AutoHide)
                    {
                        bool isPrimary = (info.MonLeft == 0 && info.MonTop == 0);
                        int barSize = isPrimary
                            ? ((info.Edge == TaskbarEdge.Left || info.Edge == TaskbarEdge.Right)
                                ? Math.Abs(pos.rc.Right - pos.rc.Left)
                                : Math.Abs(pos.rc.Bottom - pos.rc.Top))
                            : (int)Math.Round(48.0 * info.DpiScale);
                        if (barSize < 24 || barSize > 160)
                            barSize = (int)Math.Round(48.0 * info.DpiScale);
                        info.AutoHideReservePx = barSize;
                    }
                }
            }
            catch { }
        }

        /// <summary>计算小屏/高缩放下安全的最大面板高度（dip），防止溢出工作区。</summary>
        public static double ClampPanelDipHeight(MonitorAnchorInfo anchor, double desiredDipH, double winDpiScale)
        {
            double scale = (winDpiScale > 0.5) ? winDpiScale : anchor.DpiScale;
            double maxDipH = (anchor.EffectiveWorkHeight / scale) - 24.0;
            if (maxDipH < 360.0) maxDipH = 360.0;
            return Math.Min(desiredDipH, maxDipH);
        }

        /// <summary>计算主面板在目标显示器上的物理像素坐标（按任务栏停靠边优雅贴边，含自动隐藏安全余量）。</summary>
        public static void ComputePanelPhysicalPos(MonitorAnchorInfo anchor, int physW, int physH, double scale, out int px, out int py)
        {
            int margin = (int)Math.Round(12.0 * scale);
            int wl = anchor.EffectiveWorkLeft;
            int wt = anchor.EffectiveWorkTop;
            int wr = anchor.EffectiveWorkRight;
            int wb = anchor.EffectiveWorkBottom;

            if (anchor.Edge == TaskbarEdge.Top)
            {
                px = Math.Max(wl + margin, wr - margin - physW);
                py = wt + margin;
            }
            else if (anchor.Edge == TaskbarEdge.Left)
            {
                px = wl + margin;
                py = Math.Max(wt + margin, wb - margin - physH);
            }
            else if (anchor.Edge == TaskbarEdge.Right)
            {
                px = Math.Max(wl + margin, wr - margin - physW);
                py = Math.Max(wt + margin, wb - margin - physH);
            }
            else
            {
                px = Math.Max(wl + margin, wr - margin - physW);
                py = Math.Max(wt + margin, wb - margin - physH);
            }
        }

        /// <summary>
        /// 高度切换时按任务栏停靠边锚定（底栏保持底边不动向上生长，顶栏保持顶边不动向下生长），全程物理像素计算。
        /// </summary>
        public static void ComputeResizedPhysicalPos(MonitorAnchorInfo anchor, RECT currentRect, int newPhysW, int newPhysH, double scale, out int px, out int py)
        {
            int margin = (int)Math.Round(8.0 * scale);
            int wl = anchor.EffectiveWorkLeft;
            int wt = anchor.EffectiveWorkTop;
            int wr = anchor.EffectiveWorkRight;
            int wb = anchor.EffectiveWorkBottom;

            px = currentRect.Left;
            if (px + newPhysW > wr - margin) px = wr - margin - newPhysW;
            if (px < wl + margin) px = wl + margin;

            if (anchor.Edge == TaskbarEdge.Top)
            {
                py = currentRect.Top;
            }
            else
            {
                // 底栏 / 左栏 / 右栏：保持底边锚定
                py = currentRect.Bottom - newPhysH;
            }

            if (py < wt + margin) py = wt + margin;
            if (py + newPhysH > wb - margin) py = Math.Max(wt + margin, wb - margin - newPhysH);
        }

        /// <summary>计算右键菜单相对鼠标的物理像素坐标（避免跨屏与底/顶边缘截断）。</summary>
        public static void ComputeCursorMenuPhysicalPos(MonitorAnchorInfo anchor, POINT cursor, int physW, int physH, double scale, out int px, out int py, out bool openFromBelow)
        {
            int pad = (int)Math.Round(8.0 * scale);
            int wl = anchor.WorkLeft;
            int wt = anchor.WorkTop;
            int wr = anchor.WorkRight;
            int wb = anchor.WorkBottom;

            px = Math.Max(wl + pad, Math.Min(cursor.X, wr - physW - pad));
            openFromBelow = (cursor.Y - physH - pad >= wt + pad);
            py = openFromBelow
                ? (cursor.Y - physH - pad)
                : Math.Max(wt + pad, Math.Min(cursor.Y + pad, wb - physH - pad));
        }
    }
}
