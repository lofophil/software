using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using OmniPilot.Core.Contracts;
using OmniPilot.UI;

namespace OmniPilot.App.Pages;

/// <summary>设置窗口各页共用的控件。文字绑定到文字表，切换语言后立即更新。</summary>
internal static class Form
{
    public static Texts T => Texts.Current;

    public static BindingBase Text(string key) => new Binding($"[{key}]") { Source = Texts.Current, Mode = BindingMode.OneWay };

    public static TextBlock Label(string? key = null, bool muted = false, double size = 14, bool bold = false, Thickness margin = default)
    {
        var t = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = margin };
        if (bold) t.FontWeight = FontWeights.Bold;
        if (key is not null) t.SetBinding(TextBlock.TextProperty, Text(key));
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? ThemeKeys.TextMuted : ThemeKeys.Text);
        return t;
    }

    public static TextBlock Note(string? key = null, double top = 6) { var t = Label(key, true, 13, margin: new(0, top, 0, 0)); t.LineHeight = 22; return t; }
    public static TextBlock Head(string? key = null, bool first = false) => Label(key, false, 17, true, new(0, first ? 0 : 34, 0, 14));
    public static T Color<T>(this T t, string key) where T : TextBlock { t.SetResourceReference(TextBlock.ForegroundProperty, key); return t; }

    /// <summary>左边是名称，右边是控件。</summary>
    public static Grid Row(FrameworkElement label, double width, params UIElement[] controls)
    {
        var g = new Grid { Margin = new(0, 5, 0, 5), MinHeight = 34, ColumnDefinitions = { new() { Width = new(width) }, new() } };
        var right = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in controls) right.Children.Add(c);
        Grid.SetColumn(right, 1);
        g.Children.Add(label);
        g.Children.Add(right);
        return g;
    }
    public static Grid Row(string key, double width, params UIElement[] controls) => Row(Label(key), width, controls);

    public static Button Button(string? key, Action click, string style = "Omni.Button", Thickness? margin = null)
    {
        var b = new Button { Margin = margin ?? new(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (key is not null) b.SetBinding(ContentControl.ContentProperty, Text(key));
        b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += (_, _) => click();
        return b;
    }

    public static CheckBox Switch(string nameKey, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { IsChecked = get() };
        c.SetResourceReference(FrameworkElement.StyleProperty, "Omni.Switch");
        c.SetBinding(AutomationProperties.NameProperty, Text(nameKey));
        // 不用 Click：辅助功能切换开关时没有这个事件
        void Toggled(object s, RoutedEventArgs e) { if ((c.IsChecked == true) == get()) return; set(c.IsChecked == true); c.IsChecked = get(); }
        c.Checked += Toggled;
        c.Unchecked += Toggled;
        return c;
    }

    /// <summary>几个选项选一个，外观和主界面相同。</summary>
    public static Border Segments(string nameKey, IReadOnlyList<(string Value, string Key)> options, Func<string> get, Action<string> set, double each = 112)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var group = Guid.NewGuid().ToString("N");
        foreach (var (value, key) in options)
        {
            var r = new RadioButton { Width = each, GroupName = group, IsChecked = get() == value, Tag = value };
            r.SetResourceReference(FrameworkElement.StyleProperty, "Omni.Segment");
            r.SetBinding(ContentControl.ContentProperty, Text(key));
            r.Checked += (_, _) => { if (get() != value) set(value); };
            row.Children.Add(r);
        }
        var b = new Border { CornerRadius = new(7), Height = 36, HorizontalAlignment = HorizontalAlignment.Left, Child = row, Tag = group };
        b.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Track);
        b.SetBinding(AutomationProperties.NameProperty, Text(nameKey));
        return b;
    }

    /// <summary>设置从别处改变后，让选项跟着改变。</summary>
    public static void Select(Border segments, string value) { foreach (var r in ((StackPanel)segments.Child).Children.OfType<RadioButton>()) if ((string)r.Tag == value) r.IsChecked = true; }

    /// <summary>左边圆点、名称，右边说明。</summary>
    public static RadioButton Radio(string group, string key, string noteKey, Func<bool> get, Action set)
    {
        var name = Label(key);
        name.Width = 150;
        var note = Label(noteKey, true, 13, margin: new(0, 1, 0, 0));
        name.VerticalAlignment = note.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(name, Dock.Left);
        var r = new RadioButton { GroupName = group, IsChecked = get(), Margin = new(0, 5, 0, 5), Content = new DockPanel { Children = { name, note } } };
        r.SetResourceReference(FrameworkElement.StyleProperty, "Omni.Radio");
        r.SetBinding(AutomationProperties.NameProperty, Text(key));
        r.Checked += (_, _) => { if (!get()) set(); };
        return r;
    }

    /// <summary>输入框。按 Enter 或离开时保存；commit 返回 false 表示不接受，恢复原来的内容。</summary>
    public static TextBox Field(string nameKey, double width, Func<string> get, Func<string, bool> commit, string? hint = null, string? hintKey = null)
    {
        var f = new TextBox { Width = width, Text = get(), Margin = new(0, 0, 10, 0), Tag = hint ?? "", MaxLength = 400 };
        if (hintKey is not null) f.SetBinding(FrameworkElement.TagProperty, Text(hintKey));
        f.SetBinding(AutomationProperties.NameProperty, Text(nameKey));
        void Save() { if (f.Text.Trim() != get()) commit(f.Text.Trim()); f.Text = get(); }
        f.LostKeyboardFocus += (_, _) => Save();
        f.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; } };
        return f;
    }

    /// <summary>数字输入框，不接受负数和超出范围的内容。</summary>
    public static TextBox Number(string nameKey, double width, Func<double> get, Action<double> set, double max, string format) =>
        Field(nameKey, width, () => get().ToString(format, CultureInfo.InvariantCulture), s =>
        {
            if (!double.TryParse(s.TrimStart('$', ' ').Replace('，', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v < 0 || v > max) return false;
            set(v);
            return true;
        });

    public sealed record Choice(string Value, string Text) { public override string ToString() => Text; }

    public static ComboBox Combo(string nameKey, double width, Action<string> set)
    {
        var c = new ComboBox { Width = width, Margin = new(0, 0, 10, 0) };
        c.SetBinding(AutomationProperties.NameProperty, Text(nameKey));
        c.SelectionChanged += (_, _) => { if (c.Tag is not true && c.SelectedItem is Choice x) set(x.Value); };
        return c;
    }

    /// <summary>更新选项，不触发保存。现在的值不在选项中时也显示出来。</summary>
    public static void Fill(ComboBox c, IEnumerable<Choice> options, string value)
    {
        var list = options.ToList();
        if (list.All(o => o.Value != value)) list.Add(new(value, value));
        if (c.ItemsSource is List<Choice> old && old.SequenceEqual(list) && c.SelectedItem is Choice now && now.Value == value) return;
        c.Tag = true;
        c.ItemsSource = list;
        c.SelectedItem = list.First(o => o.Value == value);
        c.Tag = null;
    }

    public static Border Tag(string text, string fore, string back)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(TextBlock.ForegroundProperty, fore);
        var b = new Border { Child = t };
        b.SetResourceReference(FrameworkElement.StyleProperty, "Omni.Tag");
        b.SetResourceReference(Border.BackgroundProperty, back);
        return b;
    }

    public static Border Warning(TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Warning);
        var b = new Border { CornerRadius = new(8), Padding = new(18, 14, 18, 14), Margin = new(0, 14, 0, 0), Child = text };
        b.SetResourceReference(Border.BackgroundProperty, ThemeKeys.WarningSoft);
        return b;
    }

    public static Border Line() { var l = new Border { Height = 1 }; l.SetResourceReference(Border.BackgroundProperty, ThemeKeys.Border); return l; }

    public static void Show(this UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    public static string Money(double usd) => "$" + usd.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>把控件内容放进对话框，右下角是按钮。</summary>
    public static StackPanel Dialog(ThemedWindow w, Window? owner, string titleKey, double width, params UIElement[] body)
    {
        (w.Width, w.SizeToContent, w.ResizeMode, w.ShowInTaskbar) = (width, SizeToContent.Height, ResizeMode.NoResize, false);
        if (owner is { IsVisible: true }) (w.Owner, w.WindowStartupLocation) = (owner, WindowStartupLocation.CenterOwner);
        w.SetBinding(Window.TitleProperty, Text(titleKey));
        var p = new StackPanel { Margin = new(24, 20, 24, 20), Children = { Head(titleKey, true) } };
        foreach (var e in body) p.Children.Add(e);
        w.Content = p;
        w.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
        return p;
    }

    public static StackPanel Buttons(params UIElement[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 20, 0, 0) };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }
}
