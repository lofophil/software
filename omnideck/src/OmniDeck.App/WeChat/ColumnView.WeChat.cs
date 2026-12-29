using System.Windows;
using System.Windows.Controls;
using OmniDeck.App.Shell;
using OmniDeck.App.WeChat;

namespace OmniDeck.App.WeChat
{
    /// <summary>The two web pages of WeChat that need an explanation. Articles and other pages of WeChat are pages like any other.</summary>
    internal static class WeChatPages
    {
        public const string FileHelper = "https://filehelper.weixin.qq.com/";
        private static readonly string[] Chats = ["wx.qq.com", "wx2.qq.com", "wx8.qq.com", "web.wechat.com", "web2.wechat.com"];

        public static bool IsChat(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && Chats.Contains(uri.Host);
        public static bool IsFileHelper(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host == new Uri(FileHelper).Host;
    }
}

namespace OmniDeck.App.Columns
{
    public partial class ColumnView
    {
        /// <summary>The button beside the web version of WeChat. Null in all other columns.</summary>
        internal Button? DockInsteadButton { get; private set; }

        /// <summary>Between the title and the page. It takes a place of its own, because a page would cover it.</summary>
        private void AddWeChatNote()
        {
            var isChat = WeChatPages.IsChat(Column.HomeUrl);
            if (!isChat && !WeChatPages.IsFileHelper(Column.HomeUrl)) return;
            var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.TextProperty, isChat ? "WeChat.WebNote" : "WeChat.FilesNote");
            var content = new DockPanel();
            if (isChat)
            {
                DockInsteadButton = new Button { Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
                DockInsteadButton.SetResourceReference(ContentProperty, "WeChat.DockInstead");
                DockInsteadButton.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.WeChat.Open();
                DockPanel.SetDock(DockInsteadButton, Dock.Right);
                content.Children.Add(DockInsteadButton);
            }
            content.Children.Add(text);
            NoteHost.Child = content;
            NoteHost.Visibility = Visibility.Visible;
        }
    }
}
