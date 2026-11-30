"""Find working first hops for each fixed egress using account-free TLS probes."""
from concurrent.futures import ThreadPoolExecutor
import itertools
import json
import os
from pathlib import Path
import secrets
import socket
import subprocess
import tempfile
import time
import urllib.request
from urllib.parse import urlencode

data=Path(os.environ["ProgramData"])/"ClaudeLandingA6000"


def probe():
    routes={key:json.loads((data/(key+".json")).read_text(encoding="utf-8-sig")) for key in ("germany","nas04")}
    buckets=[]
    for label,definition in routes["germany"]["proxy-providers"].items():
        nodes=json.loads((data/definition["path"]).read_text(encoding="utf-8-sig"))["proxies"]
        buckets.append([(label,node) for node in nodes])
    entries=[pair for row in itertools.zip_longest(*buckets) for pair in row if pair]
    proxies=[]
    for i,(_,node) in enumerate(entries):
        proxies.append(dict(node,name="up"+str(i)))
        for name,cfg in routes.items():
            proxies.append(dict(cfg["proxies"][0],name=name+str(i),**{"dialer-proxy":"up"+str(i)}))
    with socket.socket() as s:
        s.bind(("127.0.0.1",0))
        port=s.getsockname()[1]
    secret=secrets.token_urlsafe(32)
    controller=f"http://127.0.0.1:{port}"
    def api(path,timeout):
        request=urllib.request.Request(controller+path,headers={"Authorization":"Bearer "+secret})
        opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
        with opener.open(request,timeout=timeout) as response:
            return json.load(response)
    with tempfile.TemporaryDirectory(dir=data,prefix="offline-probe-") as td:
        folder=Path(td)
        for fname in ["nas04.key","Country.mmdb"]:
            os.link(data/fname,folder/fname)
        config={"external-controller":f"127.0.0.1:{port}","secret":secret,"log-level":"error",
                "mode":"rule","ipv6":False,"proxies":proxies,"rules":["MATCH,REJECT"]}
        path=folder/"probe.json"
        path.write_text(json.dumps(config),encoding="utf-8")
        proc=subprocess.Popen([data/"core.exe","-d",folder,"-f",path],stdin=subprocess.DEVNULL,
                              stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            for _ in range(40):
                try:
                    api("/version",1)
                    break
                except OSError:
                    if proc.poll() is not None:
                        raise RuntimeError("Diagnostic core failed to start")
                    time.sleep(.25)
            query=urlencode({"timeout":7000,"url":"https://api.ipify.org/"})
            def test(pair):
                i,name=pair
                try:
                    return api(f"/proxies/{name}{i}/delay?{query}",9).get("delay",0)>0
                except (OSError,ValueError):
                    return False
            found={name:[] for name in routes}
            with ThreadPoolExecutor(max_workers=8) as workers:
                for start in range(0,len(entries),8):
                    checks=[(i,name) for i in range(start,min(start+8,len(entries))) for name in routes if len(found[name])<2]
                    if not checks:
                        break
                    for (i,name),ok in zip(checks,workers.map(test,checks)):
                        if ok:
                            label,node=entries[i]
                            found[name].append(label+"~"+node["name"])
            for name,valid in found.items():
                print(f"{name}: {len(valid)} working paths",flush=True)
                if valid:
                    (data/(name+".preferred")).write_text(valid[0],encoding="utf-8")
            if not all(found.values()):
                raise RuntimeError("At least one egress failed all probes")
        finally:
            proc.terminate()
            proc.wait(10)


if __name__=="__main__":
    probe()
