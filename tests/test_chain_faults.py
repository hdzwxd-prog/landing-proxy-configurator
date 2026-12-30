"""Real core with loopback-only substitutes for both hops. No remote credentials."""
import contextlib, json, os, pathlib, socket, socketserver
import subprocess, tempfile, threading, time, unittest

CORE = pathlib.Path.home()/'.ssh/GermanyRouter/StrictGermany/strict-germany-core.exe'
class Local(socketserver.ThreadingTCPServer):
    daemon_threads=True
    allow_reuse_address=True

class Hop(socketserver.StreamRequestHandler):
    def handle(self):
        self.request.settimeout(3)
        try:
            line=self.rfile.readline(2048)
            if not line:return
            self.server.hits.append(line)
            while self.rfile.readline(4096).strip():pass
            if self.server.mode=='silent':
                self.server.done.wait(2)
            elif self.server.mode in ('both','second_reject'):
                self.wfile.write(b'HTTP/1.1 200 Connection established\r\n\r\n')
                nested=self.rfile.readline(2048)
                self.server.hits.append(nested)
                while self.rfile.readline(4096).strip():pass
                if self.server.mode=='second_reject':
                    self.wfile.write(b'HTTP/1.1 502 Gateway Error\r\nContent-Length: 0\r\n\r\n')
                    return
                self.wfile.write(b'HTTP/1.1 200 Connection established\r\n\r\n')
                if self.rfile.readline(128)!=b'hello\n':return
                self.wfile.write(b'CHAIN_OK\n')
            else:
                self.wfile.write(b'HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\n\r\n')
        except OSError:pass

@contextlib.contextmanager
def endpoint(mode):
    with Local(('127.0.0.1',0),Hop) as s:
        s.mode,s.hits,s.done=mode,[],threading.Event()
        thread=threading.Thread(target=s.serve_forever,args=(.05,),daemon=True)
        thread.start()
        try:yield s
        finally:s.done.set();s.shutdown();thread.join(1)

def free():
    with socket.socket() as s:
        s.bind(('127.0.0.1',0))
        return s.getsockname()[1]

@contextlib.contextmanager
def core(up,exit_port):
    port=free()
    assert port not in (up,exit_port,18485,18484)
    cfg={'mixed-port':port,'bind-address':'127.0.0.1','allow-lan':False,'mode':'rule',
         'log-level':'error','ipv6':False,'rules':['MATCH,selected'],'proxies':[
         {'name':'up','type':'http','server':'127.0.0.1','port':up},
         {'name':'selected','type':'http','server':'127.0.0.1','port':exit_port,'dialer-proxy':'up'}]}
    with tempfile.TemporaryDirectory(prefix='landing-fault-') as tmp:
        with subprocess.Popen([CORE,'-d',tmp,'-f','-'],stdin=subprocess.PIPE,
                 creationflags=subprocess.CREATE_NO_WINDOW,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL) as p:
            try:
                p.stdin.write(json.dumps(cfg).encode());p.stdin.close()
                for _ in range(50):
                    if p.poll() is not None:raise RuntimeError('core startup')
                    try:
                        with socket.create_connection(('127.0.0.1',port),.1):break
                    except OSError:time.sleep(.05)
                else:raise RuntimeError('no listener')
                yield p,port
            finally:
                if p.poll() is None:p.kill()
                p.wait(5)

def request(port,site):
    try:
        with socket.create_connection(('127.0.0.1',port),1) as s:
            s.settimeout(1.2)
            s.sendall(f'CONNECT 127.0.0.1:{site} HTTP/1.1\r\nHost: 127.0.0.1:{site}\r\n\r\n'.encode())
            conn=s.makefile('rb',buffering=0)
            if b' 200 ' not in conn.readline(256):return False
            while conn.readline(1024).strip():pass
            s.sendall(b'hello\n')
            data=b''
            while len(data)<4096:
                part=s.recv(2048)
                if not part:return False
                data+=part
                if b'CHAIN_OK' in data:return True
    except OSError:pass
    return False

@unittest.skipUnless(CORE.is_file(),'installed core required')
class Chain(unittest.TestCase):
    def test_real_faults(self):
        with endpoint('trap') as site, endpoint('trap') as second, endpoint('both') as first:
            dest=site.server_address[1]
            hop=second.server_address[1]
            with core(first.server_address[1],hop) as (child,port):
                self.assertTrue(request(port,dest))
                self.assertIn(f'127.0.0.1:{hop}'.encode(),first.hits[0])
                self.assertIn(f'127.0.0.1:{dest}'.encode(),first.hits[1])
                for mode in ('reject','second_reject','silent','both'):
                    first.mode=mode
                    self.assertEqual(request(port,dest),mode=='both')
                child.kill();child.wait(4)
                self.assertFalse(request(port,dest))
            with core(free(),hop) as (_,port):
                self.assertFalse(request(port,dest))
            with core(first.server_address[1],hop) as (_,port):
                self.assertTrue(request(port,dest))
            self.assertEqual(second.hits,[])
            self.assertEqual(site.hits,[])

if __name__=='__main__':unittest.main()
