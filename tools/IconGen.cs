using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace HwChargeTools
{
    /// <summary>
    /// Generates src\app.ico — a multi-size (16..64px) version of the green "70"
    /// badge that the tray icon renders at runtime. Called from build.ps1.
    /// </summary>
    internal static class IconGen
    {
        private static readonly int[] Sizes = { 16, 24, 32, 48, 64 };

        private static int Main(string[] args)
        {
            if (args.Length < 1)
            {
                Console.Error.WriteLine("usage: IconGen.exe <output.ico>");
                return 2;
            }

            try
            {
                byte[] ico = BuildIco();
                File.WriteAllBytes(args[0], ico);
                Console.WriteLine("wrote {0} ({1} bytes, {2} sizes)", args[0], ico.Length, Sizes.Length);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("icon generation failed: " + ex.Message);
                return 1;
            }
        }

        private static byte[] BuildIco()
        {
            byte[][] frames = new byte[Sizes.Length][];
            for (int i = 0; i < Sizes.Length; i++)
            {
                using (Bitmap bmp = RenderBadge(Sizes[i]))
                {
                    frames[i] = PngBytes(bmp);
                }
            }

            int dirEntries = Sizes.Length;
            int offset = 6 + dirEntries * 16;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                // ICONDIR
                w.Write((short)0);                 // reserved
                w.Write((short)1);                 // type: icon
                w.Write((short)dirEntries);        // count

                // ICONDIRENTRY[]
                for (int i = 0; i < dirEntries; i++)
                {
                    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                    w.Write((byte)0);              // palette
                    w.Write((byte)0);              // reserved
                    w.Write((short)1);             // color planes
                    w.Write((short)32);            // bits per pixel
                    w.Write(frames[i].Length);     // byte size
                    w.Write(offset);               // data offset
                    offset += frames[i].Length;
                }

                for (int i = 0; i < dirEntries; i++)
                {
                    w.Write(frames[i]);
                }

                w.Flush();
                return ms.ToArray();
            }
        }

        private static byte[] PngBytes(Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static Bitmap RenderBadge(int size)
        {
            // Same visual as TrayIconRenderer.CreateBadgeIcon for upper=70 (green).
            Color bgColor = Color.FromArgb(22, 163, 74);
            string label = "70";

            Bitmap src = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(src))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);

                int radius = Math.Max(3, size / 5);
                using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, size - 1, size - 1), radius))
                using (SolidBrush fill = new SolidBrush(bgColor))
                {
                    g.FillPath(fill, path);
                }

                float fontSize = size * 0.42f;
                using (Font font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                using (SolidBrush textBrush = new SolidBrush(Color.White))
                using (StringFormat fmt = new StringFormat())
                {
                    fmt.Alignment = StringAlignment.Center;
                    fmt.LineAlignment = StringAlignment.Center;
                    fmt.FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                    g.DrawString(label, font, textBrush, new RectangleF(0, 0, size, size), fmt);
                }
            }

            // 32bpp ARGB copy so PNG encoding preserves the alpha channel.
            Bitmap rgba = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(rgba))
            {
                g.DrawImageUnscaled(src, 0, 0);
            }
            src.Dispose();
            return rgba;
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int diameter = radius * 2;
            GraphicsPath path = new GraphicsPath();
            Rectangle arc = new Rectangle(bounds.Location, new Size(diameter, diameter));

            path.AddArc(arc, 180, 90);
            arc.X = bounds.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = bounds.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = bounds.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
