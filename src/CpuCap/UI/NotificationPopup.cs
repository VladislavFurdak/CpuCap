using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CpuCap.UI
{
    /// <summary>
    /// A pop-up notification in the bottom-right corner of the primary screen (above the taskbar).
    /// A window with per-pixel transparency (UpdateLayeredWindow): smooth rounded corners and a shadow.
    /// It doesn't take focus from a game, stays on top of other windows and disappears by itself after
    /// a few seconds (the timer stops while the cursor is over it).
    /// </summary>
    internal sealed class NotificationPopup : Form
    {
        private const int FadeInMs = 220;
        private const int FadeOutMs = 200;
        private const int ScreenEdge = 12;

        private readonly PopupRenderer _renderer;
        private readonly Action _action;
        private readonly float _scale;
        private readonly int _lifetimeMs;
        private readonly Size _size;
        private readonly Point _target;
        private readonly Timer _timer = new Timer { Interval = 15 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private IntPtr _dib, _memDc, _oldBitmap, _bits;
        private Phase _phase = Phase.Hidden;
        private long _phaseStart, _lastTick;
        private int _remainingMs;
        private double _alpha;
        private float _offset;
        private bool _hover, _closeHot, _actionHot;

        private enum Phase
        {
            Hidden,
            In,
            Shown,
            Out,
        }

        public NotificationPopup(PopupContent content, int seconds)
        {
            Kind = content.Kind;
            _action = content.Action;
            using (var g = Graphics.FromHwnd(IntPtr.Zero))
                _scale = Math.Max(1f, g.DpiX / 96f);
            _renderer = new PopupRenderer(content, _scale);
            _size = _renderer.WindowSize;
            _lifetimeMs = Math.Max(3, seconds) * 1000;

            var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            float edge = ScreenEdge * _scale;
            _target = new Point(
                (int)Math.Round(work.Right - edge - _renderer.CardRect.Right),
                (int)Math.Round(work.Bottom - edge - _renderer.CardRect.Bottom));

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            ControlBox = false;
            MinimizeBox = false;
            MaximizeBox = false;
            Text = "CPU Cap";
            Bounds = new Rectangle(_target, _size);
            _timer.Tick += OnTick;
        }

        public PopupKind Kind { get; }

        public bool IsClosing => _phase == Phase.Out;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style = Native.WS_POPUP;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        public void ShowPopup()
        {
            RenderFrame();
            _alpha = 0;
            _offset = 10 * _scale;
            Present();
            Show();
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            _phase = Phase.In;
            _phaseStart = _lastTick = _clock.ElapsedMilliseconds;
            _timer.Interval = 15;
            _timer.Start();
        }

        /// <summary>Fades the popup out.</summary>
        public void Dismiss()
        {
            if (_phase == Phase.Out || _phase == Phase.Hidden)
                return;
            _phase = Phase.Out;
            _phaseStart = _clock.ElapsedMilliseconds;
            _timer.Interval = 15;
            _timer.Start();
        }

        private void OnTick(object sender, EventArgs e)
        {
            long now = _clock.ElapsedMilliseconds;
            switch (_phase)
            {
                case Phase.In:
                {
                    double t = Math.Min(1, (now - _phaseStart) / (double)FadeInMs);
                    double eased = 1 - Math.Pow(1 - t, 3);
                    _alpha = eased;
                    _offset = (float)((1 - eased) * 10 * _scale);
                    Present();
                    if (t >= 1)
                    {
                        _phase = Phase.Shown;
                        _remainingMs = _lifetimeMs;
                        _timer.Interval = 100;
                    }
                    break;
                }
                case Phase.Shown:
                    if (!_hover)
                    {
                        _remainingMs -= (int)(now - _lastTick);
                        if (_remainingMs <= 0)
                            Dismiss();
                    }
                    break;
                case Phase.Out:
                {
                    double t = Math.Min(1, (now - _phaseStart) / (double)FadeOutMs);
                    _alpha = 1 - t;
                    Present();
                    if (t >= 1)
                    {
                        _timer.Stop();
                        _phase = Phase.Hidden;
                        Close();
                    }
                    break;
                }
            }
            _lastTick = now;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _hover = true;
            bool closeHot = _renderer.CloseRect.Contains(e.Location);
            bool actionHot = _action != null && _renderer.ActionRect.Contains(e.Location);
            if (closeHot != _closeHot || actionHot != _actionHot)
            {
                _closeHot = closeHot;
                _actionHot = actionHot;
                Cursor = closeHot || actionHot ? Cursors.Hand : Cursors.Default;
                RenderFrame();
                Present();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = false;
            if (_closeHot || _actionHot)
            {
                _closeHot = false;
                _actionHot = false;
                RenderFrame();
                Present();
            }
            if (_phase == Phase.Shown && _remainingMs < 2500)
                _remainingMs = 2500;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            // A click on the notification (or its close button) closes it; a click on the button also runs its action.
            var action = _action != null && _renderer.ActionRect.Contains(e.Location) ? _action : null;
            Dismiss();
            action?.Invoke();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)Native.MA_NOACTIVATE; // don't take focus from a game even on a click
                return;
            }
            base.WndProc(ref m);
        }

        private void RenderFrame()
        {
            if (_dib == IntPtr.Zero)
            {
                var header = new Native.BITMAPINFOHEADER
                {
                    biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                    biWidth = _size.Width,
                    biHeight = -_size.Height, // top-down
                    biPlanes = 1,
                    biBitCount = 32,
                };
                _dib = Native.CreateDIBSection(IntPtr.Zero, ref header, 0, out _bits, IntPtr.Zero, 0);
                if (_dib == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                _memDc = Native.CreateCompatibleDC(IntPtr.Zero);
                _oldBitmap = Native.SelectObject(_memDc, _dib);
            }

            // GDI+ draws straight into the DIB section's memory with premultiplied alpha — the format UpdateLayeredWindow expects.
            using (var bmp = new Bitmap(_size.Width, _size.Height, _size.Width * 4, PixelFormat.Format32bppPArgb, _bits))
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                _renderer.Paint(g, _closeHot, _actionHot);
            }
        }

        private void Present()
        {
            if (_memDc == IntPtr.Zero)
                return;
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = Native.AC_SRC_OVER,
                SourceConstantAlpha = (byte)Math.Round(Math.Clamp(_alpha, 0, 1) * 255),
                AlphaFormat = Native.AC_SRC_ALPHA,
            };
            var position = new Native.POINT(_target.X, _target.Y + (int)Math.Round(_offset));
            var size = new Native.SIZE(_size.Width, _size.Height);
            var source = new Native.POINT(0, 0);
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, _memDc, ref source, 0, ref blend, Native.ULW_ALPHA);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _renderer.Dispose();
            }
            if (_memDc != IntPtr.Zero)
            {
                Native.SelectObject(_memDc, _oldBitmap);
                Native.DeleteDC(_memDc);
                _memDc = IntPtr.Zero;
            }
            if (_dib != IntPtr.Zero)
            {
                Native.DeleteObject(_dib);
                _dib = IntPtr.Zero;
            }
            base.Dispose(disposing);
        }
    }
}
