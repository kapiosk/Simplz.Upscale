"""Checks projects, clips, sounds, pictures and 360 clips, on the pages and through MCP. Usage and needs: as e2e.py, on an empty app of its own."""
import base64, html, json, os, re, secrets, subprocess, sys, tempfile, time, urllib.parse
from web import *

password = os.environ.get('TEST_PASSWORD') or secrets.token_urlsafe(12)
owner, friend = Browser(), Browser()
check('first account', b'Your videos' in owner.form('/account/register', code=SETUP, name='Owner', email='owner@example.com', password=password)[1])
invite = re.search(r'register\?code=([\w-]+)', owner.form('/people', 'Invite', note='Friend')[1].decode())[1]
check('second account', b'Your videos' in friend.form('/account/register?code=' + invite, code=invite, name='Friend', email='friend@example.com', password=password)[1])
claude, reader, foreign = Mcp(new_token(owner, 'Claude', canChange='true')), Mcp(new_token(owner, 'Reader')), Mcp(new_token(friend, 'Friend', canChange='true'))
folder = tempfile.mkdtemp()

# ---------------------------------------------------------------- material
def make(name, *args):
    path = os.path.join(folder, name)
    subprocess.run(['ffmpeg', '-v', 'error', '-y', *args, path], check=True)
    return path
film = ['-c:v', 'libx264', '-crf', '14', '-pix_fmt', 'yuv420p', '-c:a', 'aac']
colour = lambda c, size, seconds, rate=25: ['-f', 'lavfi', '-i', f'color={c}:s={size}:r={rate}:d={seconds}']
tone = lambda hz, seconds: ['-f', 'lavfi', '-i', f'sine={hz}:d={seconds}']
# All around: red in front, green to the right, blue to the left, yellow behind, white above
around = '[0]drawbox=x=240:w=160:h=320:t=fill:c=red,drawbox=x=400:w=160:h=320:t=fill:c=lime,drawbox=x=80:w=160:h=320:t=fill:c=blue,drawbox=w=640:h=60:t=fill:c=white'
# One lens: a round picture in one colour
files = {
    'Red.mp4': make('red.mp4', *colour('red', '1280x720', 6), *tone(440, 6), *film),
    'Blue.mp4': make('blue.mp4', *colour('blue', '640x480', 4, 30), *film),
    'Song.mp3': make('song.mp3', *tone(220, 10)),
    'Green.png': make('green.png', *colour('lime', '400x300', 1), '-frames:v', '1'),
    'Around.mp4': make('around.mp4', *colour('yellow', '640x320', 3), *tone(330, 3), '-filter_complex', around, *film),
    'VID_20260102_030405_00_001.insv': make('left.mp4', *colour('red', '320x320', 3), *tone(330, 3), *film),
    'VID_20260102_030405_10_001.insv': make('right.mp4', *colour('blue', '320x320', 3), *film),
}

def send(name, path):
    ok, up = claude.tool('upload_file', fileName=name, sizeInBytes=os.path.getsize(path))
    if not ok: return check('address for ' + name, False, up)
    address = BASE + urllib.parse.urlparse(up['putUrl']).path
    return up['videoId'], Browser().go('PUT', address, open(path, 'rb').read())[0], address
def ready(id, who=None, seconds=600):
    for _ in range(seconds):
        ok, v = (who or claude).tool('get_video', videoId=id)
        if ok and v['video']['status'] in ('Ready', 'Failed'): return v['video']
        time.sleep(1)
check('only tokens that may change can upload', not reader.tool('upload_file', fileName='a.mp4', sizeInBytes=5)[0])
sent = {name: send(name, path) for name, path in files.items()}
ids = {name: s[0] for name, s in sent.items()}
check('files arrive through their address', all(s[1] == 200 for s in sent.values()), {n: s[1] for n, s in sent.items()})
check('an address works once', Browser().go('PUT', sent['Red.mp4'][2], b'x')[0] == 404 and Browser().go('PUT', BASE + '/up/wrong', b'x')[0] == 404)
seen = {name: ready(id) for name, id in ids.items()}
check('videos, sounds and pictures are recognised', [seen[n] and (seen[n]['kind'], seen[n]['status']) for n in files] == [('Video', 'Ready')] * 2 + [('Sound', 'Ready'), ('Picture', 'Ready')] + [('Video', 'Ready')] * 3, seen)
check('a sound can be played and downloaded', all(x in owner.get('/video/' + ids['Song.mp3'])[1].decode() for x in ('data-stream', '/download', 'Sound')) and b'poster.jpg' in owner.get('/')[1])
check('a sound cannot be restored', not claude.tool('start_restoration', videoId=ids['Song.mp3'], preset='tape')[0])
junk = os.path.join(folder, 'junk'); open(junk, 'wb').write(b'not a film' * 50)
bad = send('Junk.mp4', junk)
check('other files are refused', (ready(bad[0]) or {}).get('status') == 'Failed')

# ---------------------------------------------------------------- looking at results
def original(id):
    t = re.search(r'/media/([^/"]+)/download', owner.get('/video/' + id)[1].decode())[1]
    path = os.path.join(folder, id + '.mp4'); open(path, 'wb').write(owner.get(f'/media/{t}/download')[1]); return path
def probe(path, what): return subprocess.run(['ffprobe', '-v', 'error', '-count_packets', '-show_entries', what, '-of', 'csv=p=0', path], capture_output=True, text=True).stdout
def pixel(path, at, x, y):
    raw = subprocess.run(['ffmpeg', '-v', 'error', '-ss', str(at), '-i', path, '-frames:v', '1', '-vf', f'crop=2:2:iw*{x}:ih*{y},scale=1:1', '-pix_fmt', 'rgb24', '-f', 'rawvideo', '-'], capture_output=True).stdout
    r, g, b = raw[:3] if len(raw) >= 3 else (0, 0, 0)
    return ('white' if min(r, g, b) > 180 else 'yellow' if r > 150 and g > 150 else 'red' if r > 150 and g < 100 else 'green' if g > 150 else 'blue' if b > 150 else 'black' if max(r, g, b) < 60 else f'{r},{g},{b}')
def loudness(path, start, length, hz):
    text = subprocess.run(['ffmpeg', '-hide_banner', '-ss', str(start), '-t', str(length), '-i', path, '-vn', '-af', f'bandpass=f={hz}:w=20,bandpass=f={hz}:w=20,volumedetect', '-f', 'null', '-'], capture_output=True, text=True).stderr
    m = re.search(r'mean_volume: (-?[\d.]+)', text); return float(m[1]) if m else -99
def finish(project, seconds=600):
    for _ in range(seconds):
        ok, p = claude.tool('get_project', projectId=project)
        if not (p['lastVideo'] or '').endswith(('Queued', 'Running')): break
        time.sleep(1)
    if p['resultVideoId']: ready(p['resultVideoId'])
    return p
def clip_of(video, seconds=600):
    for _ in range(seconds):
        step = next((s for s in claude.tool('list_jobs')[1]['videoSteps'] if s['videoId'] == video and s['step'] == 'Cut a clip'), None)
        if step and step['status'] not in ('Queued', 'Running'): break
        time.sleep(1)
    if step and step['resultVideoId']: ready(step['resultVideoId'])
    return step

# ---------------------------------------------------------------- a project through MCP
pieces = [dict(videoId=ids['Red.mp4'], **{'from': 1, 'to': 4}), dict(videoId=ids['Blue.mp4'], **{'from': 0, 'to': 2}, fade=1), dict(to=1), dict(videoId=ids['Green.png'], to=1, fill=True), dict(videoId=ids['Red.mp4'], **{'from': 0, 'to': 2}, speed=2)]
layers = [dict(kind='Picture', videoId=ids['Green.png'], at=0.5, length=1, x=80, y=20, size=20), dict(kind='Text', at=2, length=1, text="50% it's: Γιαγιά\\n, [ok]", x=50, y=85, size=12),
          dict(kind='Sound', videoId=ids['Song.mp3'], at=3, length=2), dict(kind='Video', videoId=ids['Blue.mp4'], at=6, length=50, x=10, y=90, size=20)]
check('a read-only token cannot make a project', not reader.tool('create_project', title='No', pieces=pieces)[0])
check('videos of others are refused', not foreign.tool('create_project', title='No', pieces=pieces)[0])
check('mistakes are explained', 'half of the piece' in claude.tool('create_project', title='No', pieces=[pieces[0], {**pieces[1], 'fade': 5}])[1]
      and 'only 0:06 long' in claude.tool('create_project', title='No', pieces=[{**pieces[0], 'to': 50}])[1] and '360' in claude.tool('create_project', title='No', pieces=pieces, shape='Around')[1])
ok, p = claude.tool('create_project', title='Our film', pieces=pieces, layers=layers)
check('Claude makes a project', ok and p['lengthSeconds'] == 7 and [x['startsAt'] for x in p['pieces']] == ['0:00', '0:02', '0:04', '0:05', '0:06'] and p['estimatedMinutes'] > 0, p)
project = p['projectId']
check('projects are private', foreign.tool('get_project', projectId=project)[0] is False and foreign.tool('list_projects')[1] == [] and friend.get('/project/' + project)[0] == 404 and '/account/login' in Browser().get('/projects')[2].url)
ok, p2 = claude.tool('change_project', projectId=project, version=p['version'], title='Our own film')
check('Claude changes only what it names', ok and p2['title'] == 'Our own film' and len(p2['pieces']) == 5 and len(p2['layers']) == 4)
check('an old version is not written over a newer one', not claude.tool('change_project', projectId=project, version=p['version'], title='Lost')[0])
ok, p3 = claude.tool('change_project', projectId=project, version=p2['version'], pieces=[pieces[0]])
check('a change can be taken back', ok and len(p3['pieces']) == 1 and len(claude.tool('undo_project_change', projectId=project)[1]['pieces']) == 5)
claude.tool('make_project_video', projectId=project, quality='Draft')
check('one video at a time from a project', 'already being made' in claude.tool('make_project_video', projectId=project)[1] or claude.tool('get_project', projectId=project)[1]['resultVideoId'])
p = finish(project)
check('the draft becomes a video', p['lastVideo'] == 'Draft: Done' and p['resultVideoId'], p)
if p['resultVideoId']:
    out = original(p['resultVideoId'])
    check('it has the right size and length', '640,360' in probe(out, 'stream=width,height') and ',175' in probe(out, 'stream=nb_read_packets,codec_type'), probe(out, 'stream=codec_type,width,height,nb_read_packets'))
    look = {(at, x, y): pixel(out, at, x, y) for at, x, y in ((0.2, .5, .5), (0.8, .8, .2), (1.8, .8, .2), (3.5, .5, .5), (3.5, .03, .5), (4.5, .5, .5), (5.5, .03, .5), (6.2, .5, .4), (6.5, .1, .9), (6.5, .5, .1))}
    check('pieces, layers and black bars are where they belong', list(look.values()) == ['red', 'green', 'red', 'blue', 'black', 'black', 'green', 'red', 'blue', 'red'], look)
    text = {pixel(out, 2.5, .3 + i / 100, .85) for i in range(40)}
    check('text is drawn', 'white' in text, text)
    sound = [loudness(out, 0.2, 1.4, 440), loudness(out, 3.3, 1.4, 440), loudness(out, 3.3, 1.4, 220), loudness(out, 0.2, 1.4, 220), loudness(out, 5.2, .7, 220)]
    check('sounds play only where they belong', sound[0] > -30 and sound[1] < sound[0] - 25 and sound[2] > -30 and sound[3] < -50 and sound[4] < -50, sound)

# ---------------------------------------------------------------- the same on the page
page = '/project/' + project
def fields(text):
    found = {}
    for tag in re.findall(r'<input[^>]*>', text):
        a = dict(re.findall(r'([\w-]+)="([^"]*)"', tag))
        if 'name' in a and a.get('type') not in ('radio', 'checkbox') or a.get('type') in ('radio', 'checkbox') and re.search(r'\schecked', tag): found.setdefault(a['name'], []).append(html.unescape(a.get('value', '')))
    for name, body in re.findall(r'<textarea[^>]*name="([^"]+)"[^>]*>(.*?)</textarea>', text, re.S): found[name] = [html.unescape(body)]
    for name, body in re.findall(r'<select[^>]*name="([^"]+)"[^>]*>(.*?)</select>', text, re.S): found[name] = [m[1] for m in [re.search(r'value="([^"]*)"[^>]*selected', body) or re.search(r'value="([^"]*)"', body)] if m]
    return found
def press(action, who=None, headers=None, **change):
    text = (who or owner).get(page)[1].decode()
    form = {**fields(re.search(r'<form method="post" id="editor".*?</form>', text, re.S)[0]), 'do': [action], **{k.replace('_', '-'): v if isinstance(v, list) else [v] for k, v in change.items()}}
    r = (who or owner).go('POST', page, urllib.parse.urlencode(form, doseq=True).encode(), {'Content-Type': 'application/x-www-form-urlencoded', **(headers or {})})
    return html.unescape(r[1].decode())
now = lambda: claude.tool('get_project', projectId=project)[1]
before = now()
press('save')
check('saving the page changes nothing by itself', now()['version'] == before['version'] and now()['layers'] == before['layers'], (before, now()))
order = lambda text: re.findall(r'name="part" value="(\d+)"', text)
first = order(owner.get(page)[1].decode())
check('a piece moves', order(press(f'down:{first[0]}'))[:2] == [first[1], first[0]])
press(f'up:{first[0]}')
before = now()
press(f'split:{first[0]}', at='0:01.5')
p = now()
check('a piece is split', len(p['pieces']) == 6 and p['pieces'][0]['piece']['to'] == 2.5 and p['pieces'][1]['piece']['from'] == 2.5 and p['lengthSeconds'] == before['lengthSeconds'], (p['lengthSeconds'], p['pieces'][:2]))
check('splitting outside a piece is explained', 'inside this piece' in press(f'split:{first[0]}', at='0:06'))
press('undo')
check('undo works on the page', len(now()['pieces']) == 5)
check('unreadable times are explained and kept', 'is not a number' in press('save', **{f'from_{first[0]}': 'abc'}) and now()['pieces'][0]['piece']['from'] == 1)
press('text', at='0:01'); press('add', item=ids['Song.mp3'], at='0:02'); press('add', item=ids['Blue.mp4'], place='over', at='0:03'); press('black')
p = now()
check('text, music, a video on top and black are added', [(l['kind'], l['at']) for l in p['layers'][-3:]] == [('Text', 1), ('Sound', 2), ('Video', 3)] and p['pieces'][-1]['piece']['videoId'] is None, p['layers'])
layer = re.findall(r'name="layer" value="(\d+)"', owner.get(page)[1].decode())[-1]
press(f'remove:{layer}')
check('a layer is removed', len(now()['layers']) == 6)
saved = json.loads(press('save', headers={'X-Save': '1'}, title='Typed'))
check('the page saves while typing', saved['error'] is None and saved['version'] == now()['version'] and len(saved['costs']) == 3 and now()['title'] == 'Typed', saved)
check('the page refuses an old version', 'changed somewhere else' in press('save', title='Old', version='1') and now()['title'] == 'Typed')
check('strangers cannot change it', friend.go('POST', page, b'', {'Content-Type': 'application/x-www-form-urlencoded'})[0] in (400, 404) and now()['title'] == 'Typed')
text = owner.get('/?select=true')[1].decode()
r = owner.go('POST', '/projects', urllib.parse.urlencode({'ids': [ids['Red.mp4'], ids['Blue.mp4']], '__RequestVerificationToken': re.search(r'__RequestVerificationToken" type="hidden" value="([^"]+)', text)[1]}, doseq=True).encode(), {'Content-Type': 'application/x-www-form-urlencoded'})
check('a project starts from ticked videos', '/project/' in r[2].url and len(order(r[1].decode())) == 2)
r = owner.form('/video/' + ids['Around.mp4'], 'Project', project='')
check('a project starts from a video', '/project/' in r[2].url and len(order(r[1].decode())) == 1)
check('a project can be removed', claude.tool('remove_project', projectId=r[2].url.split('/')[-1])[0] and owner.get(urllib.parse.urlparse(r[2].url).path)[0] == 404 and owner.get('/video/' + ids['Around.mp4'])[0] == 200)
press('make:High')
check('a removed project must not be at work', not claude.tool('remove_project', projectId=project)[0])
check('it shows in Jobs', 'Make the video of a project' in owner.get('/jobs')[1].decode() and 'Make the video of a project' not in friend.get('/jobs')[1].decode())
check('making can be stopped', claude.tool('stop_project_video', projectId=project)[0] and now()['lastVideo'] == 'High: Cancelled')

# ---------------------------------------------------------------- clips and 360
r = owner.form('/video/' + ids['Red.mp4'], 'Clip', **{'from': '0:01', 'to': '0:03.5', 'quality': 'Standard'})
step = clip_of(ids['Red.mp4'])
out = original(step['resultVideoId']) if step and step['resultVideoId'] else ''
check('a clip keeps size and has the right length', out and '1280,720,63' in probe(out, 'stream=width,height,nb_read_packets').replace('\r', '') or out and '1280,720,62' in probe(out, 'stream=width,height,nb_read_packets'), step)
check('a clip outside the video is refused', 'must come after' in html.unescape(owner.form('/video/' + ids['Red.mp4'], 'Clip', **{'from': '0:09', 'to': '0:12'})[1].decode()))
check('the flat map is marked', claude.tool('make_360_video', videoId=ids['Around.mp4'])[0])
for _ in range(300):
    marked = next((v for v in claude.tool('list_videos', search='Around')[1] if v['is360'] and v['status'] == 'Ready'), None)
    if marked: break
    time.sleep(1)
marked = marked['id']
check('360 video opens in the 360 player', 'data-around' in owner.get('/video/' + marked)[1].decode() and 'around.js' in owner.get('/video/' + marked)[1].decode() and 'around.js' not in owner.get('/video/' + ids['Red.mp4'])[1].decode())
claude.tool('cut_clip', videoId=marked, **{'from': 0.5, 'to': 1.5}, yaw=90, quality='Draft')
step = clip_of(marked)
out = original(step['resultVideoId']) if step and step['resultVideoId'] else ''
check('a 360 clip is still 360 video and starts where it should', out and 'equirectangular' in probe(out, 'stream_side_data=projection') and '1280,640,25' in probe(out, 'stream=width,height,nb_read_packets') and [pixel(out, .5, x, .5) for x in (.5, .25, .75)] == ['green', 'red', 'yellow'], (step, out and [pixel(out, .5, x, .5) for x in (.5, .25, .75)]))
claude.tool('cut_clip', videoId=marked, **{'from': 0, 'to': 1}, view='flat', yaw=-90, field=80, shape='Tall', quality='Draft')
step = clip_of(marked)
out = original(step['resultVideoId']) if step and step['resultVideoId'] else ''
check('a flat clip looks to the left', out and 'equirectangular' not in probe(out, 'stream_side_data=projection') and '360,640' in probe(out, 'stream=width,height') and pixel(out, .5, .5, .5) == 'blue', step)
claude.tool('cut_clip', videoId=marked, **{'from': 0, 'to': 1}, view='flat', pitch=80, quality='Draft')
step = clip_of(marked)
check('a flat clip looks up', step and step['resultVideoId'] and pixel(original(step['resultVideoId']), .5, .5, .5) == 'white', step)
lens = ids['VID_20260102_030405_10_001.insv']
ok, answer = claude.tool('cut_clip', videoId=lens, **{'from': 1, 'to': 2}, quality='Draft')
step = clip_of(lens)
out = original(step['resultVideoId']) if step and step['resultVideoId'] else ''
check('a clip comes straight from the two lens files', out and 'equirectangular' in probe(out, 'stream_side_data=projection') and 'audio' in probe(out, 'stream=codec_type') and pixel(out, .5, .5, .5) != pixel(out, .5, .02, .5), (answer, step))
ok, p = claude.tool('create_project', title='All around', shape='Around', pieces=[dict(videoId=marked, to=1), dict(videoId=lens, to=1, fade=.2)], layers=[dict(kind='Text', at=0, length=1, text='Hello')])
claude.tool('make_project_video', projectId=p['projectId'], quality='High')
p = finish(p['projectId'])
out = original(p['resultVideoId']) if p['resultVideoId'] else ''
check('a 360 project in the highest quality', out and 'equirectangular' in probe(out, 'stream_side_data=projection') and 'hevc' in probe(out, 'stream=codec_name') and '5760,2880' in probe(out, 'stream=width,height'), p)

# ---------------------------------------------------------------- the order of jobs
ok, waits = claude.tool('start_restoration', videoId=ids['Blue.mp4'], preset='tape')
claude.tool('cut_clip', videoId=ids['Red.mp4'], **{'from': 0, 'to': 1}, quality='Draft')
listed = re.findall(r'<strong class="minor">([^<]+)', html.unescape(owner.get('/jobs')[1].decode()))
check('the newest job is on top, whatever kind it is', listed[0] == 'Cut a clip' and listed[1].startswith('Preview from') and listed[2] == 'Make the video of a project', listed[:5])
clip_of(ids['Red.mp4'])

# ---------------------------------------------------------------- minutes
ok, minutes = reader.tool('get_minutes')
used = [m['what'] for m in minutes['recent']]
check('everything is in the history of minutes', any('project: “Typed”' in w for w in used) and any('Cut a clip: “Red”' in w for w in used) and any('Mark as 360' in w for w in used), used)
check('the page shows the same', 'Cut a clip: “Red”' in html.unescape(owner.get('/account/minutes')[1].decode()))
policy = {'Policy.' + k: v for k, v in dict(CreditsEnabled='true', MonthlyMinutes=0, StorageGB=1, ReferralsEnabled='false', NewMemberMinutes=0, ReferrerMinutes=0, MaxReferrals=0).items()}
owner.form('/admin', 'Policy', **policy)
mine = foreign.tool('upload_file', fileName='Mine.mp4', sizeInBytes=os.path.getsize(files['Red.mp4']))[1]
Browser().go('PUT', BASE + urllib.parse.urlparse(mine['putUrl']).path, open(files['Red.mp4'], 'rb').read()); ready(mine['videoId'], foreign)
ok, p = foreign.tool('create_project', title='Mine', pieces=[dict(videoId=mine['videoId'])])
check('without minutes nothing is made', ok and 'no processing minutes' in foreign.tool('make_project_video', projectId=p['projectId'])[1] and 'no processing minutes' in foreign.tool('cut_clip', videoId=mine['videoId'], **{'from': 0, 'to': 1})[1])

print(f'\n{len(failed)} failed' + (': ' + ', '.join(failed) if failed else ''))
sys.exit(bool(failed))
