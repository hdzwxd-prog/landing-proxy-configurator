"""Exercise the production supervisor in an isolated copy, without any account."""
import json
import itertools
import os
from pathlib import Path
import shutil
import socket
import subprocess
import tempfile
import time
import urllib.request

data=Path(os.environ["ProgramData"])/"ClaudeLandingA6000"
flags=subprocess.CREATE_NO_WINDOW


def free_ports(count):
    held=[]
    try:
        for _ in range(count):
            s=socket.socket()
            s.bind(("127.0.0.1",0))
            held.append(s)
        return [s.getsockname()[1] for s in held]
    finally:
        for s in held:
            s.close()


def run_case(bad_exit):
    cfg=json.loads((data/"germany.json").read_text(encoding="utf-8-sig"))
    desired=(data/"germany.preferred").read_text(encoding="utf-8-sig").strip()
    label,name=desired.split("~",1)
    nodes=json.loads((data/cfg["proxy-providers"][label]["path"]).read_text(encoding="utf-8-sig"))["proxies"]
    working=dict(next(n for n in nodes if n["name"]==name),name="known~working")
    proxy,ctl,unused=free_ports(3)
    cfg.pop("proxy-providers")
    cfg["mixed-port"]=proxy
    cfg["external-controller"]=f"127.0.0.1:{ctl}"
    dead={"name":"fault~closed","type":"http","server":"127.0.0.1","port":unused}
    cfg["proxies"].extend([dead,working])
    cfg["proxy-groups"]=[{"name":"Upstream","type":"select","proxies":["fault~closed","known~working"]}]
    if bad_exit:
        cfg["proxies"][0]["servername"]="wrong-peer.invalid"
        cfg["proxies"][0]["skip-cert-verify"]=False
    curl=Path(os.environ["SystemRoot"])/"System32/curl.exe"
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
    group=urllib.request.Request(f"http://127.0.0.1:{ctl}/proxies/Upstream",headers={"Authorization":"Bearer "+cfg["secret"]})
    expected=set(json.loads((data/"exits.json").read_text(encoding="utf-8-sig"))["germany"])
    with tempfile.TemporaryDirectory(dir=data,prefix="fault-test-") as td:
        root=Path(td)
        for fname in ("core.exe","Country.mmdb","Run-Landing.ps1","exits.json"):
            shutil.copyfile(data/fname,root/fname)
        (root/"germany.json").write_text(json.dumps(cfg),encoding="utf-8")
        (root/"exit.txt").write_text("germany")
        (root/"germany.preferred").write_text("known~working" if bad_exit else "")
        ps=Path(os.environ["SystemRoot"])/"System32/WindowsPowerShell/v1.0/powershell.exe"
        proc=subprocess.Popen([ps,"-NoProfile","-NonInteractive","-ExecutionPolicy","RemoteSigned","-File",
                               root/"Run-Landing.ps1","-ProxyPort",str(proxy),"-ControlPort",str(ctl)],
                              stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=flags)
        try:
            deadline=time.monotonic()+(26 if bad_exit else 70)
            saw_dead=saw_working=saw_failed=succeeded=False
            urls=itertools.cycle(("https://api.ipify.org","https://ipinfo.io/ip"))
            while time.monotonic()<deadline:
                try:
                    with opener.open(group,timeout=2) as res:
                        chosen=json.load(res)["now"]
                except OSError:
                    time.sleep(.2)
                    continue
                saw_dead |= chosen=="fault~closed"
                saw_working |= chosen=="known~working"
                result=subprocess.run([curl,"-q","-4","-fs","--noproxy","invalid.invalid","--max-time","5",
                                       "--proxy",f"http://127.0.0.1:{proxy}",next(urls)],capture_output=True,creationflags=flags)
                if result.returncode:
                    saw_failed=True
                else:
                    if bad_exit or result.stdout.decode().strip() not in expected:
                        raise RuntimeError("Unexpected externally reachable route")
                    succeeded=True
                if not bad_exit and all((saw_dead,saw_working,saw_failed,succeeded)):
                    return
                time.sleep(.35)
            if not (bad_exit and saw_working and saw_failed and not succeeded):
                raise RuntimeError("Required fault transition was not observed")
        finally:
            subprocess.run(["taskkill.exe","/PID",str(proc.pid),"/T","/F"],capture_output=True,creationflags=flags)
            proc.wait(10)
            time.sleep(.8)


if __name__=="__main__":
    run_case(False)
    print("First hop unavailable -> automatically recovered through the same German exit.",flush=True)
    run_case(True)
    print("Selected exit TLS failure -> no public connectivity, including on the known working upstream.",flush=True)
