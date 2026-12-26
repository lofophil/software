using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

/// <summary>Loopback stand-in for the Sunflower caption page. Each language can be cut and restored on its own.</summary>
internal sealed class MockService : IAsyncDisposable
{
    sealed class Lane
    {
        public readonly List<string> Text = new();
        public readonly List<Channel<string>> Pages = new();
        public bool Down;
        public int Loads, Joins;
    }
    readonly object sync = new();
    readonly Lane english = new(), chinese = new();
    WebApplication app = null!;
    int joinDelay;
    volatile TaskCompletionSource? held;
    /// <summary>Nothing is answered any more and nothing is closed. Everything goes on, all at once, after Release.</summary>
    public void Hold() => held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Release() { var h = held; held = null; h?.SetResult(); }
    async Task Wait(CancellationToken stop) { if (held is { } h) await h.Task.WaitAsync(stop); }
    /// <summary>The page shows each sentence in a paragraph of its own and keeps the old ones.</summary>
    public bool Paragraphs { get; init; }
    public string Url { get; private set; } = "";

    // Same markers as the real page: p.transcript-text plus the console lines the reader script listens to.
    const string Page = """
        <!doctype html><meta charset="utf-8"><title>Sunflower AI</title><div id="host"></div>
        <script>
        const feed=new EventSource('/events'+location.search), host=document.getElementById('host');
        // The real page (seen 2026-12-25) writes its display settings into its own address soon after it has opened. Here the
        // English page does so before it joins and the translation just after, as it happened there.
        const settings=()=>{if(!location.search.includes('bg='))history.replaceState(null,'',location.pathname+location.search+'&lines=0&bg=black&color=white&size=3&width=full&font=sans&green=0');};
        const early=location.search.includes('lang=en');
        feed.onmessage=e=>{
          const x=JSON.parse(e.data);
          if(x.config){console.log('Loaded room configuration',{source_languages:['en-US'],target_languages:['zh-Hans','ko']});if(early)settings();}
          if(x.join){console.log('Joined group TEST01');settings();}
          if(x.lost){feed.close();console.log('❌ [EVENT] "disconnected" - Setting status to "disconnected".');}
          // Its connection library joins the group again before it reports this, and "Joined group" is not repeated.
          if(x.gone)console.log('❌ [EVENT] "disconnected" - Setting status to "disconnected".');
          if(x.back)console.log('✅ [EVENT] "connected" - Setting status to "connected" with userId: x');
          if(x.parts){                       // one paragraph a sentence, and the ones that stay are not touched
            const ps=[...host.children];
            while(ps.length&&!x.parts.includes(ps[0].textContent))ps.shift().remove();
            x.parts.forEach((t,i)=>{if(ps[i]?.textContent===t)return;const p=ps[i]||document.createElement('p');p.className='transcript-text';p.textContent=t;if(!ps[i])host.append(p);});
          }
          if('text' in x){
            host.replaceChildren();
            if(x.text){const p=document.createElement('p');p.className='transcript-text';p.textContent=x.text;host.append(p);}
          }
        };
        </script>
        """;

    public static async Task<MockService> Start(int joinDelay = 300, bool paragraphs = false)
    {
        var m = new MockService { joinDelay = joinDelay, Paragraphs = paragraphs };
        var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        b.WebHost.UseSockets().UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        m.app = b.Build();
        m.app.Run(m.Serve);
        await m.app.StartAsync();
        m.Url = m.app.Urls.Single() + "/caption";
        return m;
    }
    Lane Of(bool cn) => cn ? chinese : english;
    public int Loads(bool cn) { lock (sync) return Of(cn).Loads; }
    public int Joins(bool cn) { lock (sync) return Of(cn).Joins; }
    string Text(Lane lane, bool cn) => Paragraphs ? JsonSerializer.Serialize(new { parts = lane.Text }) : JsonSerializer.Serialize(new { text = string.Join(cn ? "" : " ", lane.Text) });
    static void Send(Lane lane, string json) { foreach (var page in lane.Pages) page.Writer.TryWrite(json); }

    /// <summary>One finished sentence. Old sentences leave the page from the front, as on the real page.</summary>
    public void Say(bool cn, string sentence)
    {
        lock (sync)
        {
            var lane = Of(cn);
            lane.Text.Add(sentence);
            if (lane.Text.Count > 8) lane.Text.RemoveRange(0, 2);
            if (!lane.Down) Send(lane, Text(lane, cn));
        }
    }
    /// <summary>Traffic on the caption connection that changes nothing on the page.</summary>
    public void Fill(bool cn, int messages, int size)
    {
        string json = JsonSerializer.Serialize(new { pad = new string('x', size) });
        lock (sync) for (int i = 0; i < messages; i++) Send(Of(cn), json);
    }
    public void Cut(bool cn) { lock (sync) { var lane = Of(cn); lane.Down = true; Send(lane, "{\"lost\":true}"); } }
    /// <summary>The connection ends and the page says nothing about it. The browser tries again by itself.</summary>
    public void Drop(bool cn) { lock (sync) { var lane = Of(cn); lane.Down = true; foreach (var page in lane.Pages) page.Writer.TryComplete(); } }
    /// <summary>The page comes back with nothing on it, as after a new session.</summary>
    public void Clear(bool cn) { lock (sync) Of(cn).Text.Clear(); }
    /// <summary>The page loses its connection, or gets it back, and stays open.</summary>
    public void Blink(bool cn, bool gone) { lock (sync) Send(Of(cn), gone ? "{\"gone\":true}" : "{\"back\":true}"); }
    public void Restore(bool cn) { lock (sync) Of(cn).Down = false; }

    async Task Serve(HttpContext c)
    {
        await Wait(c.RequestAborted);
        bool cn = c.Request.Query["lang"].ToString().StartsWith("zh", StringComparison.Ordinal);
        var lane = Of(cn);
        if (c.Request.Path == "/caption")
        {
            bool down;
            lock (sync) { lane.Loads++; down = lane.Down; }
            if (down) { c.Abort(); return; }
            c.Response.ContentType = "text/html; charset=utf-8";
            await c.Response.WriteAsync(Page);
            return;
        }
        if (c.Request.Path != "/events") { c.Response.StatusCode = 404; return; }
        c.Response.ContentType = "text/event-stream";
        c.Response.Headers.CacheControl = "no-store";
        var stop = c.RequestAborted;
        async Task Write(string json)
        {
            await Wait(stop);
            await c.Response.WriteAsync("data: " + json + "\n\n", stop);
            await c.Response.Body.FlushAsync(stop);
        }
        var queue = Channel.CreateUnbounded<string>();
        try
        {
            await Write("{\"config\":true}");
            await Task.Delay(joinDelay, stop);
            lock (sync)
            {
                if (lane.Down) return;
                queue.Writer.TryWrite("{\"join\":true}"); lane.Joins++;
                if (lane.Text.Count > 0) queue.Writer.TryWrite(Text(lane, cn));   // history, must not be replayed
                lane.Pages.Add(queue);
            }
            await foreach (string json in queue.Reader.ReadAllAsync(stop)) await Write(json);
        }
        catch (OperationCanceledException) { }
        finally { lock (sync) lane.Pages.Remove(queue); }
    }
    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(500);
        try { await app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await app.DisposeAsync();
    }
}
