using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

public class InputProblem : Exception
{
    public InputProblem(string message) : base(message) { }
}

public static class Intake
{
    public const int Limit = 256 * 1024;
    public const int MaxRows = 300;
    const string Images = "*.jpg;*.jpeg;*.png;*.bmp;*.heic;*.heif";
    const string Sheets = "*.xls;*.xlsx";
    const string TextFiles = "*.txt;*.csv;*.tsv;*.md";
    public const string ImageFilter = "卡片图片|" + Images;
    public const string FileFilter = "所有支持的资料|" + Sheets + ";" + Images + ";" + TextFiles +
        "|银行卡照片|" + Images + "|Excel 工作簿|" + Sheets + "|文本与分隔值文件|" + TextFiles;
    static readonly string[] Extensions = { ".txt", ".csv", ".tsv", ".md" };

    static Intake()
    {
        AppDomain.CurrentDomain.AssemblyResolve += WorkbookImport.ResolveLibrary;
    }

    internal static bool IsPicture(string path)
    {
        return Images.Split(';').Contains("*" + Path.GetExtension(path).ToLowerInvariant());
    }

    public static List<SmartRecord> FromFiles(string[] paths)
    {
        if (paths.Length > 32) throw new InputProblem("每次最多选择 32 个文件。");
        var batch = new List<SmartRecord>();
        long remaining = 16 * 1024 * 1024;
        int textRemaining = Limit;
        foreach (var path in paths)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            bool workbook = extension == ".xls" || extension == ".xlsx";
            bool photo = IsPicture(path);
            if (!photo && !workbook && !Extensions.Contains(extension))
                throw new InputProblem("请选择银行卡照片、Excel 工作簿或 TXT、CSV、TSV、Markdown 文件。");
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length > remaining) throw new InputProblem("每批文件合计最多 16 MB，请分批导入。");
                remaining -= stream.Length;
                if (photo)
                    batch.AddRange(FromPhoto(CardPhoto.Decode(stream)));
                else if (workbook)
                    batch.AddRange(Prepare(WorkbookImport.Read(stream)));
                else
                {
                    if (stream.Length > textRemaining) throw new InputProblem("文本文件总大小最多 256 KB，请分批导入。");
                    textRemaining -= (int)stream.Length;
                    batch.AddRange(FromText(ReadText(stream)));
                }
            }
            if (batch.Count > MaxRows) throw new InputProblem("一次最多收纳 300 条，请分批导入。");
        }
        return batch;
    }

    public static List<SmartRecord> FromPhoto(BitmapSource photo)
    {
        return Prepare(new List<SmartRecord> { CardPhoto.Recognize(photo) });
    }

    internal static List<SmartRecord> FromDraft(string text, string[] documents, BitmapSource[] pictures, bool pair)
    {
        var results = new List<SmartRecord>();
        if (!String.IsNullOrWhiteSpace(text)) results.AddRange(FromText(text));
        if (documents.Length > 0) results.AddRange(FromFiles(documents));
        if (pair && pictures.Length == 2)
            results.AddRange(Prepare(new List<SmartRecord> { CardPhoto.RecognizePair(pictures[0], pictures[1]) }));
        else
            foreach (var image in pictures) results.AddRange(FromPhoto(image));
        if (results.Count > MaxRows) throw new InputProblem("一次最多收纳 300 条，请分批导入。");
        return results;
    }

    static string ReadText(Stream stream)
    {
        byte[] bytes;
        using (var reader = new BinaryReader(stream)) bytes = reader.ReadBytes((int)stream.Length);
        try
        {
            using (var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true))
                return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback).GetString(bytes);
        }
    }

    public static List<SmartRecord> FromText(string input)
    {
        if (String.IsNullOrWhiteSpace(input)) throw new InputProblem("没有读到文字。请复制资料或选择文本文件。");
        if (input.Length > Limit || input.Count(c => c == '\n' || c == '\r') > 6000)
            throw new InputProblem("内容太长，请分成几次导入。");
        if (input.Any(c => Char.IsControl(c) && c != '\t' && c != '\r' && c != '\n'))
            throw new InputProblem("文件中有无法识别的字符，请转为 UTF-8 文本后重试。");

        string text = input.TrimStart('\uFEFF');
        return Prepare(SmartTable.TryParse(text) ?? SmartParser.Parse(text));
    }

    static List<SmartRecord> Prepare(List<SmartRecord> records)
    {
        if (records.Count == 0) throw new InputProblem("没有可收纳的文字。");
        if (records.Count > MaxRows) throw new InputProblem("一次最多收纳 300 条，请分批导入。");
        string added = Today();
        foreach (var record in records)
        {
            record.Title = SuggestTitle(record);
            AddDate(record.Type, record.Values, added);
            if (record.Type == "虚拟卡" || record.Type == "信用卡" || record.Type == "银行卡")
            {
                record.NeedsReview = true;
                if (record.Reason == "已按字段识别" || record.Reason == "请确认识别出的字段和内容")
                    record.Reason = "请核对卡号和其他字段。";
                if (record.Photo != null && record.Type == "信用卡")
                {
                    var missing = new List<string>();
                    if (String.IsNullOrWhiteSpace(record.Values[2])) missing.Add("卡号");
                    if (String.IsNullOrWhiteSpace(record.Values[3])) missing.Add("有效期");
                    if (!record.CodeConflict && record.Values[4] == "" && !record.Reason.Contains("安全码")) missing.Add("安全码");
                    if (missing.Count > 0)
                        record.Reason += " " + String.Join("、", missing) + "未能确认，可对照照片补填。";
                }
            }
        }
        return records;
    }

    static string SuggestTitle(SmartRecord record)
    {
        string title = record.Title ?? "";
        var values = record.Values;
        var labels = Desk.Types[record.Type];
        bool unsafeTitle = title.Length > 80 || title.Contains("\n") || title.Contains("\r") ||
            Regex.IsMatch(title, @"(?:\d[ -]?){12,}|(?i:密码|安全码|password|cvv|cvc)\s*[:：=]");
        for (int i = 0; i < labels.Length; i++)
        {
            if ((labels[i] == "密码" || labels[i] == "安全码" || labels[i].Contains("卡号")) &&
                values[i].Length > 0 && title.Contains(values[i])) unsafeTitle = true;
        }
        if (unsafeTitle)
        {
            int index = Array.IndexOf(labels, "备注");
            values[index] = "原名称　" + title + (values[index].Length == 0 ? "" : "\r\n" + values[index]);
            record.NeedsReview = true;
            record.Reason = "原名称可能含有敏感信息，已移入备注。";
        }
        else if (!String.IsNullOrWhiteSpace(title) && title != record.Type)
        {
            if (record.Type != "电子邮箱") return title;
            // A service prefix such as "谷歌" in "谷歌邮箱" is not a custom title.
            if (title != values[0] && !Regex.IsMatch(title.Trim(),
                @"^(?i:邮箱|(?:苹果|谷歌|icloud|gmail|google|apple|qq)(?:邮箱)?)$"))
                return title;
        }

        if (record.Type == "电子邮箱") return EmailTitle(values[0]);
        if (record.Type == "网站后台")
        {
            Uri uri;
            if (Uri.TryCreate(values[0], UriKind.Absolute, out uri) &&
                (uri.Scheme == "http" || uri.Scheme == "https") && uri.Host.Length <= 70)
                return uri.Host;
        }
        if (record.Type == "电话" || record.Type == "QQ" || record.Type == "虚拟卡" || record.Type == "信用卡" || record.Type == "银行卡")
        {
            string digits = new string(values[record.Type.EndsWith("卡") ? 2 : 0].Where(Char.IsDigit).ToArray());
            if (digits.Length > 4) return record.Type + " · 尾号 " + digits.Substring(digits.Length - 4);
        }
        if ((record.Type == "GitHub" || record.Type == "微信") &&
            Regex.IsMatch(values[0], @"^[\w.@+\-]{3,64}$"))
            return record.Type + " · " + values[0].Substring(0, 2) + "•••" + values[0].Substring(values[0].Length - 1);
        return record.Type;
    }

    public static string EmailTitle(string address)
    {
        string email = address.Trim();
        int at = email.IndexOf('@');
        if (at <= 0 || at != email.LastIndexOf('@')) return "电子邮箱";
        string local = email.Substring(0, at);
        string domain = email.Substring(at + 1).ToLowerInvariant();
        switch (domain)
        {
            case "icloud.com": case "me.com": case "mac.com": return "苹果邮箱";
            case "gmail.com": case "googlemail.com": return "谷歌邮箱";
            case "qq.com": case "vip.qq.com":
                return Regex.IsMatch(local, @"^[0-9]{1,12}$") ? local + "邮箱" : "QQ邮箱";
            case "foxmail.com": return "Foxmail邮箱";
            case "outlook.com": case "outlook.cn": return "Outlook邮箱";
            case "hotmail.com": return "Hotmail邮箱";
            case "163.com": case "126.com": case "yeah.net": return domain.Split('.')[0] + "邮箱";
            default:
                return domain.Length <= 64 && Regex.IsMatch(domain, @"^[a-z0-9.-]+\.[a-z]{2,}$")
                    ? domain + "邮箱" : "电子邮箱";
        }
    }

    // Only replace the exact mask generated by the previous release.
    public static void UpdateLegacyTitle(Item item)
    {
        if (item.Type != "电子邮箱") return;
        string address = item.Values[0];
        if (address.Length >= 3 && item.Title == "电子邮箱 · " + address.Substring(0, 2) + "•••" + address.Last())
            item.Title = EmailTitle(address);
    }

    static readonly Regex DatePrefix = new Regex(@"^添加日期：[0-9]{4}-[0-9]{2}-[0-9]{2}(?=\r?\n|\z)");

    public static string Today()
    {
        return "添加日期：" + DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static void AddDate(string type, string[] values, string date)
    {
        int index = Array.IndexOf(Desk.Types[type], "备注");
        string notes = values[index];
        if (!DatePrefix.IsMatch(notes))
            values[index] = notes.Length == 0 ? date : date + Environment.NewLine + notes;
    }

    public static string DateLine(string notes)
    {
        return DatePrefix.Match(notes).Value;
    }

    static string WithoutDate(string notes)
    {
        int offset = DateLine(notes).Length;
        if (offset == 0 || offset == notes.Length) return notes.Substring(offset);
        return notes.Substring(offset + (notes[offset] == '\r' ? 2 : 1));
    }

    public static bool Same(Item a, Item b)
    {
        if (a.Type != b.Type || a.Title != b.Title) return false;
        string[] labels = Desk.Types[a.Type];
        for (int i = 0; i < labels.Length; i++)
        {
            if (a.Values[i] == b.Values[i]) continue;
            if (labels[i] != "备注" || WithoutDate(a.Values[i]) != WithoutDate(b.Values[i])) return false;
        }
        return true;
    }

    // Changing the suggested category must not discard fields with no equivalent.
    public static Item ChangeType(Item old, string type)
    {
        var labels = Desk.Types[type];
        var values = Enumerable.Repeat("", labels.Length).ToArray();
        var leftover = new List<string>();
        for (int i = 0; i < old.Values.Length; i++)
        {
            if (String.IsNullOrEmpty(old.Values[i])) continue;
            string label = Desk.Types[old.Type][i];
            int target = Array.IndexOf(labels, label);
            if (target < 0)
            {
                string[] group = Aliases.FirstOrDefault(g => g.Contains(label));
                if (group != null) target = Array.FindIndex(labels, group.Contains);
            }
            if (target < 0 || values[target] != "") leftover.Add(label + "　" + old.Values[i]);
            else values[target] = old.Values[i];
        }
        if (leftover.Count > 0)
        {
            int index = Array.IndexOf(labels, type == "自定义" ? "内容" : "备注");
            if (values[index] != "") leftover.Insert(0, values[index]);
            values[index] = String.Join("\r\n", leftover);
        }
        return new Item { Type = type, Title = old.Title == old.Type ? type : old.Title, Values = values };
    }

    static readonly string[][] Aliases = {
        new[] { "银行名称", "发卡行" }, new[] { "银行卡号", "信用卡账号／卡号", "卡号" },
        new[] { "电话号码", "绑定手机" }, new[] { "账号", "用户名", "QQ号", "微信号", "电子邮箱" }
    };
}
