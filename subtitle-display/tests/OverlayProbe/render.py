"""Headless local render checks. In-memory screenshots contain only generated fixtures."""
import json,subprocess,sys,time,io
from pathlib import Path
from PIL import Image
from playwright.sync_api import sync_playwright
proc=subprocess.Popen(['dotnet','tests/bin/Release/net8.0-windows/Tests.dll','serve'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,text=True)
def send(cmd):
    proc.stdin.write(cmd+'\n');proc.stdin.flush()
    return int(proc.stdout.readline().strip())
def alpha(page):
    return Image.open(io.BytesIO(page.screenshot(omit_background=True))).convert('RGBA').getchannel('A')
try:
    url=proc.stdout.readline().strip()
    assert url.startswith("http://127.0.0.1:")
    with sync_playwright() as p:
        browser=p.chromium.launch(channel='msedge',headless=True,timeout=10000)
        page=browser.new_page(viewport=dict(width=1920,height=1080),user_agent="OBS/31.0")
        page.set_default_timeout(5000)
        errors=[]
        page.on('pageerror',lambda e:errors.append(e.name))
        def until(predicate):
            end=time.monotonic()+5
            while not page.evaluate(predicate):
                if time.monotonic()>=end:raise AssertionError((predicate,errors))
                page.wait_for_timeout(10)
        visible=[]
        def received(message):
            d=json.loads(message)
            frame=d.get("frame",d)
            print(d["type"],frame.get("seq"),[(b["role"],b["hideAt"]) for b in frame.get("blocks",[])],d.get("s1"),round(time.monotonic()*1000))
        page.on("websocket",lambda ws:ws.on("framereceived",received))
        page.add_init_script("""window.visibleChanges=[];addEventListener('DOMContentLoaded',()=>{
          let shown=false;new MutationObserver(()=>{let current=!!document.querySelector('.line');if(current!==shown){visibleChanges.push(current);shown=current;}}).observe(document.body,{childList:true,subtree:true});
        });""")
        page.goto(url)
        until("document.title===document.documentElement.dataset.on")
        for w,h in [(1920,1080),(1280,720),(800,600)]:
            page.set_viewport_size(dict(width=w,height=h))
            page.wait_for_timeout(150)
            bounds=alpha(page).getbbox()
            assert bounds is None,(bounds,page.locator(".line").count(),page.title())
            start=time.monotonic()
            assert send("live")==1
            until("document.querySelectorAll('.line').length===2")
            elapsed=round((time.monotonic()-start)*1000,2)
            assert page.locator('#stage b').count()==0
            box=page.locator('#stage').bounding_box()
            mask=alpha(page)
            rect=mask.getbbox()
            assert rect and rect[0]>=box['x']-1 and rect[1]>=box['y']-1 and rect[2]<=box['x']+box['width']+1 and rect[3]<=box['y']+box['height']+1
            print(json.dumps(dict(w=w,h=h,bbox=rect,ms=elapsed,exterior_alpha=0)),flush=True)
            until("!document.querySelector('.line')")
            page.evaluate("window.dispatchEvent(new Event('resize'))")
            page.wait_for_timeout(80)
            assert page.evaluate('visibleChanges')==[True,False]
            page.evaluate('visibleChanges.length=0')
            bounds=alpha(page).getbbox()
            assert bounds is None,(bounds,page.locator(".line").count(),page.title())
        send("test");until("document.querySelector('.line')!==null")
        for w,h in [(1280,720),(1920,1080),(1024,768)]:       # the test subtitle follows the canvas
            page.set_viewport_size(dict(width=w,height=h))
            until("Math.abs(parseFloat(getComputedStyle(document.querySelector('.line')||document.body).fontSize)-innerHeight*.04)<.1&&document.querySelectorAll('.line').length===2")
        print('test subtitle follows the canvas',flush=True)
        begin=time.monotonic();send("restart")
        until("document.title===document.documentElement.dataset.on && !document.querySelector('.line')")
        assert send("live")==1
        until("document.querySelectorAll('.line').length===2")
        print('restart_ms',round((time.monotonic()-begin)*1000),flush=True)
        assert not errors,errors
        browser.close()
finally:
    proc.stdin.write("quit\n");proc.stdin.flush();proc.wait(timeout=8)
    assert proc.returncode==0
