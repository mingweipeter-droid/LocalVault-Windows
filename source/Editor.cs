using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed class Editor
{
    internal sealed class Draft
    {
        internal Item Row;
        internal SmartRecord Origin;
        internal CheckBox Selected;
        internal TextBlock Caption, Detail;
    }

    internal readonly Window window;
    readonly LocalStore store;
    readonly TimedCopy copy;
    readonly Item original;
    readonly bool batch;
    readonly List<Draft> drafts = new List<Draft>();
    readonly ListBox list = new ListBox();
    readonly TextBlock info = Ui.Text("", 13, Ui.Muted);
    readonly TextBlock reason = Ui.Text("", 13, Ui.Muted);
    readonly TextBlock notice = Ui.Text("", 13, Ui.Muted);
    readonly ComboBox category = new ComboBox { ItemsSource = Desk.Types.Keys, MinHeight = 36, Padding = new Thickness(9,6,8,6) };
    readonly TextBox title = new TextBox { IsUndoEnabled = false };
    readonly StackPanel fields = new StackPanel();
    readonly CheckBox visible = new CheckBox { Content = "显示敏感字段" };
    readonly Button save;
    readonly ScrollViewer page;
    Draft active;
    bool loading;
    public string Result { get; private set; }

    public Editor(Window owner, LocalStore store, TimedCopy copy, List<SmartRecord> records, Item old, string defaultType)
    {
        this.store = store;
        this.copy = copy;
        original = old;
        batch = records != null;
        string caption = batch ? "确认收纳" : old == null ? "手动新增" : "查看与编辑";
        window = Ui.Window(caption, batch ? 942 : 640, 706, batch ? 814 : 540, 478);
        window.Owner = owner;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.Background = Brushes.White;
        var root = new DockPanel { Background = Brushes.White };
        var header = new DockPanel();
        Ui.Put(header, Ui.Text(caption, 22, Ui.Ink, true), Dock.Left, 0, 0, 20);
        info.Text = batch ? "已识别 " + records.Count + " 条，勾选要保存的资料" : "";
        header.Children.Add(info);
        Ui.Put(root, header, Dock.Top, 24, 20, 24, 17);
        Ui.Put(root, new Border { Height = 1, Background = Ui.Paint(Ui.Line) }, Dock.Top);
        var footer = new DockPanel();
        save = Ui.Button("保存", Save, true);
        save.MinWidth = 106;
        Ui.Put(footer, save, Dock.Right, 10);
        Ui.Put(footer, Ui.Button("取消", window.Close), Dock.Right);
        if (old != null)
        {
            var remove = Ui.Button("删除资料", Delete);
            remove.Foreground = Ui.Paint(Ui.Red);
            Ui.Put(footer, remove, Dock.Left, 0, 0, 14);
        }
        footer.Children.Add(notice);
        Ui.Put(root, footer, Dock.Bottom, 24, 14, 24, 15);
        Ui.Put(root, new Border { Height = 1, Background = Ui.Paint(Ui.Line) }, Dock.Bottom);

        if (batch)
        {
            var left = new DockPanel { Width = 247, Background = Ui.Paint(Ui.Paper) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Ui.Button("全选", () => SelectAll(true)));
            Ui.Put(actions, Ui.Button("清空选择", () => SelectAll(false)), Dock.Left, 9);
            Ui.Put(left, actions, Dock.Top, 15, 14, 10, 10);
            Ui.Put(left, list, Dock.Left, 8, 0, 8, 8);
            Ui.Put(root, left, Dock.Left);
            foreach (var record in records)
            {
                var row = new Item { Type = record.Type, Title = record.Title, Values = (string[])record.Values.Clone() };
                bool repeated = store.Rows.Any(i => Intake.Same(i, row)) || drafts.Any(d => Intake.Same(d.Row, row));
                var draft = new Draft { Row = row, Origin = record, Selected = new CheckBox { IsChecked = !repeated },
                    Caption = Ui.Text(row.Title, 14, Ui.Ink, true), Detail = Ui.Text("", 12, Ui.Muted) };
                drafts.Add(draft);
                var line = new DockPanel();
                Ui.Put(line, draft.Selected, Dock.Left, 12, 0, 8);
                var labels = new StackPanel();
                labels.Children.Add(draft.Caption);
                Ui.Put(labels, draft.Detail, Dock.Top, 0, 4);
                Ui.Put(line, labels, Dock.Left, 0, 10, 5, 10);
                list.Items.Add(new ListBoxItem { Content = line, Tag = draft });
                draft.Selected.Click += (s,e) => UpdateSelection();
                Describe(draft, repeated);
            }
            list.SelectionChanged += (s,e) => {
                if (list.SelectedIndex >= 0) Load(drafts[list.SelectedIndex]);
            };
        }
        else
        {
            Item row = old == null
                ? new Item { Title = "", Type = defaultType, Values = Enumerable.Repeat("", Desk.Types[defaultType].Length).ToArray() }
                : new Item { Title = old.Title, Type = old.Type, Values = (string[])old.Values.Clone() };
            if (old == null) Intake.AddDate(row.Type, row.Values, Intake.Today());
            drafts.Add(new Draft { Row = row });
        }
        var form = new StackPanel { Margin = new Thickness(23, 18, 24, 20) };
        reason.TextWrapping = TextWrapping.Wrap;
        if (batch) Ui.Put(form, reason, Dock.Top, 0, 0, 0, 16);
        var picker = new DockPanel();
        Ui.Put(picker, visible, Dock.Right, 13);
        picker.Children.Add(category);
        form.Children.Add(Line("类型", picker));
        form.Children.Add(Line("名称", title));
        form.Children.Add(fields);
        page = Ui.Scroll(form);
        root.Children.Add(page);
        window.Content = root;
        title.TextChanged += (s,e) => {
            if (loading || active == null) return;
            active.Row.Title = title.Text;
            if (batch) active.Caption.Text = title.Text;
        };
        category.SelectionChanged += (s,e) => {
            if (loading || active == null || category.SelectedItem == null) return;
            active.Row = Intake.ChangeType(active.Row, (string)category.SelectedItem);
            Load(active);
            if (batch)
            {
                Describe(active, false);
                reason.Text = "已更改分类，无法对应的字段保留在内容或备注中。";
            }
        };
        visible.Click += (s,e) => BuildFields();
        if (batch)
        {
            list.SelectedIndex = 0;
            UpdateSelection();
        }
        else Load(drafts[0]);
    }

    static DockPanel Line(string label, UIElement input)
    {
        var line = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var name = Ui.Text(label, 13, Ui.Muted, true);
        name.Width = 127;
        name.TextWrapping = TextWrapping.Wrap;
        Ui.Put(line, name, Dock.Left, 0, 0, 5);
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        line.Children.Add(input);
        return line;
    }

    void SelectAll(bool select)
    {
        foreach (var draft in drafts) draft.Selected.IsChecked = select;
        UpdateSelection();
    }

    void UpdateSelection()
    {
        int n = drafts.Count(d => d.Selected.IsChecked == true);
        save.Content = "收纳 " + n + " 条";
        save.IsEnabled = n > 0;
        notice.Text = "完全相同的记录会自动跳过";
    }

    void Describe(Draft draft, bool duplicate)
    {
        bool check = draft.Origin.NeedsReview;
        draft.Caption.Text = draft.Row.Title;
        draft.Detail.Text = draft.Row.Type + (duplicate ? "  ·  重复" : check ? "  ·  待核对" : "");
        draft.Detail.Foreground = Ui.Paint(duplicate ? Ui.Muted : check ? Ui.Amber : Ui.Teal);
    }

    void Load(Draft draft)
    {
        loading = true;
        active = draft;
        visible.IsChecked = false;
        category.SelectedItem = draft.Row.Type;
        title.Text = draft.Row.Title;
        if (batch)
        {
            reason.Text = draft.Origin.Reason;
            reason.Foreground = Ui.Paint(draft.Origin.NeedsReview ? Ui.Amber : Ui.Teal);
        }
        BuildFields();
        page.ScrollToHome();
        loading = false;
    }

    void BuildFields()
    {
        fields.Children.Clear();
        Item row = active.Row;
        bool show = visible.IsChecked == true;
        string[] names = Desk.Types[row.Type];
        // Keep the previous 微信 file order while displaying notes last.
        foreach (int index in Enumerable.Range(0, names.Length).OrderBy(i => names[i] == "备注"))
        {
            string name = names[index];
            string value = row.Values[index];
            var input = new DockPanel();
            Action copyField = () => {
                notice.Text = copy.Copy(window, row.Values[index]) ? "已复制，约 30 秒后自动清除。" : "未复制，请检查字段或剪贴板。";
            };
            var button = Ui.Button("复制", copyField);
            button.Padding = new Thickness(11, 7, 11, 7);
            button.FontSize = 13;
            Ui.Put(input, button, Dock.Right, 8);
            bool multiline = name == "备注" || name == "内容" || value.Contains("\n") || value.Contains("\r");
            bool secret = name == "卡ID" || name.Contains("卡号") || name == "密码" || name == "安全码";
            string added = name == "备注" ? Intake.DateLine(value) : "";
            Control edit;
            if (!show && multiline && value.Length > 0 && value != added)
            {
                string prefix = added.Length == 0 ? "" : added + Environment.NewLine;
                edit = new TextBox { Text = prefix + "••••••••    勾选「显示敏感字段」查看", IsReadOnly = true,
                    Foreground = Ui.Paint(Ui.Muted), Background = Ui.Paint(Ui.Paper) };
            }
            else if (!show && secret)
            {
                var password = new PasswordBox { Password = value };
                password.PasswordChanged += (s,e) => row.Values[index] = password.Password;
                edit = password;
            }
            else
            {
                var text = new TextBox { Text = value, IsUndoEnabled = false, AcceptsReturn = multiline };
                if (multiline)
                {
                    text.Height = name == "内容" ? 126 : (added.Length > 0 && value == added ? 46 : 70);
                    text.VerticalContentAlignment = VerticalAlignment.Stretch;
                    text.TextWrapping = TextWrapping.Wrap;
                    text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                }
                text.TextChanged += (s,e) => {
                    if (row.Type == "电子邮箱" && name == "电子邮箱" &&
                        (String.IsNullOrWhiteSpace(row.Title) || row.Title == Intake.EmailTitle(row.Values[index])))
                        title.Text = Intake.EmailTitle(text.Text);
                    row.Values[index] = text.Text;
                };
                edit = text;
            }
            var masked = edit as TextBox;
            if (edit is PasswordBox || (masked != null && masked.IsReadOnly))
            {
                edit.ToolTip = "Ctrl+C 复制完整字段";
                edit.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
                    (s,e) => { e.Handled = true; copyField(); },
                    (s,e) => { e.CanExecute = true; e.Handled = true; }));
                if (masked != null)
                {
                    masked.ToolTip = "Ctrl+C 复制完整字段，Ctrl+V 替换内容";
                    masked.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,
                        (s,e) => {
                            e.Handled = true;
                            string incoming;
                            try { incoming = Clipboard.GetText(); }
                            catch (System.Runtime.InteropServices.ExternalException) {
                                Ui.Error(window, "剪贴板正忙，请重试。"); return;
                            }
                            if (incoming.Length == 0) return;
                            if (MessageBox.Show(window, "确定用剪贴板文字替换整个「" + name + "」字段吗？",
                                "粘贴", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                                != MessageBoxResult.Yes) return;
                            row.Values[index] = incoming;
                            BuildFields();
                        }, (s,e) => { e.CanExecute = true; e.Handled = true; }));
                }
            }
            System.Windows.Automation.AutomationProperties.SetName(edit, name);
            input.Children.Add(edit);
            fields.Children.Add(Line(name, input));
        }
        if (batch)
        {
            var origin = active.Origin;
            string photoLabel = origin.OtherPhoto == null ? "对照卡片照片（仅本次显示）" : "对照两面照片（仅本次显示）";
            var originalText = new Expander { Header = origin.Photo == null ? "查看这条原文" : photoLabel,
                Foreground = Ui.Paint(Ui.Teal), FontSize = 13 };
            originalText.Expanded += (s,e) => {
                if (origin.Photo == null)
                    originalText.Content = new TextBox { Text = origin.Source, IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap, MaxHeight = 155, Margin = new Thickness(0, 9, 0, 0),
                        VerticalContentAlignment = VerticalAlignment.Stretch, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                else originalText.Content = PhotoPreview(origin);
                originalText.UpdateLayout();
                originalText.BringIntoView();
            };
            originalText.Collapsed += (s,e) => originalText.Content = null;
            if (origin.Photo != null && (row.Type == "信用卡" || row.Type == "银行卡"))
            {
                // The photo and number should fit in the viewport together for comparison.
                originalText.Margin = new Thickness(0, 0, 0, 12);
                fields.Children.Insert(3, originalText);
            }
            else fields.Children.Add(originalText);
        }
    }

    static FrameworkElement PhotoPreview(SmartRecord origin)
    {
        var image = new Image { Source = origin.Photo, MaxHeight = 340, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 9, 0, 0) };
        if (origin.OtherPhoto == null) return image;
        var panel = new StackPanel();
        var sides = new StackPanel { Orientation = Orientation.Horizontal };
        var number = Ui.Button("正面 · 卡号与有效期", () => image.Source = origin.Photo);
        var other = Ui.Button("背面 · 安全码", () => image.Source = origin.OtherPhoto);
        number.IsEnabled = false;
        number.Click += (s,e) => { number.IsEnabled = false; other.IsEnabled = true; };
        other.Click += (s,e) => { number.IsEnabled = true; other.IsEnabled = false; };
        sides.Children.Add(number);
        Ui.Put(sides, other, Dock.Left, 8);
        Ui.Put(panel, sides, Dock.Top, 0, 9);
        panel.Children.Add(image);
        return panel;
    }

    void Save()
    {
        var next = new List<Item>(store.Rows);
        int saved = 0, skipped = 0;
        foreach (var draft in drafts)
        {
            if (batch && draft.Selected.IsChecked != true) continue;
            var row = draft.Row;
            row.Title = row.Title.Trim();
            if (String.IsNullOrEmpty(row.Title))
            {
                if (batch) list.SelectedIndex = drafts.IndexOf(draft);
                Ui.Error(window, "请填写资料名称。");
                title.Focus();
                return;
            }
            if (batch && draft.Origin.Photo != null && (row.Type == "信用卡" || row.Type == "银行卡")
                && String.IsNullOrWhiteSpace(row.Values[2]))
            {
                list.SelectedIndex = drafts.IndexOf(draft);
                Ui.Error(window, "请对照照片补全卡号，或取消勾选这条资料。");
                return;
            }
            if (batch && next.Any(item => Intake.Same(item, row))) { skipped++; continue; }
            if (original == null) next.Add(row);
            else next[next.IndexOf(original)] = row;
            saved++;
        }
        if (saved == 0) { Ui.Error(window, "所选资料已存在。可以更改内容或取消。"); return; }
        Commit(next, batch ? "已收纳 " + saved + " 条资料" + (skipped == 0 ? "" : "，跳过 " + skipped + " 条重复资料") : "已保存");
    }

    void Delete()
    {
        if (MessageBox.Show(window, "确定删除「" + original.Title + "」？", "删除资料",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        Commit(store.Rows.Where(item => item != original).ToList(), "已删除");
    }

    void Commit(List<Item> rows, string message)
    {
        try { store.Commit(rows); }
        catch (Exception)
        {
            Ui.Error(window, "保存失败，请检查磁盘空间、目录权限或资料库大小。");
            return;
        }
        Result = message;
        window.DialogResult = true;
    }

    public bool Show() { return window.ShowDialog() == true; }
}
