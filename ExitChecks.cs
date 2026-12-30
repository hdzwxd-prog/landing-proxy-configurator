using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Threading;
using System.Windows.Forms;

namespace GermanyProxyManager
{
    internal sealed partial class MainForm
    {
        private sealed class ExitMeasurement
        {
            internal readonly string Route;
            internal readonly string Address;
            internal readonly string Error;
            internal readonly bool Unreachable;
            internal readonly Fault Failure;
            internal readonly DateTime CheckedAt = DateTime.Now;

            internal ExitMeasurement(string route, string address, string error, bool unreachable = false, Fault failure = Fault.None)
            {
                Route = route;
                Address = address;
                Error = error;
                Unreachable = unreachable;
                Failure = failure==Fault.None && error!=null ? Fault.Unknown : failure;
            }

            internal bool Fresh {
                get {
                    double age = (DateTime.Now - CheckedAt).TotalSeconds;
                    return age >= 0 && age < 60;
                }
            }
        }

        private ExitMeasurement measurement;
        private CancellationTokenSource activeProbe;
        private bool testing { get { return activeProbe != null; } }
        private int routeRevision;

        private void CancelExitProbe()
        {
            var previous = activeProbe;
            activeProbe = null;
            if (previous != null) previous.Cancel();
        }

        private static int CoreOwner()
        {
            return ListenerOwner(18485, Path.Combine(StrictDir,"strict-germany-core.exe"));
        }

        private static string RouteKey()
        {
            var route=Current();
            return CoreOwner()+"|"+route.Tag+"|"+EnabledOnDisk()+"|"+route.Stamp;
        }

        private static bool MatchesLanding(string ip)
        {
            return MatchesServer(ip,ReadExit());
        }

        private static bool MatchesServer(string ip, string server)
        {
            if (server == "ssh") return ip == "212.121.132.230";
            if (server != "vless") return false;
            IPAddress parsed;
            return IPAddress.TryParse(ip, out parsed) && (parsed.ToString() == "192.248.188.234" ||
                parsed.Equals(IPAddress.Parse("2a05:f480:1800:2d04:5400:5ff:fe92:1848")));
        }

        private bool ExitVerified()
        {
            return State()==Phase.Verified;
        }

        private async void RefreshIfStale()
        {
            RefreshStatus();
            if (measurement == null || !measurement.Fresh) await TestExitAsync();
        }

        private async void StartBackgroundProbe()
        {
            try { await TestExitAsync(); }
            catch (Exception) {
                if (!IsDisposed && !testing && !routeBusy) {
                    exitLabel.Text = "出口未确认，请重新检测";
                    exitLabel.ForeColor = Red;
                }
            }
        }

        private async Task TestExitAsync()
        {
            if (Blocked || testing || routeBusy || allowExit || !EnabledOnDisk() || CoreOwner() == 0) return;
            string route = RouteKey();
            string target = ReadExit();
            long stamp = ConfigStamp();
            int owner = CoreOwner();
            bool rebuild = false;
            bool wasFailing = health.Failures > 0 || (measurement != null && !MatchesServer(measurement.Address,target));
            var probe = new CancellationTokenSource();
            activeProbe = probe;
            operationTime.Restart();
            statusTimer.Interval = 250;
            stage = measurement != null && measurement.Fresh && measurement.Route == route && MatchesServer(measurement.Address,target)
                ? "上次实测 " + measurement.Address + "，正在复测" : "后台检测出口，尚未确认";
            RefreshStatus();
            ExitMeasurement result = null;
            try {
                var profile=Current();
                if(!profile.Valid)
                    result=new ExitMeasurement(route,null,"无法读取有效配置",false,Fault.Unknown);
                else if(!IsListening(profile.Port))
                    result=new ExitMeasurement(route,null,profile.Source+" "+profile.Port+" 未监听，等待恢复",false,Fault.Upstream);
                else
                    result=await Task.Run(()=>InspectExit(profile,owner,route,probe.Token));
                if (probe.IsCancellationRequested || route != RouteKey()) return;
                if(await GuardResultAsync(result,owner,stamp,target))return;
                bool matched = MatchesServer(result.Address,target);
                bool retry = health.Record(route,DateTime.UtcNow,matched,result.Unreachable);
                if (matched && wasFailing && !staged && lastAttempt=="") {
                    resultLabel.Text = "原线路已恢复，出口验证通过。";
                    resultLabel.ForeColor = Green;
                } else if (!matched && !staged) {
                    resultLabel.ForeColor = Orange;
                    resultLabel.Text = result.Failure==Fault.Upstream ? "等待所选上游，不自动切换。" : !result.Unreachable ? "出口未确认，保留原设置，稍后复测。" :
                        health.Failures == 1 ? "首次超时，3 秒后复测。当前连接保留。" :
                        "连续超时，6 秒后复测。仅在同线路试连成功后重建。";
                }
                if (retry && !staged) {
                    stage = "同时复查原连接和同线路新连接";
                    resultLabel.Text = "仅在原连接仍不可用且新连接出口匹配时重建。";
                    var trial = Task.Run(() => CheckFreshSession(target,stamp,probe.Token));
                    var recheck = Task.Run(() => InspectExit(profile,owner,route,probe.Token));
                    await Task.WhenAll(trial,recheck);
                    if (probe.IsCancellationRequested || route != RouteKey()) return;
                    result = recheck.Result;
                    if(await GuardResultAsync(result,owner,stamp,target))return;
                    rebuild = health.ConfirmRepair(route,DateTime.UtcNow,trial.Result,result.Unreachable);
                    if (!result.Unreachable) {
                        matched = MatchesServer(result.Address,target);
                        health.Record(route,DateTime.UtcNow,matched,false);
                        resultLabel.Text = matched ? "原线路已恢复，取消重连。" : "无法确认原出口，暂停自动重连。";
                        resultLabel.ForeColor = matched ? Green : Red;
                    } else if (!trial.Result) {
                        resultLabel.Text = "原连接和同线路试连都未通过，保留当前线路，继续检测。";
                    }
                }
            } catch (OperationCanceledException) { }
              catch (Exception) {
                if (!probe.IsCancellationRequested && route == RouteKey()) {
                    result = new ExitMeasurement(route,null,"检测异常，稍后复测");
                    health.Record(route,DateTime.UtcNow,false,false);
                    resultLabel.Text = "未能完成验证，保留原线路。";
                    resultLabel.ForeColor = Orange;
                }
            }
            finally {
                // Even A -> B -> A must ignore A's first result and its timer cleanup.
                if (activeProbe == probe) {
                    activeProbe = null;
                    if (!IsDisposed && !allowExit) {
                        if (!routeBusy && route == RouteKey()) measurement = result;
                        statusTimer.Interval = 2000;
                        operationTime.Stop();
                        RefreshStatus();
                    }
                }
                probe.Dispose();
            }
            if (rebuild && !staged && !IsDisposed && !allowExit && route == RouteKey() && stamp == ConfigStamp())
                await ChangeRouteAsync(false,true,owner,stamp);
        }

        private static ExitMeasurement InspectExit(RouteProfile profile,int owner,string route,CancellationToken token)
        {
            var failure=InspectRule(profile,owner);
            if(failure!=Fault.None)return new ExitMeasurement(route,null,
                failure==Fault.Policy?"转发规则与配置不符":"控制接口未确认，暂不判定出口",false,failure);
            return CheckExit(18485,Path.Combine(StrictDir,"strict-germany-core.exe"),route,token);
        }
        private async Task<bool> GuardResultAsync(ExitMeasurement result,int owner,long stamp,string target)
        {
            bool wrong=result.Address!=null && !MatchesServer(result.Address,target);
            var fault=wrong?Fault.Address:result.Failure;
            history.Add(EventKind.Probe,Current(),fault,result.Address);
            if(!wrong && fault!=Fault.Policy)return false;
            await BlockUnexpectedAsync(owner,stamp,new ExitMeasurement(result.Route,result.Address,"出口或规则异常",false,fault));
            return true;
        }

        private async Task RecoverMissingAsync()
        {
            if(Blocked || routeBusy || testing || allowExit || !EnabledOnDisk() || CoreOwner()!=0 ||
                IsListening(18485) || !Current().Valid || staged)return;
            string route=RouteKey();
            string target=ReadExit();
            long stamp=ConfigStamp();
            var probe=new CancellationTokenSource();
            activeProbe=probe;
            operationTime.Restart();
            stage="入口已断开，独立验证原线路";
            bool ok=false;
            try {
                ok=await Task.Run(()=>CheckFreshSession(target,stamp,probe.Token));
                if(probe.IsCancellationRequested || route!=RouteKey())return;
                history.Add(EventKind.Restart,Current(),ok?Fault.None:Fault.Transport);
                if(!ok){
                    resultLabel.Text="原线路未通过试连，保持断开，稍后复查。";
                    resultLabel.ForeColor=Orange;
                }
            } catch {ok=false;}
            finally {
                if(activeProbe==probe){activeProbe=null;operationTime.Stop();}
                probe.Dispose();
            }
            if(ok && !allowExit && !Blocked && !staged && !routeBusy && route==RouteKey())
                await ChangeRouteAsync(false,true,0,stamp);
        }

        private static ExitMeasurement CheckExit(int port, string program, string route, CancellationToken cancellation)
        {
            int owner = ListenerOwner(port, program);
            if (owner == 0) return new ExitMeasurement(route, null, "无法核实入口进程",false,Fault.Listener);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            using (var pair = CancellationTokenSource.CreateLinkedTokenSource(cancellation)) {
                var token = pair.Token;
                var primary = Task.Run(() => QuerySite("https://api.ipify.org",port,program,owner,route,token));
                // Avoid doubling normal traffic. A slow primary need not consume both timeouts.
                if (primary.Wait(2000,cancellation) && primary.Result.Address != null)
                    return primary.Result;
                var backup = Task.Run(() => QuerySite("https://ipinfo.io/ip",port,program,owner,route,token));
                var first = Task.WhenAny(primary,backup).GetAwaiter().GetResult();
                var second = first == primary ? backup : primary;
                if (first.Result.Address != null) {
                    pair.Cancel();
                    try {
                        var completed=second.GetAwaiter().GetResult();
                        if(completed.Address!=null && !MatchesServer(completed.Address,route=="ssh"?"ssh":route=="vless"?"vless":ReadExit()))
                            return completed;
                    } catch (OperationCanceledException) { }
                    return first.Result;
                }
                var other = second.GetAwaiter().GetResult();
                cancellation.ThrowIfCancellationRequested();
                if (other.Address != null || !other.Unreachable) return other;
                return first.Result;
            }
        }

        private static ExitMeasurement QuerySite(string url,int port,string program,int owner,string route,CancellationToken cancellation)
        {
            if (ListenerOwner(port,program) != owner)
                return new ExitMeasurement(route,null,"入口已变化，请重测",false,Fault.Changed);
            // The framework's HTTPS CONNECT can outlive Timeout. Bound the entire probe, including CONNECT.
            string curl = Path.Combine(Environment.SystemDirectory,"curl.exe");
            string arguments = "-q --silent --proxy http://127.0.0.1:" + port +
                " --noproxy \"\" --connect-timeout 7 --max-time 8 --max-filesize 256" +
                " --proto =https --user-agent LandingProxyConfigurator/1.0 --write-out \"\\n%{http_code}\" " + url;
            var info = new ProcessStartInfo(curl,arguments) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
                RedirectStandardError=true,RedirectStandardInput=true
            };
            info.EnvironmentVariables.Remove("NO_PROXY");
            cancellation.ThrowIfCancellationRequested();
            using (var request = Process.Start(info)) {
                request.StandardInput.Close();
                var output = request.StandardOutput.ReadToEndAsync();
                request.BeginErrorReadLine();
                using (cancellation.Register(() => StopProbe(request))) {
                    if (!request.WaitForExit(9000)) {
                        StopProbe(request);
                        return new ExitMeasurement(route,null,"查询超时",true,Fault.Timeout);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (ListenerOwner(port,program) != owner)
                        return new ExitMeasurement(route,null,"入口已变化，请重测",false,Fault.Changed);
                    if (!output.Wait(500)) return new ExitMeasurement(route,null,"未收到查询结果");
                    string[] lines = output.Result.Trim().Split('\n');
                    string status = lines[lines.Length-1].Trim();
                    IPAddress ip;
                    if (request.ExitCode == 0 && lines.Length == 2 && status == "200" &&
                        IPAddress.TryParse(lines[0].Trim(),out ip))
                        return new ExitMeasurement(route,ip.ToString(),null);
                    if (status == "429" || status == "200" || request.ExitCode == 0)
                        return new ExitMeasurement(route,null,"查询站限流或返回异常，出口待确认",false,Fault.Site);
                    if(request.ExitCode==28)return new ExitMeasurement(route,null,"连接或查询超时",true,Fault.Timeout);
                    if(request.ExitCode==35 || request.ExitCode==56)return new ExitMeasurement(route,null,"隧道或 TLS 握手中断",true,Fault.Handshake);
                    if(request.ExitCode==7)return new ExitMeasurement(route,null,"本机入口连接失败",true,Fault.Listener);
                    return new ExitMeasurement(route,null,"查询失败，暂无法判断出口",false,Fault.Site);
                }
            }
        }

        private static void StopProbe(Process request)
        {
            try { if (!request.HasExited) request.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        // Windows IPv4 TCP_TABLE_OWNER_PID_LISTENER. Only accept the configured loopback listener.
        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sorted,
                                                       int family, int tableClass, int reserved);

        private static int ListenerOwner(int port, string program)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0);
            if (size < 4) return 0;
            IntPtr table = Marshal.AllocHGlobal(size);
            try {
                if (GetExtendedTcpTable(table, ref size, false, 2, 3, 0) != 0) return 0;
                int count = Marshal.ReadInt32(table);
                const int rowSize = 24;
                for (int i = 0; i < count; i++) {
                    IntPtr row = IntPtr.Add(table, 4 + i * rowSize);
                    if (Marshal.ReadInt32(row, 4) != 0x0100007f ||
                        (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, 8)) != port) continue;
                    using (Process p = Process.GetProcessById(Marshal.ReadInt32(row, 20))) {
                        if (string.Equals(p.MainModule.FileName, program, StringComparison.OrdinalIgnoreCase))
                            return p.Id;
                    }
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally { Marshal.FreeHGlobal(table); }
            return 0;
        }

        private void RenderExit(int owner)
        {
            if (measurement != null && measurement.Route != RouteKey()) measurement = null;
            Color color = Gray;
            string text;
            if (Blocked && !routeBusy) {
                text=owner==0?"出口异常，入口已锁定。请手动验证后开启。":"出口异常，未能确认停用，请立即检查";
                color=Red;
            }
            else if (routeBusy) text = ProgressText();
            else if (!EnabledOnDisk()) {
                text = owner == 0 ? "落地已停止" : "入口仍在运行，请检查服务状态";
                if (owner != 0) color = Red;
            } else if (owner == 0) { text = "入口已断开或进程无法核实"; color = Red; }
            else if (testing) text = ProgressText();
            else if (!Current().Valid) { text="配置异常，请检查诊断报告"; color=Red; }
            else if (measurement == null) { text = "入口已启动，出口待检测"; color = Orange; }
            else {
                string time = "    " + measurement.CheckedAt.ToString("HH:mm:ss");
                if (measurement.Error != null) { text = measurement.Error + time; color = Red; }
                else if (!MatchesLanding(measurement.Address)) {
                    text = "不匹配    " + measurement.Address + time; color = Red;
                } else if (!measurement.Fresh) {
                    text = "上次实测    " + measurement.Address + time + "    待复测"; color = Gray;
                } else { text = "实测    " + measurement.Address + "    匹配" + time; color = Green; }
            }
            exitLabel.Text = text;
            exitLabel.ForeColor = color;
        }
    }
}
