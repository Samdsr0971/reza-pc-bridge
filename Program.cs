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
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Reza PC Bridge")]
[assembly: AssemblyDescription("Local PC monitor and bridge for Reza")]
[assembly: AssemblyCompany("Samdsr0971")]
[assembly: AssemblyProduct("Reza PC Bridge")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace RezaPcBridge
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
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
        TextBox commandBox, outputBox;
        CheckBox startCheck;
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
            Text = "Reza PC Bridge  v1.0.0";
            Width = 980; Height = 720;
            MinimumSize = new Size(860, 620);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = back; ForeColor = text;
            Font = new Font("Segoe UI", 10f);
            Icon = MakeIcon();

            cpuName = QueryFirst("SELECT Name FROM Win32_Processor", "Name", cpuName);
            gpuName = QueryFirst("SELECT Name FROM Win32_VideoController", "Name", gpuName);
            try { cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpuCounter.NextValue(); } catch { }

            BuildLayout();
            RefreshAll();
            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { RefreshAll(); };
            timer.Start();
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
            l.Text = value; l.Location = new Point(x, y); l.Size = new Size(w, 28);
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
            statusLabel = AddLabel(this, "Ready", 720, 28, 220, 10, true, accent);
            statusLabel.TextAlign = ContentAlignment.MiddleRight;

            Panel cpu = AddCard("CPU", 28, 96, 440, 118);
            cpuValue = AddLabel(cpu, cpuName, 16, 40, 408, 11, true, text);
            cpuBar = new ProgressBar(); cpuBar.Location = new Point(16, 78); cpuBar.Size = new Size(408, 18);
            cpu.Controls.Add(cpuBar);

            Panel ram = AddCard("MEMORY", 492, 96, 440, 118);
            ramValue = AddLabel(ram, "-", 16, 40, 408, 11, true, text);
            ramBar = new ProgressBar(); ramBar.Location = new Point(16, 78); ramBar.Size = new Size(408, 18);
            ram.Controls.Add(ramBar);

            Panel gpu = AddCard("GPU / DISK / NETWORK", 28, 230, 440, 150);
            gpuValue = AddLabel(gpu, gpuName, 16, 42, 408, 10, false, text);
            diskValue = AddLabel(gpu, "-", 16, 76, 408, 10, false, text);
            netValue = AddLabel(gpu, "-", 16, 110, 408, 10, false, text);

            Panel proc = AddCard("TOP PROCESSES", 492, 230, 440, 150);
            processList = new ListView();
            processList.Location = new Point(12, 40); processList.Size = new Size(416, 98);
            processList.View = View.Details; processList.FullRowSelect = true;
            processList.BackColor = card; processList.ForeColor = text; processList.BorderStyle = BorderStyle.None;
            processList.Columns.Add("Process", 250); processList.Columns.Add("RAM", 90); processList.Columns.Add("PID", 70);
            proc.Controls.Add(processList);

            Panel tools = AddCard("TOOLS", 28, 396, 904, 76);
            AddButton(tools, "Screenshot PNG", 16, 30, 170, delegate { TakeScreenshot(); });
            AddButton(tools, "Open File Info", 198, 30, 170, delegate { PickFile(); });
            AddButton(tools, "Open Folder Info", 380, 30, 180, delegate { PickFolder(); });
            AddButton(tools, "Export Report", 572, 30, 170, delegate { ExportReport(); });
            startCheck = new CheckBox();
            startCheck.Text = "Start with Windows";
            startCheck.Location = new Point(756, 38); startCheck.Size = new Size(140, 24);
            startCheck.ForeColor = text; startCheck.BackColor = Color.Transparent;
            startCheck.Checked = IsAutoStartOn();
            startCheck.CheckedChanged += delegate { SetAutoStart(startCheck.Checked); };
            tools.Controls.Add(startCheck);

            Panel cmd = AddCard("RUN A COMMAND YOURSELF", 28, 488, 904, 168);
            commandBox = new TextBox();
            commandBox.Location = new Point(16, 40); commandBox.Size = new Size(720, 34);
            commandBox.BackColor = Color.FromArgb(13, 16, 21); commandBox.ForeColor = text;
            commandBox.BorderStyle = BorderStyle.FixedSingle; commandBox.Font = new Font("Consolas", 11f);
            commandBox.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { RunCommand(); e.SuppressKeyPress = true; } };
            cmd.Controls.Add(commandBox);
            AddButton(cmd, "Run", 748, 38, 140, delegate { RunCommand(); });
            outputBox = new TextBox();
            outputBox.Location = new Point(16, 84); outputBox.Size = new Size(872, 68);
            outputBox.Multiline = true; outputBox.ReadOnly = true; outputBox.ScrollBars = ScrollBars.Vertical;
            outputBox.BackColor = Color.FromArgb(13, 16, 21); outputBox.ForeColor = Color.FromArgb(190, 230, 200);
            outputBox.BorderStyle = BorderStyle.FixedSingle; outputBox.Font = new Font("Consolas", 9.5f);
            outputBox.Text = "Type a command above, for example:  ipconfig   or   dir C:\\";
            cmd.Controls.Add(outputBox);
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
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                        if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address))
                            return ip.Address.ToString();
                }
            }
            catch { }
            return "n/a";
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
                catch (Exception ex) { result = ex.Message; }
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
