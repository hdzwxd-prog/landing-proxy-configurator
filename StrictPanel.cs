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
                    if ((string)rules[0] == "MATCH,Germany-VLESS") return lastExit = "vless";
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

        private async Task ChangeRouteAsync(bool stop, bool recover)
        {
            if (routeBusy || testing || allowExit || (recover && (!EnabledOnDisk() || IsListening(18485)))) return;
            string choice = UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex);
            if (!recover && !stop && exitChoiceBox.SelectedIndex < 0) return;
            string selected = exitChoiceBox.SelectedIndex == 1 ? "ssh" : "vless";
            string endpoint = choice == "wanda" ? "127.0.0.1:7892" : stagedClashEndpoint;
            if (!stop && !recover && !IsListening(ParseEndpointPort(endpoint))) {
                resultLabel.Text = "未检测到 " + endpoint + "，请先启动相应的上游。原设置未改动。";
                resultLabel.ForeColor = Red;
                return;
            }
            routeBusy = true;
            operationTime.Restart();
            statusTimer.Interval = 250;
            stage = stop ? "正在停止服务" : recover ? "正在恢复原线路" : "正在校验配置并启动服务";
            measurement = null;
            edgeVerifiedKey = null;
            if (stop) edgeLease.SetEnabled(false);
            resultLabel.Text = stop ? "停止后保留应用隔离设置。" : "服务就绪后将核对出口 IP，不自动切换线路。";
            resultLabel.ForeColor = Gray;
            RefreshStatus();
            bool applied = false;
            try {
                await Task.Run(delegate {
                    if (stop) RunCleanup();
                    else {
                        string script = recover ? "Start-StrictGermany.ps1" : "Set-StrictUpstream.ps1";
                        string args = recover ? "" : " -ExitServer " + selected + " -Choice " + choice + " -Endpoint \"" + endpoint + "\"";
                        RunHiddenChecked("powershell.exe", "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(StrictDir,script) + "\" -VerifyInManager" + args);
                        if (!recover && choice == "clash") File.WriteAllText(ClashEndpointFile,endpoint);
                    }
                });
                if (!recover && !stop && ReadExit() != selected) throw new InvalidOperationException("未应用所选出口");
                if (!stop && (!EnabledOnDisk() || CoreOwner() == 0)) throw new InvalidOperationException("入口未就绪");
                applied = true;
                resultLabel.Text = stop ? "已停止。系统代理保持不变。" : "服务已就绪，正在核对所选出口。";
            } catch {
                resultLabel.Text = stop ? "未能确认停止，请检查服务。" : "应用或校验失败。请核对上方目标与实测地址，未自动切换。";
                resultLabel.ForeColor = Red;
            } finally {
                routeBusy = false;
                operationTime.Stop();
                statusTimer.Interval = 2000;
                RefreshStatus();
            }
            if (stop || !applied || IsDisposed) return;
            double ready = operationTime.Elapsed.TotalSeconds;
            operationTime.Start();
            await TestExitAsync(true);
            operationTime.Stop();
            if (IsDisposed) return;
            double elapsed = operationTime.Elapsed.TotalSeconds;
            resultLabel.ForeColor = Gray;
            resultLabel.Text = String.Format("上次操作    服务就绪 {0:0.0} 秒    出口检测 {1:0.0} 秒    共 {2:0.0} 秒",
                ready, elapsed - ready, elapsed);
        }

        private void RefreshStatus()
        {
            bool enabled = EnabledOnDisk();
            int owner = CoreOwner();
            string choice = ReadStrictChoice();
            string current = ReadExit();
            targetLabel.Text = current == "ssh" ? "目标   212.121.132.230   ·   NAS04  /  SSH" :
                current == "vless" ? "目标   192.248.188.234   ·   Vultr 机房" : "无法识别当前目标";
            string upstream = choice == "wanda" ? "Wanda  127.0.0.1:7892" :
                choice == "clash" ? "Clash  " + ReadClashEndpoint() : "上游未知";
            routeLabel.Text = (owner > 0 ? "本机入口  127.0.0.1:18485     →     " : "上次选择    ") + upstream;
            applyUpstreamButton.Text = owner > 0 ? "应用并重连" : "开启落地";
            stopButton.Enabled = !testing && !routeBusy && (enabled || owner > 0);
            applyUpstreamButton.Enabled = advancedUpstreamButton.Enabled = upstreamChoiceBox.Enabled = exitChoiceBox.Enabled = !routeBusy && !testing;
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
