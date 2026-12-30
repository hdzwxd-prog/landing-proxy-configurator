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

        private static bool EnabledOnDisk()
        {
            try { return File.ReadAllText(Path.Combine(StrictDir, "enabled.txt")).Trim() == "true"; }
            catch { return false; }
        }
        private static string ReadStrictChoice() { return Current().Choice; }
        private static string ReadExit() { return Current().Exit; }
        private static string transport { get { return Current().Transport=="SSH" ? "SSH 22" : "VLESS 443"; } }
        private long shownStamp;
        private bool staged;
        private string lastAttempt = "";
        private DateTime attemptUntil;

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
            staged=false;
            shownStamp=ConfigStamp();
            if (!Current().Valid) return;
            string active = ReadExit();
            exitChoiceBox.SelectedIndex = active == "ssh" ? 1 : active == "vless" ? 0 : -1;
            stagedClashEndpoint = Current().Choice=="clash" ? "127.0.0.1:"+Current().Port : ReadClashEndpoint();
            UpdateUpstreamChoices(UpstreamChoiceIndex(ReadStrictChoice()));
        }

        private async Task ChangeRouteAsync(bool stop, bool recover, int failedOwner = 0, long stamp = 0)
        {
            if (routeBusy || allowExit) return;
            if (!stop && !recover && shownStamp!=ConfigStamp()) {
                RestoreActiveChoice();
                resultLabel.Text="线路刚被更新，已同步选项。请重新确认。";
                return;
            }
            if (recover) {
                if(Blocked || !Current().Valid)return;
                if (!EnabledOnDisk() || CoreOwner() != failedOwner ||
                    (failedOwner == 0 && IsListening(18485)) || (stamp != 0 && ConfigStamp() != stamp)) return;
                stamp = ConfigStamp();
            }
            string choice = UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex);
            if (!recover && !stop && (exitChoiceBox.SelectedIndex < 0 || upstreamChoiceBox.SelectedIndex < 0)) return;
            string selected = exitChoiceBox.SelectedIndex == 1 ? "ssh" : "vless";
            string endpoint = choice == "wanda" ? "127.0.0.1:7892" : stagedClashEndpoint;
            if (!stop && !recover && !IsListening(ParseEndpointPort(endpoint))) {
                RestoreActiveChoice();
                history.Add(EventKind.Reject,Current(),Fault.Upstream,null,choice+"-"+(selected=="ssh"?"212":"192"));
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
            lastAttempt="";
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
                        if (!recover && choice == "clash") { try { File.WriteAllText(ClashEndpointFile,endpoint); } catch(IOException) {} }
                    }
                });
                if (!recover && !stop && ReadExit() != selected) throw new InvalidOperationException("未应用所选出口");
                if(!recover && !stop && (ReadStrictChoice()!=choice || Current().Port!=ParseEndpointPort(endpoint)))
                    throw new InvalidOperationException("上游状态与选择不一致");
                if (!stop && (!EnabledOnDisk() || CoreOwner() == 0)) throw new InvalidOperationException("入口未就绪");
                if(!stop && !recover) { interlock=false; rejectedOwner=0; }
                applied = true;
                RestoreActiveChoice();
                history.Add(stop?EventKind.Stop:recover?EventKind.Recover:EventKind.Switch,Current(),Fault.None);
                health.Reset(RouteKey(),recover);
                if (recover) strictRecoveryAfter = DateTime.UtcNow.AddSeconds(20);
                resultLabel.Text = stop ? "已停止。系统代理保持不变。" :
                    String.Format("{0}，耗时 {1:0.00} 秒。出口验证结果见上方。",
                        recover ? "已重建原线路" : previousOwner == CoreOwner() ? "已切换" : "服务已启动", operationTime.Elapsed.TotalSeconds);
            } catch (Exception error) {
                RestoreActiveChoice();
                bool retained = previousOwner > 0 && CoreOwner() == previousOwner && EnabledOnDisk()
                    && error.Message.Contains("PREFLIGHT_");
                Fault fault=Fault.Unknown;
                string observed=null;
                string reason="操作未完成";
                var match=System.Text.RegularExpressions.Regex.Match(error.Message,@"PREFLIGHT_IP_MISMATCH(?:_(ssh|vless)_([0-9a-fA-F:.]+))?");
                if(match.Success) {
                    fault=Fault.Address;
                    observed=match.Groups[2].Value;
                    reason=(match.Groups[1].Value=="ssh"?"SSH ":match.Groups[1].Value=="vless"?"VLESS ":"")+
                        "出口不符 "+RouteState.Mask(observed);
                } else if(error.Message.Contains("PREFLIGHT_UPSTREAM")) {reason="上游已变化";fault=Fault.Upstream;}
                else if(error.Message.Contains("PREFLIGHT_DNS")) {reason="VLESS 域名与目标不符或无法核实";fault=Fault.Policy;}
                else if(error.Message.Contains("PREFLIGHT_UNREACHABLE")) {reason="未测到出口";fault=Fault.Transport;}
                history.Add(EventKind.Reject,Current(),fault,observed,choice+"-"+(selected=="ssh"?"212":"192"));
                lastAttempt=DateTime.Now.ToString("HH:mm:ss")+"  "+candidate+"  "+reason;
                attemptUntil=DateTime.Now.AddSeconds(30);
                resultLabel.Text = stop ? "未能确认停止，请检查服务。" :
                    recover ? "同线路恢复未成功，稍后复查。" : "上次尝试 "+lastAttempt+
                    (retained ? "，未切换" : "，请核对状态");
                resultLabel.ForeColor = retained ? Orange : Red;
            } finally {
                routeBusy = false;
                operationTime.Stop();
                statusTimer.Interval = 2000;
                RefreshStatus();
            }
            if (!stop && (applied || (!recover && CoreOwner() > 0)) && !IsDisposed) StartBackgroundProbe();
        }

        private void StageSelection()
        {
            if(routeBusy || allowExit)return;
            staged=ReadExit()!=(exitChoiceBox.SelectedIndex==1?"ssh":"vless") ||
                ReadStrictChoice()!=UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex) ||
                (upstreamChoiceBox.SelectedIndex==0 && stagedClashEndpoint!="127.0.0.1:"+Current().Port);
            resultLabel.Text=staged?"尚未应用。点击验证并切换，验证失败不改变现有线路。":"选择与当前配置一致。";
            resultLabel.ForeColor=Gray;
            RefreshStatus();
        }

        private void RefreshStatus()
        {
            bool enabled = EnabledOnDisk();
            int owner = CoreOwner();
            if(!routeBusy && shownStamp!=ConfigStamp()) {
                RestoreActiveChoice();
                measurement=null;
                lastAttempt="";
                interlock=false;
                appConnectionLabel.Text="线路已更新，请重新核对应用连接。";
                edgeVerifiedKey=null;
                resultLabel.Text="已同步保存的线路，按上方实测结果判断连接。";
                resultLabel.ForeColor=Gray;
            }
            if(!routeBusy && !staged && lastAttempt!="" && DateTime.Now>=attemptUntil && ExitVerified()){
                resultLabel.Text="当前线路正常。上次切换记录可在网络诊断中查看。";
                resultLabel.ForeColor=Gray;
                lastAttempt="";
            }
            string choice = ReadStrictChoice();
            string current = ReadExit();
            targetLabel.Text = current == "ssh" ? "目标   212.121.132.230   ·   NAS04  /  SSH 22" :
                current == "vless" ? "目标   192.248.188.234   ·   Vultr 机房  /  " + transport : "无法识别当前目标";
            string upstream = choice == "wanda" ? "Wanda  127.0.0.1:7892" :
                choice == "clash" ? "Clash  127.0.0.1:" + Current().Port : "上游未知";
            routeLabel.Text = (owner > 0 ? "入口 18485   →   " : "上次选择    ") + upstream +
                (current == "ssh" ? "   →   SSH 22   →   NAS04" :
                 current == "vless" ? "   →   " + transport + "   →   Vultr" : "");
            if(!Current().Valid)routeLabel.Text="配置不完整，无法核对线路";
            applyUpstreamButton.Text = staged ? "验证并切换" : owner > 0 ? "重新连接" : "开启落地";
            stopButton.Enabled = !routeBusy && (enabled || owner > 0);
            applyUpstreamButton.Enabled = advancedUpstreamButton.Enabled = upstreamChoiceBox.Enabled = exitChoiceBox.Enabled = !routeBusy;
            testButton.Enabled = !Blocked && !routeBusy && !testing && enabled && owner > 0;
            RenderExit(owner);
            if (trayStatusItem != null) trayStatusItem.Text = exitLabel.Text;
            RefreshEdgePolicy();
            if (!staged && !Blocked && Current().Valid && !routeBusy && !testing && enabled && owner == 0 && IsHandleCreated && !allowExit &&
                DateTime.UtcNow > strictRecoveryAfter && !IsListening(18485)) {
                strictRecoveryAfter = DateTime.UtcNow.AddSeconds(20);
                BeginInvoke(new Action(async delegate { await RecoverMissingAsync(); }));
            }
        }
    }
}
