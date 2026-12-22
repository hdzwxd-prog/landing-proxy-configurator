using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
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
            internal readonly DateTime CheckedAt = DateTime.Now;

            internal ExitMeasurement(string route, string address, string error)
            {
                Route = route;
                Address = address;
                Error = error;
            }

            internal bool Fresh {
                get {
                    double age = (DateTime.Now - CheckedAt).TotalSeconds;
                    return age >= 0 && age < 60;
                }
            }
        }

        private ExitMeasurement strictExit, regularExit;
        private bool testingStrict, testingRegular;

        private string RouteKey(bool strict)
        {
            string upstream = strict ? ReadStrictChoice() : ReadUpstreamChoice();
            string landing = strict ? "germany" : ReadLandingChoice();
            return ReadMode() + "|" + landing + "|" + upstream + "|" +
                (upstream == "clash" ? ReadClashEndpoint() : "");
        }

        private void InvalidateExits()
        {
            strictExit = regularExit = null;
            RenderExits();
        }

        private async void RefreshIfStale()
        {
            RenderExits();
            if (strictExit == null || regularExit == null || !strictExit.Fresh || !regularExit.Fresh)
                await TestAllExitsAsync();
        }

        private async Task TestAllExitsAsync()
        {
            if (routeBusy || strictBusy || allowExit) return;
            routeBusy = true;
            SetRouteControls(false);
            try { await MeasureExitsAsync(); }
            finally {
                routeBusy = false;
                SetRouteControls(true);
                RefreshStatus();
                RefreshStrictPanel();
            }
        }

        private async Task MeasureExitsAsync()
        {
            resultLabel.ForeColor = Gray;
            resultLabel.Text = "检测仅查询两个入口的公网 IP。应用是否接入，请查看本机连接或浏览器实测。";
            await Task.WhenAll(MeasureExitAsync(true), MeasureExitAsync(false));
        }

        private async Task MeasureExitAsync(bool strict)
        {
            string route = RouteKey(strict);
            if (strict) { testingStrict = true; strictExit = null; }
            else { testingRegular = true; regularExit = null; }
            RenderExits();
            try {
                if (ReadMode() == "off" || (strict && !HasStrict)) return;
                int port = strict ? 18485 : 18484;
                string program = strict ? Path.Combine(StrictDir, "strict-germany-core.exe")
                                        : Path.Combine(RouterDir, "landing-router-core.exe");
                ExitMeasurement result = await Task.Run(() => CheckExit(port, program, route));
                if (route != RouteKey(strict)) return;
                if (strict) strictExit = result;
                else regularExit = result;
            }
            finally {
                if (strict) testingStrict = false;
                else testingRegular = false;
                RenderExits();
            }
        }

        private static ExitMeasurement CheckExit(int port, string program, string route)
        {
            int owner = ListenerOwner(port, program);
            if (owner == 0) return new ExitMeasurement(route, null, "无法核实入口进程");
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var proxy = new WebProxy("http://127.0.0.1:" + port, false);
            foreach (string url in new[] { "https://api.ipify.org", "https://ipinfo.io/ip" }) {
                try {
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.Proxy = proxy;
                    request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                    request.AllowAutoRedirect = false;
                    request.KeepAlive = false;
                    request.Timeout = request.ReadWriteTimeout = 8000;
                    request.UserAgent = "LandingProxyConfigurator/0.3";
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var reader = new StreamReader(response.GetResponseStream())) {
                        IPAddress ip;
                        if (response.StatusCode != HttpStatusCode.OK ||
                            !IPAddress.TryParse(reader.ReadToEnd().Trim(), out ip)) continue;
                        if (ListenerOwner(port, program) != owner)
                            return new ExitMeasurement(route, null, "入口已变化，请重测");
                        return new ExitMeasurement(route, ip.ToString(), null);
                    }
                }
                catch (WebException) { }
                catch (IOException) { }
            }
            return new ExitMeasurement(route, null, "出口检测失败，请重测");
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
                        IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, 8)) != port) continue;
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

        private void RenderExits()
        {
            bool off = ReadMode() == "off";
            bool strictReady = HasStrict && IsListening(18485);
            bool regularReady = IsListening(18484);
            if (off || !strictReady || (strictExit != null && strictExit.Route != RouteKey(true))) strictExit = null;
            if (off || !regularReady || (regularExit != null && regularExit.Route != RouteKey(false))) regularExit = null;
            RenderExit(strictSummary, strictResult, "Firefox / Claude 专用  18485", "germany",
                       strictExit, off, strictReady, testingStrict);
            RenderExit(regularSummary, regularResult, "常规落地  18484", ReadLandingChoice(),
                       regularExit, off, regularReady, testingRegular);
        }

        private void RenderExit(Label summary, Label detail, string name, string choice,
                                ExitMeasurement test, bool off, bool ready, bool checking)
        {
            string text = name + "  ·  " + (choice == "nas04" ? "NAS04" : "德国") + "    ";
            Color color = Gray;
            if (off) text += "已关闭";
            else if (!ready) { text += "入口未就绪"; color = Red; }
            else if (checking) { text += "检测中…"; color = Blue; }
            else if (test == null) { text += "待检测"; color = Orange; }
            else {
                bool matches = test.Address != null && MatchesLanding(test.Address, choice);
                if (test.Error != null) text += test.Error;
                else text += "实测 " + test.Address + (matches ? "  匹配" : "  出口不符");
                text += "    " + test.CheckedAt.ToString(test.CheckedAt.Date == DateTime.Today ? "HH:mm:ss" : "MM-dd HH:mm");
                color = matches ? Green : Red;
                if (!test.Fresh) {
                    text += "  已过期";
                    if (matches) color = Orange;
                }
            }
            summary.Text = detail.Text = text;
            summary.ForeColor = detail.ForeColor = color;
        }
    }
}
