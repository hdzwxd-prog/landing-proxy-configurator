using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GermanyProxyManager
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var mutex = new System.Threading.Mutex(true, "Local\\GermanyProxyManager", out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (var signal = System.Threading.EventWaitHandle.OpenExisting("Local\\GermanyProxyManagerShow"))
                            signal.Set();
                    }
                    catch { }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var showSignal = new System.Threading.EventWaitHandle(
                    false,
                    System.Threading.EventResetMode.AutoReset,
                    "Local\\GermanyProxyManagerShow"))
                {
                    MainForm form = new MainForm();
                    System.Threading.RegisteredWaitHandle registration =
                        System.Threading.ThreadPool.RegisterWaitForSingleObject(
                            showSignal,
                            delegate
                            {
                                if (!form.IsDisposed && form.IsHandleCreated)
                                    form.BeginInvoke(new Action(form.ShowFromTray));
                            },
                            null,
                            System.Threading.Timeout.Infinite,
                            false
                        );
                    Application.Run(form);
                    registration.Unregister(null);
                }
            }
        }
    }

    internal sealed partial class MainForm : Form
    {
        private static readonly string RouterDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".ssh\GermanyRouter");
        private static readonly string ClashEndpointFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".ssh\GermanyRouter\clash-upstream.txt");
        private const string InternetSettings = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        private readonly Color Navy = Color.FromArgb(24, 49, 83);
        private readonly Color Blue = Color.FromArgb(34, 113, 219);
        private readonly Color Green = Color.FromArgb(26, 151, 92);
        private readonly Color Red = Color.FromArgb(205, 64, 68);
        private readonly Color Orange = Color.FromArgb(215, 126, 28);
        private readonly Color Gray = Color.FromArgb(101, 112, 126);


        private Label routeLabel, exitLabel, resultLabel, appConnectionLabel, edgePolicyLabel;
        private CheckBox edgeLandingCheck;
        private bool edgePolicyBusy;
        private Button stopButton, testButton;
        private string stagedClashEndpoint;
        private Button advancedUpstreamButton;
        private ComboBox upstreamChoiceBox, exitChoiceBox;
        private Label targetLabel;
        private Button applyUpstreamButton;
        private bool routeBusy;
        private Timer statusTimer;
        private NotifyIcon trayIcon;
        private ToolStripMenuItem trayStatusItem;
        private bool allowExit;
        private bool cleanupDone;
        private readonly EdgeSessionLease edgeLease = new EdgeSessionLease();
        private EdgeSessionControl edgeControl;
        private bool trayNoticeShown;
        private bool startInTray;

        public MainForm()
        {
            Text = "落地代理配置器 · 0.8";
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(920, Math.Min(676, Screen.PrimaryScreen.WorkingArea.Height - 90));
            AutoScroll = true;
            MinimumSize = new Size(690, 480);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(246, 248, 251);
            Font = new Font("Microsoft YaHei UI", 18F, FontStyle.Regular, GraphicsUnit.Pixel);

            BuildUi();
            BuildTray();
            RefreshStatus();
            startInTray = Environment.GetCommandLineArgs().Any(
                value => string.Equals(value, "--tray", StringComparison.OrdinalIgnoreCase));
            HandleCreated += async delegate {
                if (edgeControl != null) return;
                edgeControl = new EdgeSessionControl(HandleEdgeControl);
                await TestExitAsync();
            };

            FormClosing += HandleFormClosing;
            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized)
                    HideToTray();
            };

            statusTimer = new Timer();
            statusTimer.Interval = 2000;
            statusTimer.Tick += delegate {
                if (routeBusy || testing) UpdateProgress();
                else { RefreshStatus(); CheckHealthIfDue(); }
            };
            statusTimer.Start();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (startInTray && value)
            {
                startInTray = false;
                if (!IsHandleCreated) CreateHandle();
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        private Label Line(Control parent, string text, int x, int y, int width, int height, int size = 16)
        {
            var label = new Label { Text = text, Location = new Point(x,y), Size = new Size(width,height),
                AutoEllipsis = true, ForeColor = Gray,
                Font = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Pixel) };
            parent.Controls.Add(label);
            return label;
        }

        private Button ActionButton(Control parent, string text, int x, int y, int width, bool primary = false)
        {
            var button = new Button { Text = text, Location = new Point(x,y), Size = new Size(width,42) };
            StyleActionButton(button, primary ? Blue : Color.White, primary ? Color.White : Navy);
            if (!primary) button.FlatAppearance.BorderColor = Color.FromArgb(194,207,223);
            parent.Controls.Add(button);
            return button;
        }

        private void BuildUi()
        {
            var header = new Panel { BackColor = Navy, Size = new Size(920,84), Dock = DockStyle.Top };
            var title = CreateSectionTitle("落地代理配置器", new Point(26,23));
            title.ForeColor = Color.White;
            title.Font = new Font(Font.FontFamily, 28, FontStyle.Bold, GraphicsUnit.Pixel);
            header.Controls.Add(title);
            Line(header, "德国    /    手动选择出口", 562,30,330,32,18).ForeColor = Color.White;
            Controls.Add(header);

            Panel status = CreateCard(new Point(24,104), new Size(872,149));
            Controls.Add(status);
            status.Controls.Add(CreateSectionTitle("德国出口", new Point(20,15)));
            targetLabel = Line(status,"",150,20,550,30,18);
            targetLabel.ForeColor = Navy;
            testButton = ActionButton(status,"检测出口",706,14,142,true);
            testButton.Click += async delegate { await TestExitAsync(); };
            exitLabel = Line(status,"",20,56,825,39,22);
            routeLabel = Line(status,"",20,105,828,32);

            Panel upstream = CreateCard(new Point(24,269), new Size(872,141));
            Controls.Add(upstream);
            upstream.Controls.Add(CreateSectionTitle("上游代理", new Point(20,13)));
            upstream.Controls.Add(CreateSectionTitle("出口服务器", new Point(320,13)));
            upstreamChoiceBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(23,60), Width = 271 };
            upstream.Controls.Add(upstreamChoiceBox);
            stagedClashEndpoint = ReadClashEndpoint();
            UpdateUpstreamChoices(UpstreamChoiceIndex(ReadStrictChoice()));
            exitChoiceBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(323,60), Width = 327 };
            exitChoiceBox.Items.Add("192.248.188.234   ·   Vultr");
            exitChoiceBox.Items.Add("212.121.132.230   ·   NAS04");
            string active = ReadExit();
            exitChoiceBox.SelectedIndex = active == "ssh" ? 1 : active == "vless" ? 0 : -1;
            upstream.Controls.Add(exitChoiceBox);
            advancedUpstreamButton = ActionButton(upstream,"Clash 端口",148,9,145);
            advancedUpstreamButton.Height = 36;
            advancedUpstreamButton.Font = new Font(Font.FontFamily, 15, GraphicsUnit.Pixel);
            advancedUpstreamButton.Click += delegate { EditUpstreamAddress(); };
            applyUpstreamButton = ActionButton(upstream,"重新连接",678,18,170,true);
            applyUpstreamButton.Click += async delegate { await ChangeRouteAsync(false,false); };
            stopButton = ActionButton(upstream,"停止落地",678,76,170);
            stopButton.Click += async delegate { await ChangeRouteAsync(true,false); };
            resultLabel = Line(upstream,"每 30 秒检测出口。连续失败会复查并尝试重连原线路，不自动切换。",21,104,646,30,15);

            // Only a user selection changes the active route. Startup and refresh are read-only.
            exitChoiceBox.SelectionChangeCommitted += async delegate { await CommitSelectionAsync(); };
            upstreamChoiceBox.SelectionChangeCommitted += async delegate { await CommitSelectionAsync(); };

            Panel apps = CreateCard(new Point(24,426), new Size(872,194));
            Controls.Add(apps);
            apps.Controls.Add(CreateSectionTitle("应用接入",new Point(20,12)));
            Line(apps,HasStrict ? "Firefox / Claude 使用同一入口。出口检测无法确认每个进程的连接。"
                : "未找到应用隔离安装记录，请检查保护设置。",150,17,695,30).ForeColor = HasStrict ? Gray : Red;
            edgeLandingCheck = new CheckBox { Text = "Edge 也使用此出口", AutoCheck = false,
                Location = new Point(24,51), Size = new Size(205,34) };
            edgeLandingCheck.Click += async delegate { await SetEdgePolicyAsync(!edgeLandingCheck.Checked); };
            apps.Controls.Add(edgeLandingCheck);
            edgePolicyLabel = Line(apps,"",235,50,613,45,15);
            Button action = ActionButton(apps,"查看 Claude 本机连接",23,96,245);
            action.Click += async delegate {
                action.Enabled = false;
                try {
                    await Task.Run(delegate { RunHiddenChecked("powershell.exe",
                        "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(RouterDir,"Test-Claude-Landing.ps1") + "\""); });
                    appConnectionLabel.Text = File.ReadAllText(Path.Combine(RouterDir, "claude-client-check.txt")).Trim() + "  " + DateTime.Now.ToString("HH:mm:ss");
                    appConnectionLabel.ForeColor = Navy;
                } catch { appConnectionLabel.Text = "本机连接读取失败，请重新检查。"; appConnectionLabel.ForeColor = Red; }
                finally { action.Enabled = true; }
            };
            Button edgeTest = ActionButton(apps,"检查 Edge 出口（IP.SB）",282,96,272);
            edgeTest.Click += async delegate { await CheckEdgeExitAsync(); };
            Button diagnose = ActionButton(apps,"导出网络诊断",568,96,280);
            diagnose.Click += async delegate {
                diagnose.Enabled=false;
                try {
                    await Task.Run(delegate {RunHiddenChecked("powershell.exe", "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(RouterDir,@"diagnostics\Get-LandingDiagnostics.ps1") + "\"");});
                    MessageBox.Show(File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"LandingProxyConfigurator\Diagnostics\latest.txt")), "只读诊断结果");
                } catch(Exception ex){MessageBox.Show(ex.Message,"诊断未完成");}
                finally {diagnose.Enabled=true;}
            };
            appConnectionLabel = Line(apps,"本机连接检查只读，不访问 Claude。Code 启动的其他程序需单独核对。",21,146,830,45,15);
            Line(this,"关闭窗口会收进托盘。彻底退出会停止落地并撤销 Edge 接入，保留已有应用隔离规则。",26,638,865,32);
        }

        private void RefreshEdgePolicy()
        {
            if (edgePolicyBusy || edgeLandingCheck == null) return;
            if (!routeBusy && (!EnabledOnDisk() || CoreOwner() == 0)) edgeLease.SetEnabled(false);
            edgeLandingCheck.Checked = edgeLease.Desired;
            edgeLandingCheck.Enabled = edgeLease.Desired || (!routeBusy && edgeLease.Accepted && ExitVerified());
            bool fresh = edgeVerifiedKey == EdgeRouteKey() && DateTime.UtcNow < edgeExpiry;
            edgePolicyLabel.Text = fresh ? edgeVerdict : (!edgeLease.Desired && edgeLease.Accepted && !ExitVerified() ? "未接入，先检测德国出口。" : edgeLease.Status);
            edgePolicyLabel.ForeColor = fresh ? edgeVerdictColor : (edgeLease.Accepted ? Gray : Orange);
        }

        private string edgeVerifiedKey, edgeVerdict;
        private DateTime edgeExpiry;
        private Color edgeVerdictColor;
        private bool EdgeRequested() { return edgeLease.Desired; }

        private string EdgeRouteKey()
        {
            return routeRevision + "|" + edgeLandingCheck.Checked + "|" + RouteKey() + "|" + GetSystemProxy();
        }

        private async Task CheckEdgeExitAsync()
        {
            if (edgePolicyBusy) return;
            RefreshEdgePolicy();
            bool wantLanding = EdgeRequested();
            string key = EdgeRouteKey();
            edgePolicyBusy = true;
            edgeLandingCheck.Enabled = false;
            edgeVerifiedKey = null;
            edgePolicyLabel.Text = "正在核对 Edge 出口，随后打开 IP.SB 查看地区…";
            try {
                string ip = await Task.Run(() => EdgeExitProbe.Run());
                bool matches = MatchesLanding(ip);
                bool known = MatchesServer(ip,"ssh") || MatchesServer(ip,"vless");
                edgeVerdict = "Edge 实测 " + ip + ((wantLanding ? matches : !known)
                    ? (matches ? "，与所选出口一致" : "，未使用这两台服务器")
                    : "，与开关不符！请保存网页并完整重开 Edge 再测");
                edgeVerdictColor = (wantLanding ? matches : !known) ? Green : Red;
            } catch (Exception ex) { edgeVerdict = ex.Message; edgeVerdictColor = Red; }
            finally {
                edgeVerifiedKey = key;
                edgeExpiry = DateTime.UtcNow.AddMinutes(1);
                edgePolicyBusy = false;
                edgeLandingCheck.Enabled = true;
                RefreshEdgePolicy();
            }
        }

        private Task SetEdgePolicyAsync(bool enable)
        {
            try { SetEdgeRequested(enable); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Edge 会话接入", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            return Task.FromResult(0);
        }

        private void SetEdgeRequested(bool enable)
        {
                if (enable) {
                    if (!edgeLease.Accepted)
                        throw new InvalidOperationException("Edge 扩展尚未连接，本次未改变浏览器代理。");
                    foreach (RegistryKey hive in new[] {Registry.CurrentUser, Registry.LocalMachine})
                        using (RegistryKey key = hive.OpenSubKey(@"Software\Policies\Microsoft\Edge"))
                            if (key != null && (key.GetValue("ProxySettings") != null || key.GetValue("ProxyMode") != null))
                                throw new InvalidOperationException("Edge 仍有代理管理策略。先完成旧版迁移；本版本不会覆盖策略。");
                    if (routeBusy || !ExitVerified())
                        throw new InvalidOperationException("请先检测并确认德国出口。");
                }
                edgeVerifiedKey = null;
                edgeLease.SetEnabled(enable);
                RefreshEdgePolicy();
        }

        private string HandleEdgeControl(string command)
        {
            try {
                return (string)Invoke(new Func<string>(delegate {
                    if(command=="on" || command=="off")SetEdgeRequested(command=="on");
                    else if(command!="status")throw new InvalidOperationException("Expected on, off, or status");
                    return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {
                        ok=true, requested=edgeLease.Desired, accepted=edgeLease.Accepted, status=edgeLease.Status,
                        exitText=exitLabel.Text, route=routeLabel.Text, target=targetLabel.Text,
                        version="0.8", healthFailures=health.Failures, repairAttempts=health.Attempts,
                        detail=resultLabel.Text, verified=ExitVerified(), checking=testing, busy=routeBusy
                    });
                }));
            } catch(Exception ex) {
                return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new {ok=false,error=ex.GetBaseException().Message});
            }
        }

        private void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem openItem = new ToolStripMenuItem("打开窗口");
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            openItem.Click += delegate { ShowFromTray(); };

            trayStatusItem = new ToolStripMenuItem("正在读取线路");
            trayStatusItem.Enabled = false;

            ToolStripMenuItem exitItem = new ToolStripMenuItem("彻底退出");
            exitItem.Click += delegate
            {
                allowExit = true;
                Close();
            };

            menu.Items.Add(openItem);
            menu.Items.Add(trayStatusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            trayIcon = new NotifyIcon();
            trayIcon.Icon = SystemIcons.Application;
            trayIcon.Text = "落地代理配置器";
            trayIcon.ContextMenuStrip = menu;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += delegate { ShowFromTray(); };
        }

        private void HandleFormClosing(object sender, FormClosingEventArgs e)
        {
            bool systemExit =
                e.CloseReason == CloseReason.WindowsShutDown ||
                e.CloseReason == CloseReason.TaskManagerClosing;

            if (!allowExit && !systemExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (routeBusy && !systemExit) {
                e.Cancel = true; allowExit = false;
                MessageBox.Show("操作正在进行，完成后请再退出。", "落地代理配置器");
                return;
            }
            CancelExitProbe();
            if (!CleanupOnExit(!systemExit) && !systemExit) {
                e.Cancel = true; allowExit = false; return;
            }
            edgeLease.Dispose();
            if(edgeControl!=null)edgeControl.Dispose();
            if (trayIcon != null)
            {
                trayIcon.Visible = false;
                trayIcon.Dispose();
            }
        }

        private void HideToTray()
        {
            Hide();
            if (!trayNoticeShown && trayIcon != null)
            {
                trayNoticeShown = true;
                trayIcon.ShowBalloonTip(
                    2500,
                    "落地代理配置器仍在运行",
                    "双击托盘图标可恢复；右键选择“彻底退出”才会关闭转发。",
                    ToolTipIcon.Info
                );
            }
        }

        public void ShowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
            RefreshIfStale();
        }

        private Panel CreateCard(Point location, Size size)
        {
            Panel panel = new Panel();
            panel.Location = location;
            panel.Size = size;
            panel.BackColor = Color.White;
            panel.BorderStyle = BorderStyle.FixedSingle;
            return panel;
        }

        private Label CreateSectionTitle(string text, Point location)
        {
            Label label = new Label();
            label.Text = text;
            label.Font = new Font("Microsoft YaHei UI", 22F, FontStyle.Bold, GraphicsUnit.Pixel);
            label.ForeColor = Navy;
            label.AutoSize = true;
            label.Location = location;
            return label;
        }

        private void StyleActionButton(Button button, Color background, Color foreground)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = background;
            button.BackColor = background;
            button.ForeColor = foreground;
            button.Cursor = Cursors.Hand;
        }

        private static int UpstreamChoiceIndex(string choice)
        {
            if (choice == "wanda") return 1;
            return 0;
        }

        private static string UpstreamChoiceFromIndex(int index)
        {
            if (index == 1) return "wanda";
            return "clash";
        }

        private void UpdateUpstreamChoices(int selectedIndex)
        {
            upstreamChoiceBox.Items.Clear();
            upstreamChoiceBox.Items.Add("Clash（" + stagedClashEndpoint + "）");
            upstreamChoiceBox.Items.Add("Wanda（127.0.0.1:7892）");
            upstreamChoiceBox.SelectedIndex = selectedIndex;
        }

        private void EditUpstreamAddress()
        {
            if (routeBusy) return;
            using (Form dialog = new Form())
            {
                dialog.Text = "上游代理 · 高级设置";
                dialog.ClientSize = new Size(620, 252);
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
                dialog.MaximizeBox = false; dialog.MinimizeBox = false;
                dialog.Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel);
                dialog.Controls.Add(new Label { Text = "Clash 本地 HTTP / 混合接口", AutoSize = true, Location = new Point(24, 22) });
                TextBox endpoint = new TextBox { Text = stagedClashEndpoint, Location = new Point(24, 56), Size = new Size(568, 32) };
                dialog.Controls.Add(endpoint);
                dialog.Controls.Add(new Label { Text = "Wanda：127.0.0.1:7892（当前版本固定接口）", AutoSize = true, Location = new Point(24, 102), ForeColor = Gray });
                dialog.Controls.Add(new Label { Text = "确定后请选 Clash，点击开启或重连才会生效。", AutoSize = true, Location = new Point(24, 145), ForeColor = Gray });
                Button accept = new Button { Text = "确定", Location = new Point(370, 194), Size = new Size(104, 38) };
                Button cancel = new Button { Text = "取消", Location = new Point(488, 194), Size = new Size(104, 38), DialogResult = DialogResult.Cancel };
                accept.Click += delegate {
                    try {
                        string value = NormalizeEndpoint(endpoint.Text);
                        int port = ParseEndpointPort(value);
                        if (!value.StartsWith("127.0.0.1:", StringComparison.Ordinal) || port == 18485)
                            throw new InvalidOperationException("请填写本机上游接口 127.0.0.1:端口，不能使用落地自身端口。");
                        int selection = upstreamChoiceBox.SelectedIndex;
                        stagedClashEndpoint = value;
                        UpdateUpstreamChoices(selection);
                        dialog.DialogResult = DialogResult.OK;
                    } catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "地址无效", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                dialog.Controls.Add(accept); dialog.Controls.Add(cancel);
                dialog.AcceptButton = accept; dialog.CancelButton = cancel;
                dialog.ShowDialog(this);
            }
        }

        private static string NormalizeEndpoint(string value)
        {
            string endpoint = (value ?? "").Trim();
            if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) endpoint = endpoint.Substring(7);
            if (endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) endpoint = endpoint.Substring(8);
            string[] parts = endpoint.Split(':');
            int port;
            if (parts.Length != 2 || String.IsNullOrWhiteSpace(parts[0]) || !Int32.TryParse(parts[1], out port) || port < 1 || port > 65535)
                throw new InvalidOperationException("接口格式应为 host:port，例如 127.0.0.1:7980");
            if (!System.Text.RegularExpressions.Regex.IsMatch(parts[0], @"^[a-zA-Z0-9.-]+$"))
                throw new InvalidOperationException("接口主机名无效");
            return parts[0] + ":" + port;
        }

        private static string ReadClashEndpoint()
        {
            try {
                string endpoint = NormalizeEndpoint(File.ReadAllText(ClashEndpointFile));
                if (endpoint.StartsWith("127.0.0.1:",StringComparison.Ordinal) && ParseEndpointPort(endpoint) != 18485)
                    return endpoint;
            } catch { }
            return "127.0.0.1:7890";
        }

        private static int ParseEndpointPort(string endpoint)
        {
            int port;
            return Int32.TryParse(endpoint.Split(':').Last(), out port) ? port : 7980;
        }

        private static bool IsListening(int port)
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties()
                    .GetActiveTcpListeners()
                    .Any(endpoint => endpoint.Port == port);
            }
            catch { return false; }
        }

        private static string GetSystemProxy()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(InternetSettings))
                {
                    int enabled = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
                    return enabled == 1 ? Convert.ToString(key.GetValue("ProxyServer", "")) : "";
                }
            }
            catch { return ""; }
        }

        private bool CleanupOnExit(bool interactive)
        {
            if (cleanupDone) return true;
            edgeLease.SetEnabled(false);
            try { RunCleanup(); cleanupDone = true; return true; }
            catch (Exception ex) {
                try { File.AppendAllText(Path.Combine(RouterDir, "cleanup-errors.log"), DateTime.UtcNow.ToString("o") + " " + ex.Message + Environment.NewLine); } catch { }
                if (interactive) MessageBox.Show("停止未完成，程序仍保留：" + ex.Message,
                    "停止失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static void RunCleanup()
        {
            if (EnabledOnDisk() || CoreOwner() != 0)
                RunHiddenChecked("powershell.exe", "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(StrictDir, "Set-StrictUpstream.ps1") + "\" -Stop");
        }

        private static void RunHiddenChecked(string file, string arguments, int timeoutMs = 90000)
        {
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = file;
            info.Arguments = arguments;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardError = true;
            Process process = Process.Start(info);
            Task<string> errorRead = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
                throw new InvalidOperationException("操作超时");
            if (process.ExitCode != 0)
                throw new InvalidOperationException(errorRead.Wait(750) ? "应用失败：" + errorRead.Result.Trim() : "应用未完成，请检查出口。");
        }

    }
}
