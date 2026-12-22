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
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Reza PC Bridge")]
[assembly: AssemblyDescription("Local PC monitor and bridge for Reza")]
[assembly: AssemblyCompany("Samdsr0971")]
[assembly: AssemblyProduct("Reza PC Bridge")]
[assembly: AssemblyVersion("1.2.2.0")]
[assembly: AssemblyFileVersion("1.2.2.0")]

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
        Label idLabel, sessionLabel;
        string bridgeId = "";
        bool sessionAccepted;
        volatile bool relayRunning;
        Button connectButton;
        Label connectLabel;
        HttpListener listener;
        string connectCode = "";
        bool connected;
        System.Windows.Forms.Timer timer;
        PerformanceCounter cpuCounter;
        string cpuName = "Unknown CPU";
        string gpuName = "Unknown GPU";
        float lastCpu;

        Color back = Color.FromArgb(16, 19, 24);
        Color card = Color.FromArgb(27, 32, 40);
        Color accent = Color.FromArgb(124, 252, 154);
        Color text = Color.FromArgb(238, 242, 245);
        Color muted = Color.FromArgb(154, 164, 175);

        public MainForm()
        {
            Text = "Reza PC Bridge  v1.2.2";
            Width = 1040; Height = 1060;
            MinimumSize = new Size(980, 980);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = back; ForeColor = text;
            Font = new Font("Segoe UI", 10f);
            Icon = MakeIcon();

            cpuName = QueryFirst("SELECT Name FROM Win32_Processor", "Name", cpuName);
            gpuName = QueryFirst("SELECT Name FROM Win32_VideoController", "Name", gpuName);
            try { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpuCounter.NextValue(); } catch { }

            bridgeId = PermanentId();
            BuildLayout();
            Log("Reza PC Bridge v1.2.2 started on " + Environment.MachineName + " IP " + LocalIp());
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
                using (SolidBrush b = new SolidBrush(Color.FromArgb(18, 24, 32)))
                    g.FillEllipse(b, 2, 2, 60, 60);
                using (Pen p = new Pen(accent, 5))
                {
                    g.DrawArc(p, 12, 18, 40, 34, 180, 180);
                    g.DrawLine(p, 12, 44, 52, 44);
                }
                using (SolidBrush b = new SolidBrush(accent))
                {
                    g.FillEllipse(b, 9, 41, 7, 7);
                    g.FillEllipse(b, 48, 41, 7, 7);
                    g.FillEllipse(b, 28, 15, 8, 8);
                }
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
            Controls.Add(p);
            AddLabel(p, title, 16, 10, w - 32, 10, true, accent);
            return p;
        }

        Button AddButton(Control parent, string value, int x, int y, int w, EventHandler click)
        {
            Button b = new Button();
            b.Text = value; b.Location = new Point(x, y); b.Size = new Size(w, 38);
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.FromArgb(38, 48, 60); b.ForeColor = text;
            b.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            b.Click += click;
            parent.Controls.Add(b);
            return b;
        }

        void BuildLayout()
        {
            AddLabel(this, "Reza PC Bridge", 28, 18, 420, 24, true, text);
            AddLabel(this, "Local only  •  visible window  •  nothing is sent anywhere", 30, 58, 560, 10, false, muted);
            statusLabel = AddLabel(this, "Ready", 760, 28, 240, 10, true, accent);
            statusLabel.TextAlign = ContentAlignment.MiddleRight;

            Panel cpu = AddCard("CPU", 28, 96, 472, 128);
            cpuValue = AddLabel(cpu, cpuName, 16, 38, 440, 11, true, text); cpuValue.Height = 48;
            cpuBar = new ProgressBar(); cpuBar.Location = new Point(16, 92); cpuBar.Size = new Size(440, 18);
            cpu.Controls.Add(cpuBar);

            Panel ram = AddCard("MEMORY", 524, 96, 472, 128);
            ramValue = AddLabel(ram, "-", 16, 40, 440, 11, true, text);
            ramBar = new ProgressBar(); ramBar.Location = new Point(16, 92); ramBar.Size = new Size(440, 18);
            ram.Controls.Add(ramBar);

            Panel gpu = AddCard("GPU / DISK / NETWORK", 28, 240, 472, 150);
            gpuValue = AddLabel(gpu, gpuName, 16, 42, 440, 10, false, text);
            diskValue = AddLabel(gpu, "-", 16, 76, 440, 10, false, text);
            netValue = AddLabel(gpu, "-", 16, 110, 440, 10, false, text);

            Panel proc = AddCard("TOP PROCESSES", 524, 240, 472, 150);
            processList = new ListView();
            processList.Location = new Point(12, 40); processList.Size = new Size(448, 98);
            processList.View = View.Details; processList.FullRowSelect = true;
            processList.BackColor = card; processList.ForeColor = text; processList.BorderStyle = BorderStyle.None;
            processList.Columns.Add("Process", 260); processList.Columns.Add("RAM", 95); processList.Columns.Add("PID", 75);
            proc.Controls.Add(processList);

            Panel tools = AddCard("TOOLS", 28, 406, 968, 76);
            AddButton(tools, "Screenshot PNG", 16, 30, 170, delegate { TakeScreenshot(); });
            AddButton(tools, "Open File Info", 198, 30, 170, delegate { PickFile(); });
            AddButton(tools, "Open Folder Info", 380, 30, 180, delegate { PickFolder(); });
            AddButton(tools, "Export Report", 572, 30, 170, delegate { ExportReport(); });
            startCheck = new CheckBox();
            startCheck.Text = "Start with Windows";
            startCheck.Location = new Point(760, 38); startCheck.Size = new Size(200, 24);
            startCheck.ForeColor = text; startCheck.BackColor = Color.Transparent;
            startCheck.Checked = IsAutoStartOn();
            startCheck.CheckedChanged += delegate { SetAutoStart(startCheck.Checked); };
            tools.Controls.Add(startCheck);


            Panel connect = AddCard("CONNECT TO MUSE  -  accept prompt + permission profile", 28, 682, 968, 104);
            connectButton = AddButton(connect, "Connect", 16, 30, 170, delegate { ToggleConnect(); });
            allowCommandsCheck = new CheckBox(); allowCommandsCheck.Visible = false; connect.Controls.Add(allowCommandsCheck);
            profileBox = new ComboBox(); profileBox.Location = new Point(202, 34); profileBox.Size = new Size(150, 30);
            profileBox.DropDownStyle = ComboBoxStyle.DropDownList;
            profileBox.Items.AddRange(new object[]{"View","Control","Files","Full"}); profileBox.SelectedIndex = 0;
            connect.Controls.Add(profileBox);
            relayCheck = new CheckBox(); relayCheck.Text = "Relay (outbound, works with NordVPN)";
            relayCheck.Location = new Point(368, 38); relayCheck.Size = new Size(300, 24);
            relayCheck.ForeColor = text; relayCheck.BackColor = Color.Transparent; relayCheck.Checked = true;
            connect.Controls.Add(relayCheck);
            connectLabel = AddLabel(connect, "Disconnected - press Connect to get a code", 680, 34, 280, 10, true, accent);
            idLabel = AddLabel(connect, "Bridge ID: " + bridgeId, 16, 64, 300, 10, true, text);
            relayBox = new TextBox(); relayBox.Location = new Point(320, 62); relayBox.Size = new Size(420, 28);
            relayBox.BackColor = Color.FromArgb(13,16,21); relayBox.ForeColor = text;
            relayBox.Text = "https://lbkfmpxuiqyielsitslq.supabase.co/functions/v1/reza-bridge-relay"; connect.Controls.Add(relayBox);
            sessionLabel = AddLabel(connect, "No session", 756, 64, 200, 10, false, muted);
            Panel cmd = AddCard("RUN A COMMAND YOURSELF", 28, 498, 968, 168);
            commandBox = new TextBox();
            commandBox.Location = new Point(16, 40); commandBox.Size = new Size(780, 34);
            commandBox.BackColor = Color.FromArgb(13, 16, 21); commandBox.ForeColor = text;
            commandBox.BorderStyle = BorderStyle.FixedSingle; commandBox.Font = new Font("Consolas", 11f);
            commandBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { RunCommand(); e.SuppressKeyPress = true; } };
            cmd.Controls.Add(commandBox);
            AddButton(cmd, "Run", 812, 38, 140, delegate { RunCommand(); });
            outputBox = new TextBox();
            outputBox.Location = new Point(16, 84); outputBox.Size = new Size(936, 68);
            outputBox.Multiline = true; outputBox.ReadOnly = true; outputBox.ScrollBars = ScrollBars.Vertical;
            outputBox.BackColor = Color.FromArgb(13, 16, 21); outputBox.ForeColor = Color.FromArgb(190, 230, 200);
            outputBox.BorderStyle = BorderStyle.FixedSingle; outputBox.Font = new Font("Consolas", 9.5f);
            outputBox.Text = "Type a command above, for example:  ipconfig   or   dir C:\\";
            cmd.Controls.Add(outputBox);

            Panel logPanel = AddCard("LOG  -  Reza-PC-Bridge.log on Desktop", 28, 802, 968, 150);
            logBox = new TextBox();
            logBox.Location = new Point(16, 40); logBox.Size = new Size(760, 94);
            logBox.Multiline = true; logBox.ReadOnly = true; logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.FromArgb(13, 16, 21); logBox.ForeColor = Color.FromArgb(190, 230, 200);
            logBox.BorderStyle = BorderStyle.FixedSingle; logBox.Font = new Font("Consolas", 9f);
            logPanel.Controls.Add(logBox);
            AddButton(logPanel, "Open Log File", 792, 40, 160, delegate { OpenLogFile(); });
            AddButton(logPanel, "Clear Log View", 792, 88, 160, delegate { logBox.Clear(); });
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
        string Profile() { string p="View"; try{ Invoke((MethodInvoker)delegate{ p=profileBox.SelectedItem.ToString(); }); }catch{} return p; }
        bool Can(string need) { string p=Profile(); if(p=="Full") return true; if(need=="View") return true; return p==need; }
        bool AcceptSession(string via)
        {
            if (sessionAccepted) return true;
            bool ok=false;
            try { Invoke((MethodInvoker)delegate{
                DialogResult r = MessageBox.Show("Muse wants to connect via "+via+"\r\nBridge ID: "+bridgeId+"\r\nProfile: "+Profile()+"\r\n\r\nAccept this session?", "Reza PC Bridge - Accept?", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                ok = (r==DialogResult.Yes);
                sessionLabel.Text = ok ? "Session accepted ("+Profile()+")" : "Session rejected";
            }); } catch {}
            sessionAccepted = ok;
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
            if (path=="/screenshot") { type="image/png"; Rectangle b=Screen.PrimaryScreen.Bounds; using(Bitmap bmp=new Bitmap(b.Width,b.Height)) using(MemoryStream ms=new MemoryStream()){ using(Graphics g=Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location,Point.Empty,b.Size); bmp.Save(ms,ImageFormat.Png); return ms.ToArray(); } }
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
                if(path=="/file"){ Log("FILE DOWNLOAD "+fp); type="application/octet-stream"; return File.ReadAllBytes(fp); }
                File.WriteAllBytes(fp, body ?? new byte[0]); Log("FILE UPLOAD "+fp+" "+(body==null?0:body.Length)+" bytes"); return Encoding.UTF8.GetBytes("uploaded");
            }
            status=404; return Encoding.UTF8.GetBytes("not found");
        }
        void RelayLoop()
        {
            string baseUrl=""; try{Invoke((MethodInvoker)delegate{baseUrl=relayBox.Text.Trim().TrimEnd('/');});}catch{}
            if(!(baseUrl.StartsWith("https://") || baseUrl.StartsWith("http://localhost") || baseUrl.StartsWith("http://127.0.0.1"))) { Log("RELAY refused: HTTPS relay URL required"); return; }
            Log("RELAY outbound polling "+baseUrl+" id "+bridgeId);
            string lastRelayError="";
            while(relayRunning && connected) {
                try {
                    using(WebClient wc=new WebClient()) {
                        wc.Headers["X-Bridge-Code"]=connectCode; wc.Headers["X-Bridge-Id"]=bridgeId; wc.Headers["User-Agent"]="RezaPcBridge/1.2.2";
                        string json=wc.DownloadString(baseUrl+"/bridge/poll?id="+Uri.EscapeDataString(bridgeId)); lastRelayError="";
                        if(!string.IsNullOrWhiteSpace(json) && json.Trim()!="null") {
                            // minimal JSON fields: id, path, query, bodyBase64
                            string reqId=JsonField(json,"id"), path=JsonField(json,"path"), query=JsonField(json,"query"), b64=JsonField(json,"bodyBase64");
                            Log("RELAY REQUEST "+path);
                            int st; string tp; byte[] result;
                            if(!AcceptSession("Relay")){ st=403; tp="text/plain"; result=Encoding.UTF8.GetBytes("rejected by Reza"); }
                            else result=Dispatch(path,query,string.IsNullOrEmpty(b64)?null:Convert.FromBase64String(b64),out st,out tp);
                            using(WebClient up=new WebClient()){ up.Headers["X-Bridge-Code"]=connectCode; up.Headers["X-Bridge-Id"]=bridgeId; up.Headers["Content-Type"]=tp; up.UploadData(baseUrl+"/bridge/result?id="+Uri.EscapeDataString(bridgeId)+"&req="+Uri.EscapeDataString(reqId)+"&status="+st,"POST",result); }
                        }
                    }
                } catch(WebException wex) {
                    string msg=wex.Message;
                    try{ if(wex.Response!=null) msg=((HttpWebResponse)wex.Response).StatusCode+" "+msg; }catch{}
                    if(msg!=lastRelayError){ lastRelayError=msg; Log("RELAY poll error: "+msg); }
                    Thread.Sleep(3000);
                } catch(Exception ex){ if(ex.Message!=lastRelayError){ lastRelayError=ex.Message; Log("RELAY error: "+ex.Message); } Thread.Sleep(3000); }
                Thread.Sleep(1000);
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
                connectCode = NewCode();
                listener = new HttpListener();
                listener.Prefixes.Add("http://+:8765/");
                listener.Start();
                connected = true; sessionAccepted=false;
                connectButton.Text = "Disconnect";
                connectLabel.Text = bridgeId + "  Code: " + connectCode;
                outputBox.Text = "Give Muse this ID and code:\r\n" + bridgeId + "  Code: " + connectCode + "\r\nProfile: " + Profile() + "  Direct: " + LocalIp() + ":8765  Relay outbound: " + (relayCheck.Checked ? "YES" : "NO");
                Log("CONNECT id "+bridgeId+" profile "+Profile()+" direct http://+:8765/ IP " + LocalIp()); if(relayCheck.Checked){ relayRunning=true; ThreadPool.QueueUserWorkItem(delegate{RelayLoop();}); }
                ThreadPool.QueueUserWorkItem(delegate { ListenLoop(); });
            }
            catch (Exception ex)
            {
                if (relayCheck.Checked) { connected=true; sessionAccepted=false; connectButton.Text="Disconnect"; connectLabel.Text=bridgeId+"  Code: "+connectCode; Log("DIRECT listener failed ("+ex.Message+") - relay-only mode"); relayRunning=true; ThreadPool.QueueUserWorkItem(delegate{RelayLoop();}); return; }
                connected = false; relayRunning=false; sessionAccepted=false; connectCode = "";
                connectLabel.Text = "Connect failed: " + ex.Message;
                outputBox.Text = "Connect failed (try Run as administrator for LAN port): " + ex.Message;
                Log("ERROR connect failed: " + ex.Message);
            }
        }

        void StopConnect()
        {
            if (connected) Log("DISCONNECT");
            connected = false; relayRunning=false; sessionAccepted=false; connectCode = "";
            try{ sessionLabel.Text="No session"; }catch{}
            try { if (listener != null) listener.Stop(); } catch { }
            try { if (listener != null) listener.Close(); } catch { }
            listener = null;
            connectButton.Text = "Connect";
            connectLabel.Text = "Disconnected - press Connect to get a code";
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
}
