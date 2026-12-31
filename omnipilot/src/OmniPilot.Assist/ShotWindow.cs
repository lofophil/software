using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OmniPilot.UI;

namespace OmniPilot.Assist;

/// <summary>截图提问：看到截图后输入问题，答案显示在主界面的对话中。</summary>
public sealed class ShotWindow : ThemedWindow
{
    public ShotWindow(AssistServices assist, byte[] png)
    {
        SetBinding(TitleProperty, Texts.Bind("assist.shot"));
        (Width, SizeToContent, ResizeMode, WindowStartupLocation) = (640, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterScreen);
        var img = new BitmapImage();
        img.BeginInit();
        (img.CacheOption, img.StreamSource) = (BitmapCacheOption.OnLoad, new MemoryStream(png));
        img.EndInit();
        var box = new TextBox { MinHeight = 38 };
        box.SetBinding(TagProperty, Texts.Bind("assist.shot.hint"));
        box.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty, Texts.Bind("assist.shot.hint"));
        var send = new Button { MinWidth = 88, MinHeight = 38, Margin = new(10, 0, 0, 0) };
        send.SetBinding(ContentProperty, Texts.Bind("assist.send"));
        send.SetResourceReference(StyleProperty, "Omni.Primary");
        async void Send()
        {
            if (box.Text.Trim() is not { Length: > 0 } q) return;
            Close();
            var task = await assist.Engine.Tasks.SubmitAsync(new(q) { Images = [png], ModelOnly = true });
            if (task is not null) assist.Ui?.ShowMain(task.Id);
        }
        send.Click += (_, _) => Send();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Send(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        DockPanel.SetDock(send, Dock.Right);
        Content = new StackPanel
        {
            Margin = new(20, 18, 20, 18),
            Children = { new Image { Source = img, MaxHeight = 360, Stretch = System.Windows.Media.Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(0, 0, 0, 14) }, new DockPanel { Children = { send, box } } },
        };
        Loaded += (_, _) => box.Focus();
    }
}
