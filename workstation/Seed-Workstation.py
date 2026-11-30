"""Seed the explicitly selected workstation over its pinned SSH connection."""
import base64
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import secrets
import shlex
import sqlite3
import subprocess
import sys
import time
from urllib.parse import urlsplit

import requests
import yaml


HOME = Path.home()
ROAMING = HOME / "AppData/Roaming"
VERGE = ROAMING / "io.github.clash-verge-rev.clash-verge-rev"
ROUTER = HOME / ".ssh/GermanyRouter"
TARGET = "a6000-1"
SSH = ["ssh", "-T", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
       "-o", "ClearAllForwardings=yes", "-o", "ConnectTimeout=10"]
DATA = "C:/ProgramData/ClaudeLandingA6000"
ALLOWED = {"vless", "vmess", "ss", "ssr", "trojan", "hysteria", "hysteria2",
           "tuic", "http", "socks5", "snell", "wireguard", "anytls"}
META = "剩余流量|到期时间|套餐到期|流量重置|距离下次重置|官网地址|订阅更新"


def run(args, data=None, timeout=65):
    result = subprocess.run(args, input=data or b"", capture_output=True,
                            creationflags=subprocess.CREATE_NO_WINDOW, timeout=timeout)
    if result.returncode:
        raise RuntimeError(f"{Path(args[0]).name} failed with status {result.returncode}")
    return result.stdout


def remote(script, data=None):
    script = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue';\n" + script
    encoded = base64.b64encode(script.encode("utf-16-le")).decode()
    return run(SSH + [TARGET, "powershell.exe", "-NoProfile", "-NonInteractive",
                      "-EncodedCommand", encoded], data)


def put(relative, content):
    path = DATA + "/" + relative
    # Data bytes travel in the encrypted stdin stream, never in shell arguments.
    digest = hashlib.sha256(content).hexdigest()
    remote(f"""
$p='{path}'
$tmp=$p+'.'+[Guid]::NewGuid().ToString('N')
try {{
    $f=[IO.File]::Open($tmp,'CreateNew','Write','None')
    try {{[Console]::OpenStandardInput().CopyTo($f)}} finally {{$f.Dispose()}}
    if((Get-FileHash -Algorithm SHA256 -LiteralPath $tmp).Hash -ne '{digest}'){{throw 'Checksum mismatch'}}
    if([IO.File]::Exists($p)){{
        $backup=$tmp+'.previous'
        [IO.File]::Replace($tmp,$p,$backup)
        [IO.File]::Delete($backup)
    }}else{{[IO.File]::Move($tmp,$p)}}
}} finally {{if([IO.File]::Exists($tmp)){{[IO.File]::Delete($tmp)}}}}
""", content)


def pin_and_authorize_nas(host, user):
    raw = run(["ssh-keygen", "-F", host, "-f", str(HOME/".ssh/known_hosts")])
    pins = [" ".join(line.split()[1:3]) for line in raw.decode().splitlines()
            if not line.startswith("#") and len(line.split()) >= 3]
    if not pins:
        raise RuntimeError("NAS04 has no trusted host key")
    remote(f"""
$key='{DATA}/nas04.key'
if(!(Test-Path $key)){{
    & "$env:USERPROFILE/miniconda3/python.exe" -c "import subprocess; subprocess.run(['ssh-keygen','-q','-t','ed25519','-N','','-f','{DATA}/nas04.key','-C','a6000-1-landing'],check=True)"
    if($LASTEXITCODE){{throw 'Key generation failed'}}
}}
""")
    public = remote(f"[Console]::Write([IO.File]::ReadAllText('{DATA}/nas04.key.pub').Trim())").decode().strip()
    if not re.fullmatch(r"ssh-ed25519 [A-Za-z0-9+/=]+ a6000-1-landing", public):
        raise RuntimeError("Unexpected dedicated public key")
    line = 'restrict,port-forwarding,command="/bin/false" ' + public
    # Preserve existing keys and grant no shell access to this new key.
    script = ("set -eu\numask 077\nmkdir -p \"$HOME/.ssh\"\nf=\"$HOME/.ssh/authorized_keys\"\n"
              "touch \"$f\"\nchmod 600 \"$f\"\n"
              f"grep -Fqx '{line}' \"$f\" || printf '\\n%s\\n' '{line}' >> \"$f\"\n")
    run(SSH + ["-F", "NUL", user+"@"+host, "sh", "-s"], script.encode())
    return pins


def load_sources():
    sources = {}

    def add(url, nodes, label):
        if urlsplit(url).scheme != "https" or url in sources:
            return
        nodes = [n for n in nodes if isinstance(n, dict) and n.get("type") in ALLOWED
                 and n.get("server") and not n.get("dialer-proxy") and not re.search(META, n.get("name",""))]
        if nodes:
            sources[url] = (label, nodes)

    wanda_db = ROAMING / "wandacloud/wandacloud/database.sqlite"
    with sqlite3.connect(wanda_db.as_uri()+"?mode=ro", uri=True) as db:
        row = db.execute("select url from profiles where id=999999").fetchone()
    if not row or urlsplit(row[0]).scheme != "https":
        raise RuntimeError("No HTTPS Wanda subscription found")
    session = requests.Session()
    session.trust_env = False
    for via in ["http://127.0.0.1:7892", "http://127.0.0.1:7980", None]:
        try:
            reply = session.get(row[0], headers={"User-Agent":"clash.meta"},
                                proxies={"https":via} if via else {}, timeout=(5,12))
            reply.raise_for_status()
            add(row[0], yaml.safe_load(reply.content)["proxies"], "wanda")
            if sources:
                break
        except (requests.RequestException, yaml.YAMLError, ValueError, KeyError, TypeError):
            continue
    if not sources:
        raise RuntimeError("Wanda subscription unavailable")
    entries = yaml.safe_load((VERGE/"profiles.yaml").read_text(encoding="utf-8-sig"))
    for item in entries.get("items", []):
        if item.get("type") != "remote" or not item.get("url"):
            continue
        meta = item.get("extra") or {}
        if meta.get("expire",0) and meta["expire"] <= time.time():
            continue
        if meta.get("total",0) and meta.get("upload",0)+meta.get("download",0) >= meta["total"]:
            continue
        f = VERGE / "profiles" / Path(item.get("file","")).name
        if f.is_file():
            add(item["url"], yaml.safe_load(f.read_text(encoding="utf-8-sig")).get("proxies",[]),
                "clash"+str(len(sources)))
    registry = HOME / ".secrets/cluster-proxy/registry.json"
    if registry.is_file():
        registered=json.loads(registry.read_text(encoding="utf-8-sig")).get("subscriptions",{})
        active={rec["secret_key"]:key for key,rec in registered.items() if rec.get("enabled")
                and (not rec.get("expires") or rec["expires"] > time.time())}
        with (HOME/".secrets/secrets.env").open(encoding="utf-8-sig") as envfile:
            for line in envfile:
                match=re.match(r"^\s*(?:export\s+)?(PROXY_SUB_[a-zA-Z0-9_]+)=(.*)$",line)
                if not match or match[1] not in active:
                    continue
                cache=registry.parent/(active[match[1]]+".json")
                vals=shlex.split(match[2],comments=True)
                if cache.is_file() and len(vals)==1:
                    add(vals[0],json.loads(cache.read_text(encoding="utf-8-sig"))["proxies"],
                        "clash"+str(len(sources)))
    if len(sources) < 2:
        raise RuntimeError("No current Clash subscription seed")
    return sources


def provider_files(sources):
    providers = {}
    for url,(label,nodes) in sources.items():
        name = "providers/" + label + "-" + hashlib.sha256(url.encode()).hexdigest()[:12] + ".yaml"
        put(name,json.dumps({"proxies":nodes},ensure_ascii=False).encode())
        providers[label] = {"type":"http","url":url,"path":"./"+name,"interval":86400,
                            "header":{"User-Agent":["clash.meta"]},"exclude-filter":META,
                            "exclude-type":"Direct|Reject|Pass|Compatible|RejectDrop",
                            "override":{"additional-prefix":label+"~"}}
    return providers


def update():
    sources=load_sources()
    providers=provider_files(sources)
    put("provider-update.json",json.dumps(providers).encode())
    remote(f"""
$d='{DATA}'
$enc=New-Object Text.UTF8Encoding($false)
$providers=Get-Content "$d/provider-update.json" -Raw -Encoding UTF8|ConvertFrom-Json
$names=@($providers.PSObject.Properties.Name)
$files=@('germany','nas04')
$done=@()
foreach($name in $files){{
    $c=Get-Content "$d/$name.json" -Raw -Encoding UTF8|ConvertFrom-Json
    $c.'proxy-providers'=$providers
    $c.'proxy-groups'[0].use=$names
    $c.'proxy-groups'[0]|Add-Member -Force -NotePropertyName proxies -NotePropertyValue @('REJECT')
    [IO.File]::WriteAllText("$d/$name.next",($c|ConvertTo-Json -Depth 40 -Compress),$enc)
    $output=& "$d/core.exe" -t -d $d -f "$d/$name.next" 2>&1
    if($LASTEXITCODE){{throw 'Provider update rejected'}}
}}
Stop-Service ClaudeLandingA6000
try {{
    foreach($name in $files){{[IO.File]::Replace("$d/$name.next","$d/$name.json","$d/$name.before-update");$done+=$name}}
    Start-Service ClaudeLandingA6000
}} catch {{
    foreach($name in $done){{[IO.File]::Copy("$d/$name.before-update","$d/$name.json",$true)}}
    Start-Service ClaudeLandingA6000
    throw
}}
foreach($name in $files){{[IO.File]::Delete("$d/$name.before-update")}}
[IO.File]::Delete("$d/provider-update.json")
""")
    print(f"Provider update: {len(sources)} subscriptions, {sum(len(n) for _,n in sources.values())} entries.")


def seed():
    guard = remote(f"""
if(Get-Service ClaudeLandingA6000 -ErrorAction SilentlyContinue){{throw 'Already installed'}}
$acl=Get-Acl '{DATA}'
if(!$acl.AreAccessRulesProtected){{throw 'Directory inherits permissions'}}
foreach($r in $acl.Access){{
    $id=$r.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value
    if($id -notin 'S-1-5-18','S-1-5-32-544'){{throw 'Unexpected private directory access'}}
}}
[Console]::Write('ready')
""")
    if guard != b"ready":
        raise RuntimeError("Target preflight failed")
    sources = load_sources()
    nas_host=str(ipaddress.IPv4Address(os.environ["LANDING_NAS_IPV4"]))
    nas_user=os.environ["LANDING_NAS_USER"]
    if not re.fullmatch(r"[a-zA-Z_][a-zA-Z0-9_-]*",nas_user):
        raise RuntimeError("Invalid NAS service account name")
    pins = pin_and_authorize_nas(nas_host,nas_user)
    providers = provider_files(sources)
    base = {"mixed-port":28485,"allow-lan":False,"bind-address":"127.0.0.1",
            "external-controller":"127.0.0.1:28486","secret":secrets.token_hex(32),
            "mode":"rule","log-level":"error","ipv6":False,"find-process-mode":"off",
            "profile":{"store-selected":False},"proxy-providers":providers,
            "proxy-groups":[{"name":"Upstream","type":"select","proxies":["REJECT"],"use":list(providers)}],
            "rules":["MATCH,Exit"]}
    original = json.loads((ROUTER/"StrictGermany/config.json").read_text(encoding="utf-8-sig"))
    german = next(n.copy() for n in original["proxies"] if n.get("type")=="vless"
                  and n.get("name")=="Germany-VLESS" and n.get("tls") and not n.get("skip-cert-verify"))
    expected={"germany":[str(ipaddress.IPv4Address(german["server"]))],"nas04":[nas_host]}
    if os.getenv("LANDING_GERMANY_IPV6"):
        expected["germany"].append(str(ipaddress.IPv6Address(os.environ["LANDING_GERMANY_IPV6"])))
    put("exits.json",json.dumps(expected).encode())
    nas = {"type":"ssh","server":nas_host,"port":22,"username":nas_user,
           "private-key":"./nas04.key","host-key":pins}
    for name,node in [("germany",german),("nas04",nas)]:
        node.update({"name":"Exit","dialer-proxy":"Upstream"})
        put(name+".json",json.dumps(dict(base,proxies=[node]),ensure_ascii=False).encode())
    put("exit.txt",b"germany")
    print(f"Verified transfer: {len(sources)} providers, {sum(len(n) for _,n in sources.values())} seed entries.")


if __name__ == "__main__":
    try:
        if sys.argv[1:]==["update"]:
            update()
        elif not sys.argv[1:]:
            seed()
        else:
            raise RuntimeError("Expected no argument or update")
    except Exception as error:
        # Library exceptions may embed signed URLs.
        print("Seed failed:", str(error) if isinstance(error,RuntimeError) else type(error).__name__, file=sys.stderr)
        sys.exit(1)
