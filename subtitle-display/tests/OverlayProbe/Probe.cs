using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Windows.Media.Imaging;

static class Probe
{
    public static int Run(string[] args)
    {
        int result = 1;
        var d = Dispatcher.CurrentDispatcher;
        d.InvokeAsync(async () =>
        {
            try { await Capture(args).WaitAsync(TimeSpan.FromSeconds(25 + int.Parse(args[4]))); result = 0; }
            catch (Exception e) { Console.WriteLine($"Probe error {e.GetType().Name} {e.HResult} {e.StackTrace?.Split('\n').FirstOrDefault()}"); }
            finally { d.InvokeShutdown(); }
        });
        Dispatcher.Run(); return result;
    }
    static async Task Capture(string[] args)
    {
        int width = int.Parse(args[2]), height = int.Parse(args[3]);
        var root = Environment.GetEnvironmentVariable("SUBTITLE_DISPLAY_DATA")!;
        using var hwnd = new HwndSource(new HwndSourceParameters("Probe") 
        {
            // shown off screen: a hidden window gets no frames and CapturePreview would never return
            WindowStyle = unchecked((int)0x90000000), ExtendedWindowStyle = 0x08000080, PositionX = -20000, PositionY = -20000, Width = width, Height = height
        });
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "profile"), new CoreWebView2EnvironmentOptions(
            "--disable-backgrounding-occluded-windows --disable-features=CalculateNativeWinOcclusion"));
        var opt = env.CreateCoreWebView2ControllerOptions(); opt.IsInPrivateModeEnabled = true;
        var ctl = await env.CreateCoreWebView2ControllerAsync(hwnd.Handle, opt);
        ctl.Bounds = new System.Drawing.Rectangle(0, 0, width, height);
        ctl.DefaultBackgroundColor = System.Drawing.Color.Transparent;
        ctl.IsVisible = true; var web = ctl.CoreWebView2;
        web.Settings.UserAgent = args.Length > 5 ? args[5] : "Probe OBS/31.0";
        int requests = 0, navigations = 0;
        web.NavigationStarting += (_, _) => navigations++;
        web.WebResourceResponseReceived += (_, _) => requests++;
        web.WebMessageReceived += (_, e) => Console.WriteLine(e.WebMessageAsJson);
        await web.AddScriptToExecuteOnDocumentCreatedAsync(@"addEventListener('DOMContentLoaded',()=>{
          let last='';new MutationObserver(()=>{
            const rows=[...document.querySelectorAll('.line')].map(x=>({id:x.dataset.id,n:x.textContent.match(/\d{4,}/g)}));
            const on=document.title===document.documentElement.dataset.on;
            const hash=on+JSON.stringify(rows);if(hash!==last){last=hash;chrome.webview.postMessage({t:performance.now(),on,rows});}
          }).observe(document.documentElement,{childList:true,characterData:true,subtree:true});
        })");
        web.Navigate(args[1]);
        // Picture every second by default, every args[6] seconds in long runs. Timed from the start, so that
        // small delays do not add up over hours.
        int every = args.Length > 6 ? int.Parse(args[6]) : 1;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < int.Parse(args[4]); i++)
        {
            await Task.Delay((int)Math.Max(1, (i + 1) * 1000L - clock.ElapsedMilliseconds));
            if ((i + 1) % every != 0) continue;
            using var ms = new MemoryStream();
            await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            ms.Position = 0;
            var pic = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var pixels = new byte[pic.PixelHeight * pic.PixelWidth * 4]; pic.CopyPixels(pixels, pic.PixelWidth * 4, 0);
            int opaque = 0;
            for (int j = 3; j < pixels.Length; j += 4) if (pixels[j] != 0) opaque++;
            var counts = await web.ExecuteScriptAsync("[document.querySelectorAll('.line').length,innerWidth,innerHeight]");
            Console.WriteLine(JsonSerializer.Serialize(new { i, requests, navigations, opaque, counts }));
        }
        ctl.Close();
    }
}
