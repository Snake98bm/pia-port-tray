using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using PiaPortTray.Core;

namespace PiaPortTray
{
    public sealed class SettingsForm : Form
    {
        readonly TextBox _host = new TextBox { Width = 260 };
        readonly NumericUpDown _port = new NumericUpDown { Minimum = 1, Maximum = 65535, Width = 80 };
        readonly CheckBox _https = new CheckBox { Text = "Use HTTPS", AutoSize = true };
        readonly CheckBox _autoFind = new CheckBox { Text = "If that fails, try HTTP or HTTPS and this PC's other addresses", AutoSize = true };
        readonly CheckBox _readOnStart = new CheckBox { Text = "Read these from qBittorrent every time this program starts", AutoSize = true };
        readonly Button _readQbt = new Button { Text = "Read from qBittorrent", AutoSize = true };
        readonly CheckBox _ignoreCert = new CheckBox { Text = "Accept a self-signed certificate", AutoSize = true };
        readonly TextBox _apiKey = new TextBox { Width = 260, UseSystemPasswordChar = true };
        readonly CheckBox _showKey = new CheckBox { Text = "Show", AutoSize = true };
        readonly TextBox _piactl = new TextBox { Width = 260 };
        readonly TextBox _qbtExe = new TextBox { Width = 260 };
        readonly NumericUpDown _interval = new NumericUpDown { Minimum = 30, Maximum = 86400, Width = 80 };
        readonly CheckBox _restartDht = new CheckBox { Text = "Restart qBittorrent when it has 0 DHT nodes", AutoSize = true };
        readonly CheckBox _updates = new CheckBox { Text = "Check GitHub for a new version once a day", AutoSize = true };
        readonly CheckBox _autoInstall = new CheckBox { Text = "Install a new version by itself (otherwise only tell me)", AutoSize = true };
        readonly CheckBox _notify = new CheckBox { Text = "Show a notification when the port changes or something fails", AutoSize = true };
        readonly CheckBox _autostart = new CheckBox { Text = "Start when I sign in to Windows", AutoSize = true };
        readonly Label _testResult = new Label { AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(3, 8, 3, 8) };
        readonly Button _test = new Button { Text = "Test", AutoSize = true };

        readonly AppSettings _opened;   // the settings as they were when the window opened
        readonly bool _autostartAtOpen;
        string _pinFromTest;            // the certificate the last successful Test accepted

        public AppSettings Result { get; private set; }
        public bool StartWithWindows { get { return _autostart.Checked; } }
        /// <summary>True when the sign-in tick was changed in this window (by hand or from the tray menu).</summary>
        public bool StartWithWindowsChanged { get { return _autostart.Checked != _autostartAtOpen; } }

        /// <summary>The tray menu changed these while the window is open: show it here too, so Save does not undo it.</summary>
        public void ShowUpdateChoice(bool check, bool install) { _updates.Checked = check; _autoInstall.Checked = install; }
        public void ShowAutostart(bool on) { _autostart.Checked = on; }

        public SettingsForm(AppSettings s, bool autostartOn)
        {
            _opened = s;
            _autostartAtOpen = autostartOn;
            Text = "PIA Port Tray settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var grid = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
            int row = 0;
            Action<string, Control, Control> add = (label, control, extra) =>
            {
                if (label != null)
                    grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 3) }, 0, row);
                grid.Controls.Add(control, 1, row);
                if (extra != null) grid.Controls.Add(extra, 2, row);
                else grid.SetColumnSpan(control, 2);
                row++;
            };
            Func<string, Label> note = text => new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(440, 0), Margin = new Padding(3, 0, 3, 8) };

            var browsePia = new Button { Text = "Browse...", AutoSize = true };
            browsePia.Click += (a, b) => Browse(_piactl, "piactl.exe|piactl.exe|Programs|*.exe");
            var browseQbt = new Button { Text = "Browse...", AutoSize = true };
            browseQbt.Click += (a, b) => Browse(_qbtExe, "qbittorrent.exe|qbittorrent.exe|Programs|*.exe");

            add(null, _readQbt, null);
            add(null, note("Fills in the Web UI port, HTTP or HTTPS, address, API key and program location from qBittorrent's own settings on this PC."), null);
            add(null, _readOnStart, null);
            add("qBittorrent address", _host, null);
            add(null, note("Leave as \"auto\" to use the PIA adapter's own address. Or type an address such as 127.0.0.1."), null);
            add("Web UI port", _port, null);
            add(null, _https, null);
            add(null, _ignoreCert, null);
            add(null, _autoFind, null);
            add("API key", _apiKey, _showKey);
            add(null, note("In qBittorrent 5.2 or newer: Options > WebUI > API Key > Generate. The key starts with qbt_. It is saved encrypted for your Windows account."), null);
            add("piactl program", _piactl, browsePia);
            add("qBittorrent program", _qbtExe, browseQbt);
            add(null, note("Only used to restart qBittorrent. Leave empty to find it automatically."), null);
            add("Check every (seconds)", _interval, null);
            add(null, _restartDht, null);
            add(null, _notify, null);
            add(null, _updates, null);
            add(null, _autoInstall, null);
            add(null, _autostart, null);
            add(null, _test, null);
            add(null, _testResult, null);

            var ok = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.None };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            grid.Controls.Add(buttons, 0, row);
            grid.SetColumnSpan(buttons, 3);
            Controls.Add(grid);
            AcceptButton = ok;
            CancelButton = cancel;

            _host.Text = s.Host;
            _port.Value = Math.Max(1, Math.Min(65535, s.Port));
            _https.Checked = s.UseHttps;
            _ignoreCert.Checked = s.IgnoreCertificateErrors;
            _apiKey.Text = s.ApiKey;
            _piactl.Text = s.PiactlPath;
            _qbtExe.Text = s.QbtExePath;
            _interval.Value = Math.Max(30, Math.Min(86400, s.CheckSeconds));
            _restartDht.Checked = s.RestartOnNoDht;
            _notify.Checked = s.NotifyOnChange;
            _updates.Checked = s.CheckForUpdates;
            _autoInstall.Checked = s.AutoInstallUpdates;
            _autoInstall.Enabled = _updates.Checked;
            _updates.CheckedChanged += (a, b) => _autoInstall.Enabled = _updates.Checked;
            _autoFind.Checked = s.AutoFind;
            _readOnStart.Checked = s.ReadQbtOnStart;
            _readQbt.Click += (a, b) => ReadFromQbt();
            _autostart.Checked = autostartOn;

            _https.CheckedChanged += (a, b) => _ignoreCert.Enabled = _https.Checked;
            _ignoreCert.Enabled = _https.Checked;
            _showKey.CheckedChanged += (a, b) => _apiKey.UseSystemPasswordChar = !_showKey.Checked;
            _test.Click += (a, b) => RunTest();
            ok.Click += (a, b) => { Result = Read(); DialogResult = DialogResult.OK; Close(); };
        }

        void Browse(TextBox target, string filter)
        {
            using (var d = new OpenFileDialog { Filter = filter, CheckFileExists = true })
            {
                try { if (target.Text.Trim().Length > 0) d.InitialDirectory = System.IO.Path.GetDirectoryName(target.Text.Trim()); } catch { }
                if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.FileName;
            }
        }

        AppSettings Read()
        {
            string host = _host.Text.Trim().Length == 0 ? "auto" : _host.Text.Trim();
            // The remembered certificate belongs to one address and port. A successful Test sets a new one.
            bool sameServer = string.Equals(host, _opened.Host, StringComparison.OrdinalIgnoreCase) && (int)_port.Value == _opened.Port;
            return new AppSettings
            {
                CertPin = _pinFromTest ?? (sameServer ? _opened.CertPin : ""),
                Host = _host.Text.Trim().Length == 0 ? "auto" : _host.Text.Trim(),
                Port = (int)_port.Value,
                UseHttps = _https.Checked,
                IgnoreCertificateErrors = _ignoreCert.Checked,
                ApiKey = _apiKey.Text.Trim(),
                PiactlPath = _piactl.Text.Trim(),
                QbtExePath = _qbtExe.Text.Trim(),
                CheckSeconds = (int)_interval.Value,
                RestartOnNoDht = _restartDht.Checked,
                NotifyOnChange = _notify.Checked,
                CheckForUpdates = _updates.Checked,
                AutoInstallUpdates = _autoInstall.Checked,
                AutoFind = _autoFind.Checked,
                ReadQbtOnStart = _readOnStart.Checked
            };
        }

        void ReadFromQbt()
        {
            QbtIni ini = QbtIniFile.Read();
            _testResult.ForeColor = SystemColors.ControlText;
            string exe = WinQbtProcess.FindExe();
            if (exe != null) _qbtExe.Text = exe;
            if (File.Exists(PiaCtl.DefaultPath) && !File.Exists(_piactl.Text.Trim())) _piactl.Text = PiaCtl.DefaultPath;
            if (ini == null) { _testResult.Text = "qBittorrent's settings file was not found at " + QbtIniFile.FilePath + "."; return; }
            if (ini.Port.HasValue) _port.Value = ini.Port.Value;
            if (ini.Https.HasValue) _https.Checked = ini.Https.Value;
            string bound = ini.SpecificAddress;
            if (bound != null) _host.Text = bound;
            if (ini.ApiKey != null) _apiKey.Text = ini.ApiKey;
            _testResult.Text = "qBittorrent's settings say: Web UI " + (ini.Enabled == false ? "is switched OFF, " : "")
                + "port " + (ini.Port.HasValue ? ini.Port.Value.ToString() : "not set (default 8080)")
                + ", " + (ini.Https == true ? "HTTPS" : "HTTP")
                + ", address " + (bound ?? "any (so \"auto\" is fine)") + ". "
                + (ini.ApiKey != null ? "API key found. " : "No API key there yet: in qBittorrent use Options > WebUI > API Key > Generate, then press this again. ")
                + (exe != null ? "Program: " + exe + ". " : "The qBittorrent program was not found. ")
                + "Filled in above. Press Test.";
        }

        async void RunTest()
        {
            AppSettings s = Read();
            _test.Enabled = false;
            _testResult.ForeColor = SystemColors.ControlText;
            _testResult.Text = "Testing...";
            string text;
            bool good;
            try
            {
                // Test is the user looking for themselves: whatever certificate answers now is taken, and Save remembers it.
                var cert = new CertPolicy { AcceptSelfSigned = s.IgnoreCertificateErrors };
                Tuple<bool, string, bool?> r = await Task.Run(() => Probe(s, cert));
                good = r.Item1; text = r.Item2;
                if (good && cert.Accepted != null) _pinFromTest = cert.Accepted;
                if (r.Item3.HasValue && !IsDisposed) _https.Checked = r.Item3.Value;
            }
            catch (Exception ex) { good = false; text = ex.Message; }
            if (IsDisposed) return;
            _testResult.ForeColor = good ? Color.FromArgb(26, 127, 55) : Color.FromArgb(207, 34, 46);
            _testResult.Text = text;
            _test.Enabled = true;
        }

        /// <summary>Reads everything a check reads but changes nothing in qBittorrent.
        /// The third value is set when the working connection is HTTP while HTTPS was ticked, or the other way round.</summary>
        static Tuple<bool, string, bool?> Probe(AppSettings s, CertPolicy cert)
        {
            SyncOptions o = s.ToSyncOptions();
            string host = o.HostIsAuto ? VpnAdapter.FindAddress() : o.Host.Trim();
            if (string.IsNullOrEmpty(host)) return Tuple.Create(false, "PIA is not connected (no VPN adapter address).", (bool?)null);

            string pia;
            try
            {
                PortReading reading = new PiaCtl(s.PiactlPath).GetForwardedPort();
                pia = reading.Port.HasValue ? "PIA port " + reading.Port.Value : "PIA has no forwarded port (" + reading.State + ")";
            }
            catch (Exception ex) { return Tuple.Create(false, "Could not run piactl: " + ex.Message, (bool?)null); }

            try
            {
                Connected c = QbtConnector.Connect(o, PortSync.Hosts(o, host, QbtIniFile.BoundAddress),
                    url => new QbtClient(url, s.ApiKey, cert), null, null);
                using ((IDisposable)c.Client)
                {
                    Dictionary<string, object> info = c.Client.GetTransferInfo();
                    bool schemeDiffers = c.Https != o.UseHttps;
                    string text = "Works. " + pia + ". qBittorrent at " + c.Url + " listens on port "
                        + MiniJson.GetLong(c.Preferences, "listen_port") + ", DHT nodes: " + MiniJson.GetLong(info, "dht_nodes") + ".";
                    if (schemeDiffers) text += " It answers " + (c.Https ? "HTTPS" : "plain HTTP") + ", so the \"Use HTTPS\" box was changed to match. Press Save.";
                    else if (c.Url != o.BaseUrl(host)) text += " The address as set did not answer, this one was found automatically.";
                    return Tuple.Create(true, text, schemeDiffers ? (bool?)c.Https : null);
                }
            }
            catch (QbtException ex) { return Tuple.Create(false, pia + ". " + ex.Message, (bool?)null); }
        }
    }
}
