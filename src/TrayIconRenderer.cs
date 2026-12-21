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

        /// <summary>
        /// 数字 + 图形化融合的 Win11 任务栏实时 CPU 负载图标：
        /// - 上半区：锐利像素适配的实时两位 CPU 百分比数字（0~99，一眼读准）
        /// - 下半区：连续比例水平进度条（绝不粗分档导致等高），融入 Win11 单色体系 + 强调色/热负载语义色
        /// </summary>
        public static Icon CreateCpuBadgeIcon(int cpuPercent, bool hasError, bool keepAwake)
        {
            int size = Math.Max(16, Math.Min(64, SystemInformation.SmallIconSize.Width));
            bool darkTaskbar = SettingsStore.IsTaskbarDark();
            using (Bitmap bmp = RenderCpuBadgeBitmap(cpuPercent, darkTaskbar, hasError, keepAwake, size))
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

        public static Bitmap RenderCpuBadgeBitmap(int cpuPercent, bool darkTaskbar, bool hasError, bool keepAwake, int size)
        {
            int pct = Math.Max(0, Math.Min(100, cpuPercent));
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                Color textColor = darkTaskbar ? Color.FromArgb(246, 248, 252) : Color.FromArgb(24, 26, 32);
                Color trackColor = darkTaskbar ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(62, 24, 26, 32);

                byte ar, ag, ab;
                SettingsStore.GetFluentAccentRgb(darkTaskbar, out ar, out ag, out ab);
                Color barColor;
                if (hasError)
                    barColor = Color.FromArgb(232, 72, 72);
                else if (pct >= 85)
                    barColor = Color.FromArgb(239, 68, 68);
                else if (pct >= 65)
                    barColor = darkTaskbar ? Color.FromArgb(255, 185, 0) : Color.FromArgb(217, 119, 6);
                else
                    barColor = Color.FromArgb(ar, ag, ab);

                // 1. 下半区：连续比例水平负载条（整数像素定位，绝不模糊）
                int barH = (size >= 24) ? 3 : 2;
                int padX = (size >= 24) ? 2 : 1;
                int barW = size - padX * 2;
                int barY = size - barH - ((size >= 24) ? 2 : 1);

                g.SmoothingMode = SmoothingMode.None;
                using (SolidBrush tb = new SolidBrush(trackColor))
                {
                    g.FillRectangle(tb, padX, barY, barW, barH);
                }
                int fillW = (pct <= 0) ? 0 : Math.Max(1, (int)Math.Round(barW * (pct / 100.0)));
                if (fillW > 0)
                {
                    using (SolidBrush fb = new SolidBrush(barColor))
                    {
                        g.FillRectangle(fb, padX, barY, Math.Min(barW, fillW), barH);
                    }
                }

                // 防休眠角标（开启时右上角 2px 强调色微点）
                if (keepAwake)
                {
                    int dot = (size >= 24) ? 3 : 2;
                    using (SolidBrush db = new SolidBrush(Color.FromArgb(ar, ag, ab)))
                    {
                        g.FillRectangle(db, size - dot - 1, 1, dot, dot);
                    }
                }

                // 2. 上半区：清晰等宽风格实时 CPU 数字
                g.SmoothingMode = SmoothingMode.AntiAlias;
                string txt = pct.ToString();
                float fontPx;
                if (size <= 16)      fontPx = (txt.Length == 1) ? 11.5f : ((txt.Length == 2) ? 10.5f : 8.5f);
                else if (size <= 20) fontPx = (txt.Length == 1) ? 13.5f : ((txt.Length == 2) ? 12.2f : 9.8f);
                else                 fontPx = (txt.Length == 1) ? 15.5f : ((txt.Length == 2) ? 14.0f : 11.2f);

                using (Font font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush sb = new SolidBrush(textColor))
                using (StringFormat sf = new StringFormat(StringFormatFlags.NoClip | StringFormatFlags.NoWrap))
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    float textAreaH = barY - 1f;
                    RectangleF rect = new RectangleF(-1f, 0f, size + 2f, textAreaH);
                    g.DrawString(txt, font, sb, rect, sf);
                }
            }
            return bmp;
        }
    }
}
