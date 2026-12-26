"""Loopback synthetic Sunflower service. Only sequence numbers and timing go to stdout."""
import argparse,json,random,threading,time,sys
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from urllib.parse import urlsplit,parse_qs
from pathlib import Path

def script(case,zh,seed=42,seconds=7200):
    rng=random.Random(seed)
    elapsed=seq=0
    stack=[]
    while elapsed<seconds*1000:
        count=([3,5,10,11,50][seq%5] if case=='S3' else
               [1,1,2,1,1,3,5,10,1,1][seq%10] if case=='S1' else 1)
        if case=='S3' and seq>=5:break
        if case=='S2' and seq>=120:break
        tag=10000+seq
        sentence=(f"第{tag}句我们今天一起阅读" if zh else f"Marker {tag} we are reading together")
        if case=='S5':
            sentence=['<script>throw 1</script>','" & <b> 字幕繁體 👨‍👩‍👧‍👦','Super'*180,''][seq%4]
            stack=[]
        if case=='S1' and seq%5==1:
            words=list(sentence) if zh else sentence.split(' ')
            sep='' if zh else ' '
            for i in range(1,len(words)):
                elapsed+=160
                yield elapsed,tag,''.join(stack)+sep.join(words[:i]),False
        if case=='S1' and seq%3==2:
            yield elapsed,tag,''.join(stack)+sentence+('真理' if zh else ' the word'),False
            elapsed+=220
            stack=stack[1:] if seq%20>9 else stack[-1:]
            sentence+=('真礼' if zh else ' the world')
        if count>1:
            sentence+=(' 一同分享今天的美好时光'*2 if zh else ' share the good news with everyone')*(count-1)
        stack.append(sentence+('。' if zh else '. ') if sentence else '')
        if len(stack)>12:stack=stack[-7:]
        yield elapsed,tag,''.join(stack),True
        elapsed+=rng.randint(500,1100) if case=='S2' else 3100 if seq%15==14 else 1200
        seq+=1

def page(lang):
    return """<!doctype html><meta charset=utf-8><title>Sunflower AI</title>
    <section>Transcript<p class="transcript-text"></p></section>
    <script>
    const lang=%s; const feed=new EventSource('/events?lang='+encodeURIComponent(lang));
    const write=t=>document.querySelector('p').textContent=t;
    let lost=0,quiet=false;
    feed.addEventListener('open',()=>{clearTimeout(lost);lost=0});
    feed.addEventListener('error',()=>{if(!lost)lost=setTimeout(()=>{if(!quiet)console.log('"disconnected"')},%s)});
    feed.onmessage=e=>{const x=JSON.parse(e.data);
      if('quiet' in x)quiet=x.quiet;
      // like the real page: its display settings go into its own address as soon as it runs
      if(x.config&&!location.search.includes('bg='))history.replaceState(null,'',location.pathname+location.search+'&lines=0&bg=true&color=51.5,0,100&size=1&width=true&font=ar-one-sans&green=false');
      if(x.config)console.log('Loaded room configuration',x.config);
      if(x.join)console.log('Joined group TEST01_'+lang);
      if(x.lost)console.log('"disconnected"');
      if('text' in x)write(x.text);
    };
    %s
    </script>"""%(json.dumps(lang),args.timeout*1000,"fetch('/rest/v1/rooms?select=source_languages,target_languages')" if args.config!='log' else "")

class Handler(BaseHTTPRequestHandler):
    def log_message(self,*args):pass
    def do_GET(self):
        url=urlsplit(self.path)
        lang=parse_qs(url.query).get('lang',['en-US'])[0]
        if lang not in ('en-US','zh-Hans','en-GB'):self.send_error(404);return
        zh=lang=='zh-Hans'
        config=dict(source_languages=[args.source],target_languages=['zh-Hans'])
        def send(x):
            self.wfile.write(('data: '+json.dumps(x)+'\n\n').encode());self.wfile.flush()
        if url.path=='/events':
            self.send_response(200);self.send_header('Content-Type','text/event-stream');self.end_headers()
            try:
                if args.config!='api':send(dict(config=config))
                if args.history:send(dict(text='History 09999.'))
                time.sleep(args.join)
                if not args.no_join:send(dict(join=True))
                if args.mute:time.sleep(args.duration);return     # connected, but no words ever
                fault=False
                for ms,tag,value,final in script(args.case,zh,args.seed,args.duration):
                    now=(time.monotonic()-start)*1000
                    if ms<now-1000:continue
                    time.sleep(max(0,(ms-now)/1000))
                    broken=args.case=='S4' and args.disconnect in ('both','tr' if zh else 'en') and args.at*1000<=ms<(args.at+args.length)*1000
                    if broken!=fault:
                        send({'lost':True} if broken else {'join':True});fault=broken
                    if broken:continue
                    send(dict(text=value))
                    if final:print(json.dumps(dict(n=tag,channel=int(zh),ms=round((time.monotonic()-start)*1000))),flush=True)
                time.sleep(30)
            except (BrokenPipeError,ConnectionError):pass
            return
        if url.path=='/rest/v1/rooms':
            data=json.dumps([config]);mime='application/json'
        elif url.path=='/caption' or url.path.startswith('/speaker/'):
            if args.reject:self.send_error(503);return
            if args.silent:time.sleep(args.duration);return
            if url.path.startswith('/speaker/'):
                data=Path(__file__).parents[2].joinpath('dev/mock/sunflowerai.io-mock.html').read_text(encoding='utf-8-sig')
            else:data=page(lang)
            mime='text/html'
        else:self.send_error(404);return
        self.send_response(200);self.send_header('Content-Type',mime+'; charset=utf-8');self.end_headers();self.wfile.write(data.encode())
if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('case',choices=['S1','S2','S3','S4','S5'])
    for name,value in dict(port=28266,duration=7500,seed=42,join=0,timeout=5,at=15,length=12).items():
        p.add_argument('--'+name,type=int,default=value)
    for name in ['history','no-join','silent','reject','mute','selftest']:p.add_argument('--'+name,action='store_true')
    p.add_argument('--config',choices=['log','api','both'],default='both')
    p.add_argument('--source',choices=['en-US','en-GB'],default='en-US')
    p.add_argument('--disconnect',choices=['both','en','tr'],default='tr')
    args=p.parse_args()
    if args.selftest:
        for zh in [True,False]:
            a=list(script('S1',zh));assert a==list(script('S1',zh))
            assert a[-1][0]>7190000 and min(len(x[2]) for x in a)<200<max(len(x[2]) for x in a)
            print('synthetic',int(zh),len(a),a[-1][0])
        sys.exit()
    start=time.monotonic()+3
    ThreadingHTTPServer(('127.0.0.1',args.port),Handler).serve_forever()
