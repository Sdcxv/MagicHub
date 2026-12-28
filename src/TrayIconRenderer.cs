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

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        private const int SM_CXSMICON = 49;

        public static int GetTaskbarIconSize()
        {
            try
            {
                uint dpi = GetDpiForSystem();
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
            int targetPx = GetTaskbarIconSize();
            int renderPx = Math.Max(32, targetPx * 2);
            if (renderPx > 64) renderPx = 64;
            bool darkTaskbar = SettingsStore.IsTaskbarDark();
            using (Bitmap bmp = (style == TrayIconStyle.Sparkline)
                ? RenderCpuSparklineBitmap(recentCpu, cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier, pulseKind, animPhase)
                : RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier, pulseKind, animPhase))
            {
                return bmp.GetHicon();
            }
        }

        public static string BuildSparklineCacheKey(double[] recentCpu, int currentCpu, bool hasError, bool keepAwake, bool darkTb, int iconPx, PerfTier tier, TrayPulseKind pulseKind, int animPhase)
        {
            const int slots = 14;
            char[] q = new char[slots];
            int count = (recentCpu != null) ? recentCpu.Length : 0;
            int fallback = Math.Max(0, Math.Min(100, currentCpu));
            int startIdx = count - slots;
            for (int i = 0; i < slots; i++)
            {
                int srcIdx = startIdx + i;
                double v = (srcIdx >= 0 && srcIdx < count && !double.IsNaN(recentCpu[srcIdx])) ? recentCpu[srcIdx] : fallback;
                int bucket = Math.Max(0, Math.Min(11, (int)Math.Round(v * 11.0 / 100.0)));
                q[i] = (char)('a' + bucket);
            }
            int phaseKey = (pulseKind != TrayPulseKind.None) ? (animPhase % 6) : 0;
            // 把当前瞬时数字纳入 key，保证趋势图上叠加的数字实时准确
            return string.Format("S|{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}",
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
                return Color.FromArgb(235, 78, 78);
            if (pulseKind == TrayPulseKind.HighLoad || pct >= 88)
                return darkTaskbar ? Color.FromArgb(245, 78, 96) : Color.FromArgb(220, 38, 38);
            if (pct >= 70)
                return darkTaskbar ? Color.FromArgb(242, 168, 46) : Color.FromArgb(217, 119, 6);
            if (perfTier == PerfTier.QuietMeeting)
                return darkTaskbar ? Color.FromArgb(46, 206, 176) : Color.FromArgb(13, 148, 136);
            if (perfTier == PerfTier.FullBoost)
                return darkTaskbar ? Color.FromArgb(235, 68, 96) : Color.FromArgb(220, 38, 38);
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
            const int slots = 14;
            double[] vals = new double[slots];
            int count = (recentCpu != null) ? recentCpu.Length : 0;
            int fallback = Math.Max(0, Math.Min(100, currentCpu));
            int startIdx = count - slots;
            for (int i = 0; i < slots; i++)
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
                Color baseLineColor = darkTaskbar ? Color.FromArgb(92, 255, 255, 255) : Color.FromArgb(80, 24, 27, 34);

                // 全画幅折线区域（16%..94%）：给趋势起伏留足两倍垂直空间，前景数字用渐变暗底 + 外描边保证可读性
                float padL = Math.Max(1.0f, size * 0.03f);
                float padR = Math.Max(2.2f, size * 0.08f);
                float padT = size * 0.16f;
                float padB = Math.Max(1.5f, size * 0.06f);
                float plotW = size - padL - padR;
                float plotH = size - padT - padB;
                float baseY = size - padB;

                // 轻基线
                using (Pen bp = new Pen(baseLineColor, Math.Max(1.0f, size * 0.03f)))
                {
                    bp.StartCap = LineCap.Round;
                    bp.EndCap = LineCap.Round;
                    g.DrawLine(bp, padL, baseY, size - padL, baseY);
                }

                // 构造折线与面积多边形点集
                PointF[] linePts = new PointF[slots];
                PointF[] areaPts = new PointF[slots + 2];
                for (int i = 0; i < slots; i++)
                {
                    float x = padL + (plotW * i) / (slots - 1);
                    float norm = (float)Math.Max(0.08, Math.Min(1.0, vals[i] / 100.0));
                    float y = baseY - norm * plotH;
                    linePts[i] = new PointF(x, y);
                    areaPts[i + 1] = linePts[i];
                }
                areaPts[0] = new PointF(linePts[0].X, baseY);
                areaPts[slots + 1] = new PointF(linePts[slots - 1].X, baseY);

                // 曲线下方竖向渐变填充（持续高负载时按余弦呼吸）
                int topAlpha = (pulseKind == TrayPulseKind.HighLoad)
                    ? (int)Math.Round(56 + breath * 95)
                    : 95;
                int botAlpha = (pulseKind == TrayPulseKind.HighLoad)
                    ? (int)Math.Round(16 + breath * 28)
                    : 18;
                using (LinearGradientBrush areaBrush = new LinearGradientBrush(
                    new RectangleF(0, padT, size, plotH + 1f),
                    Color.FromArgb(Math.Min(185, topAlpha), lineColor),
                    Color.FromArgb(Math.Min(110, botAlpha), lineColor),
                    LinearGradientMode.Vertical))
                {
                    g.FillPolygon(areaBrush, areaPts);
                }

                // 主折线
                float stroke = Math.Max(1.5f, size * 0.055f);
                using (Pen lp = new Pen(Color.FromArgb(pulseKind == TrayPulseKind.HighLoad ? 215 : 225, lineColor), stroke))
                {
                    lp.LineJoin = LineJoin.Round;
                    lp.StartCap = LineCap.Round;
                    lp.EndCap = LineCap.Round;
                    g.DrawLines(lp, linePts);
                }

                // 末端实时点（持续高负载时发射柔和扩散脉冲光环）
                PointF tip = linePts[slots - 1];
                if (pulseKind == TrayPulseKind.HighLoad)
                {
                    float haloR = (size * 0.065f) + (float)(breath * size * 0.075f);
                    int haloAlpha = (int)Math.Round(165 * (1.0 - breath * 0.65));
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(Math.Max(20, haloAlpha), lineColor)))
                    {
                        g.FillEllipse(hb, tip.X - haloR, tip.Y - haloR, haloR * 2f, haloR * 2f);
                    }
                }
                float tipR = Math.Max(1.3f, size * 0.045f);
                using (SolidBrush tb = new SolidBrush(lineColor))
                {
                    g.FillEllipse(tb, tip.X - tipR, tip.Y - tipR, tipR * 2f, tipR * 2f);
                }

                // 局部径向渐变阴影衬底（Scrim）：柔和压暗数字背后的高亮折线，不出硬边黑框
                using (GraphicsPath gpScrim = new GraphicsPath())
                {
                    gpScrim.AddEllipse(size * 0.04f, size * 0.14f, size * 0.92f, size * 0.68f);
                    using (PathGradientBrush pgb = new PathGradientBrush(gpScrim))
                    {
                        Color scrimCenter = darkTaskbar ? Color.FromArgb(145, 10, 12, 16) : Color.FromArgb(145, 245, 247, 250);
                        Color scrimEdge = darkTaskbar ? Color.FromArgb(0, 10, 12, 16) : Color.FromArgb(0, 245, 247, 250);
                        pgb.CenterColor = scrimCenter;
                        pgb.SurroundColors = new Color[] { scrimEdge };
                        g.FillPath(pgb, gpScrim);
                    }
                }

                // 居中大号粗体瞬时 CPU 数字：先圆角外描边再纯色填充，内孔不被描边吃糊；3 位数横向紧凑缩放
                string txt = fallback.ToString();
                bool threeDigits = (txt.Length >= 3);
                float fontRatio = (txt.Length == 1) ? 0.66f : (threeDigits ? 0.56f : 0.62f);
                float fontPx = Math.Max(10.5f, size * fontRatio);
                Color textColor = darkTaskbar ? Color.FromArgb(255, 255, 255) : Color.FromArgb(14, 17, 23);
                Color outlineColor = darkTaskbar ? Color.FromArgb(215, 12, 14, 18) : Color.FromArgb(215, 248, 250, 252);

                using (FontFamily ff = new FontFamily("Segoe UI"))
                using (GraphicsPath textPath = new GraphicsPath())
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    RectangleF rect = threeDigits
                        ? new RectangleF(-size * 0.16f, size * 0.02f, size * 1.32f, size * 0.92f)
                        : new RectangleF(0f, size * 0.02f, size, size * 0.92f);

                    GraphicsState gs = g.Save();
                    if (threeDigits)
                    {
                        g.TranslateTransform(size * 0.5f, 0f);
                        g.ScaleTransform(0.76f, 1.0f);
                        g.TranslateTransform(-size * 0.5f, 0f);
                    }

                    textPath.AddString(txt, ff, (int)FontStyle.Bold, fontPx, rect, sf);

                    float outlineW = Math.Max(2.0f, size * 0.11f);
                    using (Pen op = new Pen(outlineColor, outlineW))
                    {
                        op.LineJoin = LineJoin.Round;
                        g.DrawPath(op, textPath);
                    }
                    using (SolidBrush sb = new SolidBrush(textColor))
                    {
                        g.FillPath(sb, textPath);
                    }
                    g.Restore(gs);
                }

                // 重点关注呼吸微标（右上角，柔和明暗呼吸不死亮）
                if (pulseKind == TrayPulseKind.FocusAlert)
                {
                    Color warnC = darkTaskbar ? Color.FromArgb(245, 174, 48) : Color.FromArgb(217, 119, 6);
                    float bx = size - Math.Max(4.5f, size * 0.16f);
                    float by = Math.Max(4.5f, size * 0.16f);
                    float haloR = size * (0.09f + (float)(breath * 0.08f));
                    int hAlpha = (int)Math.Round(50 + breath * 110);
                    using (SolidBrush hb = new SolidBrush(Color.FromArgb(hAlpha, warnC)))
                    {
                        g.FillEllipse(hb, bx - haloR, by - haloR, haloR * 2f, haloR * 2f);
                    }
                    float coreR = Math.Max(2.0f, size * 0.072f);
                    int cAlpha = (int)Math.Round(140 + breath * 115);
                    using (SolidBrush cb = new SolidBrush(Color.FromArgb(Math.Min(255, cAlpha), warnC)))
                    {
                        g.FillEllipse(cb, bx - coreR, by - coreR, coreR * 2f, coreR * 2f);
                    }
                }

                // 保持亮屏微型锚点（左上角，不干扰折线走势）
                if (keepAwake)
                {
                    byte ar, ag, ab;
                    SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
                    float dr = Math.Max(1.6f, size * 0.055f);
                    float dx = Math.Max(3.5f, size * 0.13f);
                    float dy = Math.Max(3.5f, size * 0.13f);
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
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float optOffsetY = -size * 0.01f;
                    RectangleF textRect = new RectangleF(0f, optOffsetY, size, size);
                    if (threeDigits)
                    {
                        GraphicsState gs = g.Save();
                        g.TranslateTransform(size * 0.5f, 0f);
                        g.ScaleTransform(0.76f, 1.0f);
                        g.TranslateTransform(-size * 0.5f, 0f);
                        g.DrawString(txt, font, sb, new RectangleF(-size * 0.15f, optOffsetY, size * 1.3f, size), sf);
                        g.Restore(gs);
                    }
                    else
                    {
                        g.DrawString(txt, font, sb, textRect, sf);
                    }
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
