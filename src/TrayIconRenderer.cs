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

        /// <summary>
        /// Win11 原生风格托盘圆环仪表图标：
        /// - 270° 开口圆环（视觉分量与旁边的输入法、Wi-Fi、电池图标协调）
        /// - 圆环颜色随当前性能档位（省电青绿 / 平衡强调蓝 / 高能猩红），高负载或异常自动警示
        /// - 中央居中粗体 CPU 占用数字（高 DPI 超采样抗锯齿，杜绝低分辨率模糊与孤立细线）
        /// - 保持亮屏开启时在底部开口处亮起一颗微型圆点
        /// </summary>
        /// <summary>
        /// 直接生成 Win32 HICON（调用方负责最终 DestroyIcon），避免 Icon.Clone() 重复分配。
        /// </summary>
        public static IntPtr CreateCpuBadgeHIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            return CreateTrayHIcon(TrayIconStyle.Ring, null, cpuPercent, hasError, keepAwake, perfTier, TrayPulseKind.None, 0);
        }

        public static IntPtr CreateTrayHIcon(TrayIconStyle style, double[] recentCpu, int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase)
        {
            // 按任务栏真实物理像素 1:1 直出（16/20/24/28/32px），杜绝 2x 超采被 Explorer 二次压糊
            int renderPx = GetTaskbarIconSize();
            bool darkTaskbar = SettingsStore.IsTaskbarDark();
            using (Bitmap bmp = (style == TrayIconStyle.Sparkline)
                ? RenderCpuSparklineBitmap(recentCpu, cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier, pulseKind, animPhase)
                : RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier, pulseKind, animPhase))
            {
                return bmp.GetHicon();
            }
        }

        private struct TrayBarLayout
        {
            public int Bars;
            public int BarW;
            public int GapX;
            public int StartX;
            public int BarMaxH;
            public int BotY;
            public int DigitZoneH;
        }

        /// <summary>
        /// 基于真实物理画布尺寸（16/20/24/28/32px 等）统一推导所有几何参数：
        /// - 底部按画布 30% 分配整数像素微柱区，自动计算柱数与柱宽并居中对齐像素网格；
        /// - 顶部剩余可用高度减去安全间距全部让给数字，由字体实际 cap-height 与 MeasureString 自适应字号与水平紧凑度。
        /// </summary>
        private static TrayBarLayout ComputeTrayBarLayout(int size)
        {
            int s = Math.Max(16, size);
            int botMargin = (s <= 18) ? 0 : Math.Max(1, (int)Math.Round(s * 0.04));
            int barMaxH = Math.Max(5, (int)Math.Round(s * 0.30));
            int botY = s - botMargin;
            int barTopY = botY - barMaxH;
            int gapY = Math.Max(1, (int)Math.Round(s * 0.04));
            int digitZoneH = Math.Max(8, barTopY - gapY);

            int marginX = Math.Max(1, (int)Math.Round(s * 0.05));
            int usableW = Math.Max(10, s - marginX * 2);
            int gapX = (s >= 28) ? 2 : 1;
            int targetBarW = Math.Max(2, (int)Math.Round(s * 0.11));
            int bars = (usableW + gapX) / (targetBarW + gapX);
            if (bars < 5) bars = 5;
            if (bars > 8) bars = 8;
            int barW = Math.Max(2, (usableW - gapX * (bars - 1)) / bars);
            while (bars > 5 && (bars * barW + (bars - 1) * gapX) > usableW)
            {
                bars--;
                barW = Math.Max(2, (usableW - gapX * (bars - 1)) / bars);
            }
            int totalW = bars * barW + (bars - 1) * gapX;
            int startX = (s - totalW) / 2;

            TrayBarLayout layout;
            layout.Bars = bars;
            layout.BarW = barW;
            layout.GapX = gapX;
            layout.StartX = startX;
            layout.BarMaxH = barMaxH;
            layout.BotY = botY;
            layout.DigitZoneH = digitZoneH;
            return layout;
        }

        private static int ComputeBarHeight(double pct, int maxH)
        {
            double clamped = Math.Max(0.0, Math.Min(100.0, pct));
            double scaled = Math.Pow(clamped / 100.0, 0.72);
            return Math.Max(1, Math.Min(maxH, (int)Math.Ceiling(scaled * maxH)));
        }

        public static string BuildSparklineCacheKey(double[] recentCpu, int currentCpu, bool hasError, bool keepAwake, bool darkTb, int iconPx, PerfTier tier, TrayPulseKind pulseKind, int animPhase)
        {
            TrayBarLayout lo = ComputeTrayBarLayout(iconPx);
            char[] q = new char[lo.Bars];
            int count = (recentCpu != null) ? recentCpu.Length : 0;
            int fallback = Math.Max(0, Math.Min(100, currentCpu));
            int startIdx = count - lo.Bars;
            for (int i = 0; i < lo.Bars; i++)
            {
                int srcIdx = startIdx + i;
                double v = (srcIdx >= 0 && srcIdx < count && !double.IsNaN(recentCpu[srcIdx])) ? recentCpu[srcIdx] : fallback;
                int bh = ComputeBarHeight(v, lo.BarMaxH);
                q[i] = (char)('0' + Math.Min(9, bh));
            }
            int phaseKey = (pulseKind != TrayPulseKind.None) ? (animPhase % 6) : 0;
            // 仅按当前实际可见的 bars 柱高 + 数字生成 key，杜绝不可见历史槽变化触发无意义重绘
            return string.Format("X|{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}",
                new string(q), fallback, hasError ? 1 : 0, keepAwake ? 1 : 0, darkTb ? 1 : 0, iconPx, (int)tier, (int)pulseKind, phaseKey);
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

        private static Color ResolveTrayAccentColor(int pct, bool darkTaskbar, bool hasError, PerfTier perfTier, TrayPulseKind pulseKind)
        {
            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
            if (hasError)
                return Color.FromArgb(255, 92, 92);
            if (pulseKind == TrayPulseKind.HighLoad || pct >= 88)
                return darkTaskbar ? Color.FromArgb(255, 96, 114) : Color.FromArgb(220, 38, 38);
            if (pct >= 70)
                return darkTaskbar ? Color.FromArgb(248, 178, 56) : Color.FromArgb(217, 119, 6);
            if (perfTier == PerfTier.QuietMeeting)
                return darkTaskbar ? Color.FromArgb(52, 214, 182) : Color.FromArgb(13, 148, 136);
            if (perfTier == PerfTier.FullBoost)
                return darkTaskbar ? Color.FromArgb(255, 92, 112) : Color.FromArgb(220, 38, 38);
            return Color.FromArgb(ar, ag, ab);
        }

        /// <summary>
        /// 托盘 14 点实时趋势折线图标（28 秒走势 + 余弦呼吸动画 + 右上角重点关注呼吸微标）：
        /// - 常态：干净折线 + 柔和竖向渐变 + 末端高亮实时点；
        /// - 持续高负载：折线转琥珀/红，曲线下方渐变按 2.4 秒余弦呼吸，末端向外扩散脉冲光环；
        /// - 重点关注（内存/磁盘/SSD/大流量）：右上角柔和呼吸琥珀微标，绝不死亮。
        /// </summary>
        public static Bitmap RenderCpuSparklineBitmap(double[] recentCpu, int currentCpu, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase)
        {
            TrayBarLayout lo = ComputeTrayBarLayout(size);
            // 严格取最近 lo.Bars 个连续采样点：每次刷新整体稳定左移 1 格，绝不跳采
            double[] vals = new double[lo.Bars];
            int count = (recentCpu != null) ? recentCpu.Length : 0;
            int fallback = Math.Max(0, Math.Min(100, currentCpu));
            int startIdx = count - lo.Bars;
            for (int i = 0; i < lo.Bars; i++)
            {
                int srcIdx = startIdx + i;
                double v = (srcIdx >= 0 && srcIdx < count && !double.IsNaN(recentCpu[srcIdx])) ? recentCpu[srcIdx] : fallback;
                vals[i] = Math.Max(0.0, Math.Min(100.0, v));
            }

            // 6 相位平滑余弦呼吸系数（0.0 -> 1.0 -> 0.0）
            double breath = (pulseKind != TrayPulseKind.None)
                ? (0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (animPhase % 6) / 6.0))
                : 0.0;

            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                Color lineColor = ResolveTrayAccentColor(fallback, darkTaskbar, hasError, perfTier, pulseKind);

                // 底部整数像素对齐微柱：由 ComputeTrayBarLayout 随画布尺寸自适应推导
                g.SmoothingMode = SmoothingMode.None;
                for (int i = 0; i < lo.Bars; i++)
                {
                    int bh = ComputeBarHeight(vals[i], lo.BarMaxH);
                    int bx = lo.StartX + i * (lo.BarW + lo.GapX);
                    int by = lo.BotY - bh;

                    // 常态由旧到新稳定渐亮；持续高负载时整排微柱同相位柔和呼吸
                    int baseAlpha = (i == lo.Bars - 1) ? 255 : (130 + (int)Math.Round(i * (105.0 / Math.Max(1, lo.Bars - 1))));
                    if (pulseKind == TrayPulseKind.HighLoad)
                    {
                        double dim = 0.58 + 0.42 * breath;
                        baseAlpha = (int)Math.Round(baseAlpha * dim);
                    }
                    using (SolidBrush bb = new SolidBrush(Color.FromArgb(Math.Max(75, Math.Min(255, baseAlpha)), lineColor)))
                    {
                        g.FillRectangle(bb, bx, by, lo.BarW, bh);
                    }
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;

                // 顶部数字区：按可用高度 lo.DigitZoneH 与实际实测字宽 MeasureString 自适应字号和水平压缩，零裁切零重叠
                string txt = fallback.ToString();
                float fontPx = Math.Max(9.5f, lo.DigitZoneH * 1.12f);
                Color textColor = darkTaskbar ? Color.FromArgb(250, 251, 253) : Color.FromArgb(14, 17, 23);

                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(textColor))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;

                    SizeF measured = g.MeasureString(txt, font, PointF.Empty, sf);
                    float maxTextW = size * 0.96f;
                    float scaleX = (measured.Width > maxTextW && measured.Width > 0.1f)
                        ? Math.Max(0.68f, maxTextW / measured.Width)
                        : 1.0f;

                    float ty = -Math.Max(0.5f, lo.DigitZoneH * 0.08f);
                    float boxH = lo.DigitZoneH + Math.Max(1.0f, size * 0.08f);
                    RectangleF rect = new RectangleF(-size * 0.25f, ty, size * 1.50f, boxH);

                    GraphicsState gs = g.Save();
                    if (scaleX < 0.99f)
                    {
                        g.TranslateTransform(size * 0.5f, 0f);
                        g.ScaleTransform(scaleX, 1.0f);
                        g.TranslateTransform(-size * 0.5f, 0f);
                    }
                    g.DrawString(txt, font, sb, rect, sf);
                    g.Restore(gs);
                }

                // 重点关注呼吸微标（右上角，柔和明暗呼吸不死亮，按画布像素自适应）
                if (pulseKind == TrayPulseKind.FocusAlert)
                {
                    Color warnC = darkTaskbar ? Color.FromArgb(245, 174, 48) : Color.FromArgb(217, 119, 6);
                    float bx = size - Math.Max(2.2f, size * 0.14f);
                    float by = Math.Max(2.2f, size * 0.14f);
                    float haloR = Math.Max(1.8f, size * (0.09f + (float)(breath * 0.06f)));
                    int hAlpha = (int)Math.Round(50 + breath * 110);
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(hAlpha, warnC)))
                    {
                        g.FillEllipse(hb, bx - haloR, by - haloR, haloR * 2f, haloR * 2f);
                    }
                    float coreR = Math.Max(1.3f, size * 0.07f);
                    int cAlpha = (int)Math.Round(140 + breath * 115);
                    using (SolidBrush cb = new SolidBrush(Color.FromArgb(Math.Min(255, cAlpha), warnC)))
                    {
                        g.FillEllipse(cb, bx - coreR, by - coreR, coreR * 2f, coreR * 2f);
                    }
                }

                // 保持亮屏微型锚点（左上角，按画布像素自适应）
                if (keepAwake)
                {
                    byte ar, ag, ab;
                    SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
                    float dr = Math.Max(1.2f, size * 0.06f);
                    float dx = Math.Max(2.0f, size * 0.12f);
                    float dy = Math.Max(2.0f, size * 0.12f);
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(ar, ag, ab)))
                    {
                        g.FillEllipse(db, dx - dr, dy - dr, dr * 2f, dr * 2f);
                    }
                }
            }
            return bmp;
        }

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            return RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, size, perfTier, TrayPulseKind.None, 0);
        }

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier, TrayPulseKind pulseKind, int animPhase)
        {
            int pct = Math.Max(0, Math.Min(100, cpuPercent));
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // 基础色与 Win11 系统图标统一（提高底环对比度，低负载时仍保持完整圆环轮廓与视觉分量）
                Color textColor  = darkTaskbar ? Color.FromArgb(250, 251, 253) : Color.FromArgb(20, 23, 30);
                Color trackColor = darkTaskbar ? Color.FromArgb(128, 255, 255, 255) : Color.FromArgb(108, 24, 27, 34);

                byte ar, ag, ab;
                SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
                Color ringColor = ResolveTrayAccentColor(pct, darkTaskbar, hasError, perfTier, pulseKind);
                if (pulseKind == TrayPulseKind.HighLoad)
                {
                    double breath = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (animPhase % 6) / 6.0);
                    int alpha = (int)Math.Round(135 + breath * 120);
                    ringColor = Color.FromArgb(Math.Min(255, alpha), ringColor);
                }

                // 270° 开口圆环几何：贴边撑满图标画布，大小与系统托盘图标（中 / Wi-Fi / 音量）视觉对齐
                float stroke = Math.Max(2.0f, size * 0.125f);
                float pad = stroke * 0.52f + size * 0.005f;
                float diam = size - pad * 2f;
                RectangleF arcRect = new RectangleF(pad, pad, diam, diam);
                const float startAngle = 135f;
                const float maxSweep = 270f;

                using (Pen trackPen = new Pen(trackColor, stroke))
                {
                    trackPen.StartCap = LineCap.Round;
                    trackPen.EndCap = LineCap.Round;
                    g.DrawArc(trackPen, arcRect, startAngle, maxSweep);
                }

                if (pct > 0)
                {
                    float sweep = Math.Max(10f, maxSweep * (pct / 100f));
                    using (Pen activePen = new Pen(ringColor, stroke))
                    {
                        activePen.StartCap = LineCap.Round;
                        activePen.EndCap = LineCap.Round;
                        g.DrawArc(activePen, arcRect, startAngle, sweep);
                    }
                }

                // 保持亮屏指示点：落在底部圆环开口正中，不破坏外轮廓
                if (keepAwake)
                {
                    float dotSz = Math.Max(2.4f, stroke * 1.12f);
                    float dotX = (size - dotSz) / 2f;
                    float dotY = size - pad - dotSz * 0.62f;
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(ar, ag, ab)))
                    {
                        g.FillEllipse(db, dotX, dotY, dotSz, dotSz);
                    }
                }

                // 中央粗体数字（3 位数 100 保持高字形并横向紧凑缩放，杜绝缩小发糊）
                string txt = pct.ToString();
                bool threeDigits = (txt.Length >= 3);
                float fontRatio = (txt.Length == 1) ? 0.57f : (threeDigits ? 0.44f : 0.48f);
                float fontPx = Math.Max(9.0f, size * fontRatio);

                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(textColor))
                using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
                {
                    sf.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.NoWrap;
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float optOffsetY = -size * 0.01f;
                    RectangleF textRect = new RectangleF(-size * 0.25f, optOffsetY, size * 1.50f, size);
                    GraphicsState gs = g.Save();
                    if (threeDigits)
                    {
                        g.TranslateTransform(size * 0.5f, 0f);
                        g.ScaleTransform(0.76f, 1.0f);
                        g.TranslateTransform(-size * 0.5f, 0f);
                    }
                    g.DrawString(txt, font, sb, textRect, sf);
                    g.Restore(gs);
                }

                // 数字圆环模式下的重点关注呼吸微标（右上角）
                if (pulseKind == TrayPulseKind.FocusAlert)
                {
                    double breath = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * (animPhase % 6) / 6.0);
                    Color warnC = darkTaskbar ? Color.FromArgb(245, 174, 48) : Color.FromArgb(217, 119, 6);
                    float bx = size - Math.Max(4.2f, size * 0.15f);
                    float by = Math.Max(4.2f, size * 0.15f);
                    float coreR = Math.Max(2.0f, size * 0.072f);
                    int cAlpha = (int)Math.Round(120 + breath * 135);
                    using (SolidBrush cb = new SolidBrush(Color.FromArgb(Math.Min(255, cAlpha), warnC)))
                    {
                        g.FillEllipse(cb, bx - coreR, by - coreR, coreR * 2f, coreR * 2f);
                    }
                }
            }
            return bmp;
        }
    }

    /// <summary>
    /// 零闪烁 Win32 原生托盘图标宿主（直调 Shell_NotifyIconW）：
    /// 1. 仅提示文案变化时只发 NIF_TIP（绝不附带 NIF_ICON，根治 Win11 任务栏图标每 2 秒重绘闪烁）；
    /// 2. 图标与文案同时变化时合并为单次原子 NIM_MODIFY（杜绝 WinForms NotifyIcon 连续两次 NIM_MODIFY）；
    /// 3. 延迟一拍 DestroyIcon（保留上一帧 HICON 至下一次图标替换），避免 Win11 XAML 任务栏异步取图竞态；
    /// 4. 监听 WM_TASKBARCREATED，Explorer 重启后自动恢复托盘图标；支持 127 字符提示文案。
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
                // 任务栏刷新、RDP 重连或 Explorer 短暂异常后 NIM_MODIFY 可能失败；无论图标还是文案更新都立刻尝试重注册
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
