"""Proves that a backup can be restored: fills a throwaway copy, backs it up, destroys it, and brings it back.
Usage: python tests/backup.py <env file for the throwaway copy>. It uses its own project name and port, and removes everything after."""
import json, os, re, shutil, subprocess, sys, tempfile, time

SAVED, ENV = tempfile.mkdtemp(), os.path.abspath(sys.argv[1])
settings = dict(l.split('=', 1) for l in open(ENV, encoding='utf-8').read().splitlines() if '=' in l and not l.startswith('#'))
PORT = '8499'
env = {**os.environ, 'PORT': PORT, 'BACKUP_FOLDER': SAVED.replace('\\', '/'), 'COMPOSE_PROFILES': 'local-bucket,backup', 'MSYS_NO_PATHCONV': '1'}
env.pop('COMPOSE_FILE', None)

def compose(*args, ok=True):
    r = subprocess.run(['docker', 'compose', '-p', 'upscaletest-backup', '--env-file', ENV, '-f', 'compose.yaml', *args], env=env, capture_output=True, text=True, encoding='utf-8')
    if ok and r.returncode: raise SystemExit(f'{args} failed: {r.stdout}{r.stderr}')
    return r.stdout
def sql(text): return compose('exec', '-T', 'db', 'psql', '-U', 'upscale', '-Atc', text).strip()
def until(what, condition, seconds=90):
    for _ in range(seconds):
        try:
            if condition(): print('PASS', what, flush=True); return
        except (OSError, SystemExit): pass
        time.sleep(1)
    print('FAIL', what, flush=True); failed.append(what)
def check(what, ok, detail=''):
    print('PASS' if ok else 'FAIL', what, '' if ok else detail, flush=True)
    if not ok: failed.append(what)
failed = []

# The helpers of the main test, without its checks
source = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'e2e.py'), encoding='utf-8').read()
sys.argv = ['', f'http://127.0.0.1:{PORT}', settings['SETUP_CODE'], settings['WORKER_TOKEN'], '']
own_check, own_failed = check, failed
exec(source[:source.index('# Accounts\n')])
check, failed = own_check, own_failed
exec(source[source.index('# Upload in pieces'):source.index("name = 'Η γιαγιά")])

try:
    compose('down', '-v'); compose('up', '-d', '--build')
    up = lambda: Browser().get('/health')[0] == 200
    until('app starts', up)
    owner.form('/account/register', code=SETUP, name='Owner', email='owner@example.com', password=password)
    name = 'Η γιαγιά: 1987?.mkv'
    kept, gone = upload(name, data), upload('Gone.mkv', data); wait(kept); wait(gone)
    copies = lambda id: [f for f in os.listdir(os.path.join(SAVED, 'videos', id.replace('-', ''))) if not f.endswith('.part')]
    until('videos are copied', lambda: copies(kept) and copies(gone))
    check('copy is exact and keeps its name', copies(kept) == ['Η γιαγιά_ 1987_.mkv'] and open(os.path.join(SAVED, 'videos', kept.replace('-', ''), copies(kept)[0]), 'rb').read() == data, copies(kept))
    until('admin sees the backup', lambda: 'All videos are copied.' in owner.get('/admin')[1].decode() and 'Database last saved' in owner.get('/admin')[1].decode())

    # The first daily save was of an empty library; make today's again
    dumps = lambda: [f for f in os.listdir(os.path.join(SAVED, 'database')) if f.endswith('.dump')]
    compose('exec', '-T', 'backup', 'sh', '-c', 'rm /backup/database/*.dump'); compose('restart', 'backup')
    until('database is saved', dumps); dump = dumps()[0]

    owner.form('/video/' + gone, 'Delete')
    until('deleted video is still in the backup', lambda: copies(gone) and sql('select count(*) from "Deleted"') == '1', 5)
    sql('update "Deleted" set "When" = now() - interval \'31 days\'')
    until('its copy goes after 30 days', lambda: not os.path.exists(os.path.join(SAVED, 'videos', gone.replace('-', ''))))
    check('nothing else goes with it', copies(kept))

    compose('down', '-v')
    compose('up', '-d', 'db', 'bucket')
    until('new empty database starts', lambda: sql('select 1') == '1')
    compose('run', '--rm', 'backup', 'restore', dump)
    text = compose('run', '--rm', 'web', 'restore-videos', ok=False)
    check('only the video without a copy is reported missing', 'RESTORED ' + name in text and 'MISSING Gone.mkv' in text, text)
    compose('up', '-d')
    until('app starts again', up)
    check('old password works', b'Your videos' in owner.form('/account/login', email='owner@example.com', password=password)[1])
    page = wait(kept)
    ticket = re.search(r'/media/([^/"]+)/index.m3u8', page)
    check('restored video plays', ticket and owner.get(f'/media/{ticket[1]}/index.m3u8')[0] == 200 and owner.get(f'/media/{ticket[1]}/seg_00000.ts')[0] == 200, page[-600:])
    check('restored video is exact', ticket and owner.get(f'/media/{ticket[1]}/download')[1] == data)
finally:
    if failed: print(compose('logs', '--tail', '60', 'web', 'backup', ok=False)[-5000:])
    compose('down', '-v', ok=False)
    compose('run', '--rm', '--no-deps', '--entrypoint', 'sh', 'backup', '-c', 'rm -rf /backup/*', ok=False)
    compose('down', '-v', '--rmi', 'local', ok=False)
    shutil.rmtree(SAVED, ignore_errors=True)

print(f'\n{len(failed)} failed')
sys.exit(1 if failed else 0)
