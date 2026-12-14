using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

// The input area owns the draft until the user saves or discards it.
internal sealed class IntakeBox
{
    readonly Window owner;
    readonly Action<Func<List<SmartRecord>>> review;
    readonly TextBlock status;
    readonly TextBox entry;
    readonly List<BitmapSource> photos = new List<BitmapSource>();
    readonly List<string> documents = new List<string>();
    readonly StackPanel tiles = new StackPanel { Orientation = Orientation.Horizontal };
    readonly DockPanel tray = new DockPanel();
    readonly ScrollViewer trayScroll;
    readonly CheckBox pair = new CheckBox { Content = "同一张卡的正反面", IsChecked = true };
    readonly Button clear, recognize;
    internal readonly Border View;
    internal bool HasDraft
    {
        get { return photos.Count > 0 || documents.Count > 0 || !String.IsNullOrWhiteSpace(entry.Text); }
    }

    internal IntakeBox(Window window, TextBlock status, Action<Func<List<SmartRecord>>> review)
    {
        owner = window;
        this.status = status;
        this.review = review;
        var panel = new StackPanel();
        View = Ui.Box(panel, "#FFFFFF", 12, new Thickness(14, 10, 14, 11));
        View.BorderThickness = new Thickness(1);
        View.BorderBrush = Ui.Paint("#A4D5CB");

        var input = new Grid();
        entry = new TextBox {
            Height = 74, Padding = new Thickness(3, 3, 3, 2), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Ui.Paint(Ui.Ink), FontSize = 15,
            VerticalContentAlignment = VerticalAlignment.Stretch, TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, IsUndoEnabled = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        System.Windows.Automation.AutomationProperties.SetName(entry, "收纳资料输入框");
        input.Children.Add(entry);
        var prompt = Ui.Text("输入或粘贴资料，也可以拖入卡片照片、Excel 或文本文件", 14, Ui.Muted);
        prompt.VerticalAlignment = VerticalAlignment.Top;
        prompt.IsHitTestVisible = false;
        Ui.Put(input, prompt, Dock.Top, 6, 6);
        panel.Children.Add(input);
        entry.IsKeyboardFocusWithinChanged += (s,e) => SetHighlight(false);
        entry.TextChanged += (s,e) => {
            prompt.Visibility = entry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshActions();
        };
        entry.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,
            (s,e) => { e.Handled = true; Paste(); }, (s,e) => { e.CanExecute = true; e.Handled = true; }));

        Ui.Put(tray, pair, Dock.Right, 12, 0, 5);
        pair.Click += (s,e) => RefreshTray();
        trayScroll = new ScrollViewer { Content = tiles, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 86 };
        tray.Children.Add(trayScroll);
        Ui.Put(panel, tray, Dock.Top, 0, 0, 0, 9);
        Ui.Put(panel, new Border { Height = 1, Background = Ui.Paint(Ui.Line) }, Dock.Top, 0, 0, 0, 10);
        var toolbar = new DockPanel();
        recognize = Ui.Button("识别", Recognize, true);
        recognize.ToolTip = "识别并预览  Ctrl + Enter";
        recognize.MinWidth = 96;
        Ui.Put(toolbar, recognize, Dock.Right, 9);
        clear = ActionButton("", "清空", Clear);
        Ui.Put(toolbar, clear, Dock.Right);
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(ActionButton("\uE91B", "添加图片", () => Choose(Intake.ImageFilter)));
        Ui.Put(tools, ActionButton("\uE8B7", "选择文件", () => Choose(Intake.FileFilter)), Dock.Left, 4);
        Ui.Put(tools, ActionButton("\uE77F", "粘贴", Paste), Dock.Left, 4);
        toolbar.Children.Add(tools);
        panel.Children.Add(toolbar);
        RefreshTray();
    }

    static Button ActionButton(string glyph, string label, Action action)
    {
        var b = Ui.Button(label, action);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != "") Ui.Put(line, Ui.Icon(glyph, 16, Ui.Teal), Dock.Left, 0, 0, 7);
        line.Children.Add(Ui.Text(label, 14, Ui.Ink));
        b.Content = line;
        b.BorderBrush = b.Background = Brushes.Transparent;
        b.Padding = new Thickness(9, 8, 9, 8);
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    internal void SetHighlight(bool dragging)
    {
        View.Background = dragging ? Ui.Paint(Ui.Pale) : Brushes.White;
        View.BorderBrush = Ui.Paint(dragging || entry.IsKeyboardFocusWithin ? Ui.Teal : "#A4D5CB");
    }

    internal void Clear()
    {
        photos.Clear();
        documents.Clear();
        entry.Clear();
        RefreshTray();
        status.Text = "仅在本机识别和保存";
    }

    void RefreshActions()
    {
        recognize.IsEnabled = HasDraft;
        clear.Visibility = entry.Text.Length != 0 || photos.Count + documents.Count > 0
            ? Visibility.Visible : Visibility.Hidden;
    }

    static Border Tile(FrameworkElement child, string tooltip, Action remove)
    {
        var box = new DockPanel();
        var close = Ui.Button("×", remove);
        close.Padding = new Thickness(4, 0, 4, 1);
        close.FontSize = 17;
        close.BorderBrush = close.Background = Brushes.Transparent;
        close.ToolTip = tooltip;
        System.Windows.Automation.AutomationProperties.SetName(close, tooltip);
        Ui.Put(box, close, Dock.Right, 4);
        box.Children.Add(child);
        return Ui.Box(box, Ui.Paper, 7, new Thickness(5, 4, 2, 4));
    }

    void RefreshTray()
    {
        tiles.Children.Clear();
        for (int i = 0; i < photos.Count; i++)
        {
            int index = i;
            var thumbnail = new Image { Source = photos[i], Width = 82, Height = 52, Stretch = Stretch.Uniform };
            thumbnail.ToolTip = "点击「识别」时自动转正";
            var tile = Tile(thumbnail, "移除照片 " + (i + 1), () => { photos.RemoveAt(index); RefreshTray(); });
            Ui.Put(tiles, tile, Dock.Left, 0, 0, 9);
        }
        foreach (var path in documents)
        {
            var label = Ui.Text(Path.GetFileName(path), 13, Ui.Muted);
            label.MaxWidth = 146;
            var tile = Tile(label, "移除文件", () => { documents.Remove(path); RefreshTray(); });
            Ui.Put(tiles, tile, Dock.Left, 0, 0, 9);
        }
        bool hasAttachments = photos.Count + documents.Count > 0;
        tray.Visibility = hasAttachments ? Visibility.Visible : Visibility.Collapsed;
        if (photos.Count == 2 && pair.Visibility != Visibility.Visible) pair.IsChecked = true;
        pair.Visibility = photos.Count == 2 ? Visibility.Visible : Visibility.Collapsed;
        if (photos.Count == 1) status.Text = "单张识别全部字段。安全码在另一面时，可再添加一张照片。";
        else if (photos.Count == 2) status.Text = pair.IsChecked == true
            ? "正面读取卡号、有效期和姓名，背面单独读取安全码。两面会自动转正。"
            : "两张照片将分别识别为两条资料。";
        else if (photos.Count > 2) status.Text = "已暂存 " + photos.Count + " 张照片，识别时会逐张自动转正。";
        else status.Text = hasAttachments ? "点击「识别」预览资料。" : "仅在本机识别和保存";
        RefreshActions();
        if (hasAttachments) trayScroll.ScrollToRightEnd();
    }

    void EnsureRoom(int count)
    {
        if (photos.Count + documents.Count + count > 32)
            throw new InputProblem("每批最多添加 32 项，请分批收纳。");
    }

    void AddPhoto(BitmapSource image)
    {
        EnsureRoom(1);
        photos.Add(CardPhoto.Stage(image));
        RefreshTray();
    }

    void Choose(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter, Multiselect = true };
        if (dialog.ShowDialog(owner) == true) AddFiles(dialog.FileNames);
    }

    async void AddFiles(string[] paths)
    {
        if (paths.Length == 0) return;
        if (!HasDraft && !paths.Any(Intake.IsPicture))
        {
            review(() => Intake.FromFiles(paths));
            return;
        }
        try
        {
            EnsureRoom(paths.Length);
            owner.IsEnabled = false;
            var incoming = await Task.Run(() => {
                var snapshots = new List<BitmapSource>();
                foreach (string path in paths.Where(Intake.IsPicture))
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (stream.Length > 16 * 1024 * 1024) throw new InputProblem("单张照片不能超过 16 MB。");
                        snapshots.Add(CardPhoto.Stage(CardPhoto.Decode(stream)));
                    }
                }
                return snapshots;
            });
            if (!owner.IsVisible) return;
            photos.AddRange(incoming);
            documents.AddRange(paths.Where(p => !Intake.IsPicture(p)));
            RefreshTray();
        }
        catch (InputProblem problem) { Ui.Error(owner, problem.Message); }
        catch (Exception) { Ui.Error(owner, "读取失败，请检查图片格式和文件权限。"); }
        finally { owner.IsEnabled = true; }
    }

    internal void ReadData(IDataObject data)
    {
        try
        {
            if (data == null) throw new InputProblem("请先复制文字、表格或银行卡图片。");
            var paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null && paths.Length != 0) { AddFiles(paths); return; }
            // WPS and Excel may offer both text and a screenshot of the same cells.
            var text = data.GetData(DataFormats.UnicodeText) as string;
            if (!String.IsNullOrWhiteSpace(text))
            {
                if (!entry.IsKeyboardFocusWithin && entry.Text.Length > 0)
                {
                    entry.Select(entry.Text.Length, 0);
                    if (!entry.Text.EndsWith("\n")) text = Environment.NewLine + text;
                }
                entry.Focus();
                int start = entry.SelectionStart;
                entry.SelectedText = text;
                entry.Select(Math.Min(entry.Text.Length, start + text.Length), 0);
                entry.ScrollToLine(entry.GetLineIndexFromCharacterIndex(entry.CaretIndex));
                return;
            }
            var photo = data.GetData(DataFormats.Bitmap) as BitmapSource;
            if (photo == null) throw new InputProblem("请先复制文字、表格或银行卡图片。");
            AddPhoto(photo);
        }
        catch (InputProblem problem) { Ui.Error(owner, problem.Message); }
        catch (Exception) { Ui.Error(owner, "读取失败，请改用「选择文件」添加。"); }
    }

    internal void Paste()
    {
        try { ReadData(Clipboard.GetDataObject()); }
        catch (System.Runtime.InteropServices.ExternalException) { Ui.Error(owner, "剪贴板正忙，请重试。"); }
    }

    internal void Recognize()
    {
        if (!HasDraft) { entry.Focus(); return; }
        string text = entry.Text;
        var files = documents.ToArray();
        var snapshots = photos.ToArray();
        bool merge = pair.IsChecked == true;
        review(() => Intake.FromDraft(text, files, snapshots, merge));
    }
}

