using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HwCharge
{
    internal enum TrayIconStyle
    {
        Sparkline = 0,
        Ring = 1
    }

    internal enum TrayPulseKind
    {
        None = 0,
        HighLoad = 1,
        FocusAlert = 2
    }

    /// <summary>
    /// Quiet Fluent 托盘图标像素直出渲染器（16 / 20 / 24 / 32px 1:1）：
    /// - 16px / 20px：上半部 3×5 点阵手绘数字（"100" 宽 11px 完整居中不裁切），下半部 1px 折线 + 28% 面积填充
    /// - 24px / 32px：上半部矢量粗体数字 + 下半部 1px 折线 + 28% 面积填充
    /// - 圆环模式仅 32px 可用（270° 环 + 中央数字 + 底部缺口迷你趋势线），小尺寸自动回落为数字+趋势
    /// - 颜色：0–59% 前景色（随任务栏深浅反转）、60–84% 琥珀、85%+ 红；持续高负载时仅趋势线 2s 呼吸（0.6↔1.0）
    /// </summary>
    internal static class TrayIconRenderer
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private const int SM_CXSMICON = 49;

        // 3×5 点阵数字字模（每行 3 bit，高位在左）
        private static readonly byte[][] Font3x5 = new byte[][]
        {
            new byte[] { 0x7, 0x5, 0x5, 0x5, 0x7 }, // 0
            new byte[] { 0x2, 0x6, 0x2, 0x2, 0x7 }, // 1
            new byte[] { 0x7, 0x1, 0x7, 0x4, 0x7 }, // 2
            new byte[] { 0x7, 0x1, 0x7, 0x1, 0x7 }, // 3
            new byte[] { 0x5, 0x5, 0x7, 0x1, 0x1 }, // 4
            new byte[] { 0x7, 0x4, 0x7, 0x1, 0x7 }, // 5
            new byte[] { 0x7, 0x4, 0x7, 0x5, 0x7 }, // 6
            new byte[] { 0x7, 0x1, 0x1, 0x1, 0x1 }, // 7
            new byte[] { 0x7, 0x5, 0x7, 0x5, 0x7 }, // 8
            new byte[] { 0x7, 0x5, 0x7, 0x1, 0x7 }  // 9
        };

        public static int GetTaskbarIconSize()
        {
            try
            {
                uint dpi = 0;
                IntPtr tb = FindWindow("Shell_TrayWnd", null);
                if (tb != IntPtr.Zero) dpi = GetDpiForWindow(tb);
                if (dpi < 96) dpi = GetDpiForSystem();
                if (dpi >= 96)
                {
                    int px = GetSystemMetricsForDpi(SM_CXSMICON, dpi);
                    if (px >= 16 && px <= 64) return px;
                }
            }
            catch { }
            return Math.Max(16, Math.Min(64, SystemInformation.SmallIconSize.Width));
        }

        public static IntPtr CreateCpuBadgeHIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            return CreateTrayHIcon(TrayIconStyle.Ring, null, cpuPercent, hasError, keepAwake, perfTier, TrayPulseKind.None, 0);
        }

        public static IntPtr CreateTrayHIcon(TrayIconStyle style, double[] recentCpu, int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase)
        {
            return CreateTrayHIcon(style, recentCpu, cpuPercent, hasError, keepAwake, perfTier, pulseKind, animPhase, SettingsStore.IsTaskbarDark(), GetTaskbarIconSize());
        }

        public static IntPtr CreateTrayHIcon(TrayIconStyle style, double[] recentCpu, int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase, bool darkTaskbar, int renderPx)
        {
            if (renderPx < 16 || renderPx > 64) renderPx = GetTaskbarIconSize();
            using (Bitmap bmp = (style == TrayIconStyle.Ring && renderPx >= 32)
                ? RenderRingTrendBitmap(recentCpu, cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, pulseKind, animPhase)
                : RenderCpuSparklineBitmap(recentCpu, cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier, pulseKind, animPhase))
            {
                return bmp.GetHicon();
            }
        }

        public static Icon CreateCpuBadgeIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            IntPtr hIcon = CreateCpuBadgeHIcon(cpuPercent, hasError, keepAwake, perfTier);
            try
            {
                using (Icon temp = Icon.FromHandle(hIcon))
                {
                    return (Icon)temp.Clone();
                }
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }

        private static Color ResolveTrayColor(int pct, bool darkTaskbar, bool hasError)
        {
            if (hasError || pct >= 85)
                return darkTaskbar ? Color.FromArgb(0xFF, 0x6F, 0x61) : Color.FromArgb(0xC4, 0x2B, 0x1C);
            if (pct >= 60)
                return darkTaskbar ? Color.FromArgb(0xFC, 0xBF, 0x49) : Color.FromArgb(0x9D, 0x5D, 0x00);
            return darkTaskbar ? Color.FromArgb(0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1B, 0x1B, 0x1B);
        }

        private static void GetTrendGeometry(int size, out int x0, out int cols, out int sy, out int sh)
        {
            if (size <= 16)
            {
                x0 = 1; cols = 14; sy = 8; sh = 7;
            }
            else if (size <= 20)
            {
                x0 = 1; cols = 18; sy = 10; sh = 9;
            }
            else if (size <= 24)
            {
                x0 = 1; cols = 22; sy = 14; sh = 8;
            }
            else
            {
                cols = Math.Max(14, Math.Min(30, size - 2));
                x0 = Math.Max(1, (size - cols) / 2);
                sy = (int)Math.Round(size * 0.625);
                sh = Math.Max(8, size - sy - 2);
            }
        }

        private static double[] ExtractWindow(double[] recentCpu, int cols, int fallback)
        {
            double[] vals = new double[cols];
            int count = (recentCpu != null) ? recentCpu.Length : 0;
            int startIdx = count - cols;
            for (int i = 0; i < cols; i++)
            {
                int srcIdx = startIdx + i;
                double v = (srcIdx >= 0 && srcIdx < count && !double.IsNaN(recentCpu[srcIdx])) ? recentCpu[srcIdx] : fallback;
                vals[i] = Math.Max(0.0, Math.Min(100.0, v));
            }
            return vals;
        }

        /// <summary>
        /// 托盘趋势动态顶棚（下限 30%，上限 100%）：
        /// - 日常 2%-25% 低负载时按 30% 顶棚铺开，每 2 秒左移波动肉眼清晰可见；
        /// - 中高负载时平滑抬高至峰值×1.15（封顶 100%），高低对比直观不贴底也不挤顶。
        /// </summary>
        private static double ComputeTrayScaleMax(double[] vals)
        {
            double peak = 0.0;
            if (vals != null)
            {
                for (int i = 0; i < vals.Length; i++)
                    if (vals[i] > peak) peak = vals[i];
            }
            if (peak >= 60.0) return 100.0;
            return Math.Max(30.0, Math.Min(100.0, Math.Ceiling(peak * 1.15 / 5.0) * 5.0));
        }

        private static int MapTrendPixelHeight(double pct, double scaleMax, int sh)
        {
            if (sh <= 1 || scaleMax <= 0.1) return 0;
            double clamped = Math.Max(0.0, Math.Min(scaleMax, pct));
            if (clamped < 0.5) return 0;
            double norm = clamped / scaleMax;
            return Math.Max(1, Math.Min(sh - 1, (int)Math.Round(norm * (sh - 1))));
        }

        public static string BuildSparklineCacheKey(TrayIconStyle style, double[] recentCpu, int currentCpu, bool hasError, bool keepAwake, bool darkTb, int iconPx, PerfTier tier, TrayPulseKind pulseKind, int animPhase)
        {
            int x0, cols, sy, sh;
            GetTrendGeometry(iconPx, out x0, out cols, out sy, out sh);
            int fallback = Math.Max(0, Math.Min(100, currentCpu));
            double[] vals = ExtractWindow(recentCpu, cols, fallback);
            double scaleMax = ComputeTrayScaleMax(vals);
            char[] q = new char[cols];
            for (int i = 0; i < cols; i++)
            {
                int hPx = MapTrendPixelHeight(vals[i], scaleMax, sh);
                q[i] = (char)('0' + Math.Max(0, Math.Min(15, hPx)));
            }
            int phaseKey = (pulseKind != TrayPulseKind.None) ? (animPhase % 6) : 0;
            return string.Format("QF|{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}",
                (int)style, new string(q), fallback, hasError ? 1 : 0, darkTb ? 1 : 0, iconPx, (int)pulseKind, phaseKey);
        }

        public static string BuildSparklineCacheKey(double[] recentCpu, int currentCpu, bool hasError, bool keepAwake, bool darkTb, int iconPx, PerfTier tier, TrayPulseKind pulseKind, int animPhase)
        {
            return BuildSparklineCacheKey(TrayIconStyle.Sparkline, recentCpu, currentCpu, hasError, keepAwake, darkTb, iconPx, tier, pulseKind, animPhase);
        }

        private static void DrawBitmapDigits3x5(Bitmap bmp, string txt, int y0, Color col)
        {
            int w = bmp.Width;
            int totalW = txt.Length * 3 + Math.Max(0, txt.Length - 1);
            int xStart = (w - totalW) / 2;
            for (int c = 0; c < txt.Length; c++)
            {
                int d = txt[c] - '0';
                if (d < 0 || d > 9) continue;
                byte[] rows = Font3x5[d];
                int cx = xStart + c * 4;
                for (int r = 0; r < 5; r++)
                {
                    int py = y0 + r;
                    if (py < 0 || py >= bmp.Height) continue;
                    byte bits = rows[r];
                    for (int k = 0; k < 3; k++)
                    {
                        if ((bits & (1 << (2 - k))) != 0)
                        {
                            int px = cx + k;
                            if (px >= 0 && px < w) bmp.SetPixel(px, py, col);
                        }
                    }
                }
            }
        }

        private static void DrawTrendArea(Bitmap bmp, Graphics g, double[] vals, int x0, int sy, int sh, Color baseCol, double trendOpacity)
        {
            int n = vals.Length;
            if (n <= 0 || sh <= 1) return;

            int lineAlpha = Math.Max(100, Math.Min(255, (int)Math.Round(255.0 * trendOpacity)));
            int fillAlpha = Math.Max(24, Math.Min(120, (int)Math.Round(72.0 * trendOpacity))); // ~28% * opacity
            Color lineCol = Color.FromArgb(lineAlpha, baseCol);
            Color fillCol = Color.FromArgb(fillAlpha, baseCol);

            double scaleMax = ComputeTrayScaleMax(vals);
            int botY = sy + sh - 1;
            int[] ys = new int[n];
            for (int i = 0; i < n; i++)
            {
                int py = botY - MapTrendPixelHeight(vals[i], scaleMax, sh);
                ys[i] = Math.Max(sy, Math.Min(botY, py));
            }

            // 像素精确 28% 面积填充（1px 列对齐，清晰零发糊）
            for (int i = 0; i < n; i++)
            {
                int px = x0 + i;
                if (px < 0 || px >= bmp.Width) continue;
                int topY = ys[i];
                for (int py = topY + 1; py <= botY && py < bmp.Height; py++)
                {
                    if (py >= 0) bmp.SetPixel(px, py, fillCol);
                }
                if (topY >= 0 && topY < bmp.Height)
                    bmp.SetPixel(px, topY, lineCol);
            }

            // 连接陡峭跳变的 1px 竖段（保证折线连续不断裂）
            for (int i = 1; i < n; i++)
            {
                int px = x0 + i;
                if (px < 0 || px >= bmp.Width) continue;
                int yPrev = ys[i - 1];
                int yCur = ys[i];
                int diff = Math.Abs(yCur - yPrev);
                if (diff > 1)
                {
                    int lo = Math.Min(yPrev, yCur) + 1;
                    int hi = Math.Max(yPrev, yCur) - 1;
                    for (int py = lo; py <= hi; py++)
                    {
                        if (py >= 0 && py < bmp.Height)
                            bmp.SetPixel(px, py, lineCol);
                    }
                }
            }
        }

        public static Bitmap RenderCpuSparklineBitmap(double[] recentCpu, int currentCpu, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase)
        {
            int pct = Math.Max(0, Math.Min(100, currentCpu));
            int x0, cols, sy, sh;
            GetTrendGeometry(size, out x0, out cols, out sy, out sh);
            double[] vals = ExtractWindow(recentCpu, cols, pct);

            // 持续高负载时仅趋势线 2s 柔和呼吸（Opacity 0.6 ↔ 1.0），数字保持常亮清晰
            double breath = (pulseKind == TrayPulseKind.HighLoad)
                ? (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (animPhase % 6) / 6.0))
                : 1.0;
            double trendOpacity = (pulseKind == TrayPulseKind.HighLoad) ? (0.60 + 0.40 * breath) : 1.0;

            Color col = ResolveTrayColor(pct, darkTaskbar, hasError);

            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);

                // 下半部：1px 趋势折线 + 28% 透明面积填充
                DrawTrendArea(bmp, g, vals, x0, sy, sh, col, trendOpacity);

                // 上半部：16/20px 用 3×5 点阵手绘数字；24/32px 用矢量粗体数字
                string txt = pct.ToString();
                if (size <= 20)
                {
                    int y0 = (size <= 16) ? 1 : 2;
                    DrawBitmapDigits3x5(bmp, txt, y0, col);
                }
                else
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    float fontPx = (size <= 24) ? 12.0f : (size * 0.53f);
                    using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush sb = new SolidBrush(col))
                    using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                    {
                        sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        SizeF m = g.MeasureString(txt, font, PointF.Empty, sf);
                        float maxW = size * 0.94f;
                        float sx = (m.Width > maxW && m.Width > 0.1f) ? Math.Max(0.72f, maxW / m.Width) : 1.0f;
                        RectangleF rect = new RectangleF(-size * 0.25f, -0.5f, size * 1.50f, sy + 1.0f);
                        GraphicsState gs = g.Save();
                        if (sx < 0.99f)
                        {
                            g.TranslateTransform(size * 0.5f, 0f);
                            g.ScaleTransform(sx, 1.0f);
                            g.TranslateTransform(-size * 0.5f, 0f);
                        }
                        g.DrawString(txt, font, sb, rect, sf);
                        g.Restore(gs);
                    }
                }
            }
            return bmp;
        }

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            return RenderRingTrendBitmap(null, cpuPercent, darkTaskbar, hasError, keepAwake, size, TrayPulseKind.None, 0);
        }

        public static Bitmap RenderRingTrendBitmap(double[] recentCpu, int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, TrayPulseKind pulseKind, int animPhase)
        {
            // 圆环模式仅 32px 可用，小尺寸自动回落为数字+趋势
            if (size < 32)
                return RenderCpuSparklineBitmap(recentCpu, cpuPercent, darkTaskbar, hasError, keepAwake, size, PerfTier.BalancedOffice, pulseKind, animPhase);

            int pct = Math.Max(0, Math.Min(100, cpuPercent));
            double breath = (pulseKind == TrayPulseKind.HighLoad)
                ? (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (animPhase % 6) / 6.0))
                : 1.0;
            double trendOpacity = (pulseKind == TrayPulseKind.HighLoad) ? (0.60 + 0.40 * breath) : 1.0;
            Color col = ResolveTrayColor(pct, darkTaskbar, hasError);
            Color trackCol = darkTaskbar ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(56, 27, 27, 27);

            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float stroke = Math.Max(2.8f, size * 0.094f);
                float pad = stroke * 0.5f + 1.0f;
                float diam = size - pad * 2f;
                RectangleF arcRect = new RectangleF(pad, pad, diam, diam);
                const float startAngle = 135f;
                const float maxSweep = 270f;

                using (Pen trackPen = new Pen(trackCol, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(trackPen, arcRect, startAngle, maxSweep);

                if (pct > 0)
                {
                    float sweep = Math.Max(8f, maxSweep * (pct / 100f));
                    using (Pen activePen = new Pen(col, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawArc(activePen, arcRect, startAngle, sweep);
                }

                // 中央数字
                string txt = pct.ToString();
                float fontPx = (txt.Length >= 3) ? (size * 0.34f) : (size * 0.41f);
                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(col))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    RectangleF textRect = new RectangleF(0, size * 0.14f, size, size * 0.50f);
                    g.DrawString(txt, font, sb, textRect, sf);
                }

                // 底部缺口迷你趋势线（x0=10, n=12, sy=21, sh=6 @ 32px）
                int miniCols = Math.Max(10, (int)Math.Round(size * 0.375));
                int miniX0 = (size - miniCols) / 2;
                int miniSy = (int)Math.Round(size * 0.66);
                int miniSh = Math.Max(5, (int)Math.Round(size * 0.20));
                double[] miniVals = ExtractWindow(recentCpu, miniCols, pct);
                DrawTrendArea(bmp, g, miniVals, miniX0, miniSy, miniSh, col, trendOpacity);
            }
            return bmp;
        }
    }

    /// <summary>
    /// 零闪烁 Win32 原生托盘图标宿主（直调 Shell_NotifyIconW）。
    /// </summary>
    internal sealed class NativeTrayIcon : IDisposable
    {
        private const int WM_APP = 0x8000;
        private const int WM_TRAYICON = WM_APP + 1;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private const int NIM_ADD    = 0x00000000;
        private const int NIM_MODIFY = 0x00000001;
        private const int NIM_DELETE = 0x00000002;

        private const int NIF_MESSAGE = 0x00000001;
        private const int NIF_ICON    = 0x00000002;
        private const int NIF_TIP     = 0x00000004;
        private const int NIF_INFO    = 0x00000010;

        private const int NIIF_INFO    = 0x00000001;
        private const int NIIF_WARNING = 0x00000002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public int dwState;
            public int dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private sealed class TraySinkWindow : NativeWindow
        {
            private readonly NativeTrayIcon _owner;
            public TraySinkWindow(NativeTrayIcon owner)
            {
                _owner = owner;
                CreateHandle(new CreateParams { Caption = "MagicHub_TraySink" });
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_TRAYICON)
                {
                    int mouseMsg = (int)(m.LParam.ToInt64() & 0xFFFF);
                    if (mouseMsg == WM_LBUTTONUP) _owner.RaiseLeftClick();
                    else if (mouseMsg == WM_RBUTTONUP) _owner.RaiseRightClick();
                    return;
                }
                if (_owner._wmTaskbarCreated != 0 && (uint)m.Msg == _owner._wmTaskbarCreated)
                {
                    _owner.ReaddAfterExplorerRestart();
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private readonly TraySinkWindow _sink;
        private readonly uint _wmTaskbarCreated;
        private bool _added;
        private bool _disposed;
        private IntPtr _currentHIcon = IntPtr.Zero;
        private IntPtr _retiringHIcon = IntPtr.Zero;
        private string _lastTip = "";
        private int _iconUpdateCount;
        private int _tipOnlyUpdateCount;

        public event Action LeftClick;
        public event Action RightClick;

        public string Text { get { return _lastTip; } }
        public int IconUpdateCount { get { return _iconUpdateCount; } }
        public int TipOnlyUpdateCount { get { return _tipOnlyUpdateCount; } }

        public NativeTrayIcon()
        {
            _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _sink = new TraySinkWindow(this);
        }

        private void RaiseLeftClick()
        {
            if (!_disposed && LeftClick != null) LeftClick();
        }

        private void RaiseRightClick()
        {
            if (!_disposed && RightClick != null) RightClick();
        }

        private NOTIFYICONDATAW CreateBaseData()
        {
            NOTIFYICONDATAW nid = new NOTIFYICONDATAW();
            nid.cbSize = Marshal.SizeOf(typeof(NOTIFYICONDATAW));
            nid.hWnd = _sink.Handle;
            nid.uID = 1;
            return nid;
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return (s.Length > maxLen) ? s.Substring(0, maxLen) : s;
        }

        public void Update(IntPtr newHIcon, string newTip)
        {
            if (_disposed || _sink == null || _sink.Handle == IntPtr.Zero)
            {
                if (newHIcon != IntPtr.Zero) DestroyIcon(newHIcon);
                return;
            }

            string cleanTip = Truncate(newTip, 127);
            bool iconChanged = (newHIcon != IntPtr.Zero);
            bool tipChanged = !string.Equals(cleanTip, _lastTip, StringComparison.Ordinal);

            if (!_added)
            {
                IntPtr hAdd = iconChanged ? newHIcon : _currentHIcon;
                if (hAdd == IntPtr.Zero) return;
                NOTIFYICONDATAW add = CreateBaseData();
                add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
                add.uCallbackMessage = WM_TRAYICON;
                add.hIcon = hAdd;
                add.szTip = cleanTip;
                if (Shell_NotifyIconW(NIM_ADD, ref add))
                {
                    _added = true;
                    if (iconChanged)
                    {
                        if (_retiringHIcon != IntPtr.Zero) DestroyIcon(_retiringHIcon);
                        _retiringHIcon = _currentHIcon;
                        _currentHIcon = newHIcon;
                    }
                    _lastTip = cleanTip;
                    _iconUpdateCount++;
                }
                else if (iconChanged)
                {
                    DestroyIcon(newHIcon);
                }
                return;
            }

            if (!iconChanged && !tipChanged) return;

            NOTIFYICONDATAW mod = CreateBaseData();
            int flags = 0;
            if (iconChanged)
            {
                flags |= NIF_ICON;
                mod.hIcon = newHIcon;
            }
            if (tipChanged)
            {
                flags |= NIF_TIP;
                mod.szTip = cleanTip;
            }
            mod.uFlags = flags;
            bool ok = Shell_NotifyIconW(NIM_MODIFY, ref mod);

            if (!ok)
            {
                IntPtr hFallback = iconChanged ? newHIcon : _currentHIcon;
                if (hFallback != IntPtr.Zero)
                {
                    NOTIFYICONDATAW add = CreateBaseData();
                    add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
                    add.uCallbackMessage = WM_TRAYICON;
                    add.hIcon = hFallback;
                    add.szTip = cleanTip;
                    if (Shell_NotifyIconW(NIM_ADD, ref add))
                    {
                        _added = true;
                        ok = true;
                    }
                    else
                    {
                        _added = false;
                    }
                }
                else
                {
                    _added = false;
                }
            }

            if (iconChanged)
            {
                if (ok)
                {
                    if (_retiringHIcon != IntPtr.Zero) DestroyIcon(_retiringHIcon);
                    _retiringHIcon = _currentHIcon;
                    _currentHIcon = newHIcon;
                    _iconUpdateCount++;
                }
                else
                {
                    DestroyIcon(newHIcon);
                }
            }
            else if (tipChanged && ok)
            {
                _tipOnlyUpdateCount++;
            }

            if (tipChanged && ok)
                _lastTip = cleanTip;
        }

        public void ShowBalloonTip(int timeoutMs, string title, string text, bool isWarning)
        {
            if (_disposed || !_added || _sink == null || _sink.Handle == IntPtr.Zero) return;
            NOTIFYICONDATAW nid = CreateBaseData();
            nid.uFlags = NIF_INFO;
            nid.szInfoTitle = Truncate(title, 63);
            nid.szInfo = Truncate(text, 255);
            nid.uTimeoutOrVersion = Math.Max(1000, timeoutMs);
            nid.dwInfoFlags = isWarning ? NIIF_WARNING : NIIF_INFO;
            Shell_NotifyIconW(NIM_MODIFY, ref nid);
        }

        private void ReaddAfterExplorerRestart()
        {
            if (_disposed || _currentHIcon == IntPtr.Zero || _sink == null || _sink.Handle == IntPtr.Zero) return;
            NOTIFYICONDATAW add = CreateBaseData();
            add.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            add.uCallbackMessage = WM_TRAYICON;
            add.hIcon = _currentHIcon;
            add.szTip = _lastTip;
            _added = Shell_NotifyIconW(NIM_ADD, ref add);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_added && _sink != null && _sink.Handle != IntPtr.Zero)
                {
                    NOTIFYICONDATAW del = CreateBaseData();
                    Shell_NotifyIconW(NIM_DELETE, ref del);
                }
            }
            catch { }
            _added = false;
            if (_currentHIcon != IntPtr.Zero) { DestroyIcon(_currentHIcon); _currentHIcon = IntPtr.Zero; }
            if (_retiringHIcon != IntPtr.Zero) { DestroyIcon(_retiringHIcon); _retiringHIcon = IntPtr.Zero; }
            if (_sink != null) { try { _sink.DestroyHandle(); } catch { } }
        }
    }
}
