using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Cache;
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
                        health.Failures == 1 ? "首次失败，6 秒后再测。当前连接保留。" :
                        "出口未验证，15 秒后复测。重连尝试有冷却时间。";
                }
                if (retry) {
                    stage = "验证同一出口能否重新连接";
                    resultLabel.Text = "连续检测失败，正在试连原线路。";
                    bool fresh = await Task.Run(() => CheckFreshSession(target,stamp,probe.Token));
                    if (probe.IsCancellationRequested || route != RouteKey()) return;
                    if (fresh) {
                        stage = "新连接验证通过，复查原连接";
                        result = await Task.Run(() => CheckExit(18485,Path.Combine(StrictDir,"strict-germany-core.exe"),route,probe.Token));
                        if (probe.IsCancellationRequested || route != RouteKey()) return;
                        rebuild = result.Unreachable;
                        if (!rebuild) {
                            matched = MatchesServer(result.Address,target);
                            health.Record(route,DateTime.UtcNow,matched,false);
                            resultLabel.Text = matched ? "原线路已恢复，取消重连。" : "实测与目标不符，暂停自动重连。";
                            resultLabel.ForeColor = matched ? Green : Red;
                        }
                    } else {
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
            var proxy = new WebProxy("http://127.0.0.1:" + port, false);
            bool siteResponded = false;
            foreach (string url in new[] { "https://api.ipify.org", "https://ipinfo.io/ip" }) {
                try {
                    cancellation.ThrowIfCancellationRequested();
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.Proxy = proxy;
                    request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                    request.AllowAutoRedirect = false;
                    request.KeepAlive = false;
                    request.Timeout = request.ReadWriteTimeout = 8000;
                    request.UserAgent = "LandingProxyConfigurator/0.9";
                    using (cancellation.Register(request.Abort))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var reader = new StreamReader(response.GetResponseStream())) {
                        IPAddress ip;
                        siteResponded = true;
                        if (response.StatusCode != HttpStatusCode.OK ||
                            !IPAddress.TryParse(reader.ReadToEnd().Trim(), out ip)) continue;
                        if (ListenerOwner(port, program) != owner)
                            return new ExitMeasurement(route, null, "入口已变化，请重测");
                        return new ExitMeasurement(route, ip.ToString(), null);
                    }
                }
                catch (WebException ex) {
                    if (ex.Response != null) {
                        using (ex.Response) {
                            var response = ex.Response as HttpWebResponse;
                            if (response != null && (int)response.StatusCode == 429) siteResponded = true;
                        }
                    }
                }
                catch (IOException) { }
            }
            if (siteResponded) return new ExitMeasurement(route,null,"查询站限流或返回异常，出口待确认");
            return new ExitMeasurement(route, null, "两个查询站均未测得出口，正在复查", true);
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
