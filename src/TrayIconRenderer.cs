using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HwCharge
{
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
        public static Icon CreateCpuBadgeIcon(int cpuPercent, bool hasError, bool keepAwake, PerfTier perfTier = PerfTier.BalancedOffice)
        {
            int targetPx = GetTaskbarIconSize();
            // 始终用高分辨率（至少 32px）绘制，由系统平滑缩放至实际托盘尺寸，保证弧线与数字锐利
            int renderPx = Math.Max(32, targetPx * 2);
            if (renderPx > 64) renderPx = 64;
            bool darkTaskbar = SettingsStore.IsTaskbarDark();
            using (Bitmap bmp = RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, renderPx, perfTier))
            {
                IntPtr hIcon = bmp.GetHicon();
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
        }

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size, PerfTier perfTier = PerfTier.BalancedOffice)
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
                Color ringColor;
                if (hasError)
                {
                    ringColor = Color.FromArgb(235, 78, 78);
                }
                else if (pct >= 88)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(239, 68, 91) : Color.FromArgb(220, 38, 38);
                }
                else if (pct >= 70)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(238, 162, 42) : Color.FromArgb(217, 119, 6);
                }
                else if (perfTier == PerfTier.QuietMeeting)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(46, 206, 176) : Color.FromArgb(13, 148, 136);
                }
                else if (perfTier == PerfTier.FullBoost)
                {
                    ringColor = darkTaskbar ? Color.FromArgb(235, 68, 96) : Color.FromArgb(220, 38, 38);
                }
                else
                {
                    ringColor = Color.FromArgb(ar, ag, ab);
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

                // 中央粗体数字（放大至与系统托盘字形高度接近，清晰易读）
                string txt = pct.ToString();
                float fontRatio = (txt.Length == 1) ? 0.57f : ((txt.Length == 2) ? 0.48f : 0.36f);
                float fontPx = Math.Max(8.5f, size * fontRatio);

                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(textColor))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float optOffsetY = -size * 0.01f;
                    RectangleF textRect = new RectangleF(0f, optOffsetY, size, size);
                    g.DrawString(txt, font, sb, textRect, sf);
                }
            }
            return bmp;
        }
    }
}
