using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

internal static class Ui
{
    public const string Ink = "#152F3C", Muted = "#55707B", Teal = "#007869", Pale = "#E1F4EF", Line = "#DFE7EB";
    public const string Paper = "#F6F9FB", Navy = "#142E3B", Red = "#AB3941", Amber = "#995808";
    static readonly Dictionary<string, Brush> colors = new Dictionary<string, Brush>();

    public static Brush Paint(string value)
    {
        Brush brush;
        if (!colors.TryGetValue(value, out brush))
        {
            brush = (Brush)new BrushConverter().ConvertFromString(value);
            brush.Freeze();
            colors.Add(value, brush);
        }
        return brush;
    }

    public static void Init()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Theme.xaml"))
            Application.Current.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream);
    }

    public static Window Window(string caption, int width, int height, int minWidth, int minHeight)
    {
        var area = SystemParameters.WorkArea;
        var window = new Window {
            Title = caption, Width = Math.Min(width, area.Width), Height = Math.Min(height, area.Height),
            MinWidth = Math.Min(minWidth, area.Width), MinHeight = Math.Min(minHeight, area.Height),
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Paint(Paper),
            UseLayoutRounding = true, FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 14, Foreground = Paint(Ink)
        };
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape && window.Owner != null) { window.Close(); e.Handled = true; }
        };
        return window;
    }

    public static TextBlock Text(string value, double size = 14, string color = Ink, bool strong = false)
    {
        return new TextBlock {
            Text = value, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = size, Foreground = Paint(color), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal
        };
    }

    public static TextBlock Icon(string glyph, double size, string color)
    {
        var text = Text(glyph, size, color);
        text.FontFamily = new FontFamily("Segoe MDL2 Assets");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        return text;
    }

    public static Button Button(string label, Action action, bool primary = false)
    {
        var b = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
        if (primary)
        {
            b.Background = b.BorderBrush = Paint(Teal);
            b.Foreground = Brushes.White;
            b.FontWeight = FontWeights.SemiBold;
        }
        b.Click += (s,e) => action();
        return b;
    }

    public static Border Box(UIElement child, string color, int radius, Thickness padding)
    {
        return new Border { Child = child, Background = Paint(color), CornerRadius = new CornerRadius(radius), Padding = padding };
    }

    public static T Put<T>(Panel parent, T element, Dock side, int left = 0, int top = 0, int right = 0, int bottom = 0)
        where T : FrameworkElement
    {
        DockPanel.SetDock(element, side);
        element.Margin = new Thickness(left, top, right, bottom);
        parent.Children.Add(element);
        return element;
    }

    public static ScrollViewer Scroll(UIElement content)
    {
        return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    public static void Error(Window owner, string message)
    {
        MessageBox.Show(owner, message, "私密资料库", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

internal sealed class Unlock
{
    readonly Window window = Ui.Window("私密资料库", 468, 490, 420, 390);
    readonly PasswordBox password = new PasswordBox();
    readonly PasswordBox confirm = new PasswordBox();
    readonly LocalStore store;
    readonly TextBlock title = Ui.Text("", 23, Ui.Ink, true);
    readonly TextBlock hint = Ui.Text("", 13, Ui.Muted);
    readonly TextBlock error = Ui.Text("", 13, Ui.Red);
    readonly Button submit, change;
    string source;
    bool busy;

    public Unlock(LocalStore store)
    {
        this.store = store;
        var panel = new StackPanel { Margin = new Thickness(36, 28, 36, 26) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        brand.Children.Add(Ui.Box(Ui.Icon("\uE72E", 19, "#FFFFFF"), Ui.Teal, 8, new Thickness(10)));
        Ui.Put(brand, Ui.Text("私密资料库", 16, Ui.Teal, true), Dock.Left, 12);
        panel.Children.Add(brand);
        Ui.Put(panel, title, Dock.Top, 0, 22);
        hint.TextWrapping = error.TextWrapping = TextWrapping.Wrap;
        Ui.Put(panel, hint, Dock.Top, 0, 6, 0, 18);
        panel.Children.Add(password);
        Ui.Put(panel, confirm, Dock.Top, 0, 12);
        Ui.Put(panel, error, Dock.Top, 0, 6, 0, 6);
        submit = Ui.Button("", Open, true);
        submit.IsDefault = true;
        submit.Height = 42;
        panel.Children.Add(submit);
        change = Ui.Button("从加密备份恢复", ChooseBackup);
        Ui.Put(panel, change, Dock.Top, 0, 10);
        window.Content = Ui.Scroll(panel);
        window.Background = Brushes.White;
        window.Loaded += (s,e) => password.Focus();
        window.Closing += (s,e) => e.Cancel = busy;
        SetMode(File.Exists(store.FileName) ? store.FileName : null);
    }

    void SetMode(string path)
    {
        source = path;
        password.Clear();
        confirm.Clear();
        error.Text = "";
        bool fresh = path == null, restore = !fresh && path != store.FileName;
        title.Text = fresh ? "设置主密码" : restore ? "恢复加密备份" : "解锁资料库";
        hint.Text = fresh ? "连续输入两次主密码，至少 12 个字符。请牢记它，恢复备份时也需要这个密码。" :
            restore ? "请输入这份备份的主密码。" : "输入主密码，打开这台电脑上的资料。";
        confirm.Visibility = fresh ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(password, "主密码");
        System.Windows.Automation.AutomationProperties.SetName(confirm, "确认主密码");
        submit.Content = fresh ? "创建资料库" : restore ? "恢复并打开" : "解锁";
        change.Visibility = fresh || restore ? Visibility.Visible : Visibility.Collapsed;
        change.Content = fresh ? "从加密备份恢复" : "返回创建新库";
        window.Height = Math.Min(fresh ? 490 : restore ? 398 : 348, SystemParameters.WorkArea.Height);
        password.Focus();
    }

    void ChooseBackup()
    {
        if (source != null) { SetMode(null); return; }
        var dialog = new OpenFileDialog { Filter = "加密资料库|*.lv" };
        if (dialog.ShowDialog(window) == true) SetMode(dialog.FileName);
    }

    async void Open()
    {
        if (busy) return;
        if (source == null && (password.Password.Length < 12 || password.Password != confirm.Password))
        {
            error.Text = "请两次输入相同的主密码，至少 12 个字符。";
            return;
        }
        if (password.Password.Length == 0) { error.Text = "请输入主密码。"; return; }
        string secret = password.Password;
        password.Clear();
        confirm.Clear();
        busy = true;
        window.IsEnabled = false;
        error.Foreground = Ui.Paint(Ui.Teal);
        error.Text = "正在打开资料库…";
        bool opened = false;
        try
        {
            await Task.Run(() => store.Open(source, secret));
            opened = true;
        }
        catch (CryptographicException) { error.Text = "主密码错误或资料库已损坏，请核对后重试。"; }
        catch (Exception) { error.Text = "打开失败，请检查文件格式和访问权限。"; }
        finally
        {
            secret = null;
            window.IsEnabled = true;
            busy = false;
            error.Foreground = Ui.Paint(Ui.Red);
        }
        if (opened) window.DialogResult = true;
        else password.Focus();
    }

    public bool Show() { return window.ShowDialog() == true; }
}

internal sealed class TimedCopy
{
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();
    readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
    uint sequence;

    public TimedCopy() { timer.Tick += (s,e) => Clear(); }

    public bool Copy(Window owner, string text)
    {
        if (String.IsNullOrEmpty(text)) return false;
        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, text);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
            sequence = GetClipboardSequenceNumber();
            timer.Stop();
            timer.Start(); return true;
        }
        catch (ExternalException) { Ui.Error(owner, "剪贴板正忙，请再试一次。"); return false; }
    }

    public void Clear()
    {
        try
        {
            if (sequence != 0 && GetClipboardSequenceNumber() == sequence) Clipboard.Clear();
            sequence = 0;
            timer.Stop();
        }
        catch (ExternalException) { }
    }
}
