using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using System.Windows.Controls;
using SubtitleDisplay;
using SubtitleDisplay.Reader;
using SubtitleDisplay.Captions;
class Program
{
    static void Set(object x,string name,object v) => x.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).SetValue(x,v);
    static int failed;
    static void Check(int i, bool ok){Console.WriteLine($"AC6.{i} {(ok?"PASS":"FAIL")}");if(!ok)failed++;}
    [STAThread] static int Main()
    {
        var t=DateTime.UtcNow;
        var s=new CaptionStream {Wrap=x=>x.Select((c,i)=>(i,1)).ToList()};
        s.Feed(new(true,"p","",""),t);
        s.Feed(new(true,"p","12345",""),t);
        for(int i=0;i<=50;i++)s.Tick(t.AddMilliseconds(i*10));
        Check(1,s.VisibleLines.Last()=="5");
        using var feed=new CaptionFeed(Dispatcher.CurrentDispatcher);
        Set(feed.English,"<Joined>k__BackingField",true);
        Check(2,!feed.Healthy);
        var w=RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var cfg=new AppSettings { RoomCode="ABC" };
        Set(w,"_s",cfg); Set(w,"RoomBox",new TextBox());
        typeof(MainWindow).GetMethod("DetectRoom",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(w,new object[]{"https://app.sunflowerai.io/speaker/XYZ"});
        Check(3,cfg.RoomCode=="ABC");
        var n=new FeedNormalizer();
        var old=n.Push("Old sentence. Keep this anchor. for god so love the word");
        var next=n.Push("Keep this anchor. For God so loved the world, that he gave");
        Check(4,next.Id==old.Id && next.Text.StartsWith("Old sentence. Keep"));
        // Reproduce the state after environment creation and before either controller succeeds.
        var field=typeof(CaptionFeed).GetField("_env",BindingFlags.Instance|BindingFlags.NonPublic);
        Set(feed,"<RuntimeAvailable>k__BackingField",true);
        field.SetValue(feed,RuntimeHelpers.GetUninitializedObject(field.FieldType));
        feed.StartAsync("ABC","zh-Hans").GetAwaiter().GetResult();
        Check(5,!feed.Started || typeof(FeedChannel).GetField("_ctl",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(feed.English)!=null);
        return failed;
    }
}
