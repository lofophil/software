"""Short component check. Includes the local host, layout, WebSocket and browser callback only."""
import subprocess,sys,time,pathlib,statistics,io,json,os
from playwright.sync_api import sync_playwright
from PIL import Image
trace=pathlib.Path(sys.argv[1])
proc=subprocess.Popen(["dotnet","tests/bin/Release/net8.0-windows/Tests.dll","serve"],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
def command(name):
    proc.stdin.write(name+'\n');proc.stdin.flush()
    return int(proc.stdout.readline().strip())
try:
    url=proc.stdout.readline().strip()
    assert url.startswith("http://127.0.0.1:")
    with sync_playwright() as p:
        browser=p.chromium.launch(channel="msedge",headless=True,timeout=10000)
        tab=browser.new_page(viewport={'width':1920,'height':1080})
        response=tab.goto(url+"?wrong")
        assert response.status==404
        mask=Image.open(io.BytesIO(tab.screenshot(omit_background=True))).convert('RGBA').getchannel('A')
        assert mask.getbbox() is None
        print("404 transparent",flush=True)
        path=pathlib.Path(os.environ['SUBTITLE_DISPLAY_DATA'])/'launcher.html'
        src=pathlib.Path("src/SubtitleDisplay/Obs/Web/obs-start.html").read_text(encoding="utf8")
        path.write_text(src.replace("@port",url.split(':')[-1].split('/')[0]),encoding='utf8')
        tab.goto(path.resolve().as_uri(),wait_until="commit")
        tab.wait_for_url(url,timeout=5000)
        tab.wait_for_selector('#stage',state='attached',timeout=5000)
        tab.wait_for_timeout(500)
        print("launcher navigated",flush=True)
        for i in range(200):
            assert command("sample")==1
            tab.wait_for_timeout(110)
            actual=tab.locator('.line').all_text_contents()
            if actual!=["Sample "+str(10001+i)]:
                print("sample not current at 110ms",i+1,flush=True)
        tab.wait_for_timeout(350)
        browser.close()
finally:
    rows=proc.communicate(input="quit\n",timeout=10)[0].strip()
    trace.write_text(rows+'\n',encoding='ascii')
samples=[x.split(',') for x in rows.splitlines() if x.startswith('1,')]
times=[float(s[4]) for s in samples]
print(json.dumps(dict(n=len(times),max=max(times),median=statistics.median(times),complete=[int(s[1]) for s in samples]==list(range(1,201)))))
assert [int(s[1]) for s in samples]==list(range(1,201)) and max(times)<=300
