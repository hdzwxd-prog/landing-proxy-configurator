using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GermanyProxyManager
{
    internal sealed partial class MainForm
    {
        private static readonly string StrictDir = Path.Combine(RouterDir, "StrictGermany");
        private DateTime strictRecoveryAfter;
        private bool HasStrict { get { return File.Exists(Path.Combine(StrictDir, "isolation-install.json")); } }

        private static bool EnabledOnDisk()
        {
            try { return File.ReadAllText(Path.Combine(StrictDir, "enabled.txt")).Trim() == "true"; }
            catch { return false; }
        }
        private static string ReadStrictChoice()
        {
            try { return File.ReadAllText(Path.Combine(StrictDir,"upstream-choice.txt")).Trim(); }
            catch { return "unknown"; }
        }

        private static long lastConfigWrite;
        private static string lastExit;
        private static string transport;
        private static string ReadExit()
        {
            try {
                string path = Path.Combine(StrictDir,"config.json");
                long stamp = File.GetLastWriteTimeUtc(path).Ticks;
                if (stamp == lastConfigWrite && lastExit != null) return lastExit;
                lastExit = null;
                lastConfigWrite = stamp;
                var json = File.ReadAllText(path);
                var config = new System.Web.Script.Serialization.JavaScriptSerializer()
                    .Deserialize<System.Collections.Generic.Dictionary<string,object>>(json);
                var rules = config["rules"] as System.Collections.ArrayList;
                if (rules != null && rules.Count == 1) {
                    if ((string)rules[0] == "MATCH,Germany-SSH") return lastExit = "ssh";
                    if ((string)rules[0] == "MATCH,Germany-VLESS") {
                        transport = "未知协议";
                        foreach (System.Collections.Generic.Dictionary<string,object> node in (System.Collections.ArrayList)config["proxies"])
                            if ((string)node["name"] == "Germany-VLESS")
                                transport = (string)node["type"] == "ssh" ? "SSH 22" : "VLESS 443";
                        return lastExit = "vless";
                    }
                }
            } catch { }
            return "unknown";
        }

        private readonly System.Diagnostics.Stopwatch operationTime = new System.Diagnostics.Stopwatch();
        private string stage;
        private string ProgressText()
        {
            return stage + "…    " + operationTime.Elapsed.TotalSeconds.ToString("0.0") + " 秒";
        }
        private void UpdateProgress()
        {
            exitLabel.Text = ProgressText();
            if (trayStatusItem != null) trayStatusItem.Text = exitLabel.Text;
        }

        private void RestoreActiveChoice()
        {
            if (!EnabledOnDisk() || CoreOwner() == 0) return;
            string active = ReadExit();
            exitChoiceBox.SelectedIndex = active == "ssh" ? 1 : active == "vless" ? 0 : -1;
            stagedClashEndpoint = ReadClashEndpoint();
            UpdateUpstreamChoices(UpstreamChoiceIndex(ReadStrictChoice()));
        }

        private async Task ChangeRouteAsync(bool stop, bool recover, int failedOwner = 0, long stamp = 0)
        {
            if (routeBusy || allowExit) return;
            if (recover) {
                if (!EnabledOnDisk() || CoreOwner() != failedOwner ||
                    (failedOwner == 0 && IsListening(18485)) || (stamp != 0 && ConfigStamp() != stamp)) return;
                stamp = ConfigStamp();
            }
            string choice = UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex);
            if (!recover && !stop && exitChoiceBox.SelectedIndex < 0) return;
            string selected = exitChoiceBox.SelectedIndex == 1 ? "ssh" : "vless";
            string endpoint = choice == "wanda" ? "127.0.0.1:7892" : stagedClashEndpoint;
            if (!stop && !recover && !IsListening(ParseEndpointPort(endpoint))) {
                RestoreActiveChoice();
                resultLabel.Text = "未检测到 " + endpoint + "，请先启动相应的上游。原设置未改动。";
                resultLabel.ForeColor = Red;
                return;
            }
            int previousOwner = CoreOwner();
            bool switching = !stop && !recover && previousOwner > 0;
            routeBusy = true;
            routeRevision++;
            CancelExitProbe();
            operationTime.Restart();
            statusTimer.Interval = 250;
            string candidate = (choice == "wanda" ? "Wanda" : "Clash") +
                (selected == "ssh" ? " → 212（SSH 22）" : " → 192");
            stage = stop ? "正在停止服务" : recover ? "正在恢复原线路" : "试连并验证 " + candidate;
            appConnectionLabel.Text = "上次应用检查结果已清除，需重新核对本机连接。";
            appConnectionLabel.ForeColor = Gray;
            measurement = null;
            edgeVerifiedKey = null;
            if (stop) edgeLease.SetEnabled(false);
            resultLabel.Text = stop ? "停止后保留应用隔离设置。" : recover ? "正在重建原线路。" :
                "使用独立端口核对公网 IP，通过后才应用。";
            resultLabel.ForeColor = Gray;
            RefreshStatus();
            bool applied = false;
            try {
                await Task.Run(delegate {
                    if (stop) RunCleanup();
                    else {
                        string script = recover ? "Repair-StrictGermany.ps1" : "Set-StrictUpstream.ps1";
                        string args = recover ? " -ExpectedOwner " + failedOwner + " -Stamp " + stamp : " -ExitServer " + selected + " -Choice " + choice + " -Endpoint \"" + endpoint + "\"";
                        if (switching) args += " -FastSwitch";
                        RunHiddenChecked("powershell.exe", "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(StrictDir,script) + "\" -VerifyInManager" + args);
                        if (!recover && choice == "clash") File.WriteAllText(ClashEndpointFile,endpoint);
                    }
                });
                if (!recover && !stop && ReadExit() != selected) throw new InvalidOperationException("未应用所选出口");
                if (!stop && (!EnabledOnDisk() || CoreOwner() == 0)) throw new InvalidOperationException("入口未就绪");
                applied = true;
                health.Reset(RouteKey(),recover);
                if (recover) strictRecoveryAfter = DateTime.UtcNow.AddSeconds(20);
                resultLabel.Text = stop ? "已停止。系统代理保持不变。" :
                    String.Format("{0}，耗时 {1:0.00} 秒。出口验证结果见上方。",
                        recover ? "已重建原线路" : previousOwner == CoreOwner() ? "已切换" : "服务已启动", operationTime.Elapsed.TotalSeconds);
            } catch (Exception error) {
                RestoreActiveChoice();
                bool retained = previousOwner > 0 && CoreOwner() == previousOwner && EnabledOnDisk()
                    && error.Message.Contains("PREFLIGHT_");
                string reason = error.Message.Contains("PREFLIGHT_UPSTREAM") ? "上游未启动或已变化" :
                    error.Message.Contains("PREFLIGHT_IP_MISMATCH") ? "实测 IP 与所选出口不符" :
                    error.Message.Contains("PREFLIGHT_UNREACHABLE") ? "未能验证出口" : "操作未完成";
                resultLabel.Text = stop ? "未能确认停止，请检查服务。" :
                    recover ? "未能恢复原线路，稍后复查。" : candidate + " " + reason +
                    (retained ? "，保留原线路。" : "，请检查上方实际状态。");
                resultLabel.ForeColor = Red;
            } finally {
                routeBusy = false;
                operationTime.Stop();
                statusTimer.Interval = 2000;
                RefreshStatus();
            }
            if (!stop && (applied || (!recover && CoreOwner() > 0)) && !IsDisposed) StartBackgroundProbe();
        }

        private async Task CommitSelectionAsync()
        {
            if (routeBusy || allowExit || exitChoiceBox.SelectedIndex < 0 || upstreamChoiceBox.SelectedIndex < 0) return;
            if (!EnabledOnDisk() || CoreOwner() == 0) {
                resultLabel.Text = "已选择。点击开启落地后生效。";
                resultLabel.ForeColor = Gray;
                return;
            }
            if (ReadExit() == (exitChoiceBox.SelectedIndex == 1 ? "ssh" : "vless") &&
                ReadStrictChoice() == UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex) &&
                (upstreamChoiceBox.SelectedIndex == 1 || stagedClashEndpoint == ReadClashEndpoint())) return;
            await ChangeRouteAsync(false,false);
        }

        private void RefreshStatus()
        {
            bool enabled = EnabledOnDisk();
            int owner = CoreOwner();
            string choice = ReadStrictChoice();
            string current = ReadExit();
            targetLabel.Text = current == "ssh" ? "目标   212.121.132.230   ·   NAS04  /  SSH 22" :
                current == "vless" ? "目标   192.248.188.234   ·   Vultr 机房  /  " + transport : "无法识别当前目标";
            string upstream = choice == "wanda" ? "Wanda  127.0.0.1:7892" :
                choice == "clash" ? "Clash  " + ReadClashEndpoint() : "上游未知";
            routeLabel.Text = (owner > 0 ? "入口 18485   →   " : "上次选择    ") + upstream +
                (current == "ssh" ? "   →   SSH 22   →   NAS04" :
                 current == "vless" ? "   →   " + transport + "   →   Vultr" : "");
            applyUpstreamButton.Text = owner > 0 ? "重新连接" : "开启落地";
            stopButton.Enabled = !routeBusy && (enabled || owner > 0);
            applyUpstreamButton.Enabled = advancedUpstreamButton.Enabled = upstreamChoiceBox.Enabled = exitChoiceBox.Enabled = !routeBusy;
            testButton.Enabled = !routeBusy && !testing && enabled && owner > 0;
            RenderExit(owner);
            if (trayStatusItem != null) trayStatusItem.Text = exitLabel.Text;
            RefreshEdgePolicy();
            if (!routeBusy && !testing && enabled && owner == 0 && IsHandleCreated && !allowExit &&
                DateTime.UtcNow > strictRecoveryAfter && !IsListening(18485)) {
                strictRecoveryAfter = DateTime.UtcNow.AddSeconds(20);
                BeginInvoke(new Action(async delegate { await ChangeRouteAsync(false,true); }));
            }
        }
    }
}
