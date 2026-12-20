using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

namespace CpuCap.UI
{
    /// <summary>
    /// Draws the "chip with a colored core" icon. The core color shows the state:
    /// teal — fine, amber — CPU capped, violet — GPU capped, gray — paused.
    /// </summary>
    internal static class IconFactory
    {
        public static readonly Color Teal = Color.FromArgb(45, 212, 191);
        public static readonly Color Amber = Color.FromArgb(255, 159, 28);
        public static readonly Color Violet = Color.FromArgb(167, 139, 250);
        public static readonly Color Gray = Color.FromArgb(128, 136, 150);

        private static readonly Color Body = Color.FromArgb(40, 46, 58);
        private static readonly Color BodyEdge = Color.FromArgb(82, 92, 112);
        private static readonly Color Pin = Color.FromArgb(150, 162, 184);

        public static Bitmap Render(int size, Color core)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                int s = size;
                int inset = (int)Math.Round(s * 0.17);              // room for the pins
                int pinWidth = Math.Max(1, (int)Math.Round(s * 0.09));
                int pinStart = (int)Math.Round(s * 0.03);
                int pins = s < 24 ? 2 : 3;
                var body = new RectangleF(inset, inset, s - 2 * inset, s - 2 * inset);

                using (var pinBrush = new SolidBrush(Pin))
                {
                    for (int k = 1; k <= pins; k++)
                    {
                        float center = inset + body.Width * k / (pins + 1);
                        int p = (int)Math.Round(center - pinWidth / 2f);
                        int length = inset - pinStart + 1;
                        g.FillRectangle(pinBrush, p, pinStart, pinWidth, length);
                        g.FillRectangle(pinBrush, p, s - inset - 1, pinWidth, length);
                        g.FillRectangle(pinBrush, pinStart, p, length, pinWidth);
                        g.FillRectangle(pinBrush, s - inset - 1, p, length, pinWidth);
                    }
                }

                float radius = Math.Max(1.5f, s * 0.11f);
                Gfx.FillRoundRect(g, Body, body, radius);
                if (s >= 32)
                {
                    float edge = Math.Max(1f, s / 48f);
                    var edgeRect = body;
                    edgeRect.Inflate(-edge / 2, -edge / 2);
                    using (var path = Gfx.RoundRect(edgeRect, radius - edge / 2))
                    using (var pen = new Pen(BodyEdge, edge))
                        g.DrawPath(pen, path);
                }

                // At small sizes (the tray at 100–125%) the colored core is larger so the state stays visible.
                int ring = s < 24 ? 1 : Math.Max(2, (int)Math.Round(s * 0.1));
                int coreInset = inset + ring;
                var coreRect = new RectangleF(coreInset, coreInset, s - 2 * coreInset, s - 2 * coreInset);
                Gfx.FillRoundRect(g, core, coreRect, Math.Max(1f, s * 0.06f));
                if (s >= 32)
                    DrawMeter(g, coreRect);
            }
            return bmp;
        }

        /// <summary>Three bars, the tallest one hits the "ceiling" — the cap itself.</summary>
        private static void DrawMeter(Graphics g, RectangleF core)
        {
            float pad = core.Width * 0.2f;
            float left = core.Left + pad, right = core.Right - pad;
            float top = core.Top + pad, bottom = core.Bottom - pad;
            float capHeight = Math.Max(1f, core.Width * 0.09f);
            float gap = core.Width * 0.08f;
            float barWidth = (right - left - 2 * gap) / 3f;
            float full = bottom - (top + capHeight);
            float[] heights = { 0.42f, 0.7f, 1f };
            using (var brush = new SolidBrush(Color.FromArgb(245, 255, 255, 255)))
            {
                g.FillRectangle(brush, left, top, right - left, capHeight);
                for (int i = 0; i < 3; i++)
                {
                    float h = full * heights[i];
                    g.FillRectangle(brush, left + i * (barWidth + gap), bottom - h, barWidth, h);
                }
            }
        }

        public static Icon CreateIcon(int size, Color core)
        {
            using (var bmp = Render(size, core))
            {
                IntPtr handle = bmp.GetHicon();
                try
                {
                    using (var temp = Icon.FromHandle(handle))
                        return (Icon)temp.Clone();
                }
                finally
                {
                    Native.DestroyIcon(handle);
                }
            }
        }

        /// <summary>A multi-size .ico: BMP frames up to 128 px and a PNG for 256 px.</summary>
        public static void SaveIco(string path, Color core)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
            var images = new List<byte[]>();
            foreach (int size in sizes)
            {
                using (var bmp = Render(size, core))
                    images.Add(size >= 256 ? ToPng(bmp) : ToIconDib(bmp));
            }

            using (var stream = File.Create(path))
            using (var w = new BinaryWriter(stream))
            {
                w.Write((short)0);            // reserved
                w.Write((short)1);            // type: icon
                w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0);         // palette
                    w.Write((byte)0);         // reserved
                    w.Write((short)1);        // planes
                    w.Write((short)32);       // bpp
                    w.Write(images[i].Length);
                    w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var image in images)
                    w.Write(image);
            }
        }

        private static byte[] ToPng(Bitmap bmp)
        {
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        private static byte[] ToIconDib(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            int maskStride = ((w + 31) / 32) * 4;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                using (var ms = new MemoryStream())
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write(40);
                    bw.Write(w);
                    bw.Write(h * 2);          // color + mask
                    bw.Write((short)1);
                    bw.Write((short)32);
                    bw.Write(0);              // BI_RGB
                    bw.Write(w * h * 4 + maskStride * h);
                    bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);

                    var row = new byte[w * 4];
                    var mask = new byte[maskStride * h];
                    for (int y = h - 1; y >= 0; y--)  // bottom-up
                    {
                        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                        bw.Write(row);
                        int maskRow = (h - 1 - y) * maskStride;
                        for (int x = 0; x < w; x++)
                        {
                            if (row[x * 4 + 3] == 0)
                                mask[maskRow + x / 8] |= (byte)(0x80 >> (x % 8));
                        }
                    }
                    bw.Write(mask);
                    return ms.ToArray();
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        /// <summary>The small image in the setup wizard's header (transparent background).</summary>
        public static Bitmap RenderWizardSmall(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            using (var icon = Render((int)(size * 0.92), Teal))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int offset = (size - icon.Width) / 2;
                g.DrawImage(icon, offset, offset, icon.Width, icon.Height);
            }
            return bmp;
        }

        /// <summary>The large image on the left of the setup wizard's last page.</summary>
        public static Bitmap RenderWizardLarge(int width, int height)
        {
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                var rect = new Rectangle(0, 0, width, height);
                using (var bg = new LinearGradientBrush(rect, Color.FromArgb(20, 24, 33), Color.FromArgb(32, 38, 54), LinearGradientMode.Vertical))
                    g.FillRectangle(bg, rect);

                // a soft teal glow behind the icon
                using (var glowPath = new GraphicsPath())
                {
                    float glow = width * 0.9f;
                    glowPath.AddEllipse(width / 2f - glow / 2, height * 0.36f - glow / 2, glow, glow);
                    using (var glowBrush = new PathGradientBrush(glowPath))
                    {
                        glowBrush.CenterColor = Color.FromArgb(70, Teal);
                        glowBrush.SurroundColors = new[] { Color.FromArgb(0, Teal) };
                        g.FillPath(glowBrush, glowPath);
                    }
                }

                int iconSize = (int)(width * 0.56);
                using (var icon = Render(iconSize, Teal))
                    g.DrawImage(icon, (width - iconSize) / 2, (int)(height * 0.36f - iconSize / 2f), iconSize, iconSize);

                using (var titleFont = new Font("Segoe UI Semibold", width * 0.125f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var subFont = new Font("Segoe UI", width * 0.068f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var center = new StringFormat { Alignment = StringAlignment.Center })
                {
                    float y = height * 0.36f + iconSize / 2f + width * 0.08f;
                    g.DrawString("CPU Cap", titleFont, Brushes.White, new RectangleF(0, y, width, width * 0.2f), center);
                    using (var sub = new SolidBrush(Color.FromArgb(160, 170, 190)))
                        g.DrawString("CPU and GPU\npower limits", subFont, sub,
                            new RectangleF(0, y + width * 0.17f, width, width * 0.3f), center);
                }
            }
            return bmp;
        }
    }
}
