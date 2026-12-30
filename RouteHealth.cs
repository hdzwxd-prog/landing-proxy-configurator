using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace GermanyProxyManager
{
    // Only the running application owns this state. No scheduled task or startup entry.
    internal sealed class RouteHealth
    {
        internal int Failures { get; private set; }
        internal int Attempts { get; private set; }
        internal DateTime NextCheck { get; private set; }
        internal DateTime NextRepair { get; private set; }
        internal DateTime NextTrial { get; private set; }
        internal string Key { get; private set; }
        private int successes;

        internal void Reset(string key, bool preserveBackoff)
        {
            Key = key;
            Failures = successes = 0;
            NextCheck = DateTime.MinValue;
            NextTrial = DateTime.MinValue;
            if (!preserveBackoff) { Attempts = 0; NextRepair = DateTime.MinValue; }
        }

        internal bool Record(string key, DateTime now, bool matched, bool timedOut)
        {
            if (Key != key) Reset(key, false);
            if (matched) {
                Failures = 0;
                NextTrial = DateTime.MinValue;
                NextCheck = now.AddSeconds(Attempts > 0 && successes < 2 ? 6 : 20);
                if (++successes >= 3) { Attempts = 0; NextRepair = DateTime.MinValue; }
                return false;
            }
            successes = 0;
            Failures = timedOut ? Failures + 1 : 0;
            NextCheck = now.AddSeconds(Failures == 1 ? 3 : 6);
            if (Failures < 2 || now < NextTrial || now < NextRepair) return false;
            NextTrial = now.AddSeconds(15);
            return true;
        }

        // Trial failures never consume the restart budget.
        internal bool ConfirmRepair(string key, DateTime now, bool freshVerified, bool originalUnreachable)
        {
            if (Key != key || Failures < 2 || !freshVerified || !originalUnreachable || now < NextRepair)
                return false;
            NextRepair = now.AddSeconds(Attempts == 0 ? 30 : 60);
            Attempts++;
            return true;
        }
    }

    internal sealed partial class MainForm
    {
        private readonly RouteHealth health = new RouteHealth();
        private static long ConfigStamp()
        {
            return File.GetLastWriteTimeUtc(Path.Combine(StrictDir,"config.json")).Ticks;
        }

        private void CheckHealthIfDue()
        {
            if (Blocked || allowExit || routeBusy || testing || !EnabledOnDisk() || CoreOwner() == 0) return;
            if (health.Key != RouteKey() || DateTime.UtcNow >= health.NextCheck || health.NextCheck > DateTime.UtcNow.AddSeconds(25))
                StartBackgroundProbe();
        }

        // Feed a private copy to stdin. No other listeners, persisted secrets or alternate routes.
        private static bool CheckFreshSession(string target, long stamp, CancellationToken token)
        {
            var json = new JavaScriptSerializer();
            var source = json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(StrictDir,"config.json")));
            if (stamp != ConfigStamp() || !EnabledOnDisk()) return false;
            if (!Current().Valid) return false;
            var proxies = (System.Collections.ArrayList)source["proxies"];
            string nodeId = target == "ssh" ? "Germany-SSH" : "Germany-VLESS";
            string ip = target == "ssh" ? "212.121.132.230" : "192.248.188.234";
            var rules = (System.Collections.ArrayList)source["rules"];
            if (rules.Count != 1 || (string)rules[0] != "MATCH,"+nodeId ||
                (target != "vless" && target != "ssh")) return false;
            Dictionary<string,object> upstream = null, node = null;
            foreach (Dictionary<string,object> p in proxies) {
                if ((string)p["name"] == nodeId) node = p;
                if ((string)p["name"] == "STRICT-UPSTREAM") upstream = p;
            }
            if (node == null || upstream == null || (string)node["server"] != ip ||
                (string)node["dialer-proxy"] != "STRICT-UPSTREAM" ||
                (string)upstream["type"] != "http" || (string)upstream["server"] != "127.0.0.1" ||
                upstream.ContainsKey("dialer-proxy") || !IsListening(Convert.ToInt32(upstream["port"]))) return false;
            int port;
            var local = new TcpListener(IPAddress.Loopback,0);
            try { local.Start(); port = ((IPEndPoint)local.LocalEndpoint).Port; }
            finally { local.Stop(); }
            var candidate = new Dictionary<string,object> {
                {"mixed-port",port},{"bind-address","127.0.0.1"},{"allow-lan",false},
                {"mode","rule"},{"ipv6",false},{"log-level","error"},
                {"proxies",new object[]{upstream,node}},{"rules",rules}
            };
            string scratch = Path.Combine(StrictDir,"check-"+Guid.NewGuid().ToString("N"));
            string exe = Path.Combine(StrictDir,"strict-germany-core.exe");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(scratch);
            try {
                var info = new ProcessStartInfo(exe,"-d \""+scratch+"\" -f -") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                    RedirectStandardOutput=true,RedirectStandardError=true
                };
                info.EnvironmentVariables["SAFE_PATHS"] = Path.Combine(Path.GetDirectoryName(RouterDir),"id_rsa");
                using (var child = Process.Start(info)) {
                    try {
                        child.BeginOutputReadLine(); child.BeginErrorReadLine();
                        var data = System.Text.Encoding.UTF8.GetBytes(json.Serialize(candidate));
                        child.StandardInput.BaseStream.Write(data,0,data.Length);
                        child.StandardInput.Close();
                        var wait = Stopwatch.StartNew();
                        while (!child.HasExited && wait.ElapsedMilliseconds < 5000) {
                            token.ThrowIfCancellationRequested();
                            if (ListenerOwner(port,exe) == child.Id) {
                                var result = CheckExit(port,exe,target,token);
                                return !child.HasExited && ListenerOwner(port,exe) == child.Id &&
                                    MatchesServer(result.Address,target);
                            }
                            token.WaitHandle.WaitOne(80);
                        }
                        return false;
                    } finally {
                        if (!child.HasExited) { child.Kill(); child.WaitForExit(3000); }
                    }
                }
            } finally {
                try {
                    File.Delete(Path.Combine(scratch,"cache.db"));
                    Directory.Delete(scratch,false);
                } catch (IOException) { }
            }
        }
    }
}
