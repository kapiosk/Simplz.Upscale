"""End-to-end check of the web app. Usage: python tests/e2e.py <base url> <setup code> <worker token> <address of the fakes> [own]
Needs tests/compose.fakes.yaml. "own" also tests an account's own bucket; it needs tests/compose.azure.yaml.
Needs an empty app (it creates the first account) and ffmpeg on the PATH. Never run it against real data."""
import base64, hashlib, hmac, html, http.client, http.cookiejar, json, os, re, secrets, subprocess, sys, tempfile, time, urllib.error, urllib.parse, urllib.request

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

password = secrets.token_urlsafe(12)
owner, friend, stranger = Browser(), Browser(), Browser()

# Accounts
check('library needs sign-in', '/account/login' in stranger.get('/')[2].url)
check('uploads need sign-in', stranger.api('POST', '/api/uploads', {'fileName': 'a.mp4', 'size': 5})[0] == 401)
check('sign-in page leads to sign-up', b'href="/account/register"' in stranger.get('/account/login')[1])
r = stranger.form('/account/register', code='wrong', name='X', email='x@example.com', password=password)
check('wrong setup code refused', b'setup code is not right' in r[1])
r = owner.form('/account/register', code=SETUP, name='Owner', email='owner@example.com', password=password)
check('first account created', b'Your videos' in r[1], r[1][-600:])
r = stranger.form('/account/register', code=SETUP, name='X', email='x@example.com', password=password)
check('setup code works once', b'invite does not work' in r[1])
r = owner.form('/people', 'Invite', note='Friend')
invite = re.search(r'register\?code=([\w-]+)', r[1].decode())[1]
r = friend.form('/account/register?code=' + invite, code=invite, name='Friend Μαΐρη Γιώργος', email='friend@example.com', password=password)
check('invite works', b'Your videos' in r[1])
r = stranger.form('/account/register', code=invite, name='X', email='x@example.com', password=password)
check('invite works once', b'invite does not work' in r[1])
check('only admins see invites', b'Invite someone' not in friend.get('/people')[1])

# Upload in pieces, with an interruption
folder = tempfile.mkdtemp()
clip = os.path.join(folder, 'clip.mkv')
subprocess.run(['ffmpeg', '-v', 'error', '-y', '-f', 'lavfi', '-i', 'testsrc2=s=1280x720:r=25', '-f', 'lavfi', '-i', 'sine=440', '-t', '20',
                '-c:v', 'libx264', '-preset', 'ultrafast', '-pix_fmt', 'yuv420p', '-b:v', '9M', '-minrate', '9M', '-maxrate', '9M', '-bufsize', '9M',
                '-x264-params', 'nal-hrd=cbr', '-c:a', 'aac', clip], check=True)
data = open(clip, 'rb').read()

def upload(name, data, interrupt=False, who=None):
    owner = who or globals()['owner']
    start = json.loads(owner.api('POST', '/api/uploads', {'fileName': name, 'size': len(data)})[1])
    size = start['partSize']
    piece = lambda n: owner.go('PUT', f"/api/uploads/{start['id']}/parts/{n}", data[(n - 1) * size:n * size], {'Content-Type': 'application/octet-stream'})
    piece(1)
    if interrupt:
        check('test file needs several parts', start['parts'] > 1, len(data))
        check('unfinished upload cannot complete', owner.api('POST', f"/api/uploads/{start['id']}/complete")[0] == 409)
        check('others cannot add to an upload', friend.go('PUT', f"/api/uploads/{start['id']}/parts/2", data[size:2 * size])[0] == 404)
        again = json.loads(owner.api('POST', '/api/uploads', {'fileName': name, 'size': len(data)})[1])
        check('upload resumes', again['id'] == start['id'] and again['have'] == [1], again)
    for n in range(2, start['parts'] + 1): piece(n)
    check(f'upload of {name} completes', owner.api('POST', f"/api/uploads/{start['id']}/complete")[0] == 200)
    return start['id']

PATIENCE = 900  # seconds for one step: a small computer is slow, and a step that ends is noticed at once
def wait(video, who=None):
    owner = who or globals()['owner']
    for _ in range(PATIENCE):
        page = owner.get('/video/' + video)[1].decode()
        if 'data-pending="true"' not in page: return page
        time.sleep(1)
    return page

name = 'Η γιαγιά 1987.mkv'
video = upload(name, data, interrupt=True)
fake = upload('fake.mp4', b'#EXTM3U\n#EXTINF:1,\nfile:///etc/passwd\n')
page = wait(video)
check('page of a waiting video refreshes', 'data-pending="true"' in owner.get('/video/' + upload('Waiting.mkv', data))[1].decode())
check('video becomes ready', 'data-stream' in page, page[-900:])
check('non-video is refused', 'not a video format' in wait(fake))
ticket = re.search(r'/media/([^/"]+)/index.m3u8', page)[1]

def playable(browser, ticket):
    status, body, _ = browser.get(f'/media/{ticket}/index.m3u8')
    if status != 200: return False
    out = tempfile.mkdtemp()
    for item in ['key'] + re.findall(r'^seg_.*$', body.decode(), re.M):
        s, d, _ = browser.get(f'/media/{ticket}/{item}')
        if s != 200: return False
        open(os.path.join(out, item), 'wb').write(d)
    open(os.path.join(out, 'index.m3u8'), 'wb').write(body)
    # The stored pieces must be useless without the key
    first = os.path.join(out, 'seg_00000.ts')
    check('stream pieces are encrypted', open(first, 'rb').read(1) != b'G' or subprocess.run(['ffprobe', '-v', 'error', first], capture_output=True).returncode != 0)
    p = subprocess.run(['ffprobe', '-v', 'error', '-allowed_extensions', 'ALL', '-extension_picky', '0', '-count_packets', '-select_streams', 'v', '-show_entries', 'stream=nb_read_packets', '-of', 'csv=p=0', 'index.m3u8'],
                       cwd=out, capture_output=True, text=True)
    check('stream has every frame', p.stdout.strip().strip(',').splitlines()[:1] == ['500'], p.stdout + p.stderr)
    return True

check('owner can watch', playable(owner, ticket))
status, body, response = owner.get(f'/media/{ticket}/download')
check('owner downloads the exact original', body == data, status)
check('Greek file name survives', urllib.parse.quote(name) in response.headers['Content-Disposition'])
status, body, response = owner.get(f'/media/{ticket}/download', Range='bytes=1000-1999')
check('download can resume', status == 206 and body == data[1000:2000])
check('poster is a picture', owner.get(f'/media/{ticket}/poster.jpg')[1][:2] == b'\xff\xd8')

# Isolation
check('other accounts cannot open it', friend.get('/video/' + video)[0] == 404)
check('ticket fails in another browser', stranger.get(f'/media/{ticket}/index.m3u8')[0] == 404)
check('ticket fails for another account', friend.get(f'/media/{ticket}/key')[0] == 404)
check('altered ticket fails', owner.get(f'/media/{ticket[:-4]}AAAA/key')[0] == 404)
check('no other files are reachable', owner.get(f'/media/{ticket}/original')[0] == 404 and owner.get(f'/media/{ticket}/..%2Foriginal')[0] == 404)

# Public links
page = '/video/' + video
def link(**fields):
    before = set(re.findall(r'/s/([\w-]+)', owner.get(page)[1].decode()))
    text = owner.form(page, 'Link', days='7', **fields)[1].decode()
    token = (set(re.findall(r'/s/([\w-]+)', text)) - before).pop()
    return token
def open_link(browser, token):
    status, body, _ = browser.get('/s/' + token)
    found = re.search(r'/media/([^/"]+)/index.m3u8', body.decode())
    return status, body.decode(), found and found[1]

view = link(label='Aunt Maria', watermark='true')
status, text, t = open_link(stranger, view)
check('link plays without an account', bool(t) and playable(stranger, t))
check('view-only page offers no download', 'Download' not in text and 'nodownload' in text)
check('view-only download is refused', stranger.get(f'/media/{t}/download')[0] == 404)
check('name is shown over the video', 'class="watermark"' in text and 'Aunt Maria' in text)
check('share page hides the original name and bucket', 'mkv' not in text and 'bucket' not in text)
other = Browser()
check('copied stream address fails elsewhere', other.get(f'/media/{t}/index.m3u8')[0] == 404 and other.get(f'/media/{t}/key')[0] == 404)

down = link(label='Download', download='true')
_, text, t2 = open_link(stranger, down)
check('download link delivers the original', stranger.get(f'/media/{t2}/download')[1] == data)

cloud = {'Cf-Ray': 'test', 'X-Forwarded-Proto': 'https'}  # Cloudflare adds this to every request it passes on
files = ('index.m3u8', 'key', 'seg_00000.ts', 'download')
through = [stranger.get(f'/media/{t2}/{f}', **cloud)[0] for f in files]
text = stranger.get('/s/' + down, **cloud)[1].decode(); mine = owner.get(page, **cloud)[1].decode()
if OWN:
    check('nothing plays through Cloudflare, but downloads work', through == [403] * 3 + [200] and stranger.get(f'/media/{t2}/download', **cloud)[1] == data, through)
    check('view-only download is refused there too', stranger.get(f'/media/{t}/download', **cloud)[0] == 404)
    check('pages lead to where it plays instead of showing a player', f'href="https://videos.example.com/s/{down}"' in text and f'href="https://videos.example.com{page}"' in mine and all('also download it here' in x and '<video' not in x and '/download"' in x for x in (text, mine)))
    check('pictures still show there', stranger.get(re.search(r'/media/[^"]+poster.jpg', text)[0], **cloud)[0] == 200)
    check('playing elsewhere is not affected', playable(stranger, t2))
else: check('video goes through Cloudflare unless turned off', through[:2] == [200, 200] and through[3] == 200 and '<video' in text, through)

locked = link(label='Locked', password='open sesame')
check('password link hides the video', open_link(stranger, locked)[2] is None)
check('wrong password refused', b'not right' in stranger.form('/s/' + locked, password='nope')[1])
check('right password plays', b'index.m3u8' in stranger.form('/s/' + locked, password='open sesame')[1])
check('password is needed per browser', open_link(other, locked)[2] is None)

share = re.search(r'share=([0-9a-f-]{36})', owner.get(page)[1].decode().split('Aunt Maria</strong>')[1])[1]
owner.form(page + '?share=' + share, 'Unlink')
check('removed link stops at once', stranger.get(f'/media/{t}/key')[0] == 404 and stranger.get('/s/' + view)[0] == 404)

# Sharing with an account
def people(browser, q, where=None): r = browser.get(f'{where or page}?handler=People&q=' + urllib.parse.quote(q)); return [p['email'] for p in json.loads(r[1])] if r[0] == 200 else r[0]
check('sharing suggests by name and by email', people(owner, 'fRi') == people(owner, 'friend@ex') == people(owner, 'ΜΑΙΡΗ γιωργοσ') == people(owner, '') == ['friend@example.com'] and people(owner, 'nobody') == [], people(owner, ''))
check('strangers cannot look for people', people(friend, '') == 404 and '/account/login' in Browser().get(page + '?handler=People&q=')[2].url)
owner.form(page, 'Grant', email='friend@example.com')
_, text, _ = friend.get(page)
ft = re.search(rb'/media/([^/"]+)/index.m3u8', text)
check('shared account can watch', bool(ft) and friend.get(f'/media/{ft[1].decode()}/key')[0] == 200)
check('shared account cannot download', friend.get(f'/media/{ft[1].decode()}/download')[0] == 404)
check('shared account sees no owner controls', b'Delete this video' not in text)
token = re.search(rb'__RequestVerificationToken" type="hidden" value="([^"]+)', friend.get('/')[1])[1].decode()
check('shared account cannot delete', friend.go('POST', page + '?handler=Delete', urllib.parse.urlencode({'__RequestVerificationToken': token}).encode(), {'Content-Type': 'application/x-www-form-urlencoded'})[0] == 404)
check('it appears in their library', b'Shared with you' in friend.get('/')[1])

# Sharing several at once
select = owner.get('/?select=true')[1].decode(); several = re.findall(r'name="ids" value="([0-9a-f-]{36})"', select)
check('several videos can be ticked', video in several and len(several) >= 2, several)
check('sharing several suggests people', people(owner, 'fri', '/') == ['friend@example.com'] and people(friend, 'zzz', '/') == [])
def share(who, email, ids, **more):
    token = re.search(r'__RequestVerificationToken" type="hidden" value="([^"]+)', who.get('/')[1].decode())[1]
    body = urllib.parse.urlencode([('__RequestVerificationToken', token), ('email', email), *more.items(), *(('ids', i) for i in ids)]).encode()
    return html.unescape(who.go('POST', '/?handler=Share', body, {'Content-Type': 'application/x-www-form-urlencoded'})[1].decode())
owner.form(page, 'Grant', email='friend@example.com', download='true')
text = share(owner, 'friend@example.com', several)
check('several videos are shared together', f'can now watch {len(several)} videos' in text and '1 of them was already shared' in text and all(friend.get('/video/' + i)[0] == 200 for i in several), text[-1500:])
check('sharing several takes nothing away', b'/download"' in friend.get(page)[1])
check('sharing several needs a video and a known person', 'Tick at least one' in share(owner, 'friend@example.com', []) and 'Nobody here' in share(owner, 'no@example.com', several))
check('others cannot share your videos', 'Tick at least one' in share(friend, 'owner@example.com', several))
owner.form(page, 'Grant', email='friend@example.com')

# Restoration jobs, with this script playing the worker
class Worker(Browser):
    def __init__(self, token): super().__init__(); self.auth = {'Authorization': 'Bearer ' + token, 'Content-Type': 'application/json'}
    def call(self, url, value=None, method='POST', raw=None):
        return self.go(method, '/api/worker/' + url, raw if raw is not None else json.dumps(value).encode() if value is not None else b'', self.auth)
worker, restore = Worker(WORKER), '/restore/' + video
settings = {'Settings.' + k: v for k, v in dict(Colour=20, Brighten=10, Saturation=100, Noise=2, Detail=50, Sound=1, Left=4, Top=2, Right=0, Bottom=0, Clarity=70, Stripes='true').items()}
check('worker needs its token', Worker('x' * 30).call('next', {'previewsOnly': False})[0] == 401 and owner.api('POST', '/api/worker/next', {'previewsOnly': False})[0] == 401)
check('others cannot open the restore page', friend.get(restore)[0] == 404)
check('page says when no worker is connected', b'not connected' in owner.get(restore)[1])
check('no work yet', worker.call('next', {'previewsOnly': False})[0] == 204)
check('out of range settings refused', b'outside its range' in owner.form(restore, 'Full', **{**settings, 'Settings.Left': 9999})[1])
owner.form(restore, 'Full', **settings)
check('whole videos wait while the PC is busy', worker.call('next', {'previewsOnly': True})[0] == 204)
owner.form(restore, 'Preview', at='5', **settings)
check('an older worker does not get settings it would ignore', worker.call('next', {'previewsOnly': False})[0] == 204 and b'older program' in owner.get(restore + '?handler=Jobs')[1])
job = json.loads(worker.call('next', {'previewsOnly': False, 'version': 2})[1])
check('previews go first', job['start'] == 5 and job['duration'] == 10 and job['settings']['left'] == 4 and job['settings']['clarity'] == 70 and job['settings']['stripes'] is True, job)
check('worker gets the exact original', worker.call(job['id'] + '/source', method='GET')[1] == data)
check('progress accepted and shown', worker.call(job['id'] + '/progress', {'percent': 40, 'stage': 'Improving part 1 of 2'})[0] == 204 and b'Improving part 1 of 2' in owner.get(restore + '?handler=Jobs')[1])
def deliver(job, data):
    up = json.loads(worker.call(job['id'] + '/result', {'size': len(data)})[1])
    for n in range(1, up['parts'] + 1): worker.call(f"{job['id']}/result/{n}", method='PUT', raw=data[(n - 1) * up['partSize']:n * up['partSize']])
    return worker.call(job['id'] + '/done')[0] == 204
check('preview delivered', deliver(job, data))
for _ in range(60):
    text = owner.get(restore)[1].decode(); found = re.search(r'/video/([0-9a-f-]{36})">Compare', text)
    if found: break
    time.sleep(1)
check('preview can be watched', bool(found) and 'data-stream' in owner.get('/video/' + found[1])[1].decode())
check('preview stays out of the library', '(preview)' not in owner.get('/')[1].decode())
full = json.loads(worker.call('next', {'previewsOnly': False, 'version': 2})[1])
check('whole video comes next', full['start'] is None)
check('running job is given out once', worker.call('next', {'previewsOnly': False, 'version': 2})[0] == 204)
r = worker.call('next', {'previewsOnly': False, 'version': 2, 'unfinished': [full['id']]})
check('restarted worker gets its job back at once', r[0] == 200 and json.loads(r[1])['id'] == full['id'])
check('finished job is closed to the worker', worker.call(job['id'] + '/source', method='GET')[0] == 404)
deliver(full, data)
library = owner.get('/')[1].decode()
check('result joins the library', '(restored)' in html.unescape(library))
owner.form(restore, 'Full', **settings)
last = json.loads(worker.call('next', {'previewsOnly': False, 'version': 2})[1])
owner.form(restore + '?job=' + last['id'], 'Cancel')
check('cancelling reaches the worker', worker.call(last['id'] + '/progress', {'percent': 1, 'stage': ''})[0] == 404 and worker.call(last['id'] + '/result', {'size': 5})[0] == 404)

# MCP, with an access token per account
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
def token(browser, name, **fields):
    return re.search(r'su_[\w-]+', browser.form('/account/profile', 'Token', name=name, **fields)[1].decode())[0]
reader, writer, foreign = Mcp(token(owner, 'Reader')), Mcp(token(owner, 'Writer', canChange='true')), Mcp(token(friend, 'Friend', canChange='true'))
check('MCP needs a token', Mcp('su_wrong').rpc('tools/list')[0] == 401 and owner.api('POST', '/mcp', {})[0] == 401)
check('token does not open the website', '/account/login' in Browser().get('/', Authorization='Bearer ' + writer.token)[2].url)
check('token is not shown again', writer.token.encode() not in owner.get('/account/profile')[1])
tools = {t['name']: t for t in writer.rpc('tools/list')[1]['result']['tools']}
check('MCP offers its tools', set(tools) == {'make_360_video', 'get_passing_cars', 'look_at_passing_cars', 'scan_for_movement', 'find_passing_cars', 'choose_passing_cars', 'make_car_shots', 'choose_plates', 'add_car_shots_to_library', 'stop_video_step', 'list_videos', 'look_at_video', 'describe_video', 'get_video', 'list_jobs', 'start_restoration', 'cancel_job', 'create_share_link', 'remove_share_link', 'share_with_account', 'stop_sharing_with_account'}, set(tools))
ok, found_videos = reader.tool('list_videos', search='1987')
check('MCP finds a video by title', ok and any(v['id'] == video for v in found_videos), found_videos)
check('MCP search treats % as text', reader.tool('list_videos', search='%') == (True, []))
ok, detail = reader.tool('get_video', videoId=video)
check('MCP shows links and jobs', ok and len(detail['links']) >= 2 and len(detail['recentJobs']) >= 2, detail)
for name, args in dict(start_restoration=dict(videoId=video, preset='tape'), cancel_job=dict(jobId=video), create_share_link=dict(videoId=video, label='x'), remove_share_link=dict(linkId=detail['links'][0]['linkId']),
                       share_with_account=dict(videoId=video, email='friend@example.com'), stop_sharing_with_account=dict(videoId=video, email='friend@example.com')).items():
    ok, text = reader.tool(name, **args); check(f'read-only token cannot {name}', not ok and 'read-only' in text, text)
ok, text = foreign.tool('get_video', videoId=video); check('MCP keeps other accounts out', not ok and 'No video of yours' in text, text)
check('MCP keeps other accounts from changing it', not any(foreign.tool(n, **a)[0] for n, a in [('start_restoration', dict(videoId=video, preset='tape')), ('create_share_link', dict(videoId=video, label='x')),
      ('remove_share_link', dict(linkId=detail['links'][0]['linkId'])), ('share_with_account', dict(videoId=video, email='friend@example.com'))]))
check('others see no share links in the list', all(v['activeShares'] == 0 and v['owner'] != 'you' for v in foreign.tool('list_videos')[1]))
ok, job = writer.tool('start_restoration', videoId=video, preset='film', previewStart=3, detail=40)
check('MCP starts a preview with preset and change', ok and 'preview' in job['kind'] and 'colour 85%' in job['settings'] and 'AI detail 40%' in job['settings'], job)
check('MCP can trim, clear and remove stripes', 'clearer 100%' in job['settings'] and 'edges trimmed' in (more := writer.tool('start_restoration', videoId=video, preset='tape', clarity=55, removeStripes=True, trimLeft=4)[1])['settings'] and 'clearer 55%' in more['settings'] and 'stripes removed' in more['settings'] and writer.tool('cancel_job', jobId=more['jobId'])[0], job)
ok, text = writer.tool('start_restoration', videoId=video, preset='film', detail=400); check('MCP refuses bad settings', not ok and 'outside its range' in text, text)
check('MCP lists the job', any(j['jobId'] == job['jobId'] for j in reader.tool('list_jobs', onlyUnfinished=True)[1]['jobs']))
check('others cannot cancel it', not foreign.tool('cancel_job', jobId=job['jobId'])[0])
check('MCP cancels a job', writer.tool('cancel_job', jobId=job['jobId'])[0] and not reader.tool('list_jobs', onlyUnfinished=True)[1]['jobs'])
ok, made = writer.tool('create_share_link', videoId=video, label='Uncle', withPassword=True)
path = urllib.parse.urlparse(made['link']['url']).path
check('MCP link is view-only for a week', made['link']['viewOnly'] and made['link']['expires'] is not None and made['link']['nameOverVideo'], made)
visitor = Browser()
check('MCP link and password work', b'index.m3u8' not in visitor.get(path)[1] and b'index.m3u8' in visitor.form(path, password=made['password'])[1])
check('MCP removes a link', writer.tool('remove_share_link', linkId=made['link']['linkId'])[0] and visitor.get(path)[0] == 404)
check('MCP stops and starts account sharing', writer.tool('stop_sharing_with_account', videoId=video, email='Friend@example.com')[0] and friend.get(page)[0] == 404
      and writer.tool('share_with_account', videoId=video, email='friend@example.com')[0] and friend.get(page)[0] == 200)
ids = re.findall(r'id=([0-9a-f-]{36})&amp;handler=RemoveToken|handler=RemoveToken&amp;id=([0-9a-f-]{36})', owner.get('/account/profile')[1].decode())
check('others cannot remove a token', len(ids) == 2 and friend.form('/account/profile?id=' + ''.join(ids[0]), 'RemoveToken')[0] == 200 and writer.rpc('tools/list')[0] == 200)
owner.form('/account/profile?id=' + ''.join(ids[0]), 'RemoveToken')
check('removed token stops at once', writer.rpc('tools/list')[0] == 401 and reader.rpc('tools/list')[0] == 200)

# Titles and pictures for tagging
def details(id): t = html.unescape(owner.get('/video/' + id)[1].decode()); return tuple(re.search(rf'name="{n}" value="([^"]*)"', t)[1] if re.search(rf'name="{n}" value="([^"]*)"', t) else '' for n in ('taken', 'albums', 'people'))
def titled(name):
    id = json.loads(owner.api('POST', '/api/uploads', {'fileName': name, 'size': 5})[1])['id']
    result = details(id); owner.form('/video/' + id, 'Delete'); return result
check('title gives the year', details(video)[0] == '1987', details(video))
owner_token = Mcp(token(owner, 'Tagger', canChange='true'))
owner_token.tool('describe_video', videoId=video, albums=['Χριστούγεννα', 'Beach'], people=['Αλέξης', 'Jo'])
read = {'Xmas 1990.mp4': ('1990-12', 'Χριστούγεννα', ''), 'Sam 1st Bday-2.m4v': ('', 'Birthdays', ''), 'VID_20140523_1080p.mp4': ('2014-05-23', '', ''), 'Beach με Αλεξη 14.6.2003.mov': ('2003-06-14', 'Beach', ''),
        'ΑΛΕΞΗΣ beach 1971-1975.mkv': ('1971', 'Beach', 'Αλέξης'), 'clip 1920x1080 2160p.mp4': ('', '', ''), 'Joanna 2099.mp4': ('', '', ''), 'Trip 31-02-2001.avi': ('2001', 'Travel', '')}
said = {n: titled(n) for n in read}
check('titles give dates, occasions and known names', said == read, said)
answer = owner_token.rpc('tools/call', {'name': 'look_at_video', 'arguments': {'videoId': video}})[1]['result']
picture = next((base64.b64decode(c['data']) for c in answer['content'] if c['type'] == 'image'), b'')
open(os.path.join(folder, 'sheet.jpg'), 'wb').write(picture)
size = subprocess.run(['ffprobe', '-v', 'error', '-show_entries', 'stream=width,height', '-of', 'csv=p=0', os.path.join(folder, 'sheet.jpg')], capture_output=True, text=True).stdout.strip()
check('Claude sees sixteen pictures and the known albums', size == '1600,1200' and len(picture) > 40000 and '0:01, 0:02' in answer['content'][0]['text'] and 'Beach' in answer['content'][0]['text'], (size, len(picture), answer['content'][0]))
check('Claude can look closer', owner_token.rpc('tools/call', {'name': 'look_at_video', 'arguments': {'videoId': video, 'from': 8, 'to': 9}})[1]['result']['content'][1]['type'] == 'image')
check('Claude cannot look outside the video or at others\' videos', not owner_token.tool('look_at_video', videoId=video, **{'from': 500})[0] and not foreign.tool('look_at_video', videoId=video)[0])
check('Claude finds what it has not described', video not in [v['id'] for v in owner_token.tool('list_videos', onlyUndescribed=True)[1]] and foreign.tool('list_videos', onlyUndescribed=True) == (True, []))

# Jobs page
page_jobs = html.unescape(owner.get('/jobs')[1].decode())
check('jobs page lists the jobs with their video', page_jobs.count('Whole video') + page_jobs.count('Preview from') >= 3 and '/video/' + video in page_jobs)
check('jobs page refreshes as a part', b'<html' not in owner.get('/jobs?handler=List')[1] and b'class="share"' in owner.get('/jobs?handler=List')[1])
check('jobs page is private', '/video/' + video not in friend.get('/jobs')[1].decode() and '/account/login' in Browser().get('/jobs')[2].url)
owner.form('/restore/' + video, 'Full')
waiting = re.search(r'/jobs\?handler=Cancel&job=([0-9a-f-]{36})', html.unescape(owner.get('/jobs')[1].decode()))[1]
friend.form('/jobs?job=' + waiting, 'Cancel')
check('others cannot cancel from the jobs page', waiting in re.findall(r'handler=Cancel&job=([0-9a-f-]{36})', html.unescape(owner.get('/jobs')[1].decode())))
owner.form('/jobs?job=' + waiting, 'Cancel')
check('jobs page cancels a job', 'handler=Cancel' not in owner.get('/jobs')[1].decode())

# An account's own storage
def connect(who, **fields):
    values = dict(Endpoint='http://ownbucket:8333', Region='us-east-1', Bucket='own', AccessKey='ownkey', SecretKey='ownsecret') | fields
    return html.unescape(who.form('/account/storage', **{'Input.' + k: v for k, v in values.items()})[1].decode())
if OWN:
    check('wrong storage keys are refused', 'refused the keys' in connect(owner, SecretKey='wrong'))
    check('missing bucket is refused', 'New videos go to this bucket' not in connect(owner, Bucket='missing'))
    text = connect(owner)
    check('own bucket connects', 'New videos go to this bucket' in text, text[-1500:])
    check('secret key is not shown', 'ownsecret' not in text and 'ownsecret' not in owner.get('/account/storage')[1].decode())
    mine = upload('Own.mkv', data)
    text = wait(mine)
    check('video in own bucket plays', 'data-stream' in text and playable(owner, re.search(r'/media/([^/"]+)/index', text)[1]))
    check('video in own bucket downloads', owner.get('/media/' + re.search(r'/media/([^/"]+)/index', text)[1] + '/download')[1] == data)
    own_page = owner.get('/account/storage')[1].decode()
    check('own bucket holds one video', '1 video ·' in html.unescape(own_page), own_page[-2500:])
    store = re.search(r'/account/storage\?id=([0-9a-f-]{36})', owner.form('/account/storage', 'Use')[1].decode())[1]
    check('a bucket in use cannot be removed', 'still videos' in owner.form('/account/storage?id=' + store, 'Remove')[1].decode())
    check('others cannot use or remove the bucket', friend.form('/account/storage?id=' + store, 'Use')[0] == 404 and friend.form('/account/storage?id=' + store, 'Remove')[0] == 404)
    check('older videos still play', playable(owner, re.search(r'/media/([^/"]+)/index', owner.get(page if page.startswith('/') else '/video/' + video)[1].decode())[1]))
    owner.form('/video/' + mine, 'Delete')
    owner.form('/account/storage?id=' + store, 'Remove')
    check('own video and bucket can be removed', owner.get('/video/' + mine)[0] == 404 and store not in owner.get('/account/storage')[1].decode())
else:
    for address in ('https://127.0.0.1:8080', 'https://bucket:8333', 'https://[::1]', 'https://169.254.169.254', 'https://localtest.me'):
        text = connect(owner, Endpoint=address)
        check(f'private address {address} is refused', 'must have a public internet address' in text and 'New videos go to this bucket' not in text)
    for address in ('http://s3.example.com', 'https://user:x@s3.example.com', 'https://s3.example.com/path', 'file:///etc/passwd'):
        check(f'bad address {address} is refused', 'must look like' in connect(owner, Endpoint=address))
    check('bad bucket name is refused', 'not a bucket name' in connect(owner, Endpoint='', Bucket='../x'))

# Delete
owner.form(page, 'Delete')
check('deleted video is gone', owner.get(page)[0] == 404 and stranger.get('/s/' + down)[0] == 404 and owner.get(f'/media/{ticket}/key')[0] == 404)

check('previews go with their video', owner.get('/video/' + found[1])[0] == 404)
check('finished restoration stays', '(restored)' in html.unescape(owner.get('/')[1].decode()))

# Admin, limits, credits and referrals
check('admin page is for the admin', friend.get('/admin')[0] == 404 and owner.get('/admin')[0] == 200 and friend.form('/account/profile', 'X')[0] < 500)
check('menu shows admin only to the admin', 'href="/admin"' in owner.get('/')[1].decode() and 'href="/admin"' not in friend.get('/')[1].decode())
check('members do not see who has an account', 'owner@example.com' not in friend.get('/people')[1].decode() and 'friend@example.com' in owner.get('/people')[1].decode())
check('no limit until the admin sets one', 'no limit' in friend.get('/account/minutes')[1].decode() and 'Invite others' not in friend.get('/account/minutes')[1].decode())
policy = {'Policy.' + k: v for k, v in dict(CreditsEnabled='true', MonthlyMinutes=5, StorageGB=1, ReferralsEnabled='true', NewMemberMinutes=7, ReferrerMinutes=9, MaxReferrals=1).items()}
def admin(handler, who='', **fields): return html.unescape(owner.form('/admin' + (f'?id={who}' if who else ''), handler, **fields)[1].decode())
check('admin settings refuse nonsense', 'was not saved' in admin('Policy', **{**policy, 'Policy.MonthlyMinutes': -4}))
text = admin('Policy', **policy)
check('admin settings are saved', 'Saved.' in text and 'value="5"' in text)
friend_id = re.search(r'friend@example\.com.*?/admin\?id=([0-9a-f-]{36})', text, re.S)[1]
own_page = lambda who: html.unescape(who.get('/account/minutes')[1].decode())
check('members get the monthly minutes, the admin has no limit', '5 minutes left' in own_page(friend) and 'no limit' in own_page(owner), own_page(friend)[-1500:])
code = re.search(r'register\?code=([\w-]+)', own_page(friend))[1]
shown = re.search(r'(https?://[^/"\s]+)/account/register\?code=', own_page(friend))[1]
newbie, late = Browser(), Browser()
r = newbie.form('/account/register', code=code, name='Newbie', email='newbie@example.com', password=password)
check('referral link creates an account', b'Your videos' in r[1])
check('new member gets welcome minutes', '12 minutes left' in own_page(newbie))
check('referral limit holds', b'invite does not work' in late.form('/account/register', code=code, name='Late', email='late@example.com', password=password)[1])
newbie_id = re.search(r'newbie@example\.com.*?/admin\?id=([0-9a-f-]{36})', html.unescape(owner.get('/admin')[1].decode()), re.S)[1]
check('admin sees who invited them', 'invited by Friend' in owner.get('/admin')[1].decode())
admin('Limits', newbie_id, storage=0)
r = newbie.api('POST', '/api/uploads', {'fileName': 'x.mkv', 'size': 100})
check('storage limit of one account holds', r[0] == 400 and b'0 GB' in r[1], r[1])
admin('Limits', newbie_id)
r = newbie.api('POST', '/api/uploads', {'fileName': 'x.mkv', 'size': (1 << 30) + 1})
check('general storage limit holds', r[0] == 400 and b'1 GB' in r[1], r[1])
theirs = upload('Newbie.mkv', data, who=newbie); wait(theirs, newbie)
check('admin page does not show titles', 'Newbie.mkv' not in owner.get('/admin')[1].decode() and 'Η γιαγιά' not in owner.get('/admin')[1].decode())
def take(): r = worker.call('next', {'previewsOnly': False, 'version': 2}); return json.loads(r[1]) if r[0] == 200 else None
def work(job, seconds=7):
    worker.call(job['id'] + '/progress', {'percent': 1, 'stage': ''}); time.sleep(seconds); worker.call(job['id'] + '/progress', {'percent': 50, 'stage': ''})
newbie.form('/restore/' + theirs, 'Full', **settings)
job = take(); work(job)
check('jobs page shows the time left', '50% · ' in (p := html.unescape(newbie.get('/jobs')[1].decode())) and 'less than a minute left' in p)
check('no minutes are counted before the end', '12 minutes left' in own_page(newbie))
deliver(job, data)
check('finished job uses minutes', '11.8 minutes left' in own_page(newbie) or '11.9 minutes left' in own_page(newbie), own_page(newbie)[-1200:])
check('repeating the last call does not charge twice', worker.call(job['id'] + '/done')[0] == 404 and own_page(newbie).count('Restoring “') == 1)
check('who invited them earns minutes', '14 minutes left' in own_page(friend), own_page(friend)[-1200:])
before = own_page(newbie)
newbie.form('/restore/' + theirs, 'Full', **settings)
job = take(); work(job, 3); worker.call(job['id'] + '/fail', {'message': 'x'})
check('failed job is free', re.search(r'[\d.]+ minutes left', own_page(newbie))[0] == re.search(r'[\d.]+ minutes left', before)[0] and ', free' in own_page(newbie))
newbie.form('/restore/' + theirs, 'Full', **settings)
admin('Limits', newbie_id, minutes=0); text = admin('Give', newbie_id, minutes=-7, note='Test')
check('admin can take minutes', 'taken from Newbie' in text and '0 minutes left' in own_page(newbie))
check('waiting job stays waiting without minutes', take() is None and 'start when you have minutes again' in newbie.get('/jobs')[1].decode())
check('no new job without minutes', 'no processing minutes left' in newbie.form('/restore/' + theirs, 'Full', **settings)[1].decode())
owner_job = owner.form('/restore/' + re.search(r'/video/([0-9a-f-]{36})', owner.get('/')[1].decode())[1], 'Full', **settings)
other = take()
check('others are not held up', other is not None)
owner.form('/jobs?job=' + other['id'], 'Cancel')
admin('Give', newbie_id, minutes=2)
again = take()
check('job starts once there are minutes', again is not None)
work(again, 3); newbie.form('/jobs?job=' + again['id'], 'Cancel')
check('cancelled job costs the time it took', re.search(r'1\.\d minutes left', own_page(newbie)) is not None, own_page(newbie)[-1200:])
newbie.form('/video/' + theirs, 'Link', label='Test', days='7')
link = re.search(r'/s/[\w-]+', newbie.get('/video/' + theirs)[1].decode())
newbie_token = Mcp(token(newbie, 'Newbie'))
check('share link and token work first', link and stranger.get(link[0])[0] == 200 and newbie_token.rpc('tools/list')[0] == 200)
check('members cannot use admin actions', friend.go('POST', f'/admin?id={newbie_id}&handler=Suspend&on=True', b'')[0] in (400, 404))
owner.form(f'/admin?id={newbie_id}&on=True', 'Suspend')
r = Browser().form('/account/login', email='newbie@example.com', password=password)
check('suspended account cannot sign in', b'suspended' in r[1])
check('its links and tokens stop', stranger.get(link[0])[0] == 404 and newbie_token.rpc('tools/list')[0] == 401)
owner.form(f'/admin?id={newbie_id}&on=False', 'Suspend')
check('allowing again restores them', b'Your videos' in Browser().form('/account/login', email='newbie@example.com', password=password)[1] and stranger.get(link[0])[0] == 200)

# Buying minutes and storage
newbie = Browser(); newbie.form('/account/login', email='newbie@example.com', password=password)  # suspending signed them out
fake = lambda path: json.loads(urllib.request.urlopen(FAKES + path).read())
plan = lambda who, query='': html.unescape(who.get('/account/plan' + query)[1].decode())
check('nothing is for sale at first', 'Get more' not in plan(newbie))
check('impossible price is refused', 'was not saved' in admin('Offer', kind='Minutes', amount=60, price='0.1'))
admin('Offer', kind='Minutes', amount=60, price='4.99'); admin('Offer', kind='Storage', amount=5, price='2')
admin('Limits', newbie_id, minutes=0, storage=0)
text = plan(newbie)
check('offers and used storage are shown', '4.99 EUR' in text and '2.00 EUR every month' in text and 'of 0 GB' in text and 'storage is full' in text, text[-2500:])
check('an account without limits is offered nothing', 'Get more' not in plan(owner) and plan(owner).count('No limit') == 1)
check('full storage refuses restoring', 'storage is full' in newbie.form('/restore/' + theirs, 'Full', **settings)[1].decode() or 'no processing minutes' in newbie.form('/restore/' + theirs, 'Full', **settings)[1].decode())
def buy(what):
    offer = re.search(r'name="offer" value="([0-9a-f-]{36})">\s*<strong>' + what, plan(newbie))[1]
    session = newbie.form('/account/plan', 'Buy', offer=offer)[2].url.split('session=')[1]
    form = fake('/_sessions')[session]['form']
    return session, form, '?paid=' + form['success_url'].split('paid=')[1]
minutes_left = lambda: float(re.search(r'([\d.]+) minutes left', own_page(newbie))[1])
before = minutes_left()
session, form, back = buy('60 minutes')
check('Stripe gets the right order', form['mode'] == 'payment' and form['line_items[0][price_data][unit_amount]'] == '499' and form['line_items[0][price_data][currency]'] == 'eur' and form['customer_email'] == 'newbie@example.com', form)
check('coming back without paying gives nothing', 'not arrived yet' in plan(newbie, back) and minutes_left() == before)
fake(f'/_set/{session}/' + urllib.parse.quote(json.dumps({'status': 'complete'})))
check('a bank payment on its way gives nothing yet', 'not arrived yet' in plan(newbie, back) and minutes_left() == before)
fake('/_pay/' + session)
text = plan(newbie, back)
check('paid minutes arrive', 'Thank you' in text and minutes_left() == before + 60, minutes_left())
plan(newbie, back)
check('paid minutes arrive only once', minutes_left() == before + 60 and own_page(newbie).count('Bought') == 1)
session, form, back = buy('5 GB')
check('storage is a monthly order', form['mode'] == 'subscription' and form['line_items[0][price_data][recurring][interval]'] == 'month', form)
fake('/_pay/' + session)
check('paid storage arrives', 'Thank you' in plan(newbie, back) and 'of 5 GB' in plan(newbie) and newbie.api('POST', '/api/uploads', {'fileName': 'y.mkv', 'size': 100})[0] == 200)
check('admin sees the subscription', '1 storage subscriptions' in admin('Limits', newbie_id, minutes=0, storage=0))
bought = re.search(r'purchase=([0-9a-f-]{36})', plan(newbie))[1]
check('others cannot cancel it', friend.form('/account/plan?purchase=' + bought, 'Cancel')[0] == 404 if '__RequestVerificationToken' in plan(friend) else True)
newbie.form('/account/plan?purchase=' + bought, 'Cancel')
check('cancelled storage stays until the paid end', 'works until 1 Jan 2030' in plan(newbie) and 'of 5 GB' in plan(newbie))
fake(f"/_sub/{session.replace('cs_', 'sub_')}/unpaid")
check('unpaid storage is on hold', 'the last payment failed' in plan(newbie) and 'of 0 GB' in plan(newbie))
fake(f"/_sub/{session.replace('cs_', 'sub_')}/canceled")
check('storage ends with the subscription and nothing is deleted', 'Ended' in plan(newbie) and 'of 0 GB' in plan(newbie) and 'data-stream' in newbie.get('/video/' + theirs)[1].decode())
r = newbie.api('POST', '/api/uploads', {'fileName': 'z.mkv', 'size': 100})
check('uploads stop when over the limit', r[0] == 400 and b'0 GB' in r[1])
admin('Limits', newbie_id)

# Accounts take turns
while (left := take()): worker.call(left['id'] + '/fail', {'message': 'x'})
def queue(who, id): return re.findall(r'job=([0-9a-f-]{36})', who.form('/restore/' + id, 'Full', **settings)[1].decode())
owners = re.search(r'/video/([0-9a-f-]{36})', owner.get('/')[1].decode())[1]
newbie.form('/restore/' + theirs, 'Full', **settings); worker.call(take()['id'] + '/fail', {'message': 'x'})
owner.form('/restore/' + owners, 'Full', **settings); worker.call(take()['id'] + '/fail', {'message': 'x'})
owner.form('/restore/' + owners, 'Full', **settings); owner.form('/restore/' + owners, 'Full', **settings)
newbie.form('/restore/' + theirs, 'Full', **settings)
turns = []
while (left := take()):
    turns.append('newbie' if left['id'] in newbie.get('/jobs')[1].decode() else 'owner'); worker.call(left['id'] + '/fail', {'message': 'x'})
check('accounts take turns', turns == ['newbie', 'owner', 'owner'], turns)

# Albums, people, dates and search
page = '/video/' + theirs
newbie.form(page, 'Details', taken='1987-12', albums='Christmas, Χωριό, christmas', people='Μαρία')
text = html.unescape(newbie.get(page)[1].decode())
check('details are saved once each', 'value="1987-12"' in text and 'value="Christmas, Χωριό"' in text and 'value="Μαρία"' in text)
newbie.form(page, 'Details', taken='1987-13', albums='', people='')
text = html.unescape(newbie.get(page)[1].decode())
check('wrong date is refused and changes nothing', 'Χωριό' in text and '1987-13' not in text)
found = lambda who, **q: theirs in who.get('/?' + urllib.parse.urlencode(q))[1].decode()
check('search finds title, date, album and person', all(found(newbie, q=q) for q in ('newbie', '1987', 'χωρι', 'μαρία christmas')) and not found(newbie, q='1988') and not found(newbie, q='%'))
newbie.form(page, 'Rename', title='Newbie VID_2026_01'); check('search finds camera names with underscores', found(newbie, q='vid_2026_01') and not found(newbie, q='vid-2026')); newbie.form(page, 'Rename', title='Newbie')
check('albums and people filter', found(newbie, album='Christmas') and found(newbie, person='Μαρία') and not found(newbie, album='Christmas', person='Nobody'))
check('every order works', all(found(newbie, sort=s) for s in ('oldest', 'newest', 'title')))
known = people(newbie, '')
newbie.form(page, 'Grant', email='friend@example.com')
check('members find only people they know', 'owner@example.com' not in known and people(newbie, 'friend') == ['friend@example.com'] and people(newbie, 'owner') == [], known)
check('someone the video is shared with cannot search', people(friend, '') == 404)
text = html.unescape(friend.get(page)[1].decode()) + html.unescape(friend.get('/?q=newbie')[1].decode())
check('albums and people stay private', theirs in text and 'Μαρία' not in text and 'Χωριό' not in text and '1987-12' not in text and not found(friend, q='Μαρία'))
newbie_token = Mcp(token(newbie, 'Details', canChange='true'))
r = newbie_token.tool('describe_video', videoId=theirs, people=['Μαρία', 'Νίκος'])
check('Claude can describe videos and keeps the rest', 'Νίκος' in json.dumps(r, ensure_ascii=False) and 'Χωριό' in html.unescape(newbie.get(page)[1].decode()), r)
check('Claude finds by person', theirs in json.dumps(newbie_token.tool('list_videos', search='Νίκος')))

# Notifications
note = lambda **f: html.unescape(newbie.form('/account/notifications', **f)[1].decode())
check('wrong notification address is refused', 'not an ntfy address' in note(topic='https://ntfy.sh/a/b') and 'not an ntfy address' in note(topic='file:///etc'))
if OWN: text = note(topic='http://fakes/my-topic', email='true', test='true')
else:
    check('private notification address is refused', 'not an ntfy address' in note(topic='http://fakes/my-topic') and 'could not be reached' in note(topic='https://fakes/my-topic', test='true'))
    text = note(topic='', email='true', test='true')
check('test notification is sent', 'a test was sent' in text and any(m.get('mail') and 'newbie@example.com' in m['to'][0] for m in fake('/_messages')), text[-1500:])
if OWN:
    sent = [m['brevo'] for m in fake('/_messages') if 'brevo' in m]
    check('email goes through Brevo with the chosen sender', sent and sent[0]['sender'] == {'name': 'Family videos', 'email': 'app@example.com'} and 'https://videos.example.com/' in sent[0]['textContent'], sent)
    check('admin sees why an email failed', 'Sender is not verified' in html.unescape(owner.form('/account/notifications', topic='', email='true', test='true')[1].decode()))
    owner.form('/account/notifications', topic='')
newbie.get('/jobs')
badge = lambda who: 'class="count"' in who.get('/')[1].decode()
check('no news after looking at the jobs', not badge(newbie))
newbie.form('/restore/' + theirs, 'Full', **settings); job = take(); deliver(job, data)
check('menu shows the finished video', badge(newbie))
result = re.search(r'/video/([0-9a-f-]{36})', newbie.get('/?q=restored')[1].decode())[1]
def told():  # messages about exactly this video, by ntfy and by email
    texts = [m['click'] if 'click' in m else base64.b64decode(m['text'].split('\r\n\r\n')[1]).decode() if 'base64' in m['text'] else m['text'] for m in fake('/_messages')]
    return [t for t in texts if result in t]
for _ in range(90):
    if len(told()) >= (2 if OWN else 1): break
    time.sleep(1)
time.sleep(12)  # long enough for a second, wrong round
check('owner is told once when it can be watched', len(told()) == (2 if OWN else 1), told())
check('message names the video', not OWN or any('Newbie' in m.get('message', '') for m in fake('/_messages')))
check('download button says which version it is', '>Download restored version<' in newbie.get('/video/' + result)[1].decode() and '>Download original<' in newbie.get('/video/' + theirs)[1].decode())
check('restored video keeps date, albums and people', 'Χωριό' in html.unescape(newbie.get('/video/' + result)[1].decode()) and found(newbie, q='1987'))
newbie.get('/jobs'); check('news go away after looking', not badge(newbie))

# Two-step sign-in
def totp(key, shift=0):
    digest = hmac.new(base64.b32decode(key + '=' * (-len(key) % 8)), (int(time.time()) // 30 + shift).to_bytes(8, 'big'), hashlib.sha1).digest()
    at = digest[-1] & 15
    return f"{(int.from_bytes(digest[at:at + 4], 'big') & 0x7fffffff) % 1000000:06d}"
text = newbie.get('/account/twostep')[1].decode()
key = re.search(r'aria-label="Key" value="(\w+)"', text)[1]
check('setup shows a QR code', '<path d="M' in text)
right = totp(key); wrong = f'{(int(right) + 1) % 1000000:06d}'
check('wrong code does not turn it on', 'not right' in newbie.form('/account/twostep', 'On', code=wrong)[1].decode())
text = newbie.form('/account/twostep', 'On', code=totp(key))[1].decode()
codes = html.unescape(re.search(r'<pre>(.*?)</pre>', text, re.S)[1]).split()
check('right code turns it on', 'It is on' in text and len(codes) == 10, text[-1200:])
def sign_in():
    b = Browser(); r = b.form('/account/login', email='newbie@example.com', password=password); return b, r
b, r = sign_in()
check('password alone is not enough', b'Enter your code' in r[1] and '/account/login' in b.get('/')[2].url)
check('wrong code is refused', b'not right' in b.form('/account/code', code=wrong)[1] and '/account/login' in b.get('/')[2].url)
check('right code signs in', b'Your videos' in b.form('/account/code', code=totp(key))[1])
b, r = sign_in(); check('recovery code signs in', b'Your videos' in b.form('/account/code', code=codes[0])[1])
b, r = sign_in(); check('recovery code works once', b'not right' in b.form('/account/code', code=codes[0])[1])
for _ in range(9): r = b.form('/account/code', code='nope-nope')
check('guessing codes locks the account for a while', b'Too many wrong tries' in r[1])
check('turning it off needs the password', 'not right' in newbie.form('/account/twostep', 'Off', password='x')[1].decode())
admin('OneStep', newbie_id); admin('Suspend', newbie_id + '&on=False')
b, r = sign_in(); check('admin can turn it off for a member', b'Your videos' in r[1])
def visit(**headers):  # as a proxy passes a visitor on; redirects are not followed
    c = http.client.HTTPConnection(BASE.split('//')[1], timeout=30); c.request('GET', '/account/login?a=1', headers={k.replace('_', '-'): v for k, v in headers.items()})
    r = c.getresponse(); r.read(); return r
if OWN:
    check('shared addresses use the public address', shown == 'https://videos.example.com', shown)
    r = visit(Host='videos.example.com', X_Forwarded_Proto='http')
    check('public address without HTTPS leads to HTTPS', r.status == 307 and r.getheader('Location') == 'https://videos.example.com/account/login?a=1', r.getheader('Location'))
    r = visit(Host='other.example.com', X_Forwarded_Proto='http', Cf_Ray='test')
    check('Cloudflare visitors get HTTPS at the address they used', r.status == 307 and r.getheader('Location') == 'https://other.example.com/account/login?a=1', r.getheader('Location'))
    r = visit(Host='videos.example.com', X_Forwarded_Proto='https')
    check('public address with HTTPS opens, with secure cookies', r.status == 200 and 'secure' in (r.getheader('Set-Cookie') or '').lower(), r.getheader('Set-Cookie'))
    check('home address still opens', visit().status == 200)
else: check('shared addresses use the visited address', shown == BASE, shown)
check('pages offer the source code', b'AGPL-3.0' in stranger.get('/account/login')[1])

# Passing cars and 360 video
def film(name, *args):
    path = os.path.join(folder, name)
    subprocess.run(['ffmpeg', '-v', 'error', '-y', *args, '-c:v', 'libx264', '-crf', '16', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-f', 'mp4', path], check=True, stderr=subprocess.DEVNULL)
    return open(path, 'rb').read()
# A red block with a yellow plate drives from left to right between seconds 3 and 9
road = film('road.mp4', '-f', 'lavfi', '-i', 'color=0xa0a0a0:s=1280x720:r=25:d=12', '-f', 'lavfi', '-i', 'color=0xc82828:s=300x150:r=25:d=12', '-f', 'lavfi', '-i', 'color=0xe8c414:s=90x22:r=25:d=12',
            '-f', 'lavfi', '-i', 'sine=440:d=12', '-filter_complex', "[2]drawtext=text='ABC 1234':fontsize=19:fontcolor=black:x=(w-tw)/2:y=(h-th)/2[p];[1][p]overlay=105:100[c];[0][c]overlay=x='-300+(t-3)/6*1580':y=380:shortest=1[v]", '-map', '[v]', '-map', '3:a')
cars = upload('Rally day.mp4', road); wait(cars)
cars_page = '/cars/' + cars
def step(handler, seconds=PATIENCE, **fields):
    answer = html.unescape(owner.form(cars_page, handler, **fields)[1].decode())
    if 'data-state=' not in answer: return answer
    for _ in range(seconds):
        if not json.loads(owner.get(cars_page + '?handler=State')[1])['busy']: break
        time.sleep(1)
    return html.unescape(owner.get(cars_page)[1].decode())
def car_file(name, who=owner, **h): return who.get(f'{cars_page}/{name}', **h)
def newest(title, who=owner): m = re.search(r'/video/([0-9a-f-]{36})', who.get('/?q=' + urllib.parse.quote(title))[1].decode()); return m and m[1]
check('only the owner can look for cars', friend.get(cars_page)[0] == 404 and '/account/login' in stranger.get(cars_page)[2].url)
text = step('Scan')
value = lambda text, name: re.search(rf'name="{name}"[^>]* value="([^"]*)"', text)[1]
area = {n: value(text, n) for n in ('left', 'top', 'right', 'bottom', 'travel', 'jump')} if 'name="top"' in text else {}
check('movement is found', area and float(area['top']) < 60 < float(area['bottom']) and car_file('road.jpg')[1][:2] == b'\xff\xd8', text[-1500:])
check('too small a road is refused', 'too small' in step('Find', **{**area, 'top': 50, 'bottom': 50.5}))
text = step('Find', **area)
ids = re.findall(r'name="use" value="(\d+)" checked', text)
check('the passing car is found once', len(ids) == 1 and car_file(f'shot-{ids[0]}.jpg')[1][:2] == b'\xff\xd8', text[-2500:])
owner.form(cars_page, 'Make', **{'use': ids[0], 'car-' + ids[0]: 'Red one'})
jobs_now = html.unescape(owner.get('/jobs')[1].decode())
check('car work shows in Jobs, only to its owner', 'Passing cars: make the shots' in jobs_now and 'handler=StopEdit&video=' + cars in jobs_now and '/cars/' + cars not in friend.get('/jobs')[1].decode())
friend.form('/jobs?video=' + cars, 'StopEdit')
check('others cannot stop it', 'handler=StopEdit&video=' + cars in html.unescape(owner.get('/jobs')[1].decode()))
check('one step at a time', 'Wait until the current step' in html.unescape(owner.form('/video/' + cars, 'Mark')[1].decode()) + html.unescape(owner.go('POST', cars_page + '?handler=Scan', urllib.parse.urlencode({'__RequestVerificationToken': re.search(r'__RequestVerificationToken" type="hidden" value="([^"]+)', owner.get('/people')[1].decode())[1]}).encode(), {'Content-Type': 'application/x-www-form-urlencoded'})[1].decode()))
for _ in range(PATIENCE):
    if not json.loads(owner.get(cars_page + '?handler=State')[1])['busy']: break
    time.sleep(1)
text = html.unescape(owner.get(cars_page)[1].decode())
clip = f'clip-{ids[0]}.mp4'
shot = car_file(clip)
out = os.path.join(folder, 'shot.mp4'); open(out, 'wb').write(shot[1])
probe = lambda path, what: subprocess.run(['ffprobe', '-v', 'error', '-count_packets', '-show_entries', what, '-of', 'csv=p=0', path], capture_output=True, text=True).stdout
check('the shot follows the car in 1080p with sound', shot[0] == 200 and '1920,1080,85' in probe(out, 'stream=width,height,nb_read_packets') and 'audio' in probe(out, 'stream=codec_type'), text[-2500:])
check('the plate is found and blurred', 'Looks like a plate' in text and re.search(r'name="blur" value="[\d-]+" checked', text) is not None, text[-2500:])
check('phones can ask for a part of a shot', car_file(clip, Range='bytes=0-1')[0] == 206)
check('shots and plates are private', [car_file(f, friend)[0] for f in (clip, 'road.jpg', f'plate-{ids[0]}-1.jpg')] == [404] * 3 and '/account/login' in car_file(clip, stranger)[2].url)
check('versions without blur are never sent', car_file(f'raw-{ids[0]}.mp4')[0] == 404 and car_file(f'boxes-{ids[0]}.json')[0] == 404)
check('shots follow the rule for Cloudflare', car_file(clip, **cloud)[0] == (403 if OWN else 200))
text = step('Blur', shown=ids[0])  # nothing ticked
check('a person can say it is not a plate', not re.search(r'name="blur" value="[\d-]+" checked', text) and car_file(clip)[1] != shot[1], text[-2500:])
step('Export', together='false')
result = newest('Red one')
check('the car becomes a video in the library', result and 'data-stream' in wait(result) and '1920 × 1080' in html.unescape(owner.get('/video/' + result)[1].decode()))
check('the time counts as processing', 'Editing a video' in own_page(owner))
owner.form(cars_page, 'Remove')
check('the work can be removed, the videos stay', car_file(clip)[0] == 404 and 'Look for movement' in owner.get(cars_page)[1].decode() and owner.get('/video/' + result)[0] == 200)

def original(id): t = re.search(r'/media/([^/"]+)/download', owner.get('/video/' + id)[1].decode())[1]; path = os.path.join(folder, 'original.mp4'); open(path, 'wb').write(owner.get(f'/media/{t}/download')[1]); return path
# The same work through MCP
def claude_step(name, seconds=PATIENCE, **args):
    ok, answer = owner_token.tool(name, videoId=cars, **args)
    if not ok: return ok, answer
    for _ in range(seconds):
        if (answer := owner_token.tool('get_passing_cars', videoId=cars)[1])['stepStatus'] not in ('Queued', 'Running'): break
        time.sleep(1)
    return answer['stepStatus'] == 'Done', answer
def claude_sees(view, who=owner_token, **args):
    content = who.rpc('tools/call', {'name': 'look_at_passing_cars', 'arguments': {'videoId': cars, 'view': view, **args}})[1]['result']['content']
    return [c['type'] for c in content] == ['text', 'image'] and base64.b64decode(content[1]['data'])[:2] == b'\xff\xd8'
check('Claude cannot touch the cars of others', not any(foreign.tool(t, videoId=cars)[0] for t in ('get_passing_cars', 'scan_for_movement', 'make_360_video', 'stop_video_step')))
check('Claude is told what comes first', owner_token.tool('get_passing_cars', videoId=cars)[1]['next'] == 'scan_for_movement' and 'scan_for_movement' in owner_token.tool('make_car_shots', videoId=cars)[1])
ok, seen = claude_step('scan_for_movement')
check('Claude measures movement and sees the road', ok and claude_sees('road') and seen['roadPercent']['top'] < 60 < seen['roadPercent']['bottom'], seen)
check('Claude cannot choose too small a road', 'too small' in str(claude_step('find_passing_cars', top=50, bottom=50.5)[1]))
ok, seen = claude_step('find_passing_cars')
check('Claude finds the car and sees it', ok and len(seen['cars']) == 1 and claude_sees('cars'), seen)
car = seen['cars'][0]['carId'] if seen['cars'] else 0
ok, seen = owner_token.tool('choose_passing_cars', videoId=cars, cars=[{'carId': car, 'use': False}])
check('Claude leaves a car out', ok and not seen['cars'][0]['used'] and 'No cars' in owner_token.tool('make_car_shots', videoId=cars)[1])
owner_token.tool('choose_passing_cars', videoId=cars, cars=[{'carId': car, 'use': True, 'name': 'Blue one'}])
owner_token.tool('make_car_shots', videoId=cars)
check('Claude sees the step in its list of jobs', any(s['videoId'] == cars and 'make the shots' in s['step'] for s in owner_token.tool('list_jobs', onlyUnfinished=True)[1]['videoSteps']))
check('Claude waits for a running step', 'Wait until' in owner_token.tool('choose_passing_cars', videoId=cars, cars=[])[1])
check('Claude stops a step', owner_token.tool('stop_video_step', videoId=cars)[0] and owner_token.tool('get_passing_cars', videoId=cars)[1]['stepStatus'] == 'Cancelled')
time.sleep(3)
ok, seen = claude_step('make_car_shots')
plates = seen['cars'][0]['plates']
check('Claude makes the shot and sees the plates and stills', ok and any(p['blurred'] for p in plates) and claude_sees('plates', carId=car) and claude_sees('shot', carId=car), seen)
ok, seen = claude_step('choose_plates', plates=[{'carId': car, 'plate': p['number'], 'blur': False} for p in plates])
check('Claude chooses what is blurred', ok and seen['cars'][0]['plates'] and not any(p['blurred'] for p in seen['cars'][0]['plates']), seen)
ok, seen = claude_step('add_car_shots_to_library')
check('Claude adds the shot to the library', ok and (made := newest('Blue one')) and 'data-stream' in wait(made), seen)

# The same car in two recordings
again = upload('Rally again.mp4', road); wait(again)
first_page, cars_page = cars_page, '/cars/' + again
text = step('Scan'); text = step('Find', **{n: value(text, n) for n in area})
other = re.findall(r'name="use" value="(\d+)" checked', text)[0]
check('unfinished recordings are not offered', f'name="also" value="{again}"' not in owner.get(first_page)[1].decode() and not owner_token.tool('add_car_shots_to_library', videoId=cars, alsoFrom=[again])[0])
owner_token.tool('choose_passing_cars', videoId=again, cars=[{'carId': int(other), 'name': 'blue ONE'}])
step('Make', **{'use': other, 'car-' + other: 'blue ONE'})
before = newest('Blue one')
check('finished recordings are offered', f'name="also" value="{again}"' in owner.get(first_page)[1].decode())
cars_page = first_page
step('Export', together='false', also=again)
both = newest('Blue one')
check('shots of one car from two recordings become one video', both and both != before and wait(both) and ',170' in probe(original(both), 'stream=width,height,nb_read_packets'), both)

def result_of(title, seconds=PATIENCE):
    for _ in range(seconds):
        if id := newest(title): wait(id); return id
        time.sleep(1)
flat = upload('Around.mp4', film('around.mp4', '-f', 'lavfi', '-i', 'testsrc2=s=640x320:r=25:d=2')); wait(flat)
owner.form('/video/' + flat, 'Mark')
made = result_of('Around (360)')
check('a copy is marked as 360 video', made and 'equirectangular' in probe(original(made), 'stream_side_data=projection') and 'Is this a 360 video' not in owner.get('/video/' + made)[1].decode())
for lens in ('00', '10'): one = upload(f'VID_20260102_030405_{lens}_001.insv', film(lens + '.mp4', '-f', 'lavfi', '-i', 'testsrc2=s=320x320:r=25:d=2', '-f', 'lavfi', '-i', 'sine=440:d=2')); wait(one)
check('the other lens is noticed', 'Join into a 360 video' in owner.get('/video/' + one)[1].decode())
check('Claude joins the lenses', owner_token.tool('make_360_video', videoId=one)[0])
made = result_of('VID_20260102_030405 (360)')
check('two lenses become one 360 video', made and '640,320' in probe(original(made), 'stream=width,height') and 'equirectangular' in probe(original(made), 'stream_side_data=projection') and 'audio' in probe(original(made), 'stream=codec_type'))

first = Browser()
first.form('/account/login', email='owner@example.com', password=password)
posters = re.findall(r'/media/[^"]+poster\.jpg', first.get('/')[1].decode())
check('all pictures load on the first visit', len(posters) >= 2 and all(first.get(p)[1][:2] == b'\xff\xd8' for p in posters), len(posters))

# Last: password guessing
guesser = Browser()
body = urllib.parse.urlencode({'email': 'nobody@example.com', 'password': 'x', '__RequestVerificationToken': re.search(r'__RequestVerificationToken" type="hidden" value="([^"]+)', guesser.get('/account/login')[1].decode())[1]}).encode()
check('password guessing is slowed down', any(guesser.go('POST', '/account/login', body, {'Content-Type': 'application/x-www-form-urlencoded'})[0] == 429 for _ in range(130)))

print(f'\n{len(failed)} failed' + (': ' + ', '.join(failed) if failed else ''))
sys.exit(bool(failed))
