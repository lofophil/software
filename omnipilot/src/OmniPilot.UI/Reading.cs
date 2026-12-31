using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OmniPilot.Core.Contracts;

namespace OmniPilot.UI;

/// <summary>显示 Markdown 的只读正文，可以选中和复制。滚轮交给外面的滚动区。</summary>
public static class Reading
{
    /// <summary>在 XAML 中使用：&lt;RichTextBox ui:Reading.Text="{Binding …}"/&gt;，内容变化时更新正文。</summary>
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Reading), new(null, (d, e) =>
    {
        var box = (RichTextBox)d;
        if (e.OldValue is null) Prepare(box);
        box.Document = MarkdownText.ToFlow((string?)e.NewValue ?? "", OpenWeb, true);
    }));
    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string v) => d.SetValue(TextProperty, v);

    public static RichTextBox Create(string md, Action<string>? open = null)
    {
        var box = new RichTextBox();
        Prepare(box);
        box.Document = MarkdownText.ToFlow(md, open);
        return box;
    }

    /// <summary>怎样打开网页，由 UiServices 设置。</summary>
    internal static Action<string>? Opener { get; set; }

    /// <summary>地址来自模型，只打开网页。</summary>
    internal static void OpenWeb(string url) { if (Links.IsWeb(url)) Opener?.Invoke(url); }

    private static void Prepare(RichTextBox box)
    {
        (box.IsReadOnly, box.IsDocumentEnabled, box.BorderThickness, box.Background, box.Padding, box.FocusVisualStyle) = (true, true, new(0), Brushes.Transparent, new(0), null);
        box.Margin = new(-5, box.Margin.Top, -5, box.Margin.Bottom); // 抵消控件自带的页边距
        (box.VerticalScrollBarVisibility, box.HorizontalScrollBarVisibility) = (ScrollBarVisibility.Disabled, ScrollBarVisibility.Disabled);
        box.SetResourceReference(TextBoxBase.SelectionBrushProperty, ThemeKeys.Accent);
        box.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            (VisualTreeHelper.GetParent(box) as UIElement)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent });
        };
    }
}
