using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using PiaPortTray.Core;

namespace PiaPortTray
{
    public sealed class TrayApp : ApplicationContext
    {
        readonly NotifyIcon _tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        readonly Icon _icoOk, _icoWarn, _icoError, _icoIdle;
        readonly ToolStripMenuItem _miStatus, _miPorts, _miNext, _miAutostart, _miCheck;
        AppSettings _settings;
        PortSync _sync;
        long _nextCheckTicks;
        bool _busy;
        bool _exiting;
        Level? _lastLevel;
        SettingsForm _openSettings;

        static string Version
        {
            get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        public TrayApp()
        {
            _icoOk = MakeIcon(Color.FromArgb(46, 160, 67));
            _icoWarn = MakeIcon(Color.FromArgb(227, 160, 8));
            _icoError = MakeIcon(Color.FromArgb(207, 34, 46));
            _icoIdle = MakeIcon(Color.FromArgb(128, 128, 128));

            _settings = AppSettings.Load();
            bool firstRun = !System.IO.File.Exists(AppSettings.FilePath);
            if (_settings.ReadQbtOnStart && !firstRun)
            {
                try
                {
                    System.Collections.Generic.List<string> changed = _settings.ApplyFromQbt();
                    if (changed.Count > 0)
                    {
                        _settings.Save();
                        Log.Write("Read from qBittorrent at start, changed: " + string.Join(", ", changed) + ".");
                    }
                }
                catch (Exception ex) { Log.Write("Could not read qBittorrent's settings at start: " + ex.Message); }
            }

            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("PIA Port Tray " + Version) { Enabled = false });
            _miStatus = new ToolStripMenuItem("Starting") { Enabled = false };
            _miPorts = new ToolStripMenuItem("PIA port: unknown") { Enabled = false };
            _miNext = new ToolStripMenuItem("Next check: soon") { Enabled = false };
            menu.Items.Add(_miStatus);
            menu.Items.Add(_miPorts);
            menu.Items.Add(_miNext);
            menu.Items.Add(new ToolStripSeparator());
            _miCheck = new ToolStripMenuItem("Check now", null, (s, e) => RunCheck());
            menu.Items.Add(_miCheck);
            menu.Items.Add(new ToolStripMenuItem("Open qBittorrent Web UI", null, (s, e) => OpenWebUi()));
            menu.Items.Add(new ToolStripMenuItem("Restart qBittorrent", null, (s, e) => ManualRestart()));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Settings...", null, (s, e) => ShowSettings()));
            menu.Items.Add(new ToolStripMenuItem("Open log", null, (s, e) => OpenLog()));
            _miAutostart = new ToolStripMenuItem("Start when I sign in to Windows", null, (s, e) => ToggleAutostart());
            menu.Items.Add(_miAutostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => Exit()));
            menu.Opening += (s, e) => RefreshMenu();
            // Creating the handle now makes sure a Windows Forms message context exists for this thread.
            IntPtr unused = menu.Handle;

            _tray.Icon = _icoIdle;
            _tray.Text = "PIA Port Tray";
            _tray.ContextMenuStrip = menu;
            _tray.Visible = true;
            _tray.DoubleClick += (s, e) => ShowSettings();

            // The program was moved: keep the sign-in entry pointing at this copy.
            try { if (Autostart.PointsElsewhere()) Autostart.Set(true); } catch { }

            Log.Write("PIA Port Tray " + Version + " started.");
            Rebuild();
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            _timer.Tick += (s, e) => OnTick();
            _timer.Start();

            if (string.IsNullOrWhiteSpace(_settings.ApiKey) || !System.IO.File.Exists(AppSettings.FilePath))
            {
                // First run (or no key): show Settings. A key found in qBittorrent's own settings is already filled in.
                SetStatus(Level.Warn, string.IsNullOrWhiteSpace(_settings.ApiKey) ? "No API key yet. Open Settings." : "First run. Check the settings and press Save.");
                var first = new System.Windows.Forms.Timer { Interval = 300 };
                first.Tick += (s, e) => { first.Stop(); first.Dispose(); ShowSettings(); };
                first.Start();
            }
            else ScheduleIn(2);
        }

        // ---- checking ----------------------------------------------------

        void Rebuild()
        {
            AppSettings s = _settings;
            SyncOptions o = s.ToSyncOptions();
            _sync = new PortSync(o, new PiaCtl(s.PiactlPath), VpnAdapter.FindAddress,
                url => new QbtClient(url, o.ApiKey, o.IgnoreCertificateErrors),
                new WinQbtProcess(s.QbtExePath), Log.Write, QbtIniFile.BoundAddress);
        }

        void ScheduleIn(int seconds) { Interlocked.Exchange(ref _nextCheckTicks, DateTime.UtcNow.AddSeconds(seconds).Ticks); }

        void OnNetworkChanged(object sender, EventArgs e)
        {
            // Runs on a background thread. The VPN connecting or dropping: look again in 15 seconds instead of waiting.
            long soon = DateTime.UtcNow.AddSeconds(15).Ticks;
            if (Interlocked.Read(ref _nextCheckTicks) > soon) Interlocked.Exchange(ref _nextCheckTicks, soon);
        }

        void OnTick()
        {
            if (_busy || _exiting) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey)) return;
            if (DateTime.UtcNow.Ticks >= Interlocked.Read(ref _nextCheckTicks)) RunCheck();
        }

        async void RunCheck()
        {
            if (_busy || _exiting) return;
            if (string.IsNullOrWhiteSpace(_settings.ApiKey)) { ShowSettings(); return; }
            _busy = true;
            _miCheck.Enabled = false;
            ScheduleIn(_settings.CheckSeconds);
            PortSync sync = _sync;
            CheckResult r;
            try { r = await Task.Run(() => sync.RunOnce()); }
            catch (Exception ex) { r = new CheckResult { Level = Level.Error, Summary = ex.Message }; Log.Write(ex.ToString()); }
            _busy = false;
            if (_exiting) return;
            _miCheck.Enabled = true;
            ScheduleIn(_settings.CheckSeconds);
            Show(r);
        }

        /// <summary>qBittorrent refused the key: when its own settings now hold a different key (it was regenerated), take that one.</summary>
        bool AdoptNewKey()
        {
            QbtIni ini = QbtIniFile.Read();
            if (ini == null || ini.ApiKey == null || ini.ApiKey == _settings.ApiKey) return false;
            _settings.ApiKey = ini.ApiKey;
            try { _settings.Save(); } catch (Exception ex) { Log.Write("Could not save the settings: " + ex.Message); }
            Log.Write("qBittorrent has a new API key. Using it from now on.");
            Rebuild();
            ScheduleIn(1);
            return true;
        }

        void Show(CheckResult r)
        {
            if (r.KeyRefused && AdoptNewKey()) return;
            SetStatus(r.Level, r.Summary);
            _miPorts.Text = "PIA port: " + (r.PiaPort.HasValue ? r.PiaPort.Value.ToString() : "none")
                            + "    qBittorrent port: " + (r.QbtPort.HasValue ? r.QbtPort.Value.ToString() : "unknown")
                            + (r.DhtNodes.HasValue ? "    DHT nodes: " + r.DhtNodes.Value : "");

            bool newProblem = r.Level == Level.Error && _lastLevel != Level.Error;
            if (_settings.NotifyOnChange && (r.PortChanged || r.Restarted || newProblem))
                _tray.ShowBalloonTip(5000, "PIA Port Tray", r.Summary, r.Level == Level.Error ? ToolTipIcon.Error : ToolTipIcon.Info);
            _lastLevel = r.Level;
        }

        void SetStatus(Level level, string text)
        {
            _tray.Icon = level == Level.Ok ? _icoOk : level == Level.Warn ? _icoWarn : _icoError;
            _miStatus.Text = DateTime.Now.ToShortTimeString() + "  " + Shorten(text, 110);
            _miStatus.ToolTipText = text;
            _tray.Text = Shorten("PIA Port Tray: " + text, 63); // Windows allows 63 characters here
        }

        static string Shorten(string s, int max) { return s.Length <= max ? s : s.Substring(0, max - 3) + "..."; }

        void RefreshMenu()
        {
            _miAutostart.Checked = Autostart.IsEnabled();
            if (string.IsNullOrWhiteSpace(_settings.ApiKey)) { _miNext.Text = "Next check: after an API key is set"; return; }
            var next = new DateTime(Interlocked.Read(ref _nextCheckTicks), DateTimeKind.Utc).ToLocalTime();
            _miNext.Text = _busy ? "Checking now" : "Next check: " + next.ToShortTimeString();
        }

        // ---- menu actions --------------------------------------------------

        void ToggleAutostart()
        {
            try { Autostart.Set(!Autostart.IsEnabled()); }
            catch (Exception ex) { MessageBox.Show("Could not change the sign-in setting: " + ex.Message, "PIA Port Tray"); }
        }

        string CurrentBaseUrl()
        {
            if (_sync != null && _sync.LastGoodUrl != null) return _sync.LastGoodUrl;
            SyncOptions o = _settings.ToSyncOptions();
            bool auto = string.IsNullOrWhiteSpace(o.Host) || o.Host.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase);
            string host = auto ? VpnAdapter.FindAddress() : o.Host.Trim();
            return string.IsNullOrEmpty(host) ? null : o.BaseUrl(host);
        }

        void OpenWebUi()
        {
            string url = CurrentBaseUrl();
            if (url == null) { MessageBox.Show("PIA is not connected, so the Web UI address is not known.", "PIA Port Tray"); return; }
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "PIA Port Tray"); }
        }

        void OpenLog()
        {
            Log.Write("Log opened.");
            try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "PIA Port Tray"); }
        }

        async void ManualRestart()
        {
            if (_busy) return;
            if (MessageBox.Show("Close qBittorrent and start it again?", "PIA Port Tray", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _busy = true;
            AppSettings s = _settings;
            string url = CurrentBaseUrl();
            string error = null;
            await Task.Run(() =>
            {
                QbtClient client = null;
                try
                {
                    if (url != null && !string.IsNullOrWhiteSpace(s.ApiKey)) client = new QbtClient(url, s.ApiKey, s.IgnoreCertificateErrors);
                    new WinQbtProcess(s.QbtExePath).Restart(client);
                    Log.Write("qBittorrent restarted from the menu.");
                }
                catch (Exception ex) { error = ex.Message; Log.Write("Restart failed: " + ex.Message); }
                finally { if (client != null) client.Dispose(); }
            });
            _busy = false;
            if (_exiting) return;
            if (error != null) MessageBox.Show(error, "PIA Port Tray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ScheduleIn(30);
        }

        void ShowSettings()
        {
            if (_openSettings != null) { _openSettings.Activate(); return; }
            using (var f = new SettingsForm(_settings, Autostart.IsEnabled()))
            {
                _openSettings = f;
                DialogResult result = f.ShowDialog();
                _openSettings = null;
                if (result != DialogResult.OK || _exiting) return;
                _settings = f.Result;
                try { _settings.Save(); }
                catch (Exception ex) { MessageBox.Show("Could not save the settings: " + ex.Message, "PIA Port Tray"); }
                try { Autostart.Set(f.StartWithWindows); }
                catch (Exception ex) { MessageBox.Show("Could not change the sign-in setting: " + ex.Message, "PIA Port Tray"); }
                Log.Write("Settings saved.");
                Rebuild();
                ScheduleIn(1);
            }
        }

        void Exit()
        {
            _exiting = true;
            _timer.Stop();
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            _tray.Visible = false;
            _tray.Dispose();
            Log.Write("PIA Port Tray closed.");
            if (_openSettings != null) _openSettings.Close();
            ExitThread();
        }

        // ---- icon ------------------------------------------------------------

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);

        /// <summary>Draws the tray icon: a coloured disc with a white "P". Colour shows the state.</summary>
        static Icon MakeIcon(Color color)
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (var brush = new SolidBrush(color))
                using (var font = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    g.Clear(Color.Transparent);
                    g.FillEllipse(brush, 1, 1, 30, 30);
                    g.DrawString("P", font, Brushes.White, new RectangleF(0, 1, 32, 32), fmt);
                }
                IntPtr h = bmp.GetHicon();
                try { using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone(); }
                finally { DestroyIcon(h); }
            }
        }
    }
}
