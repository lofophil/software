"""The real program with "read directly" switched on while a browser shows the same room (reported 2026-12-24).

python -I -B tests/OverlayProbe/browser_beside.py <SubtitleDisplay.exe> <folder with Tests.exe> <new output folder> minimize|mute|browser

minimize: the hidden page works. The browser is minimized half way: the captions must go on, and all of them must come from the
          hidden page (its sentences are numbered, those of the browser page are not).
mute:     the hidden page is connected but never brings a word. The browser page must be read instead.
browser:  "read directly" is switched off, for comparison: what reading the browser alone brings.
Uses an Edge window of its own with its own profile, and ends only the processes it has started. Synthetic text only.
"""
import ctypes, json, os, pathlib, socket, subprocess, sys, threading, time
import psutil

exe, tests, out, case = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve(), pathlib.Path(sys.argv[3]).resolve(), sys.argv[4]
assert case in ('minimize', 'mute', 'browser')
root = pathlib.Path(__file__).resolve().parents[2]
out.mkdir(parents=True); data = out / 'data'; data.mkdir()
SECONDS = 40


def free(start):
    for port in range(start, start + 90):
        with socket.socket() as s:
            s.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            try: s.bind(('127.0.0.1', port)); return port
            except OSError: pass
    raise SystemExit('no free port')


feed = free({'minimize': 28400, 'mute': 28600, 'browser': 28800}[case]); port = feed + 100        # tied together, so that runs side by side never share one
(data / 'settings.json').write_text(json.dumps(dict(Enabled=True, RoomCode='TEST01', RoomSource='Manual', UseCaptionFeed=case != 'browser', TrayTipShown=True, UiLanguage='zh')))
(data / 'obs.json').write_text(json.dumps(dict(ObsEnabled=True, Port=port)))
env = dict(os.environ, SUBTITLE_DISPLAY_DATA=str(data), SUBTITLE_DISPLAY_FEED_BASE=f'http://127.0.0.1:{feed}/caption', SUBTITLE_DISPLAY_URL_MATCH=f'127.0.0.1:{feed}')
edge = next(p for p in (pathlib.Path(os.environ.get(k, '')) / 'Microsoft/Edge/Application/msedge.exe' for k in ('ProgramFiles(x86)', 'ProgramFiles')) if p.exists())
mine = []
def start(*cmd, **kw): p = subprocess.Popen([str(c) for c in cmd], **kw); mine.append(p); return p


rows, minimized = [], None
try:
    start(sys.executable, '-I', '-B', root / 'tests/MockFeed/server.py', 'S1', '--port', feed, *(['--mute'] if case == 'mute' else []), stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(1)
    browser = start(edge, f'--user-data-dir={out / "edge"}', '--no-first-run', '--no-default-browser-check', '--force-renderer-accessibility',
                    '--disable-backgrounding-occluded-windows', '--disable-features=CalculateNativeWinOcclusion',      # windows of runs side by side cover each other
                    '--new-window', f'http://127.0.0.1:{feed}/speaker/TEST01')
    app = start(exe, '--tray', env=env, cwd=data)
    limit = time.monotonic() + 15
    while time.monotonic() < limit:
        with socket.socket() as s:
            if s.connect_ex(('127.0.0.1', port)) == 0: break
        time.sleep(.1)
    probe = start(tests / 'Tests.exe', 'probe', f'http://127.0.0.1:{port}/overlay', 1280, 720, SECONDS, 'Probe OBS/31.0', 20,
                  env=dict(env, SUBTITLE_DISPLAY_DATA=str(out / 'watch')), stdout=subprocess.PIPE, text=True, encoding='utf-8')
    begun = time.monotonic()

    def read():
        for line in probe.stdout:
            try: x = json.loads(line)
            except ValueError: print(line.strip()[:200]); continue
            if x.get('rows'): rows.append((time.monotonic() - begun, [bool(r.get('n')) for r in x['rows']]))
    reader = threading.Thread(target=read, daemon=True); reader.start()
    time.sleep(SECONDS / 2)
    if case == 'minimize':
        user, own = ctypes.windll.user32, {browser.pid, *(c.pid for c in psutil.Process(browser.pid).children(recursive=True))} if browser.poll() is None else set()
        found = []
        @ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)
        def look(h, _):
            pid = ctypes.c_ulong(); user.GetWindowThreadProcessId(ctypes.c_void_p(h), ctypes.byref(pid))
            if pid.value in own and user.IsWindowVisible(ctypes.c_void_p(h)): found.append(h)
            return True
        user.EnumWindows(look, None)
        for h in found: user.ShowWindow(ctypes.c_void_p(h), 6)
        minimized = time.monotonic() - begun if found and all(user.IsIconic(ctypes.c_void_p(h)) for h in found) else None
    probe.wait(SECONDS + 30); reader.join(5)
    subprocess.run([str(exe), '--exit'], env=env, timeout=15); app.wait(15)
finally:
    for p in mine:
        try: tree = [*psutil.Process(p.pid).children(recursive=True), psutil.Process(p.pid)]
        except psutil.Error: continue
        for q in tree:
            try: q.kill()
            except psutil.Error: pass

numbered = [t for t, r in rows if any(r)]; plain = [t for t, r in rows if not any(r)]
result = dict(case=case, frames=len(rows), first_s=round(rows[0][0], 1) if rows else None, last_s=round(rows[-1][0], 1) if rows else None, from_hidden_page=len(numbered), minimized_s=minimized and round(minimized, 1), exit_code=app.returncode,
              frames_per_5_s=[sum(5 * i <= t < 5 * i + 5 for t, _ in rows) for i in range(SECONDS // 5)])
if case != 'minimize':
    result['ok'] = len(plain) > 10 and not numbered and plain[-1] > SECONDS - 10 and app.returncode == 0
else:
    after = [t for t in numbered if minimized and t > minimized]
    # The first characters of a sentence have no number yet, so a few frames without one are normal.
    result['after_minimize'] = len(after)
    result['ok'] = minimized is not None and len(after) > 10 and after[-1] > SECONDS - 6 and len(numbered) > len(plain) and app.returncode == 0
print(json.dumps(result)); sys.exit(0 if result['ok'] else 1)
