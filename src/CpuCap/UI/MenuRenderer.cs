using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CpuCap.UI
{
    /// <summary>Tray menu colors: light or dark, matching the Windows taskbar.</summary>
    internal sealed class MenuTheme
    {
        public bool Dark;
        public Color Back, Fore, Muted, Disabled, Hover, Border, Separator, Check;

        public static readonly MenuTheme Light = new MenuTheme
        {
            Dark = false,
            Back = Color.FromArgb(249, 249, 251),
            Fore = Color.FromArgb(26, 26, 30),
            Muted = Color.FromArgb(96, 96, 108),
            Disabled = Color.FromArgb(160, 160, 168),
            Hover = Color.FromArgb(232, 232, 238),
            Border = Color.FromArgb(214, 214, 222),
            Separator = Color.FromArgb(226, 226, 232),
            Check = Color.FromArgb(0, 120, 110),
        };

        public static readonly MenuTheme DarkTheme = new MenuTheme
        {
            Dark = true,
            Back = Color.FromArgb(40, 40, 44),
            Fore = Color.FromArgb(240, 240, 244),
            Muted = Color.FromArgb(168, 168, 178),
            Disabled = Color.FromArgb(118, 118, 126),
            Hover = Color.FromArgb(58, 58, 64),
            Border = Color.FromArgb(66, 66, 72),
            Separator = Color.FromArgb(62, 62, 68),
            Check = IconFactory.Teal,
        };

        /// <summary>The taskbar theme (SystemUsesLightTheme).</summary>
        public static MenuTheme Detect()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key?.GetValue("SystemUsesLightTheme") is int light && light == 0)
                        return DarkTheme;
                }
            }
            catch
            {
                // Light theme by default.
            }
            return Light;
        }
    }

    internal sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        /// <summary>The tag for informational items (not clickable, but not grayed out).</summary>
        public const string InfoTag = "info";

        private readonly MenuTheme _t;

        public MenuRenderer(MenuTheme theme) : base(new Colors(theme))
        {
            _t = theme;
            RoundedEdges = false;
        }

        public MenuTheme Theme => _t;

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var brush = new SolidBrush(_t.Back))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // No separate strip for check marks — the background is solid.
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            using (var pen = new Pen(_t.Border))
                e.Graphics.DrawRectangle(pen, r);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
                return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            Gfx.FillRoundRect(g, _t.Hover, r, 4);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool info = Equals(e.Item.Tag, InfoTag);
            if (info)
                e.TextColor = e.Item.Font.Bold ? _t.Fore : _t.Muted;
            else
                e.TextColor = e.Item.Enabled ? _t.Fore : _t.Disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false ? _t.Disabled : _t.Fore;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            float size = Math.Min(r.Width, r.Height);
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float u = size / 16f;
            using (var pen = new Pen(_t.Check, Math.Max(1.5f, 1.8f * u)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 4.5f * u, cy + 0.2f * u),
                    new PointF(cx - 1.4f * u, cy + 3.2f * u),
                    new PointF(cx + 4.8f * u, cy - 3.6f * u),
                });
            }
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(_t.Separator))
                e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
        }

        private sealed class Colors : ProfessionalColorTable
        {
            private readonly MenuTheme _t;

            public Colors(MenuTheme t)
            {
                _t = t;
                UseSystemColors = false;
            }

            public override Color ToolStripDropDownBackground => _t.Back;
            public override Color ImageMarginGradientBegin => _t.Back;
            public override Color ImageMarginGradientMiddle => _t.Back;
            public override Color ImageMarginGradientEnd => _t.Back;
            public override Color MenuBorder => _t.Border;
            public override Color MenuItemBorder => Color.Transparent;
            public override Color MenuItemSelected => _t.Hover;
            public override Color MenuItemSelectedGradientBegin => _t.Hover;
            public override Color MenuItemSelectedGradientEnd => _t.Hover;
            public override Color MenuItemPressedGradientBegin => _t.Hover;
            public override Color MenuItemPressedGradientEnd => _t.Hover;
            public override Color CheckBackground => Color.Transparent;
            public override Color CheckSelectedBackground => Color.Transparent;
            public override Color CheckPressedBackground => Color.Transparent;
            public override Color SeparatorDark => _t.Separator;
            public override Color SeparatorLight => _t.Separator;
        }
    }
}
