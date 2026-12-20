using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace CpuCap.UI
{
    internal enum PopupKind
    {
        Info,
        Cpu,
        Gpu,
    }

    internal sealed class PopupBar
    {
        public PopupBar(string label, double fraction, string valueText, bool highlight, Color? accent = null)
        {
            Label = label;
            Fraction = fraction;
            ValueText = valueText ?? "";
            Highlight = highlight;
            Accent = accent;
        }

        public string Label { get; }

        /// <summary>Bar fill 0…1; a negative value means an empty bar.</summary>
        public double Fraction { get; }

        /// <summary>The text on the right, for example "10 / 35 W".</summary>
        public string ValueText { get; }

        public bool Highlight { get; }

        /// <summary>The color of a highlighted bar (the notification's color by default).</summary>
        public Color? Accent { get; }
    }

    internal sealed class PopupContent
    {
        public PopupKind Kind = PopupKind.Info;
        public string Title = "";
        public string Message;
        public string Footer;
        public DateTime Time = DateTime.Now;
        /// <summary>How many lines of message fit; longer text is cut with an ellipsis.</summary>
        public int MaxMessageLines = 3;
        public readonly List<PopupBar> Bars = new List<PopupBar>();
        /// <summary>The button at the bottom of the notification (null — no button) and what it does.</summary>
        public string ActionText;
        public Action Action;
    }

    /// <summary>
    /// Draws the notification card: a dark card with rounded corners and a shadow, a badge, a title,
    /// a message, CPU / GPU limit bars and an optional button. Sizes are given for 96 DPI and scaled.
    /// </summary>
    internal sealed class PopupRenderer : IDisposable
    {
        public const int ShadowMargin = 18;
        private const int CardWidth = 372;
        private const int Pad = 16;
        private const int BadgeSize = 38;
        private const int BadgeGap = 12;
        private const int Radius = 10;
        private const int BarRow = 19;

        private static readonly Color CardBack = Color.FromArgb(255, 31, 31, 36);
        private static readonly Color CardBorder = Color.FromArgb(34, 255, 255, 255);
        private static readonly Color TitleColor = Color.FromArgb(246, 246, 248);
        private static readonly Color TextColor = Color.FromArgb(202, 202, 210);
        private static readonly Color MutedColor = Color.FromArgb(142, 142, 154);

        private readonly PopupContent _c;
        private readonly float _s;
        private readonly Font _headerFont, _titleFont, _messageFont, _smallFont, _valueFont, _buttonFont;
        private readonly StringFormat _wrap, _line, _right, _middle, _middleRight, _center;

        private RectangleF _card, _badge, _header, _title, _message, _footer, _close, _action;
        private float _barsTop, _labelWidth, _valueWidth;

        public PopupRenderer(PopupContent content, float scale)
        {
            _c = content;
            _s = scale;
            _headerFont = new Font("Segoe UI", S(11.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _titleFont = new Font("Segoe UI Semibold", S(15.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _messageFont = new Font("Segoe UI", S(12.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _smallFont = new Font("Segoe UI", S(11.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _valueFont = new Font("Segoe UI Semibold", S(11.5f), FontStyle.Regular, GraphicsUnit.Pixel);
            _buttonFont = new Font("Segoe UI Semibold", S(12.5f), FontStyle.Regular, GraphicsUnit.Pixel);

            _wrap = new StringFormat(StringFormatFlags.LineLimit) { Trimming = StringTrimming.EllipsisWord };
            _line = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
            _right = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.None };
            _middle = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            _middleRight = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            _center = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            DoLayout();
        }

        public Size WindowSize { get; private set; }

        public RectangleF CardRect => _card;

        public RectangleF CloseRect => _close;

        /// <summary>The action button (an empty rectangle — no button).</summary>
        public RectangleF ActionRect => _action;

        private float S(float value) => value * _s;

        public static Color AccentOf(PopupKind kind) =>
            kind == PopupKind.Cpu ? IconFactory.Amber : kind == PopupKind.Gpu ? IconFactory.Violet : IconFactory.Teal;

        private void DoLayout()
        {
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float m = S(ShadowMargin);
                float cardWidth = S(CardWidth);
                float textLeft = m + S(Pad + BadgeSize + BadgeGap);
                float textRight = m + cardWidth - S(Pad);
                float textWidth = textRight - textLeft;

                _badge = new RectangleF(m + S(Pad), m + S(Pad + 2), S(BadgeSize), S(BadgeSize));
                _close = new RectangleF(m + cardWidth - S(8 + 28), m + S(8), S(28), S(28));

                float y = m + S(12);
                float headerHeight = _headerFont.GetHeight(g);
                _header = new RectangleF(textLeft, y, _close.Left - S(4) - textLeft, headerHeight);
                y += headerHeight + S(1);

                float titleHeight = _titleFont.GetHeight(g);
                _title = new RectangleF(textLeft, y, textWidth, titleHeight);
                y += titleHeight + S(2);

                if (!string.IsNullOrEmpty(_c.Message))
                {
                    float lineHeight = _messageFont.GetHeight(g);
                    int maxLines = Math.Max(1, _c.MaxMessageLines);
                    var size = g.MeasureString(_c.Message, _messageFont, new SizeF(textWidth, lineHeight * maxLines + 1), _wrap);
                    float height = Math.Min(lineHeight * maxLines, Math.Max(lineHeight, size.Height));
                    _message = new RectangleF(textLeft, y, textWidth, height + 1);
                    y += height + S(2);
                }

                if (_c.Bars.Count > 0)
                {
                    _labelWidth = S(36);
                    _valueWidth = S(40);
                    foreach (var bar in _c.Bars)
                    {
                        _labelWidth = Math.Max(_labelWidth, g.MeasureString(bar.Label, _smallFont).Width + S(6));
                        _valueWidth = Math.Max(_valueWidth, g.MeasureString(bar.ValueText, _valueFont).Width + S(4));
                    }
                    y += S(8);
                    _barsTop = y;
                    y += _c.Bars.Count * S(BarRow);
                }

                if (!string.IsNullOrEmpty(_c.ActionText))
                {
                    y += S(10);
                    var text = g.MeasureString(_c.ActionText, _buttonFont);
                    _action = new RectangleF(textLeft, y, (float)Math.Ceiling(text.Width) + S(28), S(28));
                    y += _action.Height;
                }

                if (!string.IsNullOrEmpty(_c.Footer))
                {
                    y += S(5);
                    float footerHeight = _smallFont.GetHeight(g);
                    _footer = new RectangleF(textLeft, y, textWidth, footerHeight);
                    y += footerHeight;
                }

                float bottom = Math.Max(y + S(Pad - 2), _badge.Bottom + S(Pad));
                _card = new RectangleF(m, m, cardWidth, bottom - m);
                WindowSize = new Size((int)Math.Ceiling(_card.Right + m), (int)Math.Ceiling(_card.Bottom + m));
            }
        }

        public void Paint(Graphics g, bool closeHot, bool actionHot = false)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Color accent = AccentOf(_c.Kind);

            PaintShadow(g);

            using (var cardPath = Gfx.RoundRect(_card, S(Radius)))
            {
                using (var back = new SolidBrush(CardBack))
                    g.FillPath(back, cardPath);

                var borderRect = _card;
                borderRect.Inflate(-0.5f, -0.5f);
                using (var borderPath = Gfx.RoundRect(borderRect, S(Radius) - 0.5f))
                using (var pen = new Pen(CardBorder, 1f))
                    g.DrawPath(pen, borderPath);
            }

            using (var badge = new SolidBrush(Gfx.WithAlpha(accent, 42)))
                g.FillEllipse(badge, _badge);
            DrawGlyph(g, _c.Kind, _badge, accent);

            using (var muted = new SolidBrush(MutedColor))
            {
                g.DrawString("CPU Cap", _headerFont, muted, _header, _line);
                g.DrawString(_c.Time.ToString("HH:mm"), _headerFont, muted, _header, _right);
            }

            if (closeHot)
            {
                using (var hot = new SolidBrush(Color.FromArgb(36, 255, 255, 255)))
                    g.FillEllipse(hot, _close);
            }
            float cx = _close.X + _close.Width / 2, cy = _close.Y + _close.Height / 2, d = S(4.5f);
            using (var pen = new Pen(closeHot ? Color.White : Color.FromArgb(172, 172, 182), Math.Max(1f, S(1.3f))))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(pen, cx - d, cy + d, cx + d, cy - d);
            }

            using (var title = new SolidBrush(TitleColor))
                g.DrawString(_c.Title, _titleFont, title, _title, _line);
            if (!string.IsNullOrEmpty(_c.Message))
            {
                using (var text = new SolidBrush(TextColor))
                    g.DrawString(_c.Message, _messageFont, text, _message, _wrap);
            }

            float y = _barsTop;
            foreach (var bar in _c.Bars)
            {
                DrawBar(g, bar, y, accent);
                y += S(BarRow);
            }

            if (!_action.IsEmpty)
            {
                // Under the cursor the button gets a fifth lighter.
                Color fill = actionHot
                    ? Color.FromArgb(accent.A, accent.R + (255 - accent.R) / 5, accent.G + (255 - accent.G) / 5, accent.B + (255 - accent.B) / 5)
                    : accent;
                Gfx.FillRoundRect(g, fill, _action, S(6));
                using (var text = new SolidBrush(Color.FromArgb(24, 24, 28)))
                    g.DrawString(_c.ActionText, _buttonFont, text, _action, _center);
            }

            if (!string.IsNullOrEmpty(_c.Footer))
            {
                using (var muted = new SolidBrush(MutedColor))
                    g.DrawString(_c.Footer, _smallFont, muted, _footer, _line);
            }
        }

        private void PaintShadow(Graphics g)
        {
            int layers = Math.Max(4, (int)S(ShadowMargin - 4));
            const double strength = 72;
            for (int i = layers; i >= 1; i--)
            {
                // Darker closer to the card: the total opacity falls off quadratically.
                double outer = Math.Pow(1 - (double)i / layers, 2);
                double inner = Math.Pow(1 - (double)(i - 1) / layers, 2);
                int alpha = (int)Math.Round(strength * (inner - outer));
                if (alpha <= 0)
                    continue;
                var r = _card;
                r.Inflate(i, i);
                r.Offset(0, S(3));
                using (var path = Gfx.RoundRect(r, S(Radius) + i))
                using (var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                    g.FillPath(brush, path);
            }
        }

        private void DrawBar(Graphics g, PopupBar bar, float y, Color accent)
        {
            float rowHeight = S(BarRow);
            float labelWidth = _labelWidth, valueWidth = _valueWidth;
            float left = _title.Left, right = _title.Right;
            Color fillColor = bar.Accent ?? accent;
            var labelRect = new RectangleF(left, y, labelWidth, rowHeight);
            var valueRect = new RectangleF(right - valueWidth, y, valueWidth, rowHeight);

            float trackLeft = left + labelWidth, trackRight = right - valueWidth - S(8);
            float trackHeight = S(6);
            var track = new RectangleF(trackLeft, y + (rowHeight - trackHeight) / 2, trackRight - trackLeft, trackHeight);

            using (var labelBrush = new SolidBrush(MutedColor))
                g.DrawString(bar.Label, _smallFont, labelBrush, labelRect, _middle);

            Gfx.FillRoundRect(g, Color.FromArgb(30, 255, 255, 255), track, trackHeight / 2);
            if (bar.Fraction >= 0)
            {
                float width = track.Width * (float)Math.Clamp(bar.Fraction, 0, 1);
                if (width >= 0.5f)
                {
                    var fill = new RectangleF(track.X, track.Y, Math.Max(width, trackHeight), trackHeight);
                    Gfx.FillRoundRect(g, bar.Highlight ? fillColor : Color.FromArgb(125, 255, 255, 255), fill, trackHeight / 2);
                }
            }

            using (var valueBrush = new SolidBrush(bar.Highlight ? fillColor : Color.FromArgb(214, 214, 222)))
                g.DrawString(bar.ValueText, _valueFont, valueBrush, valueRect, _middleRight);
        }

        private void DrawGlyph(Graphics g, PopupKind kind, RectangleF r, Color color)
        {
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using (var pen = new Pen(color, Math.Max(1.2f, S(1.6f))) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                if (kind == PopupKind.Gpu)
                {
                    // GPU: a board with a fan and contacts.
                    var board = new RectangleF(cx - S(10), cy - S(7), S(20), S(12.5f));
                    using (var path = Gfx.RoundRect(board, S(2)))
                        g.DrawPath(pen, path);
                    float fan = S(3.6f);
                    float fanX = cx - S(3.5f), fanY = cy - S(0.75f);
                    g.DrawEllipse(pen, fanX - fan, fanY - fan, fan * 2, fan * 2);
                    g.FillEllipse(brush, fanX - S(1), fanY - S(1), S(2), S(2));
                    for (int k = 0; k < 3; k++)
                        g.FillRectangle(brush, cx + S(2.5f), cy - S(3.6f) + k * S(3.1f), S(4.5f), S(1.5f));
                    g.DrawLine(pen, cx - S(6), cy + S(8.5f), cx + S(3), cy + S(8.5f));
                }
                else
                {
                    // CPU: a package, a die and three pins on each side.
                    float half = S(7);
                    var body = new RectangleF(cx - half, cy - half, half * 2, half * 2);
                    using (var path = Gfx.RoundRect(body, S(2)))
                        g.DrawPath(pen, path);
                    Gfx.FillRoundRect(g, color, new RectangleF(cx - S(3), cy - S(3), S(6), S(6)), S(1));
                    for (int k = -1; k <= 1; k++)
                    {
                        float o = k * S(4);
                        float a = half + S(1.6f), b = half + S(3.6f);
                        g.DrawLine(pen, cx + o, cy - a, cx + o, cy - b);
                        g.DrawLine(pen, cx + o, cy + a, cx + o, cy + b);
                        g.DrawLine(pen, cx - a, cy + o, cx - b, cy + o);
                        g.DrawLine(pen, cx + a, cy + o, cx + b, cy + o);
                    }
                }
            }
        }

        /// <summary>Renders into a regular bitmap (a preview for the developer).</summary>
        public static Bitmap RenderToBitmap(PopupContent content, float scale)
        {
            using (var renderer = new PopupRenderer(content, scale))
            {
                var bmp = new Bitmap(renderer.WindowSize.Width, renderer.WindowSize.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    renderer.Paint(g, false);
                }
                return bmp;
            }
        }

        public void Dispose()
        {
            _headerFont.Dispose();
            _titleFont.Dispose();
            _messageFont.Dispose();
            _smallFont.Dispose();
            _valueFont.Dispose();
            _buttonFont.Dispose();
            _center.Dispose();
            _wrap.Dispose();
            _line.Dispose();
            _right.Dispose();
            _middle.Dispose();
            _middleRight.Dispose();
        }
    }
}
