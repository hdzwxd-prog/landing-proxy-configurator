"""Finite, opt-in workstation soak. No production listener, controller, CLI or browser."""
import argparse, concurrent.futures, ipaddress, json, os, pathlib, socket
import subprocess, tempfile, time
import psutil

ROOT = pathlib.Path.home()/'.ssh/GermanyRouter/StrictGermany'
CORE = ROOT/'strict-germany-core.exe'
BIN = pathlib.Path(os.environ['SystemRoot'])/'System32'
FLAGS = subprocess.CREATE_NO_WINDOW
IPS = {'192':'192.248.188.234','212':'212.121.132.230'}
SITES = ['https://api.ipify.org','https://ipinfo.io/ip','https://www.cloudflare.com/cdn-cgi/trace']
def run(args):
    return subprocess.run(args,capture_output=True,timeout=12,stdin=subprocess.DEVNULL,
                          creationflags=FLAGS)
def listener(port):
    rows = [c for c in psutil.net_connections('tcp4') if c.status=='LISTEN'
            and c.laddr.port==port and c.laddr.ip in ('0.0.0.0','127.0.0.1')]
    if len(rows)==1 and rows[0].laddr.ip=='127.0.0.1':
        return rows[0].pid

def sample(source, address, index):
    upstream = listener(source)
    if not upstream: return 'upstream_offline'
    name=psutil.Process(upstream).name().lower()
    if name not in ('wandacloudcore.exe','verge-mihomo.exe','verge-mihomo-alpha.exe'):
        return 'unexpected_owner'
    keys=run([BIN/'OpenSSH/ssh-keygen.exe','-F',address,'-f',pathlib.Path.home()/'.ssh/known_hosts'])
    keys={' '.join(x.split()[1:3]) for x in keys.stdout.decode().splitlines()
          if len(x.split())>=3 and x.split()[1]=='ssh-ed25519'}
    if len(keys)!=1: return 'pin_missing'
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0))
        port=sock.getsockname()[1]
    if port in [18484,18485,source]:return 'port_conflict'
    identity=str(pathlib.Path.home()/'.ssh/id_rsa')
    user='root' if address==IPS['192'] else 'h50055690'
    config={'mixed-port':port,'bind-address':'127.0.0.1','allow-lan':False,'mode':'rule',
            'ipv6':False,'log-level':'error','rules':['MATCH,selected'],'proxies':[
            {'name':'up','type':'http','server':'127.0.0.1','port':source},
            {'name':'selected','type':'ssh','port':22,'server':address,'username':user,
             'host-key':list(keys),'host-key-algorithms':['ssh-ed25519'],
             'private-key':identity,'dialer-proxy':'up'}]}
    with tempfile.TemporaryDirectory(prefix='landing-soak-') as folder:
        with subprocess.Popen([CORE,'-d',folder,'-f','-'],env=dict(os.environ,SAFE_PATHS=identity),
                stdin=subprocess.PIPE,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,
                creationflags=FLAGS) as p:
            try:
                p.stdin.write(json.dumps(config).encode())
                p.stdin.close()
                for _ in range(35):
                    if p.poll() is not None:return 'core_failed'
                    if listener(port)==p.pid:break
                    time.sleep(.08)
                else:return 'bind_failed'
                for n in range(2):
                    i=(index+n)%3
                    q=run([BIN/'curl.exe','-q','--noproxy','','--proxy',f'http://127.0.0.1:{port}',
                       '--connect-timeout','6','--max-time','8','--max-filesize','4096','-fsS',SITES[i]])
                    if p.poll() is not None or listener(port)!=p.pid or listener(source)!=upstream:
                        return 'owner_changed'
                    if q.returncode:continue
                    data=q.stdout.strip()
                    if i==2:data=next((x[3:] for x in data.splitlines() if x.startswith(b'ip=')),b'')
                    try: ip=str(ipaddress.ip_address(data.decode()))
                    except ValueError:continue
                    if ip!=address and not (address==IPS['192'] and ip=='2a05:f480:1800:2d04:5400:5ff:fe92:1848'):
                        return 'mismatch'
                    return 'ok' if n==0 else 'backup_ok'
                return 'no_exit'
            finally:
                if p.poll() is None:p.kill()
                p.wait(timeout=4)
def test(pair,i):
    t=time.monotonic()
    try:status=sample(pair[0],IPS[pair[1]],i)
    except Exception as e:status='error_'+type(e).__name__
    return [time.strftime('%H:%M:%S'),*pair,status,round(time.monotonic()-t,2)]
if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--minutes',type=int,required=True,choices=range(1,121))
    parser.add_argument('--clash',type=int,required=True)
    opt=parser.parse_args()
    pairs=[(p,ip) for p in (7892,opt.clash) for ip in IPS]
    seen=set()
    start=time.monotonic()
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        for i in range(1+opt.minutes*2):
            time.sleep(max(0,start+i*30-time.monotonic()))
            for row in pool.map(lambda p:test(p,i),pairs.copy()):
                print(json.dumps(row),flush=True)
                if row[3] in ('ok','backup_ok'):seen.add(tuple(row[1:3]))
                elif row[3]!='no_exit' or (i>=2 and tuple(row[1:3]) not in seen):
                    pairs.remove(tuple(row[1:3]))
            if not pairs:break
