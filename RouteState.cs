using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace GermanyProxyManager {
    internal enum Phase { Stopped, Missing, Checking, Verified, Expired, Unknown, Offline, Mismatch, Invalid, Blocked }
    internal enum EventKind { Probe, Switch, Reject, Recover, Stop, Block, Restart, NetworkChange, Conflict }
    internal enum Fault { None, Upstream, Listener, Timeout, Handshake, Site, Address, Controller, Policy, Changed, Transport, Unknown }

    // Derived from a single config revision. Never retain the controller secret or node credentials.
    internal sealed class RouteProfile {
        internal readonly string Exit, Transport, Choice;
        internal readonly int Port;
        internal readonly long Stamp;
        internal bool Valid { get { return Port > 0; } }
        internal string Name { get { return Exit == "ssh" ? "212" : Exit == "vless" ? "192" : "?"; } }
        internal string Source { get { return Choice == "wanda" ? "Wanda" : Choice == "clash" ? "Clash" : "?"; } }
        internal string Tag { get { return Source+"-"+Port+"-"+Name+"-"+Transport; } }
        internal RouteProfile(long stamp) { Stamp=stamp; Choice=Exit=Transport="unknown"; }
        private RouteProfile(long stamp,int port,string exit,string transport) {
            Stamp=stamp; Exit=exit; Transport=transport; Port=port;
            Choice=port==7892 ? "wanda" : "clash";
        }
        internal static RouteProfile Parse(string json,long stamp) {
            try {
                var c=new JavaScriptSerializer().Deserialize<Map>(json);
                var rules=(ArrayList)c["rules"];
                if ((string)c["mode"]!="rule" || (int)c["mixed-port"]!=18485 ||
                    (string)c["bind-address"]!="127.0.0.1" || (bool)c["allow-lan"] || rules.Count!=1 ||
                    c.ContainsKey("listeners") || c.ContainsKey("proxy-providers") || c.ContainsKey("proxy-groups"))
                    return new RouteProfile(stamp);
                string rule=(string)rules[0];
                bool nas=rule=="MATCH,Germany-SSH";
                if(!nas && rule!="MATCH,Germany-VLESS")return new RouteProfile(stamp);
                var nodes=new Dictionary<string,Map>();
                foreach(Map p in (ArrayList)c["proxies"]) nodes.Add((string)p["name"],p);
                var up=nodes["STRICT-UPSTREAM"];
                var n=nodes[rule.Substring(6)];
                int port=(int)up["port"];
                if((string)up["type"]!="http" || (string)up["server"]!="127.0.0.1" ||
                   up.ContainsKey("dialer-proxy") || port<=0 || port>65535 || port==18485 || port==18484 ||
                   (string)n["server"]!=(nas?"212.121.132.230":"192.248.188.234") ||
                   (string)n["dialer-proxy"]!="STRICT-UPSTREAM")return new RouteProfile(stamp);
                bool ssh=(string)n["type"]=="ssh";
                if(ssh) {
                    if((int)n["port"]!=22 || ((ArrayList)n["host-key"]).Count!=1 ||
                       !((string)((ArrayList)n["host-key"])[0]).StartsWith("ssh-ed25519 "))return new RouteProfile(stamp);
                } else if(nas || (string)n["type"]!="vless" || (int)n["port"]!=443 ||
                    !(bool)n["tls"] || (n.ContainsKey("skip-cert-verify") && (bool)n["skip-cert-verify"]))
                    return new RouteProfile(stamp);
                return new RouteProfile(stamp,port,nas?"ssh":"vless",ssh?"SSH":"VLESS");
            } catch { return new RouteProfile(stamp); }
        }
    }

    internal static class RouteState {
        internal static Phase Resolve(bool enabled, bool owner, bool valid, bool blocked, bool busy,
                                      bool fresh, bool matched, bool hasIp, Fault fault) {
            if(blocked)return Phase.Blocked;
            if(!enabled)return owner?Phase.Invalid:Phase.Stopped;
            if(!valid)return Phase.Invalid;
            if(!owner)return Phase.Missing;
            if(fault==Fault.Policy || (hasIp && !matched))return Phase.Mismatch;
            if(busy)return Phase.Checking;
            if(!fresh)return Phase.Expired;
            if(fault==Fault.Upstream || fault==Fault.Timeout || fault==Fault.Handshake)return Phase.Offline;
            if(!hasIp || !matched || fault!=Fault.None)return Phase.Unknown;
            return Phase.Verified;
        }

        internal static string Mask(string value) {
            IPAddress ip;
            if(!IPAddress.TryParse(value,out ip))return "-";
            string s=ip.ToString();
            if(s=="192.248.188.234" || s=="212.121.132.230" || s=="2a05:f480:1800:2d04:5400:5ff:fe92:1848")return s;
            if(s.Contains(":"))return ip.GetAddressBytes()[0].ToString("x2")+"xx:…";
            return s.Substring(0,s.LastIndexOf('.')+1)+"x";
        }
    }

    internal sealed class RouteJournal {
        private readonly string path;
        private string previous;
        private DateTime last;
        internal bool Failed {get;private set;}
        internal RouteJournal(string folder) { path=Path.Combine(folder,"routes.log"); }
        internal void Add(EventKind kind, RouteProfile profile, Fault fault,string address=null,string requested=null) {
            string target=requested=="wanda-192" || requested=="wanda-212" || requested=="clash-192" ||
                          requested=="clash-212" ? requested : "-";
            string record=kind+" active="+profile.Tag+" requested="+target+" fault="+fault+" ip="+RouteState.Mask(address);
            var now=DateTime.UtcNow;
            if(kind==EventKind.Probe && previous==record && now>=last && (now-last).TotalMinutes<5)return;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if(File.Exists(path) && new FileInfo(path).Length>256*1024) {
                    File.Delete(path+".1"); File.Move(path,path+".1");
                }
                File.AppendAllText(path,now.ToString("o")+" "+record+Environment.NewLine,new UTF8Encoding(false));
                previous=record; last=now; Failed=false;
            } catch { Failed=true; }
        }
    }

    internal sealed partial class MainForm {
        private readonly RouteJournal history=new RouteJournal(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"LandingProxyConfigurator\Diagnostics"));
        private static RouteProfile cached;
        private static RouteProfile Current() {
            try {
                long stamp=ConfigStamp();
                if(cached!=null && cached.Valid && cached.Stamp==stamp)return cached;
                var next=RouteProfile.Parse(File.ReadAllText(Path.Combine(StrictDir,"config.json")),stamp);
                if(stamp==ConfigStamp())return cached=next;
            } catch {}
            return new RouteProfile(0);
        }
        private static readonly string BlockPath=Path.Combine(StrictDir,"exit-blocked.txt");
        private bool interlock;
        private int rejectedOwner;
        private long rejectedStamp;
        private DateTime retryBlock;
        private void EnforceBlock() {
            if(!Blocked || allowExit || routeBusy || testing || DateTime.UtcNow<retryBlock)return;
            if(rejectedOwner==0 && File.Exists(BlockPath)) {
                rejectedOwner=CoreOwner();
                rejectedStamp=ConfigStamp();
            }
            if(rejectedOwner>0 && rejectedOwner==CoreOwner() && rejectedStamp==ConfigStamp())
                RetryBlockAsync();
        }
        private async void RetryBlockAsync() {
            await BlockUnexpectedAsync(rejectedOwner,rejectedStamp,
                new ExitMeasurement(RouteKey(),null,"锁定重试",false,Fault.Policy));
            if(!IsDisposed)RefreshStatus();
        }
        private bool Blocked {get{return interlock || File.Exists(BlockPath);}}
        private Phase State() {
            var m=measurement!=null && measurement.Route==RouteKey()?measurement:null;
            return RouteState.Resolve(EnabledOnDisk(),CoreOwner()!=0,Current().Valid,Blocked,routeBusy,
                m!=null && m.Fresh, m!=null && MatchesLanding(m.Address),m!=null && m.Address!=null,
                m==null ? Fault.Unknown : m.Failure);
        }

        // Only the independently owned core can be stopped. A later user selection wins.
        internal static bool Trip(string folder,int expected,long stamp,Func<int> owner,Action<int> stop) {
            using(var mutex=new Mutex(false,@"Local\StrictGermanyRoute18485")) {
                bool held=false;
                try {
                    try {held=mutex.WaitOne(1200);} catch(AbandonedMutexException){held=true;}
                    if(!held || expected<=0 || owner()!=expected ||
                       File.GetLastWriteTimeUtc(Path.Combine(folder,"config.json")).Ticks!=stamp)return false;
                    try {
                        File.WriteAllText(Path.Combine(folder,"exit-blocked.txt"),DateTime.UtcNow.ToString("o"));
                        File.WriteAllText(Path.Combine(folder,"enabled.txt"),"false");
                    } finally { if(owner()==expected)stop(expected); }
                    return owner()==0;
                } finally {if(held)mutex.ReleaseMutex();}
            }
        }
        private async System.Threading.Tasks.Task BlockUnexpectedAsync(int owner,long stamp,ExitMeasurement result) {
            interlock=true;
            rejectedStamp=stamp;
            rejectedOwner=owner;
            retryBlock=DateTime.UtcNow.AddSeconds(5);
            routeBusy=true;
            edgeLease.SetEnabled(false);
            history.Add(EventKind.Block,Current(),result.Failure,result.Address);
            stage="出口异常，正在停止本机入口";
            bool stopped=false;
            try {
                stopped=await System.Threading.Tasks.Task.Run(()=>Trip(StrictDir,owner,stamp,CoreOwner,id=>{
                    using(var p=Process.GetProcessById(id)) {
                        if(CoreOwner()!=id || p.HasExited)return;
                        p.Kill();p.WaitForExit(2500);
                    }
                }));
            } catch {} finally {
                routeBusy=false;
                if(stamp!=ConfigStamp())interlock=false;
                if(stopped || !interlock)rejectedOwner=0;
                resultLabel.Text=stopped ? "已锁定。请核对出口后手动开启。" : "停止未确认，请核对当前入口。";
                resultLabel.ForeColor=Red;
            }
        }

        // Local controller only. Never consult the user's Clash/Wanda controllers.
        private static Fault InspectRule(RouteProfile profile,int owner) {
            if(!profile.Valid)return Fault.Policy;
            try {
                var js=new JavaScriptSerializer();
                var c=js.Deserialize<Map>(File.ReadAllText(Path.Combine(StrictDir,"config.json")));
                if(ConfigStamp()!=profile.Stamp || owner==0)return Fault.Changed;
                string addr=(string)c["external-controller"];
                int port;
                if(!addr.StartsWith("127.0.0.1:",StringComparison.Ordinal) || !int.TryParse(addr.Substring(10),out port) ||
                    port<1 || port>65535 || addr!="127.0.0.1:"+port ||
                    ListenerOwner(port,Path.Combine(StrictDir,"strict-germany-core.exe"))!=owner)return Fault.Controller;
                foreach(string endpoint in new[]{"configs","rules"}) {
                    var req=(HttpWebRequest)WebRequest.Create("http://"+addr+"/"+endpoint);
                    req.Proxy=null; req.AllowAutoRedirect=false; req.KeepAlive=false;
                    req.Timeout=req.ReadWriteTimeout=1500;
                    req.Headers["Authorization"]="Bearer "+(string)c["secret"];
                    using(var response=req.GetResponse())
                    using(var input=new StreamReader(response.GetResponseStream())) {
                        var data=js.Deserialize<Map>(input.ReadToEnd());
                        if(endpoint=="configs"){
                            if((string)data["mode"]!="rule")return Fault.Policy;
                            continue;
                        }
                        var rules=(ArrayList)data["rules"];
                        return rules.Count==1 && (string)((Map)rules[0])["proxy"]==
                            (profile.Exit=="ssh"?"Germany-SSH":"Germany-VLESS") &&
                            (string)((Map)rules[0])["type"]=="Match" ? Fault.None : Fault.Policy;
                    }
                }
                return Fault.Controller;
            } catch {return Fault.Controller;}
        }
    }
}
