using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;

public static class SmartTable
{
    // Normalize headers only. Cell values (including leading zeros and spaces) are literal.
    internal static string Header(string value)
    {
        string label = value.Trim();
        var profile = SmartParser.ProfileKey(label);
        if (profile != null) return profile;
        switch (label.ToLowerInvariant())
        {
            case "资料类型": case "类型": case "分类": case "类别": case "type": return "类型";
            case "姓名": return "名称";
            case "地址": return "管理地址";
            case "本身密码": return "本身密码";
            case "expiration": return "有效期（月/年）";
            default: return SmartParser.NormalizeLabel(label);
        }
    }

    internal static SmartRecord Review(string source, string reason = "表格字段不完整或含有其他列，已保留原文。")
    {
        return new SmartRecord {
            Type = "自定义", Title = "待核对的表格资料", NeedsReview = true,
            Reason = reason,
            Source = source, Values = new[] { source, "" }
        };
    }

    // Track physical lines to preserve quoted delimiters, embedded newlines and spaces in the preview.
    private static int NextRow(string body, int start, long lineCount)
    {
        if (lineCount <= 0) return body.Length;
        int pos = start;
        while (pos < body.Length && lineCount > 0)
        {
            char current = body[pos++];
            if (current != '\r' && current != '\n') continue;
            if (current == '\r' && pos < body.Length && body[pos] == '\n') pos++;
            lineCount--;
        }
        return pos;
    }

    public static List<SmartRecord> TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string body = text.TrimStart('\uFEFF', '\r', '\n');
        int end = body.IndexOfAny(new[] { '\n', '\r' });
        if (end < 0) return null;
        string first = body.Substring(0, end);
        string separator = first.Contains("\t") ? "\t" : ",";
        if (!first.Contains(separator)) return null;

        using (var reader = new TextFieldParser(new StringReader(body)))
        {
            reader.SetDelimiters(separator);
            reader.TrimWhiteSpace = false;
            reader.HasFieldsEnclosedInQuotes = true;
            string[] header;
            try { header = reader.ReadFields(); }
            catch (MalformedLineException) { return null; }
            if (header == null || reader.EndOfData) return null;
            string[] columns = header.Select(Header).ToArray();
            if (columns.Count(key => key != null) < 2) return null;

            var records = new List<SmartRecord>();
            int previewBudget = 1000000;
            int start = NextRow(body, 0, reader.LineNumber - 1);
            try
            {
                while (!reader.EndOfData)
                {
                    long line = reader.LineNumber;
                    string[] cells = reader.ReadFields();
                    int next = NextRow(body, start, reader.LineNumber - line);
                    string row = body.Substring(start, next - start).TrimEnd('\r', '\n');
                    start = next;
                    if (cells == null || cells.All(string.IsNullOrEmpty)) continue;
                    previewBudget -= first.Length + 2 + row.Length;
                    if (previewBudget < 0)
                        return new List<SmartRecord> { Review(text, "表头或记录过多，已保留原文。请分批导入。") };
                    records.Add(Classify(columns, cells, first + "\r\n" + row));
                }
            }
            catch (MalformedLineException)
            {
                // Broken quoting can merge multiple rows. Keep the entire table together.
                return new List<SmartRecord> { Review(text) };
            }
            return records.Count == 0 ? null : records;
        }
    }

    private static string Infer(Dictionary<string, string> fields)
    {
        if (fields.ContainsKey("类型"))
        {
            string label = fields["类型"].Trim();
            if (label == "网站") return "网站后台";
            if (label == "邮箱") return "电子邮箱";
            if (label == "手机号") return "电话";
            return Desk.Types.Keys.FirstOrDefault(t => t.Equals(label, StringComparison.OrdinalIgnoreCase));
        }
        if (fields.ContainsKey("管理地址")) return "网站后台";
        if (fields.ContainsKey("信用卡账号／卡号") || fields.ContainsKey("有效期（月/年）") || fields.ContainsKey("安全码")) return "信用卡";
        if (fields.ContainsKey("银行卡号")) return "银行卡";
        if (fields.ContainsKey("用户名")) return "GitHub";
        if (fields.ContainsKey("QQ号")) return "QQ";
        if (fields.ContainsKey("微信号")) return "微信";
        string name;
        if (fields.ContainsKey("账号") && fields.TryGetValue("名称", out name))
        {
            if (name.Equals("GitHub", StringComparison.OrdinalIgnoreCase)) return "GitHub";
            if (name.Equals("QQ", StringComparison.OrdinalIgnoreCase)) return "QQ";
            if (name == "微信") return "微信";
        }
        if (fields.ContainsKey("电子邮箱")) return "电子邮箱";
        string account;
        if (fields.TryGetValue("账号", out account) && SmartParser.IsMailAddress(account)) return "电子邮箱";
        if (fields.ContainsKey("电话号码")) return "电话";
        return null;
    }

    internal static SmartRecord Classify(string[] columns, string[] cells, string source)
    {
        if (cells.Length != columns.Length) return Review(source);
        var fields = new Dictionary<string, string>();
        for (int i = 0; i < columns.Length; i++)
        {
            if (cells[i].Length == 0) continue;
            if (columns[i] == null || fields.ContainsKey(columns[i])) return Review(source);
            string key = columns[i];
            if (!columns.Contains("电子邮箱") || columns.Contains("管理地址")) {
                if (key == "详细地址") key = "管理地址";
                if (key == "姓名") key = "名称";
            }
            if (fields.ContainsKey(key)) return Review(source);
            fields.Add(key, cells[i]);
        }
        string type = Infer(fields);
        if (type == null || type == "自定义") return Review(source);
        bool multiplePasswords = false;
        string secondary;
        if (type == "电子邮箱" && fields.TryGetValue("本身密码", out secondary))
        {
            fields.Remove("本身密码");
            if (!fields.ContainsKey("密码")) fields["密码"] = secondary;
            else if (fields["密码"] != secondary)
            {
                string note;
                fields["备注"] = "本身密码：" + secondary +
                    (fields.TryGetValue("备注", out note) ? Environment.NewLine + note : "");
                multiplePasswords = true;
            }
        }
        else if (fields.ContainsKey("本身密码") && !fields.ContainsKey("密码"))
        {
            fields["密码"] = fields["本身密码"];
            fields.Remove("本身密码");
        }
        string title;
        if (!fields.TryGetValue("名称", out title) || string.IsNullOrWhiteSpace(title)) title = type;
        fields.Remove("名称");
        fields.Remove("类型");

        string[] labels = Desk.Types[type];
        string[] values = Enumerable.Repeat("", labels.Length).ToArray();
        foreach (var pair in fields)
        {
            string label = pair.Key;
            if (label == "账号" && type != "网站后台" && type != "银行卡" && type != "信用卡") label = labels[0];
            if (label == "电子邮箱" && type == "网站后台") label = "账号";
            if (label == "电话号码" && type == "微信") label = "绑定手机";
            if (label == "银行名称" && type == "信用卡") label = "发卡行";
            if (label == "银行卡号" && type == "信用卡") label = "信用卡账号／卡号";
            int index = Array.IndexOf(labels, label);
            if (index < 0 || values[index].Length > 0) return Review(source);
            values[index] = pair.Value;
        }
        if (type == "电子邮箱") SmartParser.ExpandAddress(values);
        bool card = type == "银行卡" || type == "信用卡";
        int keyIndex = card ? 2 : 0;
        if (string.IsNullOrWhiteSpace(values[keyIndex])) return Review(source);
        string reason = card ? "请核对卡号和其他字段。" : "按表格列名识别";
        if (multiplePasswords) reason = "检测到多个密码，本身密码已保留在备注里，请核对。";
        return new SmartRecord {
            Type = type, Title = title, Values = values, Source = source,
            NeedsReview = card || multiplePasswords, Reason = reason
        };
    }
}
