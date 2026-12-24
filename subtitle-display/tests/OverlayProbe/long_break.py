"""The subtitle page comes back within five seconds after the program was closed for a while (AT1-11).

python -I -B tests/OverlayProbe/long_break.py <SubtitleDisplay.exe> <new folder> [seconds closed, 120] [rounds, 2] [pages, 8]

Several pages in one headless Edge: Chromium delays WebSockets per address and browser, so they make it harder for each
other. The program runs in the tray without room and without desktop subtitles. Times are counted from the last moment at
which nothing listened on the port. This is not a test in OBS.
"""
import json, os, pathlib, subprocess, sys, time
import psutil
from playwright.sync_api import sync_playwright

exe, out = pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve()
closed, rounds, count = (int(sys.argv[i]) if len(sys.argv) > i else d for i, d in ((3, 120), (4, 2), (5, 8)))
out.mkdir(parents=True)
port = next(p for p in range(28700, 28800) if all(c.laddr.port != p for c in psutil.net_connections('tcp') if c.status == 'LISTEN'))
(out / 'settings.json').write_text(json.dumps(dict(Enabled=False, UseCaptionFeed=False, TrayTipShown=True)))
(out / 'obs.json').write_text(json.dumps(dict(ObsEnabled=True, Port=port)))
env = dict(os.environ, SUBTITLE_DISPLAY_DATA=str(out), SUBTITLE_DISPLAY_URL_MATCH='127.0.0.1:1')
launch = lambda *args: subprocess.Popen([str(exe), *args], env=env, cwd=out)


def listening(app, limit=20):
    end, before = time.time() + limit, time.time()
    while time.time() < end:
        look = time.time()
        owners = {c.pid for c in psutil.net_connections('tcp') if c.status == 'LISTEN' and c.laddr.port == port}
        if owners:
            if owners != {app.pid}: raise SystemExit('the port belongs to another program')
            return before
        before = look; time.sleep(.02)
    raise SystemExit('the program does not listen')


def leave(app):
    ask = launch('--exit'); app.wait(15); ask.wait(5); return app.returncode


times, codes, lost = [], [], 0
app = launch('--tray')
try:
    listening(app)
    with sync_playwright() as p:
        browser = p.chromium.launch(channel='msedge', headless=True, timeout=15000)
        pages = [browser.new_context(viewport={'width': 1280, 'height': 720}).new_page() for _ in range(count)]
        on = 'document.title===document.documentElement.dataset.on'
        for page in pages:
            page.goto(f'http://127.0.0.1:{port}/overlay')
            limit = time.time() + 10          # the page's own policy forbids wait_for_function
            while not page.evaluate(on):
                if time.time() > limit: raise SystemExit('the page did not connect')
                time.sleep(.05)
            page.evaluate("()=>{window.back=0;new MutationObserver(()=>{if(" + on + ")window.back=Date.now();}).observe(document.head,{subtree:true,childList:true,characterData:true});}")
        for k in range(rounds):
            codes.append(leave(app)); time.sleep(closed)
            for page in pages: page.evaluate('()=>{window.back=0}')
            app = launch('--tray'); service = listening(app)
            limit = time.time() + 25
            while time.time() < limit and not all(page.evaluate('()=>window.back') for page in pages): time.sleep(.1)
            row = [page.evaluate('()=>window.back') for page in pages]
            lost += row.count(0)
            row = [round(t - service * 1000) for t in row if t]
            times += row; print('round', k + 1, 'ms', sorted(row), flush=True)
        browser.close()
finally:
    if app.poll() is None: codes.append(leave(app))
ok = lost == 0 and len(times) == rounds * count and all(0 <= t <= 5000 for t in times) and not any(codes)
print(json.dumps(dict(closed_s=closed, n=len(times), lost=lost, maximum=max(times, default=None), over_5s=sum(t > 5000 for t in times), exit_codes=codes, ok=ok)))
sys.exit(0 if ok else 1)
