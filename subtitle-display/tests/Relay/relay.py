"""Loopback HTTP/WS relay. Enter toggles a silent network partition."""
import asyncio,sys,re
pause=False
async def client(r,w):
    upstream,server=await asyncio.open_connection('127.0.0.1',int(sys.argv[2]))
    async def copy(a,b):
        try:
            while data:=await a.read(65536):
                if not pause:b.write(data);await b.drain()
        finally:b.close()
    try:
        h=await r.readuntil(b'\r\n\r\n')
        for name in (b'Host',b'Origin'):
            h=re.sub(b'(?im)^('+name+b': *(?:http://)?127\\.0\\.0\\.1:)'+sys.argv[1].encode()+b'\r$',rb'\g<1>'+sys.argv[2].encode()+b'\r',h)
        if not pause:server.write(h)
        if b'upgrade: websocket' not in h.lower():
            first=await upstream.readuntil(b'\r\n\r\n')
            first=first.replace(b'ws://127.0.0.1:'+sys.argv[2].encode(),b'ws://127.0.0.1:'+sys.argv[1].encode())
            if not pause:w.write(first)
        await asyncio.gather(copy(r,server),copy(upstream,w))
    except (ConnectionError,asyncio.IncompleteReadError):pass
    finally:w.close();server.close()
async def main():
    global pause
    async with await asyncio.start_server(client,'127.0.0.1',int(sys.argv[1])):
        while await asyncio.to_thread(sys.stdin.readline):
            pause=not pause;print('paused',pause,flush=True)
if __name__=='__main__':asyncio.run(main())
