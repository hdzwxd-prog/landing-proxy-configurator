using System;
using System.IO;
using System.Web.Script.Serialization;
using GermanyProxyManager;
class RouteStateTests {
    static int count;
    static void Expect(bool ok, string label) {
        if(!ok)throw new Exception(label);
        ++count;
    }
    static string Config() {
        return @"{'mixed-port':18485,'bind-address':'127.0.0.1','allow-lan':false,'mode':'rule',
        'rules':['MATCH,Germany-SSH'],'proxies':[
        {'name':'STRICT-UPSTREAM','type':'http','port':7892,'server':'127.0.0.1'},
        {'name':'Germany-SSH','type':'ssh','server':'212.121.132.230','port':22,
        'host-key':['ssh-ed25519 AAAA'],'dialer-proxy':'STRICT-UPSTREAM'}]}".Replace('\'','"');
    }
    static void Main() {
        try {Run(); Console.WriteLine("PASS "+count+" route and recovery assertions");}
        catch(Exception e){Console.Error.WriteLine(e.Message);Environment.ExitCode=1;}
    }
    static void Run() {
        string c=Config();
        var a=RouteProfile.Parse(c,1);
        var b=RouteProfile.Parse(c.Replace("7892","7980"),2);
        Expect(a.Tag=="Wanda-7892-212-SSH" && b.Tag=="Clash-7980-212-SSH","upstream switch");
        foreach(string bad in new[]{c.Replace("MATCH,Germany-SSH","MATCH,DIRECT"),c.Replace("7892","18485"),
                c.Replace("127.0.0.1","0.0.0.0"),c.Replace("212.121","112.121"),c.Replace("false","true"),
                c.Replace("rule\"","global\""),c.Replace("dialer-proxy","unused"),c.Replace("host-key","x"),
                c.Substring(10),c.Replace("212.121.132.230","192.248.188.234")})
            Expect(!RouteProfile.Parse(bad,1).Valid,"invalid route accepted");
        var v=c.Replace("Germany-SSH","Germany-VLESS").Replace("212.121.132.230","192.248.188.234")
            .Replace("\"ssh\"","\"vless\"").Replace("\"port\":22","\"port\":443,\"tls\":true");
        Expect(RouteProfile.Parse(v,3).Tag=="Wanda-7892-192-VLESS","VLESS parse");
        Expect(!RouteProfile.Parse(v.Replace("\"tls\":true","\"tls\":false"),3).Valid,"bad TLS");
        Expect(RouteState.Resolve(true,true,true,false,false,true,true,true,Fault.None)==Phase.Verified,"healthy");
        Expect(RouteState.Resolve(true,false,true,false,false,true,true,true,Fault.None)==Phase.Missing,"crash");
        Expect(RouteState.Resolve(false,false,true,false,false,false,false,false,Fault.Unknown)==Phase.Stopped,"reboot stopped");
        Expect(RouteState.Resolve(true,true,true,false,false,false,true,true,Fault.None)==Phase.Expired,"stale");
        Expect(RouteState.Resolve(true,true,true,false,false,true,false,false,Fault.Upstream)==Phase.Offline,"upstream down");
        Expect(RouteState.Resolve(true,true,true,false,false,true,false,false,Fault.Site)==Phase.Unknown,"site failure");
        Expect(RouteState.Resolve(true,true,true,false,false,true,false,true,Fault.None)==Phase.Mismatch,"wrong IP");
        Expect(RouteState.Resolve(true,true,true,false,false,true,true,true,Fault.Policy)==Phase.Mismatch,"rule replaced");
        string dir=Path.Combine(Path.GetTempPath(),"landing-unit-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string config=Path.Combine(dir,"config.json");
        string flag=Path.Combine(dir,"enabled.txt");
        string block=Path.Combine(dir,"exit-blocked.txt");
        string log=Path.Combine(dir,"routes.log");
        try {
            File.WriteAllText(config,c);
            File.WriteAllText(flag,"true");
            long stamp=File.GetLastWriteTimeUtc(config).Ticks;
            int owner=1234;
            Func<int> read=()=>owner;
            Action<int> stop=id=>{Expect(id==owner && File.Exists(block) && File.ReadAllText(flag)=="false","durable before stop");owner=0;};
            Expect(!MainForm.Trip(dir,1234,stamp-1,read,stop),"stale route");
            Expect(!MainForm.Trip(dir,4321,stamp,read,stop),"stale listener");
            Expect(owner==1234 && !File.Exists(block),"wrong stop");
            Expect(MainForm.Trip(dir,1234,stamp,read,stop),"trip");
            Expect(RouteState.Resolve(File.ReadAllText(flag)=="true",owner!=0,true,File.Exists(block),
                false,false,false,false,Fault.Unknown)==Phase.Blocked,"blocked after reboot");
            var journal=new RouteJournal(dir);
            journal.Add(EventKind.Reject,a,Fault.Address,"203.0.113.55","clash-192");
            journal.Add(EventKind.Probe,a,Fault.Unknown,"sensitive","\nBearer test");
            journal.Add(EventKind.Probe,a,Fault.Unknown,"sensitive","\nBearer test");
            string content=File.ReadAllText(log);
            Expect(File.ReadAllLines(log).Length==2 && content.Contains("203.0.113.x") && !content.Contains(".55 ") &&
                content.Contains("clash-192") && !content.Contains("sensitive") && !content.Contains("Bearer"),"journal privacy");
            File.WriteAllText(log,new string('x',262146));
            journal.Add(EventKind.Stop,b,Fault.None);
            Expect(File.Exists(log+".1") && new FileInfo(log).Length<256,"bounded journal");
        } finally {
            foreach(string path in new[]{flag,config,block,log,log+".1"})File.Delete(path);
            Directory.Delete(dir,false);
        }
        var rng=new Random(7031);
        var policy=new RouteHealth();
        var now=DateTime.UtcNow;
        for(int i=0;i<10000;i++){
            now=now.AddSeconds(5);
            string key=(i/71).ToString();
            bool matched=rng.Next(5)==0;
            bool timeout=!matched && rng.Next(4)!=0;
            bool trial=policy.Record(key,now,matched,timeout);
            if(!trial)continue;
            bool ok=rng.Next(2)==1, oldDown=rng.Next(2)==1, stale=rng.Next(2)==1;
            bool repair=policy.ConfirmRepair(stale?"stale":key,now,ok,oldDown);
            Expect(repair==(!stale && ok && oldDown && timeout),"automatic repair without proof");
        }
    }
}
