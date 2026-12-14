using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

public class Desk
{
    public static readonly Dictionary<string, string[]> Types = new Dictionary<string, string[]> {
        { "网站后台", new[] { "管理地址", "账号", "密码", "备注" } },
        { "GitHub", new[] { "用户名", "电子邮箱", "密码", "备注" } },
        { "电话", new[] { "电话号码", "备注" } },
        { "银行卡", new[] { "银行名称", "持卡人", "银行卡号", "备注" } },
        { "虚拟卡", new[] { "卡ID", "持卡人", "卡号", "有效期（月/年）", "安全码", "状态", "国家", "地址第1行", "地址第2行", "城市", "州/省", "邮政编码", "备注" } },
        { "信用卡", new[] { "发卡行", "持卡人", "信用卡账号／卡号", "有效期（月/年）", "安全码", "备注" } },
        { "QQ", new[] { "QQ号", "密码", "备注" } },
        { "微信", new[] { "微信号", "绑定手机", "备注", "密码" } },
        { "电子邮箱", new[] { "电子邮箱", "密码", "备注", "姓名", "电话号码", "详细地址", "城市", "州/省", "邮政编码", "国家", "备用邮箱", "性别", "区/县", "街道", "完整地址" } },
        { "自定义", new[] { "内容", "备注" } }
    };

    const string All = "全部资料";
    readonly Dictionary<string, string> glyphs = new Dictionary<string, string> {
        { All, "\uE80A" }, { "网站后台", "\uE774" }, { "GitHub", "\uE943" }, { "电话", "\uE717" },
        { "银行卡", "\uE8C7" }, { "信用卡", "\uE8C7" }, { "虚拟卡", "\uE8C7" }, { "QQ", "\uE77B" }, { "微信", "\uE8BD" },
        { "电子邮箱", "\uE715" }, { "自定义", "\uE70B" }
    };
    readonly LocalStore store;
    readonly TimedCopy copy = new TimedCopy();
    internal readonly Window window = Ui.Window("私密资料库", 1010, 704, 858, 540);
    readonly StackPanel nav = new StackPanel();
    readonly TextBlock heading = Ui.Text(All, 25, Ui.Ink, true);
    readonly TextBox search = new TextBox { Width = 208, Padding = new Thickness(35, 7, 9, 7) };
    readonly ListBox list = new ListBox();
    readonly TextBlock status = Ui.Text("", 13, Ui.Muted);
    readonly TextBlock counter = Ui.Text("", 13, Ui.Muted, true);
    readonly StackPanel empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock emptyLabel = Ui.Text("", 16, Ui.Muted, true);
    readonly IntakeBox inbox;
    string category = All;
    bool busy;

    public Desk(LocalStore store)
    {
        this.store = store;
        var root = new DockPanel { Background = Ui.Paint(Ui.Paper) };
        var sidebar = new DockPanel { Width = 196, Background = Ui.Paint(Ui.Navy) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal };
        brand.Children.Add(Ui.Box(Ui.Icon("\uE72E", 18, Ui.Navy), "#69DAC2", 9, new Thickness(10)));
        Ui.Put(brand, Ui.Text("私密资料库", 18, "#FFFFFF", true), Dock.Left, 10);
        Ui.Put(sidebar, brand, Dock.Top, 20, 24, 6, 24);
        Ui.Put(sidebar, NavButton("\uE72E", "锁定并关闭", window.Close, false, ""), Dock.Bottom, 12, 0, 12, 18);
        Ui.Put(sidebar, NavButton("\uE896", "加密备份", Backup, false, ""), Dock.Bottom, 12, 0, 12, 2);
        Ui.Put(sidebar, Ui.Scroll(nav), Dock.Left, 12, 0, 12);
        Ui.Put(root, sidebar, Dock.Left);

        var main = new DockPanel { Margin = new Thickness(25, 25, 25, 15) };
        var top = new DockPanel();
        Ui.Put(top, Ui.Button("＋  手动新增", () => Edit(null)), Dock.Right, 12);
        var searchBox = new Grid();
        searchBox.Children.Add(search);
        var placeholder = Ui.Text("搜索名称或类型", 13, Ui.Muted);
        placeholder.IsHitTestVisible = false;
        Ui.Put(searchBox, placeholder, Dock.Left, 36);
        var icon = Ui.Icon("\uE721", 15, Ui.Muted);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.IsHitTestVisible = false;
        Ui.Put(searchBox, icon, Dock.Left, 12);
        search.TextChanged += (s,e) => {
            placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            RefreshList();
        };
        Ui.Put(top, searchBox, Dock.Right);
        top.Children.Add(heading);
        Ui.Put(main, top, Dock.Top, 0, 0, 0, 21);
        inbox = new IntakeBox(window, status, Import);
        Ui.Put(main, inbox.View, Dock.Top, 0, 0, 0, 19);
        Ui.Put(main, status, Dock.Bottom, 0, 12, 0, 0);
        var table = new DockPanel();
        var labels = new DockPanel();
        Ui.Put(labels, Ui.Text("双击资料查看详情", 12, Ui.Muted), Dock.Right);
        labels.Children.Add(counter);
        Ui.Put(table, labels, Dock.Top, 14, 10, 14, 10);
        Ui.Put(table, new Border { Background = Ui.Paint(Ui.Line), Height = 1 }, Dock.Top, 10, 0, 10);
        var content = new Grid();
        content.Children.Add(list);
        empty.Children.Add(Ui.Icon("\uE8B7", 32, "#82A9A8"));
        emptyLabel.HorizontalAlignment = HorizontalAlignment.Center;
        Ui.Put(empty, emptyLabel, Dock.Top, 0, 13);
        var tip = Ui.Text("复制多条资料，按 Ctrl + V 一起整理", 13, Ui.Muted);
        tip.HorizontalAlignment = HorizontalAlignment.Center;
        Ui.Put(empty, tip, Dock.Top, 0, 7);
        content.Children.Add(empty);
        table.Children.Add(content);
        var card = Ui.Box(table, "#FFFFFF", 12, new Thickness(6));
        card.BorderBrush = Ui.Paint(Ui.Line);
        card.BorderThickness = new Thickness(1);
        main.Children.Add(card);
        root.Children.Add(main);
        window.Content = root;
        window.AllowDrop = true;
        window.PreviewDragOver += Drag;
        window.PreviewDrop += Drop;
        window.DragLeave += (s,e) => inbox.SetHighlight(false);
        window.PreviewKeyDown += (s,e) => {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.V && !(Keyboard.FocusedElement is TextBox) && !(Keyboard.FocusedElement is PasswordBox))
            { e.Handled = true; inbox.Paste(); }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter)
            { e.Handled = true; inbox.Recognize(); }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            { e.Handled = true; search.Focus(); search.SelectAll(); }
            if (e.Key == Key.Enter && list.IsKeyboardFocusWithin && list.SelectedItem != null)
            { e.Handled = true; Edit((Item)((ListBoxItem)list.SelectedItem).Tag); }
        };
        window.Closed += (s,e) => { inbox.Clear(); copy.Clear(); };
        Refresh("仅在本机识别和保存");
    }

    static Button NavButton(string icon, string text, Action action, bool selected, string count)
    {
        var button = Ui.Button("", action);
        var line = new DockPanel();
        var fg = selected ? "#FFFFFF" : "#D0E1EA";
        Ui.Put(line, Ui.Icon(icon, 16, selected ? "#75E6CB" : "#A8C2CF"), Dock.Left, 0, 0, 12);
        Ui.Put(line, Ui.Text(count, 12, selected ? "#B5F1E5" : "#A8C2CF"), Dock.Right);
        line.Children.Add(Ui.Text(text, 14, fg, selected));
        button.Content = line;
        button.Height = 39;
        button.Padding = new Thickness(13, 0, 13, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Background = selected ? Ui.Paint("#245155") : Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
        return button;
    }

    void Refresh(string message)
    {
        status.Text = message;
        nav.Children.Clear();
        foreach (string type in new[] { All }.Concat(Types.Keys))
        {
            int n = type == All ? store.Rows.Count : store.Rows.Count(it => it.Type == type);
            var button = NavButton(glyphs[type], type, () => {
                category = type;
                search.Clear();
                Refresh("仅在本机识别和保存");
            }, type == category, n.ToString());
            Ui.Put(nav, button, Dock.Top, 0, 0, 0, 2);
            if (type == All) Ui.Put(nav, Ui.Text("分类", 12, "#9AB5C4"), Dock.Top, 13, 14, 0, 8);
        }
        heading.Text = category;
        RefreshList();
    }

    void RefreshList()
    {
        list.Items.Clear();
        foreach (var row in store.Rows.AsEnumerable().Reverse())
        {
            if (category != All && row.Type != category) continue;
            if (row.ToString().IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
            var item = new ListBoxItem { Tag = row };
            var line = new DockPanel();
            Ui.Put(line, Ui.Box(Ui.Icon(glyphs[row.Type], 16, Ui.Teal), Ui.Pale, 7, new Thickness(9)), Dock.Left, 12, 11, 13, 11);
            var open = Ui.Button("查看", () => Edit(row));
            open.Padding = new Thickness(13, 4, 13, 4);
            open.FontSize = 13;
            Ui.Put(line, open, Dock.Right, 8, 0, 12);
            var kind = Ui.Text(row.Type, 13, Ui.Muted);
            kind.Width = 90;
            Ui.Put(line, kind, Dock.Right, 16);
            line.Children.Add(Ui.Text(row.Title, 15, Ui.Ink, true));
            item.Content = line;
            item.MouseDoubleClick += (s,e) => { e.Handled = true; Edit(row); };
            list.Items.Add(item);
        }
        emptyLabel.Text = search.Text.Length > 0 ? "没有匹配的资料" : "这里还没有资料";
        empty.Visibility = list.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        counter.Text = "共 " + list.Items.Count + " 条";
    }

    void Drag(object sender, DragEventArgs e)
    {
        e.Handled = true;
        bool valid = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText)
            || e.Data.GetDataPresent(DataFormats.Bitmap);
        e.Effects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        inbox.SetHighlight(valid);
    }

    void Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        inbox.SetHighlight(false);
        inbox.ReadData(e.Data);
    }

    async void Import(Func<List<SmartRecord>> read)
    {
        if (busy) return;
        busy = true;
        window.IsEnabled = false;
        status.Text = "正在本机识别…";
        List<SmartRecord> batch = null;
        try { batch = await Task.Run(read); }
        catch (InputProblem problem) { Ui.Error(window, problem.Message); }
        catch (Exception) { Ui.Error(window, "无法识别这批资料，请检查文件编码、内容及读取权限。"); }
        finally
        {
            busy = false;
            window.IsEnabled = true;
            status.Text = inbox.HasDraft ? "暂存内容已保留，可修改后重新识别。" : "仅在本机识别和保存";
        }
        if (!window.IsVisible || batch == null) return;
        var review = new Editor(window, store, copy, batch, null, null);
        if (review.Show())
        {
            inbox.Clear();
            category = All;
            search.Clear();
            Refresh(review.Result);
        }
        else if (inbox.HasDraft) status.Text = "暂存内容已保留，可继续添加或点击「清空」。";
    }

    void Edit(Item row)
    {
        var editor = new Editor(window, store, copy, null, row, category == All ? "网站后台" : category);
        if (editor.Show())
        {
            if (row == null) { category = All; search.Clear(); }
            Refresh(editor.Result);
        }
    }

    void Backup()
    {
        var dialog = new SaveFileDialog { Filter = "加密资料库|*.lv", FileName = "私密资料备份-" + DateTime.Now.ToString("yyyyMMdd") + ".lv" };
        if (dialog.ShowDialog(window) != true) return;
        try
        {
            Vault.Write(dialog.FileName, File.ReadAllBytes(store.FileName));
            status.Text = "已保存加密备份";
        }
        catch (Exception) { Ui.Error(window, "备份失败，请检查保存位置和写入权限。"); }
    }

    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Ui.Init();
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalVaultDesk");
        try
        {
            using (var store = new LocalStore(folder))
            {
                if (new Unlock(store).Show())
                {
                    var desk = new Desk(store);
                    app.MainWindow = desk.window;
                    app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                    app.Run(desk.window);
                }
            }
        }
        catch (IOException) { MessageBox.Show("请检查资料库是否已打开或目录是否可写。", "私密资料库"); }
        catch (UnauthorizedAccessException) { MessageBox.Show("请检查本地资料库的访问权限。", "私密资料库"); }
    }
}
