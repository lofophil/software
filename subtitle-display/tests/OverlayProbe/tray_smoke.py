"""W26 background startup, loopback liveness and clean exit. No room, real input, GUI interaction or installer."""
from contextlib import ExitStack
import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import time
import uuid
from zipfile import ZipFile
from playwright.sync_api import sync_playwright


def check(ok, what):
    if not ok:
        raise RuntimeError(what)


def main(archive, x86, seconds):
    root = Path(os.environ['SUBTITLE_DISPLAY_DATA']).resolve() / ('tray-' + uuid.uuid4().hex)
    root.mkdir(parents=True)
    with ZipFile(archive) as src:
        src.extractall(root / '测试 解压')
    builds = {'x64': root / '测试 解压' / 'SubtitleDisplay.exe', 'x86': Path(x86).resolve()}
    for arch, exe in builds.items():
        with exe.open('rb') as fp:
            fp.seek(60)
            fp.seek(int.from_bytes(fp.read(4), 'little') + 4)
            machine = int.from_bytes(fp.read(2), 'little')
        check(machine == {'x64': 0x8664, 'x86': 0x14c}[arch], arch + ' PE')
    local = '127.0.0.1'
    with ExitStack() as stack:
        pw = stack.enter_context(sync_playwright())
        browser = pw.chromium.launch(channel='msedge', headless=True, timeout=15000)
        stack.callback(browser.close)
        apps = {}

        def stop(arch, process, env):
            if process.poll() is None:
                try:
                    request = subprocess.run([builds[arch], '--exit'], env=env, timeout=12)
                    check(request.returncode == 0, arch + ' exit request')
                    process.wait(timeout=12)
                finally:
                    if process.poll() is None:
                        process.kill()
                        process.wait(timeout=10)
                        raise RuntimeError(arch + ' exit timeout')
            print(arch, 'exit', process.returncode, flush=True)
            check(process.returncode == 0, arch + ' exit')

        for arch, exe in builds.items():
            folder = root / arch
            folder.mkdir()
            with socket.socket() as sock:
                for port in range(28320, 28380):
                    try:
                        sock.bind((local, port))
                        break
                    except OSError:
                        continue
                else:
                    raise RuntimeError('no test port')
            url = f'http://{local}:{port}/overlay'
            settings = dict(Enabled=False, UseCaptionFeed=False, TrayTipShown=True, UiLanguage='zh')
            (folder / 'settings.json').write_text(json.dumps(settings), encoding='utf8')
            (folder / 'obs.json').write_text(json.dumps(dict(ObsEnabled=True, Port=port)), encoding='utf8')
            env = dict(os.environ, SUBTITLE_DISPLAY_DATA=str(folder), SUBTITLE_DISPLAY_URL_MATCH='isolated.invalid',
                       SUBTITLE_DISPLAY_FEED_BASE='http://127.0.0.1:1/caption')
            start = time.monotonic()
            process = subprocess.Popen([exe, '--tray'], env=env, cwd=folder)
            stack.callback(stop, arch, process, env)
            launcher = folder / 'obs-start.html'
            while not launcher.exists() and time.monotonic() - start < 20 and process.poll() is None:
                time.sleep(.1)
            check(launcher.exists(), arch + ' did not start')
            page = browser.new_page(user_agent='OBS/31.0.0', viewport={'width': 1280, 'height': 720})
            page.set_default_timeout(8000)
            page.add_init_script("""window.openCount=0;
                window.WebSocket = class extends WebSocket {
                   constructor(...a) { super(...a); this.addEventListener('open',()=>window.openCount++); }
                };""")
            page.goto(launcher.as_uri(), wait_until='commit')
            page.wait_for_url(url)
            while not page.evaluate("document.title===document.documentElement.dataset.on"):
                check(time.monotonic() - start < 30, arch + ' WebSocket handshake timeout')
                page.wait_for_timeout(50)
            print(arch, 'pid', process.pid, 'ready_ms', round((time.monotonic() - start)*1000), flush=True)
            apps[arch] = (process, page, folder)

        start = time.monotonic()
        while True:
            for arch, (process, page, folder) in apps.items():
                check(process.poll() is None, arch + ' stopped')
                check(page.evaluate("""window.openCount===1 && document.title===document.documentElement.dataset.on
                    && document.querySelectorAll('.line').length===0"""), arch + ' lost connection or nonempty page')
                log = folder / 'log.txt'
                if log.exists():
                    check(not any(x.split()[2] in ['Fatal','Ui','Host'] for x in log.read_text().splitlines()), arch + ' error')
            elapsed = time.monotonic() - start
            msg = f'x64 x86 alive; single WebSocket each; elapsed_seconds={elapsed:.2f}'
            print(msg, flush=True)
            (root / 'checkpoint.txt').write_text(msg)
            if elapsed >= seconds:
                break
            time.sleep(min(15, seconds - elapsed))


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], int(sys.argv[3]))
