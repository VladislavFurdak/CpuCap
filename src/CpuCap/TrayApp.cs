using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CpuCap.Monitoring;
using CpuCap.UI;

namespace CpuCap
{
    /// <summary>The tray icon, the menu, notifications and the "at most once every N minutes" rule.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        /// <summary>How long after startup the CPU limit check runs: let the sign-in settle first.</summary>
        private const int StartupCheckDelaySeconds = 15;

        private readonly SynchronizationContext _ui;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly MonitorService _monitor;
        private readonly NotifyGate _gate = new NotifyGate();
        private readonly KnownLimits _known = new KnownLimits();
        private readonly Icon _iconOk, _iconCpu, _iconGpu, _iconPaused;
        /// <summary>There is a driver for the "Remove cap" button to restart.</summary>
        private readonly bool _resetAvailable;
        private bool _resetting;
        /// <summary>The running CPU check (at startup or after "Remove cap"): two at once would distort each other.</summary>
        private Task _check = Task.CompletedTask;
        private int _measuring;

        private Settings _settings;
        private DateTime _settingsStamp;
        private NotificationPopup _popup;
        private PowerVerdict _lastVerdict;
        private PowerSample? _lastSample;
        private bool _syncingMenu;
        private bool _exiting;
        private string _failure;

        private ToolStripMenuItem _miLive, _miState, _miReset, _miPause, _miAutostart, _miNotifyCpu, _miNotifyGpu;
        private EventWaitHandle _exitEvent, _showEvent;
        private RegisteredWaitHandle _exitWait, _showWait;

        public TrayApp(bool startedByAutostart)
        {
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            _ui = SynchronizationContext.Current;

            _settings = Settings.Load();
            _settingsStamp = Settings.Stamp();

            int iconSize = SystemInformation.SmallIconSize.Width;
            _iconOk = IconFactory.CreateIcon(iconSize, IconFactory.Teal);
            _iconCpu = IconFactory.CreateIcon(iconSize, IconFactory.Amber);
            _iconGpu = IconFactory.CreateIcon(iconSize, IconFactory.Violet);
            _iconPaused = IconFactory.CreateIcon(iconSize, IconFactory.Gray);

            var resetDevices = PowerReset.FindDevices();
            _resetAvailable = resetDevices.Count > 0;

            _menu = BuildMenu();
            _tray = new NotifyIcon
            {
                Icon = _iconOk,
                Text = "CPU Cap",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ToggleStatus();
            };

            _monitor = new MonitorService(_ui, _settings);
            _monitor.SampleTaken += OnSample;
            _monitor.Evaluated += OnEvaluated;
            _monitor.Failed += OnFailed;
            _monitor.Start();

            ListenForCommands();
            Log.Info($"CPU Cap {Program.Version} started{(startedByAutostart ? " (autostart)" : "")}");
            Log.Info(_resetAvailable
                ? "The \"Remove cap\" button will restart: " + string.Join(", ", resetDevices.ConvertAll(d => $"{d.Name} ({d.Id})"))
                : "No \"Remove cap\" button: there's no NVIDIA Dynamic Boost driver");

            if (!startedByAutostart)
                ShowPopup(Texts.Welcome(_settings));
            if (_settings.CheckOnStartup)
                _ = StartupCheckAsync();
        }

        // ---------------------------------------------------------------- menu

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip
            {
                ShowImageMargin = false,
                ShowCheckMargin = true,
                Renderer = new MenuRenderer(MenuTheme.Detect()),
                Font = new Font("Segoe UI", 9f),
            };

            var header = Info("CPU Cap", bold: true);
            _miState = Info(Texts.StateLine(null, false, false));
            _miLive = Info(Texts.LiveLine(null, false));

            var miStatus = new ToolStripMenuItem("Show status", null, (s, e) => ShowStatus());
            _miReset = new ToolStripMenuItem("Remove CPU cap", null, (s, e) => ResetPower()) { Visible = _resetAvailable };

            _miNotifyCpu = new ToolStripMenuItem("When the CPU is capped") { CheckOnClick = true, Checked = _settings.NotifyCpu };
            _miNotifyGpu = new ToolStripMenuItem("When the GPU is capped") { CheckOnClick = true, Checked = _settings.NotifyGpu };
            _miNotifyCpu.CheckedChanged += (s, e) => { if (!_syncingMenu) SetNotify(cpu: _miNotifyCpu.Checked, gpu: null); };
            _miNotifyGpu.CheckedChanged += (s, e) => { if (!_syncingMenu) SetNotify(cpu: null, gpu: _miNotifyGpu.Checked); };
            var miNotify = new ToolStripMenuItem("Notifications");
            miNotify.DropDownItems.AddRange(new ToolStripItem[]
            {
                _miNotifyCpu,
                _miNotifyGpu,
                new ToolStripSeparator(),
                new ToolStripMenuItem("Example: CPU capped", null, (s, e) => ShowPopup(Texts.Demo("cpu"))),
                new ToolStripMenuItem("Example: GPU capped", null, (s, e) => ShowPopup(Texts.Demo("gpu"))),
            });
            if (miNotify.DropDown is ToolStripDropDownMenu dropDown)
            {
                dropDown.ShowImageMargin = false;
                dropDown.ShowCheckMargin = true;
            }

            _miPause = new ToolStripMenuItem("Pause") { CheckOnClick = true };
            _miPause.CheckedChanged += (s, e) => { if (!_syncingMenu) SetPaused(_miPause.Checked); };

            _miAutostart = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
            _miAutostart.CheckedChanged += (s, e) => { if (!_syncingMenu) SetAutostart(_miAutostart.Checked); };

            var miSettings = new ToolStripMenuItem("Open settings…", null, (s, e) => OpenFile(Settings.FilePath, ensureSettings: true));
            var miLog = new ToolStripMenuItem("Open log", null, (s, e) => OpenFile(Log.FilePath, ensureSettings: false));
            var miExit = new ToolStripMenuItem("Exit", null, (s, e) => ExitThread());

            menu.Items.AddRange(new ToolStripItem[]
            {
                header, _miState, _miLive,
                new ToolStripSeparator(),
                miStatus, _miReset, miNotify, _miPause, _miAutostart,
                new ToolStripSeparator(),
                miSettings, miLog,
                new ToolStripSeparator(),
                miExit,
            });
            foreach (ToolStripItem item in menu.Items)
                item.Padding = new Padding(item.Padding.Left, 2, item.Padding.Right, 2);

            menu.Opening += (s, e) => RefreshMenu();
            return menu;
        }

        private static ToolStripMenuItem Info(string text, bool bold = false)
        {
            var item = new ToolStripMenuItem(text) { Enabled = false, Tag = MenuRenderer.InfoTag };
            if (bold)
                item.Font = new Font("Segoe UI Semibold", 9f);
            return item;
        }

        private void RefreshMenu()
        {
            // The taskbar theme may have changed while the app was running.
            var theme = MenuTheme.Detect();
            if (_menu.Renderer is MenuRenderer current && current.Theme != theme)
                _menu.Renderer = new MenuRenderer(theme);

            _syncingMenu = true;
            try
            {
                var lim = Summary();
                _miState.Text = _failure ?? Texts.StateLine(lim, _lastSample.HasValue, _monitor.Paused);
                _miLive.Text = _failure != null ? "Monitoring unavailable" : Texts.LiveLine(_lastSample, lim.GpuPresent);
                _miReset.Enabled = !_resetting;
                _miPause.Checked = _monitor.Paused;
                _miAutostart.Checked = Autostart.IsEnabled();
                _miNotifyCpu.Checked = _settings.NotifyCpu;
                _miNotifyGpu.Checked = _settings.NotifyGpu;
            }
            finally
            {
                _syncingMenu = false;
            }
        }

        private void SetNotify(bool? cpu, bool? gpu)
        {
            var s = _settings.Clone();
            if (cpu.HasValue) s.NotifyCpu = cpu.Value;
            if (gpu.HasValue) s.NotifyGpu = gpu.Value;
            s.Save();
            ApplySettings(s);
        }

        private void SetPaused(bool paused)
        {
            _monitor.Paused = paused;
            Log.Info(paused ? "Monitoring paused" : "Monitoring resumed");
            UpdateTrayIcon();
        }

        private void SetAutostart(bool enabled)
        {
            try
            {
                Autostart.Set(enabled);
                Log.Info(enabled ? "Autostart enabled" : "Autostart disabled");
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't change autostart", ex);
                MessageBox.Show("Couldn't change autostart:\n" + ex.Message, "CPU Cap",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void OpenFile(string path, bool ensureSettings)
        {
            try
            {
                if (ensureSettings && !File.Exists(path))
                    new Settings().Save();
                if (!File.Exists(path))
                {
                    MessageBox.Show("The file doesn't exist yet:\n" + path, "CPU Cap", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't open " + path, ex);
            }
        }

        // ---------------------------------------------------------------- monitoring

        private void OnSample(PowerSample sample)
        {
            _lastSample = sample;
            if (sample.GpuRead)
                _known.RememberGpu(sample.GpuLimit);
            UpdateTrayIcon(); // the power source may have changed — it has its own CPU measurement
        }

        private void OnEvaluated(PowerVerdict v)
        {
            ReloadSettingsIfChanged();
            _lastVerdict = v;
            // The verdict may have been computed with the old nominal value — don't keep such a measurement.
            if (v.CpuNominal == PowerDetector.CpuNominal(_settings))
                _known.Remember(v);
            UpdateTrayIcon();

            // Keep only the caps the user wants to hear about.
            var shown = v.Clone();
            shown.CpuLimited &= _settings.NotifyCpu;
            shown.GpuLimited &= _settings.NotifyGpu;

            string action = "";
            if (v.AnyLimited)
            {
                if (_monitor.Paused)
                    action = " → paused, no notification";
                else if (!shown.AnyLimited)
                    action = " → notifications of this kind are off";
                else if (!_gate.TryPass(DateTime.UtcNow, TimeSpan.FromMinutes(_settings.CooldownMinutes)))
                    action = $" → skipped: less than {_settings.CooldownMinutes} min since the last notification";
                else
                {
                    action = " → notification shown";
                    ShowPopup(WithReset(Texts.ForVerdict(shown),
                        shown.CpuLimited && PowerReset.IsDeepCut(shown.CpuLimitWatts, shown.CpuNominal)));
                }
            }
            Log.Info(Texts.Describe(v) + action);
        }

        private void OnFailed(string message)
        {
            _failure = "Error: " + message;
            _tray.Icon = _iconPaused;
            _tray.Text = "CPU Cap\nMonitoring unavailable";
        }

        private void ReloadSettingsIfChanged()
        {
            var stamp = Settings.Stamp();
            if (stamp == _settingsStamp)
                return;
            _settingsStamp = stamp;
            ApplySettings(Settings.Load());
            Log.Info("Settings reloaded");
        }

        private void ApplySettings(Settings s)
        {
            // CPU measurements were made with the old nominal value and thresholds — they have to be redone.
            if (PowerDetector.CpuNominal(_settings) != PowerDetector.CpuNominal(s)
                || _settings.MinLimitWatts != s.MinLimitWatts || _settings.CpuLoadPercent != s.CpuLoadPercent)
                _known.ForgetCpu();
            _settings = s;
            _settingsStamp = Settings.Stamp();
            _monitor.UpdateSettings(s);
        }

        /// <summary>The known limits for the icon, the menu and the Status window.</summary>
        /// <param name="current">The current minute's readings: a measurement under load from it is fresher than the stored one.</param>
        private LimitSummary Summary(PowerVerdict current = null) => new LimitSummary
        {
            Cpu = CpuMeasurement.From(current) ?? _known.Cpu(PowerContext.OnBattery, PowerContext.ModeName()),
            CpuAvailable = _monitor.CpuPowerAvailable,
            GpuPresent = _monitor.Gpu != null,
            GpuNominal = PowerDetector.GpuNominal(_settings, _monitor.Gpu),
            GpuLimit = _known.GpuLimit,
            GpuTime = _known.GpuTime,
            MinCut = _settings.MinLimitWatts,
            Measuring = _measuring > 0,
        };

        private void UpdateTrayIcon()
        {
            if (_failure != null)
                return;
            var lim = Summary();
            Icon icon = _monitor.Paused ? _iconPaused
                : lim.CpuCut ? _iconCpu
                : lim.GpuCut ? _iconGpu
                : _iconOk;
            if (_tray.Icon != icon)
                _tray.Icon = icon;
            string text = Texts.Tooltip(_lastSample, lim, _monitor.Paused);
            if (_tray.Text != text)
                _tray.Text = text;
        }

        // ---------------------------------------------------------------- CPU checks under load

        /// <summary>
        /// Right after startup the CPU limit is unknown until the first heavy load, so a short check runs:
        /// 10 seconds of full load on all cores (turned off with CheckOnStartup=false in the settings).
        /// </summary>
        private async Task StartupCheckAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(StartupCheckDelaySeconds));
                if (_exiting || _resetting || _monitor.Paused || !_settings.CheckOnStartup)
                    return;
                var verdict = await MeasureCpuAsync();
                if (_exiting)
                    return;
                Log.Info("Startup check under load: " + Texts.Describe(verdict));
                _known.Remember(verdict);
                UpdateTrayIcon();

                // A cap found at startup gets the usual CPU notification (and counts toward the cooldown).
                var shown = verdict.Clone();
                shown.GpuLimited = false;
                if (shown.CpuLimited && _settings.NotifyCpu && !_monitor.Paused
                    && _gate.TryPass(DateTime.UtcNow, TimeSpan.FromMinutes(_settings.CooldownMinutes)))
                {
                    ShowPopup(WithReset(Texts.ForVerdict(shown), PowerReset.IsDeepCut(shown.CpuLimitWatts, shown.CpuNominal)));
                }
            }
            catch (Exception ex)
            {
                Log.Error("The startup check failed", ex);
            }
        }

        /// <summary>Runs <see cref="PowerCheck"/> in the background, one check at a time.</summary>
        private async Task<PowerVerdict> MeasureCpuAsync()
        {
            try
            {
                await _check; // a check that's already running would distort this one
            }
            catch
            {
                // its failure was already logged by whoever started it
            }
            var cfg = _settings;
            var task = Task.Run(() => PowerCheck.Measure(cfg));
            _check = task;
            _measuring++;
            UpdateTrayIcon();
            try
            {
                return await task;
            }
            finally
            {
                _measuring--;
            }
        }

        // ---------------------------------------------------------------- windows

        private void ShowPopup(PopupContent content)
        {
            if (_exiting)
                return;
            _popup?.Close();
            var popup = new NotificationPopup(content, _settings.PopupSeconds);
            popup.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(_popup, s))
                    _popup = null;
            };
            _popup = popup;
            try
            {
                popup.ShowPopup();
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't show the notification", ex);
                popup.Dispose();
                _popup = null;
            }
        }

        private void ShowStatus()
        {
            var snapshot = _monitor.Snapshot();
            // Right after a check the current minute is almost empty — then "now" comes from the previous minute's verdict.
            var now = snapshot.Samples >= 5 || _lastVerdict == null ? snapshot : _lastVerdict;
            var lim = Summary(snapshot);
            bool deepCut = lim.CpuCut && PowerReset.IsDeepCut(lim.Cpu.Watts, lim.Cpu.Nominal);
            ShowPopup(WithReset(Texts.Status(now, lim, _monitor.Paused, _gate.LastUtc), deepCut && !_monitor.Paused));
        }

        // ---------------------------------------------------------------- "Remove cap"

        /// <summary>
        /// Adds the "Remove cap" button to a window if the CPU is capped deeply (below half its nominal power —
        /// like the cap a reboot removed) and there's a driver to restart.
        /// </summary>
        private PopupContent WithReset(PopupContent content, bool deepCut)
        {
            if (deepCut && _resetAvailable && !_resetting)
            {
                content.ActionText = Texts.ResetActionText;
                content.Action = ResetPower;
            }
            return content;
        }

        /// <summary>
        /// Restarts the NVIDIA Dynamic Boost driver (the UAC prompt) and right away checks under load whether
        /// the power came back: the CPU limit only shows under load.
        /// </summary>
        private async void ResetPower()
        {
            if (_resetting || _exiting)
                return;
            _resetting = true;
            try
            {
                var before = Summary().Cpu;
                Log.Info("Removing the cap: requested; before it — " + Texts.DescribeMeasurement(before));
                ShowPopup(Texts.ResetStarted());
                int code = await PowerReset.RunElevatedAsync();
                if (_exiting)
                    return;
                if (code != PowerReset.Done)
                {
                    Log.Info($"Removing the cap: not done, code {code}");
                    ShowPopup(Texts.ResetFailed(code));
                    return;
                }

                ShowPopup(Texts.ResetChecking());
                var verdict = await MeasureCpuAsync();
                if (_exiting)
                    return;
                // The previous measurement was made before the driver restart — it's no longer valid.
                _known.ForgetCpu();
                _known.Remember(verdict);
                UpdateTrayIcon();
                var measurement = CpuMeasurement.From(verdict);
                Log.Info("Removing the cap: check under load — " + Texts.Describe(verdict));
                ShowPopup(Texts.ResetResult(measurement, before));
            }
            catch (Exception ex)
            {
                Log.Error("Removing the cap failed", ex);
                if (!_exiting)
                    ShowPopup(Texts.ResetFailed(PowerReset.Failed));
            }
            finally
            {
                _resetting = false;
            }
        }

        private void ToggleStatus()
        {
            if (_popup != null && !_popup.IsClosing)
                _popup.Dismiss();
            else
                ShowStatus();
        }

        // ---------------------------------------------------------------- commands from other copies

        private void ListenForCommands()
        {
            try
            {
                _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitEventName);
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
                _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
                    (state, timedOut) => _ui.Post(_ => ExitThread(), null), null, Timeout.Infinite, true);
                _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
                    (state, timedOut) => _ui.Post(_ => ShowStatus(), null), null, Timeout.Infinite, false);
            }
            catch (Exception ex)
            {
                Log.Error("Couldn't create the command events", ex);
            }
        }

        protected override void ExitThreadCore()
        {
            if (_exiting)
                return;
            _exiting = true;
            Log.Info("CPU Cap is exiting");

            _exitWait?.Unregister(null);
            _showWait?.Unregister(null);
            _exitEvent?.Dispose();
            _showEvent?.Dispose();

            _monitor.Dispose();
            _popup?.Close();
            _tray.Visible = false;
            _tray.Dispose();
            _menu.Dispose();
            _iconOk.Dispose();
            _iconCpu.Dispose();
            _iconGpu.Dispose();
            _iconPaused.Dispose();
            base.ExitThreadCore();
        }
    }
}
