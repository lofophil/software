using SubtitleDisplay;
using SubtitleDisplay.Obs;
using SubtitleDisplay.Captions;
using System.Net;
internal static class TestFeed
{
    public static async Task<int> Run()
    {
        Scene empty = new(new(), new(), Style.Read(new(), new()), 0, 2, 2);
        using var hub = new FrameHub(empty);
        var ep = new Endpoint(IPAddress.Loopback, PortPicker.First());
        ObsHost host = new(ep, hub);
        await host.Start();
        Console.WriteLine(ep.Url());
        long number=0;
        TimingTrace.Enabled=true;
        string? cmd;
        while ((cmd = Console.ReadLine()) != null && cmd != "quit")
        {
            if(cmd=="sample"){
                var n=++number;
                double t=Clock.Now;
                TimingTrace.Received(n,t);
                hub.Post(empty with {En=new Cue($"Sample {10000+n}",1,0,t+2000,n,"en-US")});
            }
            switch (cmd)
            {
                case "restart":
                    await host.DisposeAsync(); await Task.Delay(750);
                    host = new(ep, hub); await host.Start(); break;
                case "test": hub.SendTest(); break;
                case "live":
                    hub.Post(empty with
                    {
                        En = new Cue("Test 10001 <b> & 🔆", 1, 0, Clock.Now + 2000, 1, "en-US"),
                        Tr = new Cue("欢迎参加测试 10001", 1, 0, Clock.Now + 2000, 2, "zh-Hans")
                    }); break;
                case "clear": hub.Post(empty); break;
            }
            Console.WriteLine(host.Connected.Length);
        }
        await host.DisposeAsync();
        await TimingTrace.FlushAsync();
        if(number>0){
            foreach(string row in System.IO.File.ReadLines(System.IO.Path.Combine(AppSettings.LocalDataDirectory,"timing.csv")))
                Console.WriteLine(row);
        }
        return 0;
    }
}