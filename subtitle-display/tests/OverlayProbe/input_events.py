"""Check the shipped read-only JS against S4 in real headless Edge. No WebView2 or production room."""
import contextlib
import importlib.util
import io
import json
from pathlib import Path
import threading
import time
from types import SimpleNamespace
from playwright.sync_api import sync_playwright

root = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('mock_feed', root / 'tests/MockFeed/server.py')
mock = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mock)
# Read the C# verbatim string. Do not maintain another implementation of the observer.
source = (root / 'src/SubtitleDisplay/Reader/CaptionFeed.cs').read_text(encoding='utf-8-sig')
script = source.split('internal const string Script = @"', 1)[1].split('})();";', 1)[0].replace('""', '"') + '})();'
bridge = r"""
window.report = {states:[], ids:[], configs:0};
window.chrome.webview = {postMessage(raw) {
  const m=JSON.parse(raw);
  if(m.type==='config' && m.source[0]==='en-US' && m.target[0]==='zh-Hans') report.configs++;
  if(m.type==='status') report.states.push(m.state);
  if(m.type==='text' && m.text) report.ids.push(Number(m.text.match(/\d{5}/g).at(-1)));
}};
"""


def check(browser, fault):
    mock.args = SimpleNamespace(case='S4', disconnect=fault, at=4, length=8, duration=17, seed=42,
                                timeout=5, config='log', history=False, source='en-US', join=0,
                                no_join=False, reject=False, silent=False)
    sent = io.StringIO()
    with mock.ThreadingHTTPServer(('127.0.0.1', 0), mock.Handler) as service:
        thread = threading.Thread(target=service.serve_forever, daemon=True)
        thread.start()
        try:
            url = f'http://127.0.0.1:{service.server_port}/caption?lang='
            pages = [browser.new_page() for _ in range(2)]
            with contextlib.redirect_stdout(sent):
                mock.start = time.monotonic() + 1
                for page, lang in zip(pages, ('en-US', 'zh-Hans')):
                    page.add_init_script(bridge + '\n' + script)
                    page.goto(url + lang, timeout=5000)
                reports = []
                for page in pages:
                    page.wait_for_function('report.ids.at(-1) === 10014', timeout=23000)
                    reports.append(page.evaluate('report'))
                    page.close()
        finally:
            service.shutdown()
            thread.join()
    events = [json.loads(line) for line in sent.getvalue().splitlines()]
    for i, report in enumerate(reports):
        disrupted = fault in ('both', ['en', 'tr'][i])
        required = ['joined', 'disconnected', 'joined'] if disrupted else ['joined']
        expected = [e['n'] for e in events if e['channel'] == i]
        if (report['configs'] != 1 or report['states'] != required or report['ids'] != expected
                or len(expected) != (9 if disrupted else 15) or expected != sorted(set(expected))):
            raise AssertionError((fault, i, expected, report))
        print(f'{fault} lane={i} observer={len(expected)} states={required} missing=0 repeats=0 disorder=0', flush=True)


if __name__ == '__main__':
    with sync_playwright() as pw:
        edge = pw.chromium.launch(channel='msedge', headless=True)
        for case in ('tr', 'en', 'both'):
            check(edge, case)
        edge.close()
