"""What the tests of the web app share. The arguments are those of e2e.py."""
import http.cookiejar, json, re, sys, time, urllib.error, urllib.parse, urllib.request

# Windows tries localhost as IPv6 first and then waits two seconds for each request.
BASE, FAKES = (a.rstrip('/').replace('//localhost', '//127.0.0.1') for a in (sys.argv[1], sys.argv[4]))
SETUP, WORKER, OWN = sys.argv[2], sys.argv[3], 'own' in sys.argv[5:]
failed = []

def check(name, ok, detail=''):
    print(('PASS ' if ok else 'FAIL ') + name + (f'  [{detail}]' if not ok else ''), flush=True)
    if not ok: failed.append(name)

class Browser:
    def __init__(self):
        self.jar = http.cookiejar.CookieJar()
        self.web = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.jar))
    def go(self, method, url, body=None, headers=None):
        request = urllib.request.Request(url if url.startswith('http') else BASE + url, body, headers or {}, method=method)
        for last in (False, True):
            try: r = self.web.open(request, timeout=120); break
            except urllib.error.HTTPError as e: r = e; break
            except urllib.error.URLError as e:  # Docker on Windows now and then does not open a connection
                if last or getattr(e.reason, 'winerror', 0) != 10060: raise
                print('NOTE connection did not open, trying once more: ' + url[:80], flush=True)
        data = r.read()
        return r.status, data, r
    def get(self, url, **h): return self.go('GET', url, headers=h)
    def form(self, page, handler=None, **fields):
        text = self.get(page)[1].decode()
        fields['__RequestVerificationToken'] = re.search(r'__RequestVerificationToken" type="hidden" value="([^"]+)', text)[1]
        url = page + (('&' if '?' in page else '?') + 'handler=' + handler if handler else '')
        for _ in range(5):
            result = self.go('POST', url, urllib.parse.urlencode(fields).encode(), {'Content-Type': 'application/x-www-form-urlencoded'})
            if result[0] != 429: return result
            time.sleep(20)  # the app limits form posts per minute
        return result
    def api(self, method, url, value=None):
        return self.go(method, url, json.dumps(value).encode() if value is not None else b'', {'Content-Type': 'application/json'})

class Mcp(Browser):
    def __init__(self, token): super().__init__(); self.token = token
    def rpc(self, method, params=None):
        body = json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': method, 'params': params or {}}).encode()
        status, data, r = self.go('POST', '/mcp', body, {'Authorization': 'Bearer ' + self.token, 'Content-Type': 'application/json', 'Accept': 'application/json, text/event-stream'})
        text = data.decode()
        if 'event-stream' in (r.headers['Content-Type'] or ''): text = next(l[5:] for l in text.splitlines() if l.startswith('data:'))
        return status, json.loads(text) if status == 200 else {}
    def tool(self, name, **args):
        answer = self.rpc('tools/call', {'name': name, 'arguments': args})[1]
        result = answer.get('result') or {'isError': True, 'content': [{'text': json.dumps(answer.get('error'))}]}
        text = result['content'][0]['text'] if result['content'] else '[]'
        if result.get('isError'): return False, text
        try: return True, json.loads(text)
        except ValueError: return True, text
def new_token(browser, name, **fields):
    return re.search(r'su_[\w-]+', browser.form('/account/profile', 'Token', name=name, **fields)[1].decode())[0]
