using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using OmniPilot.Core.Contracts;

namespace OmniPilot.Mocks;

/// <summary>切换深浅色后，找出窗口中仍在使用另一种主题颜色的控件。</summary>
public static class ThemeCheck
{
    private static readonly DependencyProperty[] Brushes =
    [
        TextElement.ForegroundProperty, TextElement.BackgroundProperty, Border.BackgroundProperty, Border.BorderBrushProperty, Panel.BackgroundProperty,
        Control.BackgroundProperty, Control.BorderBrushProperty, Shape.StrokeProperty, Shape.FillProperty,
    ];

    private static HashSet<Color> Palette(ThemeName t) => [.. ThemePalette.Build(t).Values.OfType<SolidColorBrush>().Select(b => b.Color)];

    /// <summary>返回每一处旧颜色的说明；空白表示全部换好了。checkedCount 是检查过的主题颜色数量，用来确认窗口不是空的。</summary>
    public static List<string> Stale(Window w, ThemeName now, out int checkedCount)
    {
        var (good, old) = (Palette(now), Palette(now == ThemeName.Dark ? ThemeName.Light : ThemeName.Dark));
        old.ExceptWith(good);
        var bad = new List<string>();
        int n = 0;
        var seen = new HashSet<DependencyObject>();
        void Walk(DependencyObject o)
        {
            if (!seen.Add(o)) return;
            foreach (var p in Brushes)
            {
                // 系统默认样式给的白色背景没有画出来：本软件的模板不用它
                if (o.GetValue(p) is not SolidColorBrush b || DependencyPropertyHelper.GetValueSource(o, p).BaseValueSource == BaseValueSource.DefaultStyle) continue;
                if (good.Contains(b.Color)) n++;
                else if (old.Contains(b.Color)) bad.Add($"{o.GetType().Name}“{(o as TextBlock)?.Text ?? (o as Run)?.Text}” {p.Name} {b.Color}");
            }
            if (o is Visual) for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i));
            // 正文和链接只在逻辑树中
            if (o is TextBlock or RichTextBox or FlowDocument or TextElement) foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) Walk(c);
        }
        Walk(w);
        if (w.Content is DependencyObject root) Walk(root); // 没有显示的窗口还没有自己的视觉树
        checkedCount = n;
        return bad;
    }

    /// <summary>文字的颜色和主题中这个键的颜色是否相同。</summary>
    public static bool Is(TextBlock t, string key, ThemeName now) => t.Foreground is SolidColorBrush b && b.Color == ThemePalette.Color(key, now);
}
