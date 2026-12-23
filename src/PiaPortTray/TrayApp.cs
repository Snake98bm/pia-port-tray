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
        bool _saved;               // settings have been saved at least once; until then nothing is changed anywhere
        readonly ToolStripMenuItem _miUpdate;
        readonly ToolStripMenuItem _miAutoUpdate;
        long _nextUpdateCheckTicks = DateTime.UtcNow.AddSeconds(45).Ticks;
        bool _updateBusy;
        bool _installing;
        string _installFailedFor;
        UpdateInfo _update;        // a newer version that was found
        string _balloonUrl;        // page to open when the current notification is clicked
        Level? _lastLevel;
        SettingsForm _openSettings;
        CertPolicy _cert = new CertPolicy();

        static string Version
        {
            get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        public TrayApp(bool afterUpdate = false)
        {
            _icoOk = MakeIcon(Color.FromArgb(46, 160, 67));
            _icoWarn = MakeIcon(Color.FromArgb(227, 160, 8));
            _icoError = MakeIcon(Color.FromArgb(207, 34, 46));
            _icoIdle = MakeIcon(Color.FromArgb(128, 128, 128));

            _settings = AppSettings.Load();
            bool firstRun = !System.IO.File.Exists(AppSettings.FilePath);
            _saved = !firstRun;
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
            _miUpdate = new ToolStripMenuItem("Check for updates", null, (s, e) => UpdateMenuClicked());
            menu.Items.Add(_miUpdate);
            _miAutoUpdate = new ToolStripMenuItem("Update automatically", null, (s, e) => ToggleAutoUpdate());
            menu.Items.Add(_miAutoUpdate);
            menu.Items.Add(new ToolStripMenuItem("Open GitHub page", null, (s, e) => OpenPage(UpdateCheck.RepoPage)));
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
            _tray.BalloonTipClicked += (s, e) => { if (_balloonUrl != null) OpenPage(_balloonUrl); };

            // The program was moved (the file the sign-in entry names is gone): point the entry at this copy.
            // An entry for another copy that still exists is left alone.
            try { if (Autostart.PointsAtMissingFile()) Autostart.Repoint(); } catch { }

            Log.Write("PIA Port Tray " + Version + (afterUpdate ? " started after an update." : " started."));
            if (afterUpdate && _settings.NotifyOnChange)
                _tray.ShowBalloonTip(5000, "PIA Port Tray", "Updated to version " + Version + ".", ToolTipIcon.Info);
            Rebuild();
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            _timer.Tick += (s, e) => OnTick();
            _timer.Start();

            if (!Ready)
            {
                // First run (or no key): show Settings. A key found in qBittorrent's own settings is already filled in,
                // but no check runs, and so nothing in qBittorrent is touched, until Save has been pressed once.
                SetStatus(Level.Warn, _saved ? "No API key yet. Open Settings." : "Not set up yet. Open Settings and press Save.");
                var first = new System.Windows.Forms.Timer { Interval = 300 };
                first.Tick += (s, e) => { first.Stop(); first.Dispose(); ShowSettings(); };
                first.Start();
            }
            else ScheduleIn(2);
        }

        // ---- checking ----------------------------------------------------

        /// <summary>True when checks may run: there is an API key and the settings have been saved at least once.</summary>
        bool Ready { get { return _saved && !string.IsNullOrWhiteSpace(_settings.ApiKey); } }

        void Rebuild()
        {
            AppSettings s = _settings;
            SyncOptions o = s.ToSyncOptions();
            CertPolicy cert = new CertPolicy { AcceptSelfSigned = s.IgnoreCertificateErrors, Pinned = s.CertPin ?? "", ExpectedFromQbt = QbtIniFile.ExpectedCertThumbprint };
            _cert = cert;
            _sync = new PortSync(o, new PiaCtl(s.PiactlPath), VpnAdapter.FindAddress,
                url => new QbtClient(url, o.ApiKey, cert),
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
            if (!_exiting && _settings.CheckForUpdates && DateTime.UtcNow.Ticks >= _nextUpdateCheckTicks) CheckForUpdate(false);
            if (_busy || _exiting) return;
            if (!Ready) return;
            if (DateTime.UtcNow.Ticks >= Interlocked.Read(ref _nextCheckTicks)) RunCheck();
        }

        async void RunCheck()
        {
            if (_busy || _exiting) return;
            if (!Ready) { ShowSettings(); return; }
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

        /// <summary>Remembers the self-signed certificate qBittorrent answered with (the first one seen, or the new
        /// one its settings point at), so that only that one is accepted from now on.</summary>
        void RememberCertificate()
        {
            string accepted = _cert.Accepted;
            if (accepted == null || string.Equals(accepted, _settings.CertPin, StringComparison.OrdinalIgnoreCase)) return;
            bool first = string.IsNullOrEmpty(_settings.CertPin);
            _settings.CertPin = accepted;
            _cert.Pinned = accepted;
            try { _settings.Save(); } catch (Exception ex) { Log.Write("Could not save the settings: " + ex.Message); }
            Log.Write(first ? "qBittorrent's certificate is remembered. Only this one is accepted from now on."
                            : "qBittorrent has a new certificate (the one its settings name). It is remembered now.");
        }

        void Show(CheckResult r)
        {
            if (_saved) RememberCertificate();
            if (r.KeyRefused && AdoptNewKey()) return;
            SetStatus(r.Level, r.Summary);
            _miPorts.Text = "PIA port: " + (r.PiaPort.HasValue ? r.PiaPort.Value.ToString() : "none")
                            + "    qBittorrent port: " + (r.QbtPort.HasValue ? r.QbtPort.Value.ToString() : "unknown")
                            + (r.DhtNodes.HasValue ? "    DHT nodes: " + r.DhtNodes.Value : "");

            bool newProblem = r.Level == Level.Error && _lastLevel != Level.Error;
            if (_settings.NotifyOnChange && (r.PortChanged || r.Restarted || newProblem))
            {
                _balloonUrl = null;
                _tray.ShowBalloonTip(5000, "PIA Port Tray", r.Summary, r.Level == Level.Error ? ToolTipIcon.Error : ToolTipIcon.Info);
            }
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
            _miAutoUpdate.Checked = _settings.CheckForUpdates && _settings.AutoInstallUpdates;
            if (!Ready) { _miNext.Text = _saved ? "Next check: after an API key is set" : "Next check: after Save is pressed in Settings"; return; }
            var next = new DateTime(Interlocked.Read(ref _nextCheckTicks), DateTimeKind.Utc).ToLocalTime();
            _miNext.Text = _busy ? "Checking now" : "Next check: " + next.ToShortTimeString();
        }

        // ---- updates -------------------------------------------------------

        /// <summary>The tray tick: on = check once a day and install by itself. Off = no daily check
        /// ("Check for updates" in the menu still works by hand).</summary>
        void ToggleAutoUpdate()
        {
            bool on = !(_settings.CheckForUpdates && _settings.AutoInstallUpdates);
            _settings.CheckForUpdates = on;
            _settings.AutoInstallUpdates = on;
            try { _settings.Save(); }
            catch (Exception ex) { MessageBox.Show("Could not save the settings: " + ex.Message, "PIA Port Tray"); }
            if (_openSettings != null) _openSettings.ShowUpdateChoice(on, on); // or its Save would put the old choice back
            Log.Write("Automatic updates switched " + (on ? "on." : "off."));
            if (on) { _installFailedFor = null; _nextUpdateCheckTicks = DateTime.UtcNow.AddSeconds(5).Ticks; }
        }

        void UpdateMenuClicked()
        {
            if (_update == null) CheckForUpdate(true);
            else if (_update.ExeUrl != null) InstallUpdate(_update, true);
            else OpenPage(_update.PageUrl);
        }

        /// <summary>Downloads the new exe, checks it, swaps it in and restarts into it.</summary>
        async void InstallUpdate(UpdateInfo info, bool askedByUser)
        {
            if (_installing || _exiting) return;
            if (_openSettings != null)
            {
                // Installing restarts the program, which would close Settings and drop what was typed there.
                if (askedByUser) MessageBox.Show("Close the Settings window first, then install the update.", "PIA Port Tray");
                else _nextUpdateCheckTicks = DateTime.UtcNow.AddMinutes(2).Ticks;
                return;
            }
            if (_busy && !askedByUser) { _nextUpdateCheckTicks = DateTime.UtcNow.AddMinutes(2).Ticks; return; }
            if (_busy) { if (askedByUser) MessageBox.Show("A check is running. Try again in a moment.", "PIA Port Tray"); return; }
            _installing = true;
            _busy = true; // no port check while the program file is being swapped
            string agent = "PiaPortTray/" + Version;
            string error = null;
            try { await Task.Run(() => SelfUpdate.DownloadAndSwap(info, agent)); }
            catch (Exception ex)
            {
                Exception inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                error = inner.Message;
            }
            _busy = false;
            _installing = false;
            if (_exiting) return;
            if (error != null)
            {
                Log.Write("Update to " + info.Version + " failed: " + error);
                _installFailedFor = info.Version; // do not retry by itself, the menu entry still works
                _balloonUrl = info.PageUrl;
                if (askedByUser) MessageBox.Show("The update could not be installed: " + error, "PIA Port Tray", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                else _tray.ShowBalloonTip(10000, "PIA Port Tray " + info.Version + " is available",
                    "It could not be installed by itself (" + Shorten(error, 120) + "). Click here to open the download page.", ToolTipIcon.Warning);
                return;
            }
            Log.Write("Updated to " + info.Version + ". Restarting.");
            try { SelfUpdate.StartNew(); }
            catch (Exception ex) { Log.Write("Could not start the new version: " + ex.Message); }
            Exit();
        }

        /// <summary>Asks GitHub for the newest release. Only tells, with a link: nothing is downloaded or installed.</summary>
        async void CheckForUpdate(bool askedByUser)
        {
            if (_updateBusy) return;
            _updateBusy = true;
            _nextUpdateCheckTicks = DateTime.UtcNow.AddHours(24).Ticks;
            Version mine = Assembly.GetExecutingAssembly().GetName().Version;
            UpdateInfo found = null;
            string problem = null;
            try
            {
                found = await Task.Run(() =>
                {
                    using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) })
                    {
                        http.DefaultRequestHeaders.UserAgent.ParseAdd("PiaPortTray/" + Version);
                        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                        using (var resp = http.GetAsync(UpdateCheck.LatestApi).GetAwaiter().GetResult())
                        {
                            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no release published yet
                            resp.EnsureSuccessStatusCode();
                            return UpdateCheck.NewerThan(mine, resp.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                Exception inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                problem = inner.Message;
                Log.Write("Update check failed: " + problem);
            }
            _updateBusy = false;
            if (_exiting) return;

            if (found != null)
            {
                bool isNews = _update == null || _update.Version != found.Version;
                _update = found;
                bool canInstall = found.ExeUrl != null;
                _miUpdate.Text = "Version " + found.Version + " is available (" + (canInstall ? "install now" : "open download page") + ")";
                if (isNews) Log.Write("Version " + found.Version + " is available: " + found.PageUrl);
                if (canInstall && !askedByUser && _settings.AutoInstallUpdates && _installFailedFor != found.Version)
                {
                    InstallUpdate(found, false);
                }
                else if (isNews || askedByUser)
                {
                    _balloonUrl = found.PageUrl;
                    _tray.ShowBalloonTip(10000, "PIA Port Tray " + found.Version + " is available",
                        "You have " + Version + ". " + (canInstall ? "Use \"install now\" in the tray menu, or click here for the download page." : "Click here to open the download page."), ToolTipIcon.Info);
                }
            }
            else if (askedByUser)
            {
                MessageBox.Show(problem != null ? "Could not check for updates: " + problem : "You have the newest version (" + Version + ").",
                    "PIA Port Tray", MessageBoxButtons.OK, problem != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            }
        }

        static void OpenPage(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "PIA Port Tray"); }
        }

        // ---- menu actions --------------------------------------------------

        void ToggleAutostart()
        {
            try
            {
                bool on = !Autostart.IsEnabled();
                Autostart.Set(on);
                if (_openSettings != null) _openSettings.ShowAutostart(on);
            }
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
            if (!_saved) { ShowSettings(); return; }
            if (MessageBox.Show("Close qBittorrent and start it again?", "PIA Port Tray", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _busy = true;
            AppSettings s = _settings;
            CertPolicy cert = _cert;
            string url = CurrentBaseUrl();
            string error = null;
            QbtStillOpenException stillOpen = null;
            Func<bool, Task> restart = force => Task.Run(() =>
            {
                QbtClient client = null;
                error = null;
                stillOpen = null;
                try
                {
                    if (url != null && !string.IsNullOrWhiteSpace(s.ApiKey))
                    {
                        try { client = new QbtClient(url, s.ApiKey, cert); } catch (QbtException) { /* cannot ask it; handled as "not asked" */ }
                    }
                    new WinQbtProcess(s.QbtExePath).Restart(client, force);
                    Log.Write("qBittorrent restarted from the menu" + (force ? " (force-closed if it did not close by itself)." : "."));
                }
                catch (QbtStillOpenException ex) { stillOpen = ex; }
                catch (Exception ex) { error = ex.Message; Log.Write("Restart failed: " + ex.Message); }
                finally { if (client != null) client.Dispose(); }
            });
            // First the gentle way only: qBittorrent is asked to close and given a minute. It is force-closed
            // only after a second, separate yes.
            await restart(false);
            if (stillOpen != null && !_exiting)
            {
                string why = stillOpen.Asked ? "qBittorrent was asked to close but is still open after a minute."
                                             : "qBittorrent could not be asked to close (its Web UI did not answer).";
                Log.Write(why + " Nothing was force-closed.");
                if (MessageBox.Show(why + "\n\nForce-close it and start it again? Recent changes it has not saved yet can be lost.",
                        "PIA Port Tray", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    await restart(true);
            }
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
                try { _settings.Save(); _saved = true; }
                catch (Exception ex) { MessageBox.Show("Could not save the settings: " + ex.Message, "PIA Port Tray"); }
                // Only when the tick was changed: a Save for another reason must not repoint the sign-in entry
                // at this copy or undo what Task Manager says.
                if (f.StartWithWindowsChanged)
                {
                    try { Autostart.Set(f.StartWithWindows); }
                    catch (Exception ex) { MessageBox.Show("Could not change the sign-in setting: " + ex.Message, "PIA Port Tray"); }
                }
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
