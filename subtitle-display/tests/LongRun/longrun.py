"""Long run of the real program (AT1-01, AT1-02): portable zip -> loopback Sunflower page -> subtitle page.

python -I -B tests/LongRun/longrun.py <portable zip> <folder with Tests.dll> <new output folder> <minutes> [--faults] [--every M]

The text is script S1 of tests/MockFeed/server.py with a fixed seed. The subtitle page is watched in a WebView2 that
identifies itself as OBS. --faults cuts, in turn, both languages, the translation, and restarts the program. A cut
lasts 60 s and one fault starts every M minutes (12 by default). Every other cut of both languages is one the page
never reports. One continuous run, a checkpoint every minute, sentence
numbers and times only. Exit code 0 means: nothing missing, repeated or out of order outside the faults; nothing said
during a fault first shown after it (replayed); every fault followed by a new join of each language it hit, and a
restart by a new connection of the page, all in time. Runs of 120 minutes or more are formal: they also need complete
checkpoints, at most 20 % more memory at minute 120 than at minute 30, and with --faults three faults of each kind.
Shorter runs are for diagnosis and say "formal": false. checkpoints.jsonl lists the memory of each process ("parts").
"receipts" are the delay samples of the last start of the program, matched by number (tests/Compare/compare.py). Samples
without a receipt or with two fail the run. The delays themselves are reported and judged by the latency test.

python -I -B tests/LongRun/longrun.py --selftest     checks these rules on made-up records, starts nothing
"""
import argparse, importlib.util, json, os, pathlib, queue, re, socket, statistics, subprocess, sys, threading, time, zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from types import SimpleNamespace
from urllib.parse import parse_qs, urlsplit
import psutil

JOIN_LIMIT, PAGE_LIMIT, GROWTH_LIMIT, EDGE = 30000, 5000, .20, 300


def fault_errors(f):
    """Only events of this fault count: a join or a page connection from an earlier round proves nothing."""
    errors = []
    for i in f['channels']:
        at = f['joined'].get(str(i))
        if at is None: errors.append(f'channel {i} did not join again')
        elif not 0 <= at - f['release'] <= JOIN_LIMIT: errors.append(f"channel {i} joined after {at - f['release']} ms")
    if f['kind'] == 'restart':
        lost, back, service = (f.get(k) for k in ('page_lost', 'page_back', 'service'))
        if f.get('exit') != 0: errors.append(f"exit code {f.get('exit')}")
        if None in (lost, back, service): errors.append('the page did not lose and regain its connection')
        elif not (f['start'] <= lost <= back and 0 <= back - service <= PAGE_LIMIT): errors.append(f'page back after {back - service} ms')
    return errors


def compare(sent, begun, order, first, faults):
    """One language. sent and begun: when a sentence was finished and started. order and first: what the page showed."""
    end = float('inf')
    joined = [f['joined'].get(str(f['channel'])) or end for f in faults]
    # A little on both sides: words on their way when the fault began, or that arrived together with the history.
    # After a restart nothing can be seen before the page is back.
    spans = [(f['start'] - EDGE, max(j, f.get('page_back') or 0) + EDGE) for f, j in zip(faults, joined)]
    skipped = {n for n, ms in sent.items() if any(s <= ms <= e or s <= begun.get(n, ms) <= e for s, e in spans)}
    missing = sorted(set(sent) - skipped - set(order))
    # Finished during the fault and first seen once the service was back. Words that were on screen before are no
    # replay: a program asked to exit goes on showing text until it has ended.
    replayed = sorted({n for n, ms in sent.items() for f, j in zip(faults, joined) if f['start'] <= ms <= j - EDGE and first.get(n, -1) >= f['release']})
    return dict(skipped=skipped, missing=missing, replayed=replayed, repeated=len(order) - len(set(order)),
                disorder=sum(y < x for x, y in zip(order, order[1:])), unexpected=len(set(order) - set(begun)))


def checkpoint_errors(usage, minutes):
    """Formal runs only. Returns the memory figures and what is wrong with them."""
    def at(minute):
        near = [u for u in usage if u['alive'] and u['processes'] > 1 and u['private_mb'] > 0 and abs(u['ms'] - minute * 60000) <= 30000]
        return min(near, key=lambda u: abs(u['ms'] - minute * 60000))['private_mb'] if near else None
    errors, times = [], [u['ms'] for u in usage]
    if not times or times[0] > 30000 or times[-1] < minutes * 60000 - 30000 or any(not 0 < y - x <= 90000 for x, y in zip(times, times[1:])):
        errors.append('checkpoints are not complete')
    a30, a120 = at(30), at(120)
    growth = None if None in (a30, a120) else a120 / a30 - 1
    if growth is None: errors.append('no valid checkpoint at minute 30 or 120')
    elif growth > GROWTH_LIMIT: errors.append(f'memory grew by {growth:.1%}')
    return dict(minute_30=a30, minute_120=a120, growth=growth and round(growth, 4)), errors


def selftest():
    good = dict(kind='restart', channels=[0, 1], start=1000, release=2000, joined={'0': 4000, '1': 4400}, exit=0, page_lost=1900, service=3000, page_back=3600)
    assert not fault_errors(good)
    for change in (dict(joined={'0': 4000, '1': 1800}), dict(joined={'0': 4000, '1': None}), dict(joined={'0': 4000}), dict(joined={'0': 4000, '1': 32001}), dict(page_back=2990),
                   dict(page_back=None), dict(page_lost=None), dict(page_lost=900), dict(page_back=8001), dict(service=None), dict(exit=1)):
        assert fault_errors({**good, **change}), change
    row = lambda m, mb: dict(ms=m * 60000 + 40, alive=True, processes=8, private_mb=mb)
    steady = [row(m, 300 + m / 4) for m in range(121)]
    assert not checkpoint_errors(steady, 120)[1]
    grown = [row(m, 300 if m < 60 else 450) for m in range(121)]
    assert 'memory grew by 50.0%' in checkpoint_errors(grown, 120)[1]
    for lost in (30, 120, 77): assert checkpoint_errors([u for u in steady if u['ms'] != lost * 60000 + 40], 120)[1], lost
    assert checkpoint_errors([{**u, 'alive': u['ms'] < 7100000} for u in steady], 120)[1] and checkpoint_errors([], 120)[1]
    # AT1-02 of build b02, Chinese: 13507 was finished after the request to exit and on screen before the program ended.
    f = dict(good, channel=1, start=6490127, release=6491608, service=6497349, page_lost=6490900, page_back=6497942, joined={'0': 6497000, '1': 6497194})
    sent = {13506: 6489496, 13507: 6490696, 13508: 6491896, 13511: 6499856}
    seen = {13506: 6489500, 13507: 6490712, 13511: 6499870}
    r = compare(sent, sent, list(seen), seen, [f])
    assert not (r['replayed'] or r['missing'] or r['repeated'] or r['disorder'] or r['unexpected'])
    late = {**seen, 13508: 6498000}
    assert compare(sent, sent, sorted(late), late, [f])['replayed'] == [13508]
    assert compare(sent, sent, sorted(late), {**late, 13507: 6498000}, [f])['replayed'] == [13507, 13508]
    assert compare(sent, sent, [13506, 13507], seen, [f])['missing'] == [13511]
    assert compare(sent, sent, [13506, 13507, 13511, 13507], seen, [f])['repeated'] == 1
    print('selftest ok')


if sys.argv[1:] == ['--selftest']: selftest(); sys.exit()
ap = argparse.ArgumentParser()
ap.add_argument('zip'); ap.add_argument('tests'); ap.add_argument('out'); ap.add_argument('minutes', type=float)
ap.add_argument('--faults', action='store_true'); ap.add_argument('--every', type=float, default=12)
ap.add_argument('--length', type=float, default=60); ap.add_argument('--seed', type=int, default=42)
a = ap.parse_args()
root = pathlib.Path(__file__).resolve().parents[2]
def load(name, path):
    spec = importlib.util.spec_from_file_location(name, root / path)
    module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module); return module


mock = load('mock_feed', 'tests/MockFeed/server.py')
mock.args = SimpleNamespace(timeout=5, config='log')
out = pathlib.Path(a.out).resolve(); out.mkdir(parents=True)          # never mixes two runs
data = out / 'data'; data.mkdir()
begin = time.monotonic()
clock = lambda: round((time.monotonic() - begin) * 1000)
guard = threading.Lock()
files = {n: open(out / (n + '.jsonl'), 'w', encoding='utf-8') for n in ('sent', 'seen', 'checkpoints', 'faults')}


def note(name, **row):
    with guard:
        files[name].write(json.dumps(row) + '\n'); files[name].flush()


class Lane:
    """One language. The page text goes on while the lane is down; a page that joins gets the current text as history."""
    def __init__(self, zh):
        self.zh, self.text, self.down, self.pages, self.joins, self.loads = zh, '', False, [], [], 0
        self.sent, self.first, self.lock = {}, {}, threading.Lock()

    def play(self, start, seconds):
        for ms, n, text, final in mock.script('S1', self.zh, a.seed, seconds):
            time.sleep(max(0, start + ms / 1000 - time.monotonic()))
            with self.lock:
                self.text, now = text, clock()
                if str(n) in text: self.first.setdefault(n, now)
                if final:
                    self.sent[n] = now
                    note('sent', n=n, channel=int(self.zh), ms=now)
                for q in self.pages: q.put({'text': text})

    def cut(self, silent, quiet=False):
        with self.lock:
            self.down = True
            for q in self.pages:
                q.put({'quiet': quiet})
                q.put(None if silent else {'lost': True})


lanes = [Lane(False), Lane(True)]


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_): pass

    def do_GET(self):
        url = urlsplit(self.path)
        lang = parse_qs(url.query).get('lang', ['en-US'])[0]
        lane = lanes[lang.startswith('zh')]
        if lane.down:                       # no answer, as without a network
            self.close_connection = True; return
        if url.path == '/caption':
            lane.loads += 1
            body = mock.page(lang).encode()
            self.send_response(200); self.send_header('Content-Type', 'text/html; charset=utf-8'); self.end_headers()
            self.wfile.write(body); return
        if url.path != '/events': self.send_error(404); return
        self.send_response(200); self.send_header('Content-Type', 'text/event-stream'); self.end_headers()
        send = lambda x: (self.wfile.write(('data: ' + json.dumps(x) + '\n\n').encode()), self.wfile.flush())
        q = queue.Queue()
        try:
            send({'config': dict(source_languages=['en-US'], target_languages=['zh-Hans'])})
            time.sleep(.3)
            with lane.lock:
                if lane.down: return
                send({'join': True})
                if lane.text: send({'text': lane.text})
                lane.pages.append(q); lane.joins.append(clock())
            while (item := q.get()) is not None: send(item)
        except (ConnectionError, OSError): pass
        finally:
            with lane.lock:
                if q in lane.pages: lane.pages.remove(q)
            self.close_connection = True


class Service(ThreadingHTTPServer):
    daemon_threads, allow_reuse_address = True, False

    def server_bind(self):
        self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1); super().server_bind()


def pair():
    """The feed port is held from here on and decides the program's port, so runs side by side never share one."""
    for feed in range(28300, 28900):
        try: held = Service(('127.0.0.1', feed), Handler)
        except OSError: continue
        with socket.socket() as s:
            s.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            try: s.bind(('127.0.0.1', feed + 700)); return held, feed, feed + 700
            except OSError: held.server_close()
    raise SystemExit('no free port')


service, feed_port, port = pair()
threading.Thread(target=service.serve_forever, daemon=True).start()
with zipfile.ZipFile(a.zip) as z: z.extractall(out / '测试 解压')
exe = out / '测试 解压' / 'SubtitleDisplay.exe'
# test_plan.md 4.3: both languages, two rows, two seconds, default style, desktop subtitles and OBS output on
(data / 'settings.json').write_text(json.dumps(dict(Enabled=True, RoomCode='TEST01', RoomSource='Manual', TrayTipShown=True, UiLanguage='zh')))
(data / 'obs.json').write_text(json.dumps(dict(ObsEnabled=True, Port=port)))
env = dict(os.environ, SUBTITLE_DISPLAY_DATA=str(data), SUBTITLE_DISPLAY_FEED_BASE=f'http://127.0.0.1:{feed_port}/caption',
           SUBTITLE_DISPLAY_URL_MATCH='127.0.0.1:1')
launch = lambda *args: subprocess.Popen([str(exe), *args], env=env, cwd=data)


def listening(limit=20):
    """The last moment at which the service was not there yet, so that times counted from it are never too short."""
    end, before = time.monotonic() + limit, clock()
    while time.monotonic() < end:
        look = clock()
        owners = {c.pid for c in psutil.net_connections('tcp') if c.status == 'LISTEN' and c.laddr.port == port}
        if owners:
            if owners != {app.pid}: raise SystemExit(f'port {port} belongs to {owners}, not to this run')
            return before
        before = look
        time.sleep(.02)
    raise SystemExit('the program does not listen')


class Watch:
    """The subtitle page. Rows are compared by sentence number."""
    def __init__(self, seconds):
        self.on, self.changes, self.pictures, self.problems = False, [], [], []
        self.visible, self.order = [set(), set()], [[], []]
        self.first = [{}, {}]
        self.p = subprocess.Popen(['dotnet', str(pathlib.Path(a.tests).resolve() / 'Tests.dll'), 'probe', f'http://127.0.0.1:{port}/overlay',
                                   '1920', '1080', str(seconds), 'Probe OBS/31.0', '60'], env=dict(env, SUBTITLE_DISPLAY_DATA=str(out / 'watch')),
                                  stdout=subprocess.PIPE, text=True, encoding='utf-8')
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.p.stdout:
            now = clock()
            try: x = json.loads(line)
            except ValueError: self.problems.append(line.strip()[:200]); continue
            if 'rows' not in x: self.pictures.append(x); continue
            note('seen', ms=now, on=x['on'], rows=x['rows'])
            if x['on'] != self.on: self.on = x['on']; self.changes.append((now, self.on))
            for i, prefix in enumerate(('en-', 'tr-')):
                # Chinese arrives character by character: a number still being typed is not a sentence yet.
                numbers = [int(n) for r in x['rows'] if r['id'].startswith(prefix) for n in r.get('n') or [] if len(n) == 5]
                for n in numbers:
                    if n not in self.visible[i]:
                        self.order[i].append(n); self.first[i].setdefault(n, now)
                self.visible[i] = set(numbers)


started = clock(); app = launch('--tray', '--timing'); ready = listening()
watch = Watch(int(a.minutes * 60 + 20))
until = time.monotonic() + 25
while not (watch.on and all(l.joins for l in lanes)):
    if time.monotonic() > until: app.kill(); watch.p.kill(); raise SystemExit(f'not ready: page={watch.on} joined={[l.joins for l in lanes]} {watch.problems}')
    time.sleep(.05)
print(f'start seed={a.seed} minutes={a.minutes} faults={a.faults} service_ms={ready - started} connected_ms={clock() - ready}', flush=True)
time.sleep(1)
zero = time.monotonic(); origin = clock()
players = [threading.Thread(target=l.play, args=(zero, a.minutes * 60), daemon=True) for l in lanes]
for t in players: t.start()

faults, usage, cpu, restarts = [], [], {}, 0


def fault(kind):
    """Cuts, waits, restores, then waits for the new joins of this round, language by language."""
    global app, restarts
    hit = [1] if kind == 'translation' else [0, 1]
    f = dict(kind=kind, channels=hit, start=clock())
    if kind == 'network': f['quiet'] = sum(x['kind'] == kind for x in faults) % 2 == 0
    loads = [l.loads for l in lanes]
    if kind == 'restart':
        ask = launch('--exit'); app.wait(15); f['exit'] = app.returncode; ask.wait(5)
        f['release'] = clock(); app = launch('--tray', '--timing'); f['service'] = listening(); restarts += 1
        def page():
            lost = next((t for t, on in list(watch.changes) if not on and t >= f['start']), None)
            return lost, next((t for t, on in list(watch.changes) if on and lost is not None and t > lost), None)
        while page()[1] is None and clock() < f['service'] + 20000: time.sleep(.02)
        f['page_lost'], f['page_back'] = page()
        f['page_ms'] = f['page_back'] - f['service'] if f['page_back'] is not None else None
    else:
        for i in hit: lanes[i].cut(silent=kind == 'network', quiet=f.get('quiet', False))
        time.sleep(a.length)
        f['release'] = clock()
        for i in hit: lanes[i].down = False
    joined = lambda i: next((t for t in list(lanes[i].joins) if t >= f['release']), None)
    while any(joined(i) is None for i in hit) and clock() < f['release'] + 60000: time.sleep(.02)
    f['joined'] = {str(i): joined(i) for i in hit}
    f['joined_ms'] = {i: None if t is None else t - f['release'] for i, t in f['joined'].items()}
    f['loads'] = [l.loads - n for l, n in zip(lanes, loads)]
    f['errors'] = fault_errors(f)
    faults.append(f); note('faults', **f)
    print('fault', json.dumps(f), flush=True)


def checkpoint(minute):
    tree, parts, spent = [], [], 0
    try: tree = [psutil.Process(app.pid), *psutil.Process(app.pid).children(recursive=True)]
    except psutil.Error: pass
    for p in tree:
        try:
            kind = re.search(r'--type=([a-z-]+)', ' '.join(p.cmdline())); t = p.cpu_times(); now = t.user + t.system
            parts.append([p.pid, kind.group(1) if kind else p.name(), round(p.memory_info().private / 2**20, 1)])
            spent += now - cpu.get(p.pid, now); cpu[p.pid] = now
        except psutil.Error: pass
    row = dict(minute=minute, ms=clock() - origin, alive=app.poll() is None, connected=watch.on, processes=len(tree), private_mb=round(sum(x[2] for x in parts), 1), parts=parts,
               cpu_s=round(spent, 2), sent=[len(l.sent) for l in lanes], seen=[len(f) for f in watch.first], opaque=watch.pictures[-1]['opaque'] if watch.pictures else None)
    usage.append(row); note('checkpoints', **row)
    if minute % 10 == 0 or minute < 2: print('checkpoint', json.dumps(row), flush=True)


kinds = ['network', 'translation', 'restart']
minute, next_fault, runner = 0, a.every, None
while any(t.is_alive() for t in players):
    at = (time.monotonic() - zero) / 60
    if at >= minute: checkpoint(minute); minute += 1
    if a.faults and at >= next_fault and at < a.minutes - a.length / 60 - min(1, a.every):
        runner = threading.Thread(target=fault, args=(kinds[len(faults) % 3],)); runner.start(); next_fault += a.every
    if app.poll() is not None and not (runner and runner.is_alive()): print('the program ended', app.returncode, flush=True); break
    time.sleep(.2)
if runner: runner.join(90)
time.sleep(4)
checkpoint(minute); ended = clock()
page_navigations = watch.pictures[-1]['navigations'] if watch.pictures else None
ask = launch('--exit')
try: app.wait(15); exit_code = app.returncode
except subprocess.TimeoutExpired: app.kill(); exit_code = 'forced'
ask.wait(5); watch.p.kill(); service.shutdown()

channels = []
for i, lane in enumerate(lanes):
    seen = watch.order[i]
    r = compare(lane.sent, lane.first, seen, watch.first[i], [dict(f, channel=i) for f in faults if i in f['channels']])
    delays = sorted(watch.first[i][n] - lane.first[n] for n in lane.sent if n in watch.first[i] and n not in r['skipped'])
    channels.append(dict(channel=['English', 'Chinese'][i], sent=len(lane.sent), shown=len(set(seen)), excluded=len(r['skipped']), missing=len(r['missing']), missing_numbers=r['missing'][:20],
                         replayed=len(r['replayed']), replayed_numbers=r['replayed'][:20], repeated=r['repeated'], disorder=r['disorder'], unexpected=r['unexpected'],
                         delay_ms=dict(n=len(delays), median=statistics.median(delays), p99=delays[int(len(delays) * .99)], max=delays[-1]) if delays else None))
lost = [c for c in watch.changes if not c[1] and c[0] <= ended]        # not the regular exit at the end
steady = [u['private_mb'] for u in usage if u['alive'] and u['processes'] > 1]
try: receipts = load('compare', 'tests/Compare/compare.py').timing((data / 'timing.csv').read_text(encoding='utf-8-sig').splitlines())
except (OSError, ValueError, IndexError) as e: receipts = dict(error=type(e).__name__)
formal = a.minutes >= 120
memory, wrong = checkpoint_errors(usage, a.minutes) if formal else ({}, [])
wrong += [f"fault {k + 1} {f['kind']}: {e}" for k, f in enumerate(faults) for e in f['errors']]
if formal and a.faults: wrong += [f'only {n} faults of kind {k}' for k in ('network', 'translation', 'restart') if (n := sum(f['kind'] == k for f in faults)) < 3]
if receipts.get('error') or not receipts['painted'] or receipts['missing'] or receipts['repeated'] or receipts['unknown'] or receipts['not_shown']['timeout']: wrong.append('receipts are not complete')
if a.faults and not faults: wrong.append('no fault was made')
result = dict(formal=formal, minutes=round((ended - origin) / 60000, 2), faults=len(faults), channels=channels, receipts=receipts, page_navigations=page_navigations, page_lost=len(lost), restarts=restarts, exit_code=exit_code,
              private_mb=dict(memory, last=steady[-1] if steady else None, maximum=max(steady, default=None)),
              cpu_percent_of_one_core=round(100 * sum(u['cpu_s'] for u in usage) / ((ended - origin) / 1000), 1), problems=watch.problems + wrong)
ok = all(c['missing'] + c['repeated'] + c['disorder'] + c['unexpected'] + c['replayed'] == 0 for c in channels) and len(lost) == restarts and exit_code == 0 and page_navigations == 1 and not result['problems'] \
    and result['minutes'] >= a.minutes and all(c['shown'] for c in channels)
result['ok'] = ok
(out / 'result.json').write_text(json.dumps(result, indent=1, ensure_ascii=False), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False)); sys.stdout.flush()
os._exit(0 if ok else 1)
