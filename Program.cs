using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Reza PC Bridge")]
[assembly: AssemblyDescription("Local PC monitor and bridge for Reza.")]
[assembly: AssemblyCompany("Samdsr0971")]
[assembly: AssemblyProduct("Reza PC Bridge")]
[assembly: AssemblyVersion("1.2.9.0")]
[assembly: AssemblyFileVersion("1.2.9.0")]

namespace RezaPcBridge
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            // Built with the old csc.exe (no target-framework attribute), so .NET
            // defaults to TLS 1.0, which Supabase refuses. Force TLS 1.2 (3072)
            // + 1.1 (768) + 1.0; numeric values because the old reference
            // assemblies may not name Tls12.
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 768 | 192); } catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    class MainForm : Form
    {
        Label cpuValue, ramValue, gpuValue, diskValue, netValue, statusLabel;
        ProgressBar cpuBar, ramBar;
        ListView processList;
        TextBox commandBox, outputBox, logBox;
        CheckBox startCheck, allowCommandsCheck, relayCheck;
        ComboBox profileBox;
        TextBox relayBox;
        // TODO: paste the deployed Cloudflare relay URL here, e.g.
        // "https://reza-bridge-relay.<account>.workers.dev"
        // (printed by `npx wrangler deploy` in relay/cloudflare).
        // Empty on purpose until then: relay stays off and only
        // direct/Tailscale mode works, instead of polling a guessed URL.
        const string DefaultRelayUrl = "https://reza-bridge-relay.asra09169148985.workers.dev";
        Label idLabel, sessionLabel;
        string bridgeId = "";
        bool sessionAccepted;
        volatile bool relayRunning;
        Button connectButton;
        Button copyCodeButton, copyIdButton;
        Label connectLabel, copiedLabel;
        System.Windows.Forms.Timer copiedTimer;
        HttpListener listener;
        string connectCode = "";
        bool connected;
        System.Windows.Forms.Timer timer;
        PerformanceCounter cpuCounter;
        string cpuName = "Unknown CPU";
        string gpuName = "Unknown GPU";
        float lastCpu;

        Color back = Color.FromArgb(11, 11, 16);
        Color card = Color.FromArgb(23, 23, 31);
        Color accent = Color.FromArgb(212, 175, 55);
        Color ready = Color.FromArgb(57, 255, 136);
        Color text = Color.FromArgb(245, 242, 235);
        Color muted = Color.FromArgb(168, 162, 158);
        Label heroIdLabel;
        System.Collections.Generic.Dictionary<Control, Rectangle> baseBounds = new System.Collections.Generic.Dictionary<Control, Rectangle>();
        System.Collections.Generic.Dictionary<Control, float> baseFonts = new System.Collections.Generic.Dictionary<Control, float>();
        System.Collections.Generic.Dictionary<ColumnHeader, int> baseColumns = new System.Collections.Generic.Dictionary<ColumnHeader, int>();
        int designW, designH;

        public MainForm()
        {
            Text = "Reza PC Bridge  v1.2.9";
            Width = 1040; Height = 1100;
            MinimumSize = new Size(760, 820);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = back; ForeColor = text;
            Font = new Font("Segoe UI", 10f);
            Icon = MakeIcon();

            cpuName = QueryFirst("SELECT Name FROM Win32_Processor", "Name", cpuName);
            gpuName = QueryFirst("SELECT Name FROM Win32_VideoController", "Name", gpuName);
            try { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpuCounter.NextValue(); } catch { }

            bridgeId = PermanentId();
            BuildLayout();
            designW = ClientSize.Width; designH = ClientSize.Height;
            CaptureLayout(this);
            Resize += delegate { ApplyScale(); };
            Log("Reza PC Bridge v1.2.9 started on " + Environment.MachineName + " IP " + LocalIp());
            RefreshAll();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { RefreshAll(); };
            timer.Start();
            FormClosing += delegate { StopConnect(); };
        }

        Icon MakeIcon()
        {
            Bitmap bmp = new Bitmap(64, 64);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(11, 11, 16)))
                    g.FillEllipse(b, 2, 2, 60, 60);
                using (Pen ring = new Pen(accent, 3))
                    g.DrawEllipse(ring, 3, 3, 58, 58);
                using (Pen p = new Pen(accent, 5))
                {
                    g.DrawArc(p, 12, 18, 40, 34, 180, 180);
                    g.DrawLine(p, 12, 44, 52, 44);
                }
                using (SolidBrush b = new SolidBrush(ready))
                {
                    g.FillEllipse(b, 9, 41, 7, 7);
                    g.FillEllipse(b, 48, 41, 7, 7);
                }
                using (SolidBrush b = new SolidBrush(accent))
                    g.FillEllipse(b, 28, 15, 8, 8);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        Label AddLabel(Control parent, string value, int x, int y, int w, float size, bool bold, Color color)
        {
            Label l = new Label();
            l.Text = value; l.Location = new Point(x, y); l.Size = new Size(w, size > 18 ? 44 : 30); l.AutoEllipsis = false;
            l.Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.ForeColor = color; l.BackColor = Color.Transparent;
            parent.Controls.Add(l);
            return l;
        }

        Panel AddCard(string title, int x, int y, int w, int h)
        {
            Panel p = new Panel();
            p.Location = new Point(x, y); p.Size = new Size(w, h); p.BackColor = card;
            p.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Color.FromArgb(120, 95, 30), 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            Controls.Add(p);
            AddLabel(p, title, 16, 10, w - 32, 10, true, accent);
            return p;
        }

        Button AddButton(Control parent, string value, int x, int y, int w, EventHandler click)
        {
            Button b = new Button();
            b.Text = value; b.Location = new Point(x, y); b.Size = new Size(w, 38);
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Color.FromArgb(120, 95, 30);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 48, 20);
            b.BackColor = Color.FromArgb(28, 28, 36); b.ForeColor = text;
            b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            b.Click += click;
            parent.Controls.Add(b);
            return b;
        }

        void BuildLayout()
        {
            AddLabel(this, "◆ Reza PC Bridge", 28, 16, 460, 25, true, accent);
            AddLabel(this, "Black Gold  •  visible window  •  ID + code only, no address to give", 30, 58, 640, 10, false, muted);
            statusLabel = AddLabel(this, "Ready", 736, 28, 260, 10, true, ready);
            statusLabel.TextAlign = ContentAlignment.MiddleRight;

            // AnyDesk-style hero: your ID big in the middle, code under it,
            // one gold Connect button. No remote-address field anywhere.
            Panel hero = AddCard("", 28, 92, 968, 212);
            Label heroTitle = AddLabel(hero, "YOUR BRIDGE ID", 284, 14, 400, 10, true, muted);
            heroTitle.TextAlign = ContentAlignment.MiddleCenter;
            heroIdLabel = AddLabel(hero, bridgeId, 184, 38, 600, 30, true, accent);
            heroIdLabel.Height = 52; heroIdLabel.TextAlign = ContentAlignment.MiddleCenter;
            connectLabel = AddLabel(hero, "Code:  - - - - - -    press Connect", 184, 96, 600, 15, true, text);
            connectLabel.Height = 32; connectLabel.TextAlign = ContentAlignment.MiddleCenter;
            // One click copies the ID / code, so Reza never has to screenshot
            // the window just to send them. Clicking the ID or the code
            // itself copies too.
            copyIdButton = AddButton(hero, "Copy ID", 806, 44, 132, delegate { CopyText(bridgeId); });
            copyCodeButton = AddButton(hero, "Copy Code", 806, 94, 132, delegate { CopyText(connectCode); });
            copyCodeButton.Enabled = false;
            copiedLabel = AddLabel(hero, "Copied", 806, 136, 132, 11, true, ready);
            copiedLabel.TextAlign = ContentAlignment.MiddleCenter;
            copiedLabel.Visible = false;
            heroIdLabel.Cursor = Cursors.Hand;
            heroIdLabel.Click += delegate { CopyText(bridgeId); };
            connectLabel.Cursor = Cursors.Hand;
            connectLabel.Click += delegate { CopyText(connectCode); };
            sessionLabel = AddLabel(hero, "● Ready to connect", 284, 130, 400, 11, true, ready);
            sessionLabel.TextAlign = ContentAlignment.MiddleCenter;
            connectButton = AddButton(hero, "Connect", 364, 158, 240, delegate { ToggleConnect(); });
            connectButton.Height = 42;
            connectButton.BackColor = accent; connectButton.ForeColor = Color.Black;
            connectButton.Font = new Font("Segoe UI", 13f, FontStyle.Bold);
            connectButton.FlatAppearance.BorderColor = accent;
            connectButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 197, 90);
            allowCommandsCheck = new CheckBox(); allowCommandsCheck.Visible = false; hero.Controls.Add(allowCommandsCheck);
            idLabel = AddLabel(hero, "Profile", 16, 162, 60, 10, true, muted);
            profileBox = new ComboBox(); profileBox.Location = new Point(78, 160); profileBox.Size = new Size(120, 30);
            profileBox.DropDownStyle = ComboBoxStyle.DropDownList; profileBox.FlatStyle = FlatStyle.Flat;
            profileBox.BackColor = Color.FromArgb(13, 13, 18); profileBox.ForeColor = text;
            profileBox.Items.AddRange(new object[]{"View","Control","Files","Full"}); profileBox.SelectedIndex = 0; { string _sp=RegGet("Profile"); int _si=profileBox.Items.IndexOf(_sp); if(_si>=0) profileBox.SelectedIndex=_si; } profileBox.SelectedIndexChanged += delegate { RegSet("Profile", profileBox.SelectedItem.ToString()); };
            hero.Controls.Add(profileBox);
            relayCheck = new CheckBox(); relayCheck.Text = "Relay (works with NordVPN)";
            relayCheck.Location = new Point(640, 166); relayCheck.Size = new Size(300, 24);
            relayCheck.ForeColor = text; relayCheck.BackColor = Color.Transparent; relayCheck.Checked = true;
            hero.Controls.Add(relayCheck);
            relayBox = new TextBox(); relayBox.Visible = false;
            relayBox.Text = DefaultRelayUrl;
            hero.Controls.Add(relayBox);

            Panel cpu = AddCard("CPU", 28, 320, 472, 118);
            cpuValue = AddLabel(cpu, cpuName, 16, 36, 440, 11, true, text); cpuValue.Height = 44;
            cpuBar = new ProgressBar(); cpuBar.Location = new Point(16, 86); cpuBar.Size = new Size(440, 16);
            cpuBar.Style = ProgressBarStyle.Continuous; cpuBar.ForeColor = accent; cpuBar.BackColor = Color.FromArgb(13, 13, 18);
            cpu.Controls.Add(cpuBar);

            Panel ram = AddCard("MEMORY", 524, 320, 472, 118);
            ramValue = AddLabel(ram, "-", 16, 38, 440, 11, true, text);
            ramBar = new ProgressBar(); ramBar.Location = new Point(16, 86); ramBar.Size = new Size(440, 16);
            ramBar.Style = ProgressBarStyle.Continuous; ramBar.ForeColor = accent; ramBar.BackColor = Color.FromArgb(13, 13, 18);
            ram.Controls.Add(ramBar);

            Panel gpu = AddCard("GPU / DISK / NETWORK", 28, 454, 472, 138);
            gpuValue = AddLabel(gpu, gpuName, 16, 40, 440, 10, false, text);
            diskValue = AddLabel(gpu, "-", 16, 72, 440, 10, false, text);
            netValue = AddLabel(gpu, "-", 16, 104, 440, 10, false, text);

            Panel proc = AddCard("TOP PROCESSES", 524, 454, 472, 138);
            processList = new ListView();
            processList.Location = new Point(12, 38); processList.Size = new Size(448, 90);
            processList.View = View.Details; processList.FullRowSelect = true;
            processList.BackColor = card; processList.ForeColor = text; processList.BorderStyle = BorderStyle.None;
            processList.Columns.Add("Process", 260); processList.Columns.Add("RAM", 95); processList.Columns.Add("PID", 75);
            proc.Controls.Add(processList);

            Panel tools = AddCard("TOOLS", 28, 608, 968, 72);
            AddButton(tools, "Screenshot PNG", 16, 28, 170, delegate { TakeScreenshot(); });
            AddButton(tools, "Open File Info", 198, 28, 170, delegate { PickFile(); });
            AddButton(tools, "Open Folder Info", 380, 28, 180, delegate { PickFolder(); });
            AddButton(tools, "Export Report", 572, 28, 170, delegate { ExportReport(); });
            startCheck = new CheckBox();
            startCheck.Text = "Start with Windows";
            startCheck.Location = new Point(760, 28); startCheck.Size = new Size(200, 24); AddButton(tools, "Revoke pairing", 760, 52, 170, delegate { RevokePairing(); });
            startCheck.ForeColor = text; startCheck.BackColor = Color.Transparent;
            startCheck.Checked = IsAutoStartOn();
            startCheck.CheckedChanged += delegate { SetAutoStart(startCheck.Checked); };
            tools.Controls.Add(startCheck); if(RegGet("PairCode").Length>=8){ System.Windows.Forms.Timer _at=new System.Windows.Forms.Timer(); _at.Interval=800; _at.Tick += delegate { _at.Stop(); if(!connected) ToggleConnect(); }; _at.Start(); }

            Panel cmd = AddCard("RUN A COMMAND YOURSELF", 28, 696, 968, 154);
            commandBox = new TextBox();
            commandBox.Location = new Point(16, 38); commandBox.Size = new Size(780, 34);
            commandBox.BackColor = Color.FromArgb(9, 9, 13); commandBox.ForeColor = text;
            commandBox.BorderStyle = BorderStyle.FixedSingle; commandBox.Font = new Font("Consolas", 11f);
            commandBox.KeyDown += delegate(object s2, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { RunCommand(); e.SuppressKeyPress = true; } };
            cmd.Controls.Add(commandBox);
            AddButton(cmd, "Run", 812, 36, 140, delegate { RunCommand(); });
            outputBox = new TextBox();
            outputBox.Location = new Point(16, 80); outputBox.Size = new Size(936, 60);
            outputBox.Multiline = true; outputBox.ReadOnly = true; outputBox.ScrollBars = ScrollBars.Vertical;
            outputBox.BackColor = Color.FromArgb(9, 9, 13); outputBox.ForeColor = Color.FromArgb(220, 205, 160);
            outputBox.BorderStyle = BorderStyle.FixedSingle; outputBox.Font = new Font("Consolas", 9.5f);
            outputBox.Text = "Press Connect above, then give Muse the ID and code. No address needed.";
            cmd.Controls.Add(outputBox);

            Panel logPanel = AddCard("LOG  -  Reza-PC-Bridge.log on Desktop", 28, 866, 968, 140);
            logBox = new TextBox();
            logBox.Location = new Point(16, 38); logBox.Size = new Size(760, 86);
            logBox.Multiline = true; logBox.ReadOnly = true; logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.FromArgb(9, 9, 13); logBox.ForeColor = Color.FromArgb(190, 230, 200);
            logBox.BorderStyle = BorderStyle.FixedSingle; logBox.Font = new Font("Consolas", 9f);
            logPanel.Controls.Add(logBox);
            AddButton(logPanel, "Open Log File", 792, 38, 160, delegate { OpenLogFile(); });
            AddButton(logPanel, "Clear Log View", 792, 84, 160, delegate { logBox.Clear(); });
        }

        void CopyText(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                outputBox.Text = "Press Connect first, then Copy Code copies the code.";
                return;
            }
            try
            {
                Clipboard.SetText(value);
                copiedLabel.Visible = true;
                if (copiedTimer != null) copiedTimer.Stop();
                copiedTimer = new System.Windows.Forms.Timer();
                copiedTimer.Interval = 1600;
                copiedTimer.Tick += delegate { copiedTimer.Stop(); copiedLabel.Visible = false; };
                copiedTimer.Start();
            }
            catch (Exception ex) { outputBox.Text = "Copy failed: " + ex.Message; }
        }

        // Responsive scaling: remember the design-time layout, then scale
        // every control (bounds + font) together when the window grows or
        // shrinks, so maximizing fills the screen instead of leaving the
        // menu small in the corner.
        void CaptureLayout(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                baseBounds[c] = c.Bounds;
                baseFonts[c] = c.Font.Size;
                ListView lv = c as ListView;
                if (lv != null)
                    foreach (ColumnHeader col in lv.Columns) baseColumns[col] = col.Width;
                CaptureLayout(c);
            }
        }

        void ApplyScale()
        {
            if (designW == 0 || designH == 0 || baseBounds.Count == 0) return;
            float s = Math.Min(ClientSize.Width / (float)designW, ClientSize.Height / (float)designH);
            if (s < 0.55f) s = 0.55f;
            if (s > 2.4f) s = 2.4f;
            int offX = (int)((ClientSize.Width - designW * s) / 2);
            int offY = (int)((ClientSize.Height - designH * s) / 2);
            SuspendLayout();
            ScaleControls(this, s, offX, offY, true);
            ResumeLayout();
        }

        void ScaleControls(Control parent, float s, int offX, int offY, bool top)
        {
            foreach (Control c in parent.Controls)
            {
                Rectangle b;
                if (baseBounds.TryGetValue(c, out b))
                {
                    c.Bounds = new Rectangle(
                        (int)(b.X * s) + (top ? offX : 0),
                        (int)(b.Y * s) + (top ? offY : 0),
                        Math.Max(1, (int)(b.Width * s)),
                        Math.Max(1, (int)(b.Height * s)));
                    float fs;
                    if (baseFonts.TryGetValue(c, out fs))
                        c.Font = new Font(c.Font.FontFamily, Math.Max(6f, fs * s), c.Font.Style);
                    ListView lv = c as ListView;
                    if (lv != null)
                        foreach (ColumnHeader col in lv.Columns)
                        {
                            int w;
                            if (baseColumns.TryGetValue(col, out w)) col.Width = Math.Max(10, (int)(w * s));
                        }
                }
                ScaleControls(c, s, 0, 0, false);
            }
        }

        string LogPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Reza-PC-Bridge.log");
        }

        readonly object logLock = new object();
        void Log(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
            lock (logLock)
            {
                try { File.AppendAllText(LogPath(), line + "\r\n", Encoding.UTF8); } catch { }
            }
            try
            {
                if (logBox == null) return;
                if (logBox.InvokeRequired)
                    logBox.BeginInvoke((MethodInvoker)delegate { logBox.AppendText(line + "\r\n"); });
                else
                    logBox.AppendText(line + "\r\n");
            }
            catch { }
        }

        void OpenLogFile()
        {
            try
            {
                if (!File.Exists(LogPath())) File.WriteAllText(LogPath(), "", Encoding.UTF8);
                Process.Start(LogPath());
                Log("Log file opened: " + LogPath());
            }
            catch (Exception ex) { Log("ERROR open log: " + ex.Message); }
        }

        string QueryFirst(string query, string field, string fallback)
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(query))
                    foreach (ManagementObject o in s.Get())
                        if (o[field] != null) return o[field].ToString().Trim();
            }
            catch { }
            return fallback;
        }

        string CpuTemperature()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature"))
                    foreach (ManagementObject o in s.Get())
                    {
                        double kelvin = Convert.ToDouble(o["CurrentTemperature"]) / 10.0;
                        double celsius = kelvin - 273.15;
                        if (celsius > 0 && celsius < 130) return celsius.ToString("0") + " °C";
                    }
            }
            catch { }
            return "temp n/a";
        }

        void RefreshAll()
        {
            try
            {
                if (cpuCounter != null) lastCpu = cpuCounter.NextValue();
                int cpuPct = Math.Max(0, Math.Min(100, (int)Math.Round(lastCpu)));
                cpuBar.Value = cpuPct;
                cpuValue.Text = cpuName + "\r\n" + cpuPct + "%  •  " + CpuTemperature();

                ulong total = 0, free = 0;
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize,FreePhysicalMemory FROM Win32_OperatingSystem"))
                    foreach (ManagementObject o in s.Get())
                    {
                        total = Convert.ToUInt64(o["TotalVisibleMemorySize"]) * 1024UL;
                        free = Convert.ToUInt64(o["FreePhysicalMemory"]) * 1024UL;
                    }
                if (total > 0)
                {
                    ulong used = total - free;
                    int pct = (int)(used * 100 / total);
                    ramBar.Value = Math.Max(0, Math.Min(100, pct));
                    ramValue.Text = Gb(used) + " / " + Gb(total) + " GB used  (" + pct + "%)";
                }

                gpuValue.Text = "GPU: " + gpuName;
                diskValue.Text = DiskText();
                netValue.Text = "IP: " + LocalIp() + "   •   " + Environment.MachineName;
                RefreshProcesses();
                statusLabel.Text = "Updated " + DateTime.Now.ToString("HH:mm:ss");
            }
            catch (Exception ex) { statusLabel.Text = ex.Message; }
        }

        string Gb(ulong bytes) { return (bytes / 1073741824.0).ToString("0.0"); }

        string DiskText()
        {
            List<string> parts = new List<string>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                double freeGb = d.AvailableFreeSpace / 1073741824.0;
                double totalGb = d.TotalSize / 1073741824.0;
                parts.Add(d.Name + " " + freeGb.ToString("0") + "/" + totalGb.ToString("0") + " GB free");
                if (parts.Count >= 3) break;
            }
            return parts.Count == 0 ? "Disk: n/a" : "Disk: " + string.Join("   ", parts.ToArray());
        }

        string LocalIp()
        {
            // Prefer the Tailscale address (100.64.0.0/10) so Muse can reach
            // this PC through the tailnet; fall back to the first LAN address.
            // The listener itself binds every interface (http://+:8765/).
            string fallback = null;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ip.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(ip.Address)) continue;
                        byte[] b = ip.Address.GetAddressBytes();
                        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
                            return ip.Address.ToString();
                        if (fallback == null) fallback = ip.Address.ToString();
                    }
                }
            }
            catch { }
            return fallback ?? "n/a";
        }

        void RefreshProcesses()
        {
            List<Process> list = new List<Process>(Process.GetProcesses());
            list.Sort(delegate(Process a, Process b)
            {
                long av = 0, bv = 0;
                try { av = a.WorkingSet64; } catch { }
                try { bv = b.WorkingSet64; } catch { }
                return bv.CompareTo(av);
            });
            processList.BeginUpdate();
            processList.Items.Clear();
            int shown = 0;
            foreach (Process p in list)
            {
                if (shown >= 6) break;
                try
                {
                    ListViewItem item = new ListViewItem(p.ProcessName);
                    item.SubItems.Add((p.WorkingSet64 / 1048576) + " MB");
                    item.SubItems.Add(p.Id.ToString());
                    processList.Items.Add(item);
                    shown++;
                }
                catch { }
            }
            processList.EndUpdate();
        }

        string DesktopFile(string name)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name);
        }

        void TakeScreenshot()
        {
            try
            {
                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                using (Bitmap bmp = new Bitmap(bounds.Width, bounds.Height))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                        g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    string path = DesktopFile("Reza-PC-Bridge-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    bmp.Save(path, ImageFormat.Png);
                    outputBox.Text = "Screenshot saved:\r\n" + path;
                }
            }
            catch (Exception ex) { outputBox.Text = "Screenshot failed: " + ex.Message; }
        }

        void PickFile()
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "Choose a file";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                FileInfo f = new FileInfo(dlg.FileName);
                outputBox.Text = "File: " + f.FullName + "\r\nSize: " + (f.Length / 1024.0).ToString("0.0") + " KB" +
                    "\r\nChanged: " + f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
            }
        }

        void PickFolder()
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "Choose a folder";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                int files = 0; long size = 0;
                try
                {
                    foreach (string file in Directory.GetFiles(dlg.SelectedPath, "*", SearchOption.TopDirectoryOnly))
                    {
                        files++;
                        try { size += new FileInfo(file).Length; } catch { }
                    }
                }
                catch (Exception ex) { outputBox.Text = ex.Message; return; }
                outputBox.Text = "Folder: " + dlg.SelectedPath + "\r\nFiles here: " + files +
                    "\r\nSize here: " + (size / 1048576.0).ToString("0.0") + " MB";
            }
        }

        void RunCommand()
        {
            string command = commandBox.Text.Trim();
            if (command.Length == 0) return;
            outputBox.Text = "Running: " + command + " ...";
            Log("LOCAL COMMAND: " + command);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string result;
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c " + command);
                    psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    psi.CreateNoWindow = true;
                    using (Process p = Process.Start(psi))
                    {
                        string stdout = p.StandardOutput.ReadToEnd();
                        string stderr = p.StandardError.ReadToEnd();
                        p.WaitForExit();
                        result = (stdout + stderr).Trim();
                        if (result.Length == 0) result = "(no output, exit code " + p.ExitCode + ")";
                    }
                }
                catch (Exception ex) { result = ex.Message; Log("ERROR local command: " + ex.Message); }
                BeginInvoke((MethodInvoker)delegate { outputBox.Text = result; });
            });
        }

        string ReportText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Reza PC Bridge report");
            sb.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("PC: " + Environment.MachineName + "  User: " + Environment.UserName);
            sb.AppendLine("Windows: " + Environment.OSVersion.VersionString);
            sb.AppendLine("CPU: " + cpuValue.Text.Replace("\r\n", "  "));
            sb.AppendLine("RAM: " + ramValue.Text);
            sb.AppendLine(gpuValue.Text);
            sb.AppendLine(diskValue.Text);
            sb.AppendLine(netValue.Text);
            sb.AppendLine();
            sb.AppendLine("Top processes:");
            foreach (ListViewItem item in processList.Items)
                sb.AppendLine("- " + item.Text + "  " + item.SubItems[1].Text + "  PID " + item.SubItems[2].Text);
            return sb.ToString();
        }

        void ExportReport()
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Title = "Export report";
                dlg.Filter = "Text file|*.txt";
                dlg.FileName = "Reza-PC-Bridge-report.txt";
                if (dlg.ShowDialog() != DialogResult.OK) return;
                File.WriteAllText(dlg.FileName, ReportText(), Encoding.UTF8);
                outputBox.Text = "Report saved:\r\n" + dlg.FileName;
            }
        }



        string PermanentId()
        {
            try {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\RezaPcBridge")) {
                    object v = k.GetValue("BridgeId");
                    if (v != null && v.ToString().Length > 4) return v.ToString();
                    string id = "REZA-PC-" + NewCode().Substring(0, 6);
                    k.SetValue("BridgeId", id); return id;
                }
            } catch { return "REZA-PC-LOCAL"; }
        }
        // v1.2.9 permanent pairing (Reza request): code + accepted profile
        // persist in HKCU until Reza presses Revoke; reconnect/internet
        // drop/app restart need no new code and no new Accept prompt.
        string RegGet(string name){ try{ using(RegistryKey k=Registry.CurrentUser.CreateSubKey(@"Software\RezaPcBridge")){ object v=k.GetValue(name); return v==null?"":v.ToString(); } }catch{ return ""; } }
        void RegSet(string name,string val){ try{ using(RegistryKey k=Registry.CurrentUser.CreateSubKey(@"Software\RezaPcBridge")){ if(val==null) k.DeleteValue(name,false); else k.SetValue(name,val); } }catch{} }
        string PermanentCode(){ string c=RegGet("PairCode"); if(c.Length>=8) return c; c=NewCode(); RegSet("PairCode",c); return c; }
        void RevokePairing(){ StopConnect(); RegSet("PairCode",null); RegSet("AcceptedProfile",null); sessionAccepted=false; connectCode=""; try{ sessionLabel.Text="● Pairing revoked - press Connect for a new code"; }catch{} Log("PAIRING REVOKED by Reza"); }
        string Profile() { string p="View"; try{ Invoke((MethodInvoker)delegate{ p=profileBox.SelectedItem.ToString(); }); }catch{} return p; }
        bool Can(string need) { string p=Profile(); if(p=="Full") return true; if(need=="View") return true; return p==need; }
        bool AcceptSession(string via)
        {
            if (sessionAccepted) return true;
            bool ok=false;
            try { Invoke((MethodInvoker)delegate{
                DialogResult r = MessageBox.Show("Muse wants to connect via "+via+"\r\nBridge ID: "+bridgeId+"\r\nProfile: "+Profile()+"\r\n\r\nAccept this session?", "Reza PC Bridge - Accept?", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                ok = (r==DialogResult.Yes);
                sessionLabel.Text = ok ? "● Session accepted ("+Profile()+")" : "● Session rejected";
            }); } catch {}
            sessionAccepted = ok; if(ok) RegSet("AcceptedProfile", Profile());
            Log(ok ? "SESSION ACCEPTED via "+via+" profile "+Profile() : "SESSION REJECTED via "+via);
            return ok;
        }
        byte[] Dispatch(string path, string query, byte[] body, out int status, out string type)
        {
            status=200; type="text/plain; charset=utf-8";
            System.Collections.Specialized.NameValueCollection q = new System.Collections.Specialized.NameValueCollection();
            foreach(string pair in (query ?? "").Split('&')) { if(pair.Length==0) continue; int eq=pair.IndexOf('='); string k=eq<0?pair:pair.Substring(0,eq); string v=eq<0?"":pair.Substring(eq+1); q[Uri.UnescapeDataString(k.Replace("+"," "))]=Uri.UnescapeDataString(v.Replace("+"," ")); }
            if (path=="/status") { type="application/json"; return Encoding.UTF8.GetBytes("{\"id\":\""+bridgeId+"\",\"profile\":\""+Profile()+"\",\"pc\":\""+JsonEscape(Environment.MachineName)+"\",\"cpu\":\""+JsonEscape(cpuName)+"\",\"gpu\":\""+JsonEscape(gpuName)+"\",\"ram\":\""+JsonEscape(ramValue.Text)+"\",\"disk\":\""+JsonEscape(diskValue.Text)+"\",\"ip\":\""+LocalIp()+"\"}"); }
            if (path=="/report") { string r=""; try{Invoke((MethodInvoker)delegate{r=ReportText();});}catch{r="unavailable";} return Encoding.UTF8.GetBytes(r); }
            if (path=="/screenshot") {
                // Fast monitoring shot: small JPEG (default 960px wide, q70)
                // instead of a full-screen PNG that choked the relay.
                int w=960, quality=70;
                int.TryParse(q["w"], out w); if(w<320) w=320; if(w>1920) w=1920;
                int.TryParse(q["q"], out quality); if(quality<40) quality=40; if(quality>90) quality=90;
                type="image/jpeg";
                Rectangle b=Screen.PrimaryScreen.Bounds;
                int h=Math.Max(1,(int)Math.Round((double)b.Height*w/b.Width));
                using(Bitmap bmp=new Bitmap(b.Width,b.Height))
                using(Bitmap small=new Bitmap(w,h))
                using(MemoryStream ms=new MemoryStream()){
                    using(Graphics g=Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location,Point.Empty,b.Size);
                    using(Graphics g=Graphics.FromImage(small)){ g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(bmp,0,0,w,h); }
                    ImageCodecInfo jpg=null;
                    foreach(ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if(c.FormatID==ImageFormat.Jpeg.Guid) jpg=c;
                    using(EncoderParameters ep=new EncoderParameters(1)){
                        ep.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)quality);
                        small.Save(ms,jpg,ep);
                    }
                    Log("SCREENSHOT jpeg "+w+"x"+h+" q"+quality+" "+ms.Length+" bytes");
                    return ms.ToArray();
                }
            }
            if (path=="/audio") {
                // Short clip of whatever the PC is playing (game sound etc.)
                // via WASAPI loopback on the default output device. Same
                // gate as /screenshot: the session Accept prompt already ran,
                // and View is the lowest profile, so every profile may listen.
                // 16 kHz mono WAV keeps 5 s at ~160 KB, well under the relay cap.
                int seconds=5;
                int.TryParse(q["seconds"], out seconds);
                if(seconds<1) seconds=1; if(seconds>15) seconds=15;
                try {
                    byte[] wav = AudioCapture.RecordWav(seconds);
                    type="audio/wav";
                    Log("AUDIO "+seconds+"s wav "+wav.Length+" bytes");
                    return wav;
                } catch(Exception ex) {
                    status=500; Log("AUDIO failed: "+ex.Message);
                    return Encoding.UTF8.GetBytes("audio capture failed: "+ex.Message);
                }
            }
            if (path=="/command") {
                if(!Can("Control")){status=403;Log("REJECTED command profile "+Profile());return Encoding.UTF8.GetBytes("Profile does not allow commands");}
                string cmd=q["cmd"]; Log("REMOTE COMMAND: "+cmd);
                if(string.IsNullOrEmpty(cmd)){status=400;return Encoding.UTF8.GetBytes("missing cmd");}
                ProcessStartInfo psi=new ProcessStartInfo("cmd.exe","/c "+cmd); psi.UseShellExecute=false; psi.RedirectStandardOutput=true; psi.RedirectStandardError=true; psi.CreateNoWindow=true;
                using(Process pr=Process.Start(psi)){ string o=pr.StandardOutput.ReadToEnd()+pr.StandardError.ReadToEnd(); pr.WaitForExit(); return Encoding.UTF8.GetBytes(o); }
            }
            if (path=="/files" || path=="/file" || path=="/upload" || path=="/clipboard") {
                if(!Can("Files")){status=403;Log("REJECTED files profile "+Profile());return Encoding.UTF8.GetBytes("Profile does not allow files");}
                if(path=="/clipboard") { string t=""; try{Invoke((MethodInvoker)delegate{ if(body!=null&&body.Length>0) Clipboard.SetText(Encoding.UTF8.GetString(body)); t=Clipboard.GetText(); });}catch(Exception ex){status=500;t=ex.Message;} Log("CLIPBOARD "+(body!=null&&body.Length>0?"set":"get")); return Encoding.UTF8.GetBytes(t); }
                string fp=q["path"]; if(string.IsNullOrEmpty(fp)){status=400;return Encoding.UTF8.GetBytes("missing path");}
                if(path=="/files"){ StringBuilder sb=new StringBuilder(); foreach(string e in Directory.GetFileSystemEntries(fp)) sb.AppendLine(e); Log("FILES LIST "+fp); return Encoding.UTF8.GetBytes(sb.ToString()); }
                if(path=="/file"){ FileInfo fi=new FileInfo(fp); if(fi.Length>4*1024*1024){status=413;Log("FILE TOO LARGE "+fp+" "+fi.Length);return Encoding.UTF8.GetBytes("file too large for relay (max 4 MB)");} Log("FILE DOWNLOAD "+fp+" "+fi.Length+" bytes"); type="application/octet-stream"; return File.ReadAllBytes(fp); }
                File.WriteAllBytes(fp, body ?? new byte[0]); Log("FILE UPLOAD "+fp+" "+(body==null?0:body.Length)+" bytes"); return Encoding.UTF8.GetBytes("uploaded");
            }
            status=404; return Encoding.UTF8.GetBytes("not found");
        }
        void RelayLoop()
        {
            string baseUrl=""; try{Invoke((MethodInvoker)delegate{baseUrl=relayBox.Text.Trim().TrimEnd('/');});}catch{}
            if(string.IsNullOrEmpty(baseUrl)) { Log("RELAY not configured yet (DefaultRelayUrl empty) - direct/Tailscale only"); return; }
            if(!(baseUrl.StartsWith("https://") || baseUrl.StartsWith("http://localhost") || baseUrl.StartsWith("http://127.0.0.1"))) { Log("RELAY refused: HTTPS relay URL required"); return; }
            Log("RELAY outbound long-polling "+baseUrl+" id "+bridgeId);
            string lastRelayError="";
            while(relayRunning && connected) {
                try {
                    using(WebClient wc=new WebClient()) {
                        wc.Headers["X-Bridge-Code"]=connectCode; wc.Headers["X-Bridge-Id"]=bridgeId; wc.Headers["User-Agent"]="RezaPcBridge/1.2.9";
                        string json=wc.DownloadString(baseUrl+"/bridge/poll?id="+Uri.EscapeDataString(bridgeId)); lastRelayError="";
                        if(!string.IsNullOrWhiteSpace(json) && json.Trim()!="null") {
                            // minimal JSON fields: id, path, query, bodyBase64
                            string reqId=JsonField(json,"id"), path=JsonField(json,"path"), query=JsonField(json,"query"), b64=JsonField(json,"bodyBase64");
                            Log("RELAY REQUEST "+path);
                            int st; string tp; byte[] result;
                            if(!AcceptSession("Relay")){ st=403; tp="text/plain"; result=Encoding.UTF8.GetBytes("rejected by Reza"); }
                            else result=Dispatch(path,query,string.IsNullOrEmpty(b64)?null:Convert.FromBase64String(b64),out st,out tp);
                            using(WebClient up=new WebClient()){ up.Headers["X-Bridge-Code"]=connectCode; up.Headers["X-Bridge-Id"]=bridgeId; up.Headers["Content-Type"]=tp; up.Headers["User-Agent"]="RezaPcBridge/1.2.9"; up.UploadData(baseUrl+"/bridge/result?id="+Uri.EscapeDataString(bridgeId)+"&req="+Uri.EscapeDataString(reqId)+"&status="+st,"POST",result); }
                        }
                    }
                } catch(WebException wex) {
                    string msg=wex.Message;
                    try{ if(wex.Response!=null) msg=((HttpWebResponse)wex.Response).StatusCode+" "+msg; }catch{}
                    if(msg!=lastRelayError){ lastRelayError=msg; Log("RELAY poll error: "+msg); }
                    Thread.Sleep(3000);
                } catch(Exception ex){ if(ex.Message!=lastRelayError){ lastRelayError=ex.Message; Log("RELAY error: "+ex.Message); } Thread.Sleep(3000); }
                Thread.Sleep(300);
            }
            Log("RELAY stopped");
        }
        string JsonField(string json,string name){ string key="\""+name+"\""; int i=json.IndexOf(key); if(i<0) return ""; i=json.IndexOf(':',i); if(i<0) return ""; i++; while(i<json.Length && char.IsWhiteSpace(json[i])) i++; if(i>=json.Length||json[i]!='"') return ""; StringBuilder sb=new StringBuilder(); for(i++;i<json.Length;i++){ if(json[i]=='\\'&&i+1<json.Length){i++; sb.Append(json[i]=='n'?'\n':json[i]);} else if(json[i]=='"') break; else sb.Append(json[i]); } return sb.ToString(); }

        string NewCode()
        {
            byte[] b = new byte[6];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return BitConverter.ToString(b).Replace("-", "");
        }

        void ToggleConnect()
        {
            if (connected) { StopConnect(); return; }
            try
            {
                connectCode = PermanentCode();
                listener = new HttpListener();
                listener.Prefixes.Add("http://+:8765/");
                listener.Start();
                connected = true; sessionAccepted = (RegGet("AcceptedProfile") == Profile());
                connectButton.Text = "Disconnect";
                connectLabel.Text = "Code:  " + connectCode; copyCodeButton.Enabled = true;
                sessionLabel.Text = "● Waiting for Muse…";
                outputBox.Text = "Give Muse this ID and code:\r\n" + bridgeId + "  Code: " + connectCode + "\r\nProfile: " + Profile() + "  Direct: " + LocalIp() + ":8765  Relay outbound: " + (relayCheck.Checked ? "YES" : "NO");
                Log("CONNECT id "+bridgeId+" profile "+Profile()+" direct http://+:8765/ IP " + LocalIp()); if(relayCheck.Checked){ relayRunning=true; ThreadPool.QueueUserWorkItem(delegate{RelayLoop();}); }
                ThreadPool.QueueUserWorkItem(delegate { ListenLoop(); });
            }
            catch (Exception ex)
            {
                if (relayCheck.Checked) { connected=true; sessionAccepted = (RegGet("AcceptedProfile") == Profile()); connectButton.Text="Disconnect"; connectLabel.Text="Code:  "+connectCode; copyCodeButton.Enabled=true; sessionLabel.Text="● Waiting for Muse…"; Log("DIRECT listener failed ("+ex.Message+") - relay-only mode"); relayRunning=true; ThreadPool.QueueUserWorkItem(delegate{RelayLoop();}); return; }
                connected = false; relayRunning=false; sessionAccepted=false; connectCode = ""; if (copyCodeButton != null) copyCodeButton.Enabled = false;
                connectLabel.Text = "Connect failed"; sessionLabel.Text = ex.Message;
                outputBox.Text = "Connect failed (try Run as administrator for LAN port): " + ex.Message;
                Log("ERROR connect failed: " + ex.Message);
            }
        }

        void StopConnect()
        {
            if (connected) Log("DISCONNECT");
            connected = false; relayRunning=false; if (copyCodeButton != null) copyCodeButton.Enabled = false;
            try{ sessionLabel.Text="● Ready - pairing kept, press Connect"; }catch{}
            try { if (listener != null) listener.Stop(); } catch { }
            try { if (listener != null) listener.Close(); } catch { }
            listener = null;
            connectButton.Text = "Connect";
            connectLabel.Text = "Code:  - - - - - -    press Connect";
        }

        bool TokenOk(HttpListenerRequest req)
        {
            string t = req.Headers["X-Bridge-Code"];
            if (string.IsNullOrEmpty(t)) t = req.QueryString["code"];
            return connected && !string.IsNullOrEmpty(connectCode) && t == connectCode;
        }

        void Send(HttpListenerResponse res, int status, string type, byte[] data)
        {
            try {
                res.StatusCode = status; res.ContentType = type; res.ContentLength64 = data.Length;
                res.OutputStream.Write(data, 0, data.Length);
            } catch { } finally { try { res.OutputStream.Close(); } catch { } }
        }

        void ListenLoop()
        {
            while (connected && listener != null && listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); } catch { break; }
                ThreadPool.QueueUserWorkItem(delegate { Handle(ctx); });
            }
        }

        string JsonEscape(string v) { return v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " "); }

        void Handle(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath.ToLowerInvariant();
            Log("REQUEST " + path + " from " + ctx.Request.RemoteEndPoint);
            if (!TokenOk(ctx.Request)) { Log("REJECTED bad code " + path); Send(ctx.Response, 401, "text/plain", Encoding.UTF8.GetBytes("bad code")); return; }
            if (!AcceptSession("Direct/Tailscale")) { Send(ctx.Response, 403, "text/plain", Encoding.UTF8.GetBytes("rejected by Reza")); return; }
            try {
                byte[] body=null;
                if (ctx.Request.HasEntityBody) using(MemoryStream ms=new MemoryStream()){ ctx.Request.InputStream.CopyTo(ms); body=ms.ToArray(); }
                int st; string tp; byte[] data=Dispatch(path, ctx.Request.Url.Query.TrimStart('?'), body, out st, out tp);
                Send(ctx.Response, st, tp, data);
            } catch(Exception ex){ Log("ERROR handle "+path+": "+ex.Message); Send(ctx.Response,500,"text/plain",Encoding.UTF8.GetBytes(ex.Message)); }
        }

        bool IsAutoStartOn()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return key != null && key.GetValue("RezaPcBridge") != null;
            }
            catch { return false; }
        }

        void SetAutoStart(bool on)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (on) key.SetValue("RezaPcBridge", "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue("RezaPcBridge", false);
                }
                statusLabel.Text = on ? "Auto-start ON" : "Auto-start OFF";
            }
            catch (Exception ex) { statusLabel.Text = ex.Message; }
        }
    }

    // Records the sound the PC itself is playing (game, video, music) with
    // WASAPI loopback on the default output device - no microphone, no extra
    // installs, plain COM interop so the single EXE stays small. The clip is
    // downmixed to mono and resampled to 16 kHz 16-bit WAV: small enough for
    // the relay and plenty for hearing what is happening in a game.
    static class AudioCapture
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorComObject { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                         [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B174-C2F568A703B2"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            int Initialize(int shareMode, int streamFlags, long bufferDuration,
                           long periodicity, IntPtr format, IntPtr sessionGuid);
            int GetBufferSize(out int bufferFrames);
            int GetStreamLatency(out long latency);
            int GetCurrentPadding(out int paddingFrames);
            int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
            int GetMixFormat(out IntPtr format);
            int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr eventHandle);
            int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr data, out int frames, out int flags,
                          out long devicePosition, out long qpcPosition);
            int ReleaseBuffer(int frames);
            int GetNextPacketSize(out int frames);
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new Exception(what + " failed (0x" + hr.ToString("X8") + ")");
        }

        public static byte[] RecordWav(int seconds)
        {
            IMMDeviceEnumerator enumerator =
                (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            IMMDevice device;
            // eRender (0) + eConsole (0): the speakers/headphones in use.
            Check(enumerator.GetDefaultAudioEndpoint(0, 0, out device),
                  "default output device");
            Guid audioClientIid = new Guid("1CB9AD4C-DBFA-4C32-B174-C2F568A703B2");
            object clientObj;
            Check(device.Activate(ref audioClientIid, 23 /* CLSCTX_ALL */,
                                  IntPtr.Zero, out clientObj), "audio client");
            IAudioClient client = (IAudioClient)clientObj;

            IntPtr formatPtr;
            Check(client.GetMixFormat(out formatPtr), "mix format");
            int channels, sampleRate, bitsPerSample;
            bool isFloat;
            try
            {
                // WAVEFORMATEX layout; WAVEFORMATEXTENSIBLE keeps the same
                // head and puts the real format GUID at offset 24.
                int formatTag = Marshal.ReadInt16(formatPtr, 0) & 0xFFFF;
                channels = Marshal.ReadInt16(formatPtr, 2) & 0xFFFF;
                sampleRate = Marshal.ReadInt32(formatPtr, 4);
                bitsPerSample = Marshal.ReadInt16(formatPtr, 14) & 0xFFFF;
                if (formatTag == 0xFFFE)
                    formatTag = Marshal.ReadInt32(formatPtr, 24) & 0xFFFF;
                isFloat = formatTag == 3; // WAVE_FORMAT_IEEE_FLOAT
                if (!isFloat && formatTag != 1)
                    throw new Exception("unsupported mix format tag " + formatTag);
                if (channels < 1 || sampleRate < 8000)
                    throw new Exception("odd mix format " + channels + "ch " + sampleRate + "Hz");

                // Shared mode + AUDCLNT_STREAMFLAGS_LOOPBACK (0x00020000):
                // capture what is rendered to the device instead of a mic.
                Check(client.Initialize(0, 0x00020000, 10000000, 0,
                                        formatPtr, IntPtr.Zero), "loopback init");
            }
            finally { Marshal.FreeCoTaskMem(formatPtr); }

            Guid captureIid = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
            object captureObj;
            Check(client.GetService(ref captureIid, out captureObj), "capture service");
            IAudioCaptureClient capture = (IAudioCaptureClient)captureObj;

            List<float> mono = new List<float>(sampleRate * seconds);
            int bytesPerSample = Math.Max(1, bitsPerSample / 8);
            Stopwatch clock = Stopwatch.StartNew();
            Check(client.Start(), "capture start");
            try
            {
                int wanted = sampleRate * seconds;
                while (mono.Count < wanted)
                {
                    int packetFrames;
                    Check(capture.GetNextPacketSize(out packetFrames), "packet size");
                    if (packetFrames <= 0)
                    {
                        // Loopback sends nothing while the PC is silent, so
                        // pad with silence once we fall behind real time.
                        long expected = (long)(clock.Elapsed.TotalSeconds * sampleRate);
                        if (expected - mono.Count > sampleRate / 5)
                        {
                            long pad = Math.Min(expected, wanted) - mono.Count;
                            for (long i = 0; i < pad; i++) mono.Add(0f);
                            continue;
                        }
                        if (clock.Elapsed.TotalSeconds > seconds + 3) break;
                        Thread.Sleep(10);
                        continue;
                    }
                    IntPtr data; int frames, flags; long devPos, qpcPos;
                    Check(capture.GetBuffer(out data, out frames, out flags,
                                            out devPos, out qpcPos), "capture buffer");
                    try
                    {
                        bool silent = (flags & 2) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                        byte[] raw = new byte[frames * channels * bytesPerSample];
                        if (!silent && data != IntPtr.Zero)
                            Marshal.Copy(data, raw, 0, raw.Length);
                        for (int f = 0; f < frames; f++)
                        {
                            float sum = 0f;
                            for (int c = 0; c < channels; c++)
                            {
                                int at = (f * channels + c) * bytesPerSample;
                                if (isFloat && bitsPerSample == 32)
                                    sum += BitConverter.ToSingle(raw, at);
                                else if (bitsPerSample == 16)
                                    sum += BitConverter.ToInt16(raw, at) / 32768f;
                                else if (bitsPerSample == 24)
                                {
                                    int v = raw[at] | (raw[at + 1] << 8) | (raw[at + 2] << 16);
                                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                                    sum += v / 8388608f;
                                }
                                else if (bitsPerSample == 32)
                                    sum += BitConverter.ToInt32(raw, at) / 2147483648f;
                            }
                            mono.Add(sum / channels);
                        }
                    }
                    finally { capture.ReleaseBuffer(frames); }
                }
            }
            finally
            {
                try { client.Stop(); } catch { }
                Marshal.ReleaseComObject(capture);
                Marshal.ReleaseComObject(client);
                Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
            while (mono.Count < sampleRate * seconds) mono.Add(0f);
            if (mono.Count > sampleRate * seconds)
                mono.RemoveRange(sampleRate * seconds, mono.Count - sampleRate * seconds);
            return ToWav16k(mono, sampleRate);
        }

        // Linear resample to 16 kHz and wrap in a plain PCM WAV header.
        static byte[] ToWav16k(List<float> mono, int sampleRate)
        {
            const int outRate = 16000;
            int outFrames = (int)((long)mono.Count * outRate / sampleRate);
            using (MemoryStream ms = new MemoryStream(44 + outFrames * 2))
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36 + outFrames * 2);
                w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                w.Write(16);            // fmt chunk size
                w.Write((short)1);      // PCM
                w.Write((short)1);      // mono
                w.Write(outRate);
                w.Write(outRate * 2);   // byte rate
                w.Write((short)2);      // block align
                w.Write((short)16);     // bits per sample
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(outFrames * 2);
                for (int i = 0; i < outFrames; i++)
                {
                    double pos = (double)i * sampleRate / outRate;
                    int at = (int)pos;
                    float a = mono[Math.Min(at, mono.Count - 1)];
                    float b = mono[Math.Min(at + 1, mono.Count - 1)];
                    float v = a + (b - a) * (float)(pos - at);
                    if (v > 1f) v = 1f;
                    if (v < -1f) v = -1f;
                    w.Write((short)(v * 32767f));
                }
                w.Flush();
                return ms.ToArray();
            }
        }
    }
}
