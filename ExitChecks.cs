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
            internal readonly DateTime CheckedAt = DateTime.Now;

            internal ExitMeasurement(string route, string address, string error, bool unreachable = false)
            {
                Route = route;
                Address = address;
                Error = error;
                Unreachable = unreachable;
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
            return CoreOwner() + "|" + ReadExit() + "|" + EnabledOnDisk() + "|" + ReadStrictChoice() + "|" + ReadClashEndpoint() + "|" + ConfigStamp();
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
            return measurement != null && measurement.Fresh && measurement.Route == RouteKey() &&
                EnabledOnDisk() && CoreOwner() > 0 && MatchesLanding(measurement.Address);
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
            if (testing || routeBusy || allowExit || !EnabledOnDisk() || CoreOwner() == 0) return;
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
                string choice = ReadStrictChoice();
                int upstreamPort = choice == "wanda" ? 7892 : ParseEndpointPort(ReadClashEndpoint());
                if ((choice == "wanda" || choice == "clash") && !IsListening(upstreamPort))
                    result = new ExitMeasurement(route,null,(choice == "wanda" ? "Wanda " : "Clash ") + upstreamPort + " 未监听，等待恢复");
                else
                    result = await Task.Run(() => CheckExit(18485, Path.Combine(StrictDir,"strict-germany-core.exe"),route,probe.Token));
                if (probe.IsCancellationRequested || route != RouteKey()) return;
                bool matched = MatchesServer(result.Address,target);
                bool retry = health.Record(route,DateTime.UtcNow,matched,result.Unreachable);
                if (matched && wasFailing) {
                    resultLabel.Text = "原线路已恢复，出口验证通过。";
                    resultLabel.ForeColor = Green;
                } else if (!matched) {
                    resultLabel.ForeColor = Orange;
                    resultLabel.Text = !result.Unreachable ? "出口未确认，保留原设置，稍后复测。" :
                        health.Failures == 1 ? "首次超时，3 秒后复测。当前连接保留。" :
                        "连续超时，6 秒后复测。仅在同线路试连成功后重建。";
                }
                if (retry) {
                    stage = "同时复查原连接和同线路新连接";
                    resultLabel.Text = "仅在原连接仍不可用且新连接出口匹配时重建。";
                    var trial = Task.Run(() => CheckFreshSession(target,stamp,probe.Token));
                    var recheck = Task.Run(() => CheckExit(18485,Path.Combine(StrictDir,"strict-germany-core.exe"),route,probe.Token));
                    await Task.WhenAll(trial,recheck);
                    if (probe.IsCancellationRequested || route != RouteKey()) return;
                    result = recheck.Result;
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
            if (rebuild && !IsDisposed && !allowExit && route == RouteKey() && stamp == ConfigStamp())
                await ChangeRouteAsync(false,true,owner,stamp);
        }

        private static ExitMeasurement CheckExit(int port, string program, string route, CancellationToken cancellation)
        {
            int owner = ListenerOwner(port, program);
            if (owner == 0) return new ExitMeasurement(route, null, "无法核实入口进程");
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
                    try { second.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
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
                return new ExitMeasurement(route,null,"入口已变化，请重测");
            // The framework's HTTPS CONNECT can outlive Timeout. Bound the entire probe, including CONNECT.
            string curl = Path.Combine(Environment.SystemDirectory,"curl.exe");
            string arguments = "-q --silent --proxy http://127.0.0.1:" + port +
                " --noproxy \"\" --connect-timeout 7 --max-time 8 --max-filesize 256" +
                " --proto =https --user-agent LandingProxyConfigurator/0.10 --write-out \"\\n%{http_code}\" " + url;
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
                        return new ExitMeasurement(route,null,"查询超时",true);
                    }
                    cancellation.ThrowIfCancellationRequested();
                    if (ListenerOwner(port,program) != owner)
                        return new ExitMeasurement(route,null,"入口已变化，请重测");
                    if (!output.Wait(500)) return new ExitMeasurement(route,null,"未收到查询结果");
                    string[] lines = output.Result.Trim().Split('\n');
                    string status = lines[lines.Length-1].Trim();
                    IPAddress ip;
                    if (request.ExitCode == 0 && lines.Length == 2 && status == "200" &&
                        IPAddress.TryParse(lines[0].Trim(),out ip))
                        return new ExitMeasurement(route,ip.ToString(),null);
                    if (status == "429" || status == "200" || request.ExitCode == 0)
                        return new ExitMeasurement(route,null,"查询站限流或返回异常，出口待确认");
                    return new ExitMeasurement(route,null,"两个查询站均未测得出口，正在复查",true);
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
            if (routeBusy) text = ProgressText();
            else if (!EnabledOnDisk()) {
                text = owner == 0 ? "落地已停止" : "入口仍在运行，请检查服务状态";
                if (owner != 0) color = Red;
            } else if (owner == 0) { text = "德国入口不可用或进程无法核实"; color = Red; }
            else if (testing) text = ProgressText();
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
