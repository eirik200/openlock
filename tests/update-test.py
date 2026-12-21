#!/usr/bin/env python3
"""Updates a real single-file OpenLock from a pretend release on this computer.

Usage: tests/update-test.py <published OpenLock or OpenLock.exe> [folder for screenshots of the window (Windows)]

Starts a copy of the program in a scratch folder, clicks "Restart OpenLock" in the window, and checks that the
program file was replaced, that the new one opened by itself and that the download was cleaned up. Needs a display.
"""
import hashlib, http.server, io, json, os, pathlib, shutil, subprocess, sys, tarfile, tempfile, threading, time

WINDOWS = os.name == 'nt'
built = pathlib.Path(sys.argv[1])
scratch = pathlib.Path(tempfile.mkdtemp(prefix='openlock-update-'))
app = scratch / 'app' / ('OpenLock.exe' if WINDOWS else 'OpenLock')
data = scratch / 'data'
app.parent.mkdir()
data.mkdir()
shutil.copy2(built, app)
# The same program with a few bytes added at the end still runs, but is a different file.
new = built.read_bytes() + b'new version'
if WINDOWS:
    name, asset = 'OpenLock.exe', new
else:
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode='w:gz', compresslevel=1) as tar:
        entry = tarfile.TarInfo('OpenLock-linux-x64/OpenLock')
        entry.size, entry.mode = len(new), 0o755
        tar.addfile(entry, io.BytesIO(new))
    name, asset = 'OpenLock-linux-x64.tar.gz', buffer.getvalue()


class Release(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        root = f'http://127.0.0.1:{self.server.server_port}'
        # After the update there is nothing newer, as with a real release.
        tag = 'v0.0.1' if (data / 'updated').exists() else 'v99.0.0'
        body = asset if self.path == '/asset' else json.dumps({'tag_name': tag, 'assets': [{
            'name': name, 'browser_download_url': root + '/asset', 'digest': 'sha256:' + hashlib.sha256(asset).hexdigest()}]}).encode()
        self.send_response(200)
        self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Release)
threading.Thread(target=server.serve_forever, daemon=True).start()

script = scratch / 'click.js'
script.write_text('''
(async () => {
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const wait = async (what, test) => { for (let i = 0; i < 300; i++) { const v = test(); if (v) return v; await sleep(100); } throw new Error('waited too long for ' + what); };
  try {
    await wait('the cards', () => document.querySelector('.card, [id^=card-]'));
    if (!(await call('init')).updated) {
      (await wait('the update', () => document.querySelector('[data-role=update-now]'))).click();
      return;
    }
    const toast = document.querySelector('#toast').textContent;
    await sleep(SHOW); // long enough for a screenshot
    await call('checkUpdate');
    await call('testDone', { failures: 0, log: 'toast: ' + toast });
  } catch (e) { await call('testDone', { failures: 1, log: e.message }); }
})();
'''.replace('SHOW', '4000' if WINDOWS else '0'))
env = dict(os.environ, OPENLOCK_DATA=str(data), OPENLOCK_UITEST=str(script),
           OPENLOCK_UPDATE_FEED=f'http://127.0.0.1:{server.server_port}/latest')
failures = 0
photos = []


def check(ok, what):
    global failures
    failures += not ok
    print(('  ok   ' if ok else '  FAIL ') + what, flush=True)


def photo():
    """Windows only: what the screen shows now. A window that opens but stays blank passes no other check."""
    if WINDOWS and len(sys.argv) > 2:
        file = pathlib.Path(sys.argv[2]).resolve() / f'window-{len(photos)}.png'
        photos.append(file)
        subprocess.run(['powershell', '-NoProfile', '-Command', 'Add-Type -AssemblyName System.Windows.Forms, System.Drawing; '
                        '$b = [System.Windows.Forms.SystemInformation]::VirtualScreen; $i = New-Object System.Drawing.Bitmap $b.Width, $b.Height; '
                        '[System.Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size); '
                        f"$i.Save('{file}')"])


def report():
    """What the app was doing when it got stuck."""
    for file in sorted(p for p in scratch.rglob('*') if p.is_file() and 'WebView2' not in p.parts):
        print(f'  {file.relative_to(scratch)} {file.stat().st_size}')
        if file.suffix in ('.log', '.txt'):
            print(file.read_text(errors='replace'))
    sys.stdout.flush()


try:
    old = subprocess.Popen([str(app)], env=env)
    try:
        code = old.wait(75)
    except subprocess.TimeoutExpired:
        photo()
        report()
        old.kill()
        code = 'none, it was still open after 75 seconds'
    (data / 'updated').touch()
    check(code == 0, f'the old version closed by itself after Restart OpenLock (exit {code})')
    result = data / 'uitest.txt'
    deadline = time.time() + 45
    while not result.exists() and time.time() < deadline:
        photo()
        time.sleep(0.5)
    time.sleep(1.5)  # the window closes just after it writes the result
    text = result.read_text() if result.exists() else 'nothing'
    check(text.startswith('exit 0') and 'OpenLock is now' in text, 'the new version opened by itself: ' + ' / '.join(text.split('\n')))
    check(app.read_bytes() == new, 'the program file is the new one')
    check([p.name for p in app.parent.iterdir()] == [app.name], 'nothing else is left next to it')
    check(not (data / 'update').exists(), 'the download is cleaned up')
finally:
    server.shutdown()
    shutil.rmtree(scratch, ignore_errors=True)
print('exit', int(failures > 0))
sys.exit(failures > 0)
