"""Lets the restoration worker send a piece of video and get it back with its detail redrawn. One at a time.
The model runs in a program of its own: that can be stopped when the graphics card hangs, and frees its memory when nothing comes in."""
import hashlib, os, select, shutil, socket, subprocess, sys, tempfile, threading, time, urllib.parse, urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

SOURCE = 'https://huggingface.co/JunhaoZhuang/FlashVSR-v1.1/resolve/2aa7e1f3ab50e743537d1eca243fb0bff442b336/'
FILES = {'LQ_proj_in.ckpt': 'd6d011cdaaba6a52645086caa08fa04124e746f6ca568140a24007591142bfd2', 'TCDecoder.ckpt': 'e224bdcf2f52745cbf4d393ff5374c2ba09e90285d5d19062d2bf63b915b6161',
         'diffusion_pytorch_model_streaming_dmd.safetensors': 'bd28180edcf3446c028e32fc6b731a80bf7e4da2ab4caac3186b9499964d37be'}
FOLDER, STUCK, IDLE, TRIES, LARGEST = '/models/flashvsr/', 300, 600, 12, 4 << 30
busy, state = threading.Lock(), {'ready': False, 'child': None, 'used': 0.0}

def log(text): print(time.strftime('%H:%M:%S'), text, flush=True)

def fetch():
    os.makedirs(FOLDER, exist_ok=True)
    for name, wanted in FILES.items():
        if os.path.exists(FOLDER + name): continue
        while True:
            try:
                log(f'Downloading {name}'); sha = hashlib.sha256()
                with urllib.request.urlopen(SOURCE + name, timeout=60) as i, open(FOLDER + name + '.part', 'wb') as o:
                    while data := i.read(1 << 22): o.write(data); sha.update(data)
                if sha.hexdigest() != wanted: raise OSError('the file is not the expected one')
                os.replace(FOLDER + name + '.part', FOLDER + name); break
            except OSError as e: log(f'{name}: {e}. Trying again in a minute.'); time.sleep(60)
    state['ready'] = True; log('Ready')

def stop():
    if child := state['child']: child.kill(); child.wait(); state['child'] = None

def idle():
    while True:
        time.sleep(30)
        if busy.acquire(blocking=False):
            try:
                if state['child'] and time.time() - state['used'] > IDLE: stop(); log('Nothing to do; memory freed')
            finally: busy.release()

class Gone(Exception): pass
class Unwell(RuntimeError): pass

def redraw(source, target, skip, client):
    if not state['child'] or state['child'].poll() is not None:
        log('Loading the model')
        state['child'] = subprocess.Popen([sys.executable, '/app/model.py'], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        state['text'] = b''
    child, heard = state['child'], time.time()
    child.stdin.write(f'{source} {target} {skip}\n'.encode()); child.stdin.flush()
    while True:
        if select.select([client], [], [], 0)[0] and client.recv(1, socket.MSG_PEEK) == b'': raise Gone
        if select.select([child.stdout], [], [], 1)[0]:
            data = os.read(child.stdout.fileno(), 65536)
            if not data: raise RuntimeError('the model stopped')
            *lines, state['text'] = (state['text'] + data).split(b'\n'); heard = time.time()
            for line in lines:
                if line == b'done': return
                if line == b'unwell': raise Unwell('the graphics card makes mistakes')
                if line.startswith(b'failed'): raise RuntimeError(line[7:].decode())
        elif time.time() - heard > STUCK: raise RuntimeError('the graphics card stopped answering')

class Service(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    def log_message(self, *_): pass
    def answer(self, code, text):
        data = text.encode(); self.send_response(code); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)
    def do_GET(self): self.answer(200 if state['ready'] else 503, 'ready' if state['ready'] else 'getting ready')
    def do_POST(self):
        self.close_connection = True
        url = urllib.parse.urlparse(self.path); skip = urllib.parse.parse_qs(url.query).get('skip', ['0'])[0]; size = int(self.headers.get('Content-Length', 0))
        # A web page open on this computer cannot send this header, so it cannot start work here.
        if url.path != '/redraw' or self.headers.get('X-Worker') != '1' or not skip.isdigit() or not 0 < size <= LARGEST: return self.answer(400, 'not a request for this service')
        if not state['ready']: return self.answer(503, 'getting ready')
        with tempfile.TemporaryDirectory() as folder, busy:
            source, target, started = folder + '/in.mkv', folder + '/out.mkv', time.time()
            try:
                with open(source, 'wb') as o:
                    while size and (data := self.rfile.read(min(size, 1 << 20))): o.write(data); size -= len(data)
                if size: raise Gone
                for left in reversed(range(TRIES)): # a new start of the model usually helps
                    try: redraw(source, target, int(skip), self.connection); break
                    except (RuntimeError, BrokenPipeError) as e:
                        stop(); log(f'{e}; {left} tries left')
                        if not left: raise
            except Gone: stop(); return log('Cancelled')
            except (RuntimeError, OSError) as e: stop(); log(f'Failed: {e}'); return self.answer(500, str(e))
            finally: state['used'] = time.time()
            log(f'Redrew a piece in {time.time() - started:.0f}s')
            self.send_response(200); self.send_header('Content-Length', str(os.path.getsize(target))); self.end_headers()
            with open(target, 'rb') as i: shutil.copyfileobj(i, self.wfile, 1 << 20)

threading.Thread(target=fetch, daemon=True).start(); threading.Thread(target=idle, daemon=True).start()
ThreadingHTTPServer(('', 8080), Service).serve_forever()
