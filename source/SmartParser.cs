using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

public sealed class SmartRecord
{
    public string Type, Title, Source, Reason;
    public string[] Values;
    public bool NeedsReview;
    internal bool CodeConflict;
    internal System.Windows.Media.Imaging.BitmapSource Photo;
    internal System.Windows.Media.Imaging.BitmapSource OtherPhoto;
}

// Only inspect the text supplied by the user. Keep the source available until the
// preview is accepted, and fall back to the original text on ambiguous mappings.
public static class SmartParser
{
    private static readonly Dictionary<string, string> Labels = BuildLabels();
    private static readonly Regex Label = Pattern(
        @"(?:^(?<prefix>[\p{L}\d_\-（）()·. ]{0,32}?)|[\s,，;；、|]|(?<=\d)(?=有效期|安全码|cvv|cvc)|(?=(?:账号|帐号|密码)[:：]))" +
        @"(?<key>" + String.Join("|", Labels.Keys.OrderByDescending(s => s.Length).Select(Regex.Escape)) + ")" +
        @"(?=$|[\s:：=,，;；、|]|(?<=[\u4e00-\u9fff]|qq|cvv|cvc)\d|https?://)(?:[ \t]*[:：=])?");
    private static readonly Regex Email = Pattern(@"^[^\s@,，;；]+@[^\s@,，;；]+\.[^\s@,，;；]+$");
    private static readonly Regex BareAddress = Pattern(@"^[^\s@,，;；:：=]+@[\p{L}\d.-]+\.[\p{L}\d-]+$");
    private static readonly Regex Url = Pattern(@"^(?:https?://|www\.)\S+$");
    private static readonly Regex Phone = Pattern(@"^(?:\+?\d[\d() \-]{5,21}\d)$");
    private static readonly Regex NamedPhone = Pattern(
        @"^(?<name>[\p{L}_.-]{1,20})[\s:：]+(?<number>\+?\d[\d() \-]{5,21}\d)$");
    private static readonly Regex Card = Pattern(@"^(?:\d[ -]?){12,18}\d$");
    private static readonly Regex CreditLine = Pattern(
        @"^(?<card>(?:\d[ -]?){12,18}\d)\s+(?<expiry>\d{1,2}[/\-]\d{2,4})\s+(?<cvv>\d{3,4})$");
    private static readonly Regex Issuer = Pattern(@"^(?<bank>\p{L}{1,18}银行)\s+(?<number>\d.+)$");
    private static readonly Regex Columns = Pattern(@"^(\S+)\s+(\S+)(?:\s+(.+))?$");

    private static Regex Pattern(string expression)
    {
        return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }

    internal static bool IsMailAddress(string value)
    {
        return BareAddress.IsMatch(value.Trim());
    }

    internal static string NormalizeLabel(string key)
    {
        string name;
        return key != null && Labels.TryGetValue(key, out name) ? name : null;
    }

    private static Dictionary<string, string> BuildLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Action<string, string> add = (name, variants) =>
        {
            foreach (string alias in variants.Split('|')) labels.Add(alias, name);
        };
        add("名称", "名称|标题|姓名|联系人|网站名称|网站名|站点名称|title|name");
        add("管理地址", "网站后台管理地址|网站后台地址|后台管理地址|管理地址|登录网址|登录地址|后台网址|后台地址|网站地址|网站后台|管理后台|后台|网站|网址|地址|链接|url|website");
        add("账号", "登录账号|登录帐号|登录名|用户名|账号|帐号|账户|account|username|user|login");
        add("密码", "登录密码|登陆密码|邮箱密码|本身密码|微信密码|QQ密码|GitHub密码|密码|口令|password|passwd|pwd");
        add("备注", "备注|说明|补充|notes|note");
        add("用户名", "GitHub用户名|GitHub账号|GitHub帐号|GitHub账户|GitHub");
        add("电子邮箱", "电子邮箱|邮件地址|邮箱地址|电子邮件|绑定邮箱|邮箱账号|QQ邮箱|邮箱|email|e-mail|gmail|mail");
        add("QQ号", "QQ号码|QQ账号|QQ帐号|QQ号|QQ");
        add("微信号", "微信账号|微信帐号|微信号|微信|wechat|weixin|wx");
        add("绑定手机", "绑定手机号|绑定手机|绑定电话");
        add("电话号码", "联系电话|手机号码|电话号码|手机号|电话|手机|座机|tel|phone|mobile");
        add("银行名称", "银行名称|开户银行|开户行|发卡银行|发卡行|银行|bank");
        add("持卡人", "持卡人姓名|持卡人|户名|cardholder");
        add("银行卡号", "银行卡号码|银行卡账号|银行账号|银行卡号|银行卡|借记卡|储蓄卡|卡号|card number");
        add("信用卡账号／卡号", "信用卡账号／卡号|信用卡卡号|信用卡号码|信用卡账号|信用卡帐号|信用卡号|信用卡|credit card");
        add("有效期（月/年）", "有效期（月/年）|有效期|到期时间|到期日|expiry|exp");
        add("安全码", "信用卡安全码|安全码|验证码CVV|cvv2|cvc2|cvv|cvc");
        return labels;
    }

    private sealed class Part
    {
        public string Key, Text, Source, Prefix, Kind;
        public bool Review, NewLine;
    }

    private static string Category(string key)
    {
        switch (key)
        {
            case "用户名": return "GitHub";
            case "管理地址": return "网站后台";
            case "QQ号": return "QQ";
            case "微信号": case "绑定手机": return "微信";
            case "电话号码": return "电话";
            case "电子邮箱": return "电子邮箱";
            case "银行名称": case "持卡人": case "银行卡号": return "银行卡";
            case "信用卡账号／卡号": case "有效期（月/年）": case "安全码": return "信用卡";
            case "内容": return "自定义";
            default: return null;
        }
    }

    private static Match ContactNumber(string line)
    {
        var contact = NamedPhone.Match(line);
        if (!contact.Success) return null;
        string number = contact.Groups["number"].Value;
        return number.Contains("-") || Regex.IsMatch(number, @"^1[3-9]\d{9}$") ? contact : null;
    }

    private static Part Bare(string line)
    {
        var contact = ContactNumber(line);
        if (contact != null)
            return new Part { Key = "电话号码", Text = contact.Groups["number"].Value, Prefix = contact.Groups["name"].Value,
                Source = line, NewLine = true, Review = true };
        var first = Columns.Match(line);
        string head = first.Success ? first.Groups[1].Value : line;
        string key = "内容";
        if (Url.IsMatch(head)) key = "管理地址";
        else if (Email.IsMatch(head)) key = "电子邮箱";
        else if (CreditLine.IsMatch(line)) key = "信用卡账号／卡号";
        else if (Card.IsMatch(line)) key = "银行卡号";
        else if (Phone.IsMatch(line) && (line.Length == 11 || line.IndexOfAny(new[] { '+', '-', ' ' }) >= 0))
            key = "电话号码";
        return new Part { Key = key, Text = line, Source = line, NewLine = true,
            Review = key != "管理地址" && key != "电子邮箱" };
    }

    private static IEnumerable<Part> ReadLine(string line)
    {
        // An address can itself start with a label such as QQ followed by digits.
        if (BareAddress.IsMatch(line.TrimEnd()))
        {
            yield return new Part { Key = "电子邮箱", Text = line.TrimEnd(), Source = line, NewLine = true };
            yield break;
        }
        if (line.Length > 2 && line.Length < 30 && line.EndsWith("银行") && Regex.IsMatch(line, @"^\p{L}+$"))
        {
            yield return new Part { Key = "银行名称", Text = line, Source = line, NewLine = true };
            yield break;
        }
        // Do not mistake values like “user” and “password” in a pasted three-column
        // login for labels. Explicit separators and Chinese labels take precedence.
        var hits = new List<Match>();
        foreach (Match candidate in Label.Matches(line))
        {
            string word = candidate.Groups["key"].Value;
            bool explicitLabel = candidate.Value.IndexOfAny(new[] { ':', '：', '=' }) >= 0;
            Match prior = hits.LastOrDefault();
            if (prior != null && NormalizeLabel(prior.Groups["key"].Value) == "密码")
            {
                // Punctuation and words glued to a password are part of the secret.
                if (!explicitLabel || candidate.Index == candidate.Groups["key"].Index) continue;
            }
            if (candidate.Index != 0 && word[0] < 128 && !explicitLabel)
            {
                int priorEnd = prior == null ? 0 : prior.Index + prior.Length;
                if (candidate.Index + candidate.Length == line.Length ||
                    String.IsNullOrWhiteSpace(line.Substring(priorEnd, candidate.Index - priorEnd))) continue;
                if (hits.Count == 0 && Url.IsMatch(line.Substring(0, candidate.Index))) continue;
            }
            hits.Add(candidate);
        }
        if (hits.Count == 0)
        {
            yield return Bare(line);
            yield break;
        }

        // A URL or email can precede labelled fields without a label of its own.
        if (hits[0].Index > 0)
            yield return Bare(line.Substring(0, hits[0].Index).Trim());
        for (int i = 0; i < hits.Count; i++)
        {
            Match hit = hits[i];
            int end = i + 1 == hits.Count ? line.Length : hits[i + 1].Index;
            int start = hit.Index + hit.Length;
            string value = line.Substring(start, end - start).TrimStart(' ', '\t');
            string key = NormalizeLabel(hit.Groups["key"].Value);
            string prefix = hit.Groups["prefix"].Value.Trim();
            int sourceStart = hit.Index;
            if (Card.IsMatch(prefix))
            {
                sourceStart = hit.Groups["key"].Index;
                Part number = Bare(prefix);
                number.Source = line.Substring(0, sourceStart);
                yield return number;
                prefix = "";
            }
            if (hit.Groups["key"].Value == "地址" && !Url.IsMatch(value) && !value.Contains("."))
                key = "内容";
            if (i + 1 < hits.Count && (key != "密码" || value.EndsWith("，") || value.EndsWith("；")))
                value = value.TrimEnd(' ', '\t', '，', '；', ',', ';', '、', '|');
            if (key == "银行名称" && prefix != "" && hit.Groups["key"].Value == "银行" && value == "")
            {
                value = prefix + "银行";
                prefix = "";
            }
            if ((key == "银行卡号" || key == "信用卡账号／卡号") && value.EndsWith("银行"))
            {
                yield return new Part { Key = key, Text = "", Prefix = prefix,
                    Source = line.Substring(hit.Index, start - hit.Index), NewLine = hit.Index == 0 };
                yield return new Part { Key = "银行名称", Text = value, Source = line.Substring(start, end - start) };
                continue;
            }
            yield return new Part { Key = key, Text = value, Prefix = prefix,
                Source = line.Substring(sourceStart, end - sourceStart),
                NewLine = sourceStart == 0, Review = key == "密码" && value.TrimEnd() != value };
        }
    }

    private static bool Separate(string kind, HashSet<string> occupied, Part next)
    {
        if (next.Key == "名称" || !String.IsNullOrEmpty(next.Prefix)) return true;
        if (next.Key == "备注") return false;
        if (kind == "自定义") return next.Kind != "自定义";
        if (next.Kind == null) return false;
        if (kind == null) return false;
        if (kind == "GitHub" && next.Kind == "电子邮箱")
            return occupied.Contains(next.Key) || (next.NewLine && occupied.Contains("密码"));
        if (kind == "网站后台" && next.Kind == "电子邮箱")
            return occupied.Contains("账号") || occupied.Contains("密码") || occupied.Contains("电子邮箱");
        if (kind == "微信" && next.Kind == "电话" && !next.Source.TrimStart().StartsWith("电话"))
            return occupied.Contains("绑定手机") || occupied.Contains("电话号码");
        // A second number starts a new card, even if one is a debit card and the other is credit.
        if ((next.Key == "银行卡号" || next.Key == "信用卡账号／卡号") &&
            (occupied.Contains("银行卡号") || occupied.Contains("信用卡账号／卡号"))) return true;
        if (kind != next.Kind && !(IsCard(kind) && IsCard(next.Kind))) return true;
        return occupied.Contains(next.Key) && next.Text.Length > 0;
    }

    private static bool IsCard(string kind)
    {
        return kind == "银行卡" || kind == "信用卡";
    }

    // Three unlabelled lines may be a URL, username and password copied from a note.
    // Only use this positional guess for a complete block and require confirmation.
    private static bool IsLoginBlock(string[] lines, int row)
    {
        if (row + 2 >= lines.Length || !Url.IsMatch(lines[row])) return false;
        if (row + 3 < lines.Length && !String.IsNullOrWhiteSpace(lines[row + 3])) return false;
        string login = lines[row + 1];
        if (!Regex.IsMatch(login, @"^[\w.+@-]{1,128}$") || Label.IsMatch(login)) return false;
        string password = lines[row + 2];
        if (String.IsNullOrWhiteSpace(password) || password.Length > 16384) return false;
        return !Label.IsMatch(password) && !Url.IsMatch(password) && !Email.IsMatch(password);
    }

    private static bool IsBareMailPassword(string line)
    {
        // A password may contain spaces, punctuation, or only digits. Only exclude
        // clear record boundaries and labelled fields. The original line is saved.
        var columns = Columns.Match(line);
        string first = columns.Success ? columns.Groups[1].Value : line.TrimEnd();
        if (BareAddress.IsMatch(first) || Url.IsMatch(first) || ContactNumber(line) != null) return false;
        var label = Label.Match(line);
        if (!label.Success || label.Index > 0) return true;
        if (label.Value.IndexOfAny(new[] { ':', '：', '=' }) >= 0) return false;
        // An embedded word such as "Password" at the end of a token is literal.
        string word = label.Groups["key"].Value;
        if (word[0] < 128 && label.Groups["prefix"].Length > 0) return true;
        if (NormalizeLabel(word) == "密码" && label.Length == line.Length) return true;
        if (NormalizeLabel(word) == "QQ号" && label.Length < line.Length && Char.IsDigit(line[label.Length]))
            return !Regex.IsMatch(line.Substring(label.Length), @"^\d{5,12}($|[\s,，;；、|])");
        return false;
    }

    static List<SmartRecord> VirtualCards(string text)
    {
        const string start = @"^[ \t]*(?:卡 *ID|Card[ ]*ID)(?=[ \t:：=\r\n]|$)";
        if (!Regex.IsMatch(text, start, RegexOptions.Multiline | RegexOptions.IgnoreCase)) return null;
        var blocks = Regex.Split(text, "(?=" + start + ")", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var result = new List<SmartRecord>();
        var labels = Desk.Types["虚拟卡"];
        var aliases = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"卡ID","卡ID"},{"CardID","卡ID"},{"全名","持卡人"},{"CVV","安全码"},{"CVC","安全码"},
            {"有效期","有效期（月/年）"},{"州","州/省"},{"洲","州/省"},{"省","州/省"},
            {"地址1","地址第1行"},{"地址2","地址第2行"},{"邮编","邮政编码"}
        };
        foreach (var label in labels) aliases[label] = label;
        var field = new Regex(@"^(卡 *ID|Card *ID|有效期(?:[（(](?:MM/YY|月/年)[）)])?|全名|持卡人|卡号|CVV|CVC|安全码|状态|国家|地址第[12]行|地址[12]|城市|州/省|州|洲|省|邮政编码|邮编|备注)(?:[ \t]*[:：=][ \t]*|\s+|$)(.*)$", RegexOptions.IgnoreCase);
        foreach (string block in blocks)
        {
            if (String.IsNullOrWhiteSpace(block) || block.Trim()=="虚拟卡") continue;
            if (!Regex.IsMatch(block,start,RegexOptions.IgnoreCase)) { result.AddRange(Parse(block)); continue; }
            var values = Enumerable.Repeat("",labels.Length).ToArray();
            var notes = new List<string>();
            int pending = -1;
            foreach (string raw in block.Split('\r','\n'))
            {
                string line = raw.Trim();
                if (line.Length==0) continue;
                var m = field.Match(line);
                if (m.Success)
                {
                    string key = m.Groups[1].Value.Replace(" ","");
                    if (key.StartsWith("有效期")) key="有效期";
                    pending=Array.IndexOf(labels,aliases[key]);
                    line=m.Groups[2].Value.Trim();
                    if (line.Length==0) continue;
                }
                if (pending<0 || values[pending]!="") notes.Add(raw.Trim());
                else values[pending]=line;
                pending=-1;
            }
            if (notes.Count>0) values[12]=(values[12]+"\r\n"+String.Join("\r\n",notes)).Trim();
            result.Add(new SmartRecord {Type="虚拟卡",Title="虚拟卡",Source=block,Values=values,
                NeedsReview=true,Reason="请核对卡号、有效期、安全码和账单地址。未匹配的文字保留在备注中。"});
        }
        return result;
    }
    internal static string ProfileKey(string label)
    {
        switch (label.Trim().ToLowerInvariant()) {
            case "姓名": case "名字": case "全名": case "name": case "full name": return "姓名";
            case "电话": case "电话号码": case "手机": case "手机号": case "手机号码": case "phone": case "phone number": case "mobile": case "tel": return "电话号码";
            case "详细地址": case "地址": case "address": case "adress": return "详细地址";
            case "性别": case "gender": case "sex": return "性别";
            case "区/县": case "区县": case "区": case "县": case "county": case "district": return "区/县";
            case "街道": case "street": return "街道";
            case "完整地址": case "full address": return "完整地址";
            case "城市": case "city": return "城市";
            case "省份": case "州": case "省": case "州/省": case "state": case "province": return "州/省";
            case "邮编": case "邮政编码": case "zip": case "zipcode": case "zip code": case "postal code": return "邮政编码";
            case "国家": case "country": return "国家";
            case "备用邮箱": case "辅助邮箱": case "恢复邮箱": case "recovery email": return "备用邮箱";
            default: return null;
        }
    }

    internal static void ExpandAddress(string[] values)
    {
        var keys = Desk.Types["电子邮箱"];
        int index = Array.IndexOf(keys, "详细地址");
        var match = Regex.Match(values[index], @"(?i)^(.+?),\s*([^,]+),\s*([a-z]{2})\s+(\d{5}(?:-\d{4})?)\s*,\s*(USA|US|United States(?: of America)?)$");
        if (!match.Success) return;
        string[] names = { "详细地址", "城市", "州/省", "邮政编码", "国家" };
        for (int i = 1; i < names.Length; i++)
            if (values[Array.IndexOf(keys,names[i])] != "") return;
        for (int i = 0; i < names.Length; i++)
            values[Array.IndexOf(keys,names[i])] = match.Groups[i+1].Value.Trim();
    }

    public static List<SmartRecord> Parse(string text)
    {
        var records = new List<SmartRecord>();
        if (String.IsNullOrWhiteSpace(text)) return records;
        var virtualCards = VirtualCards(text); if (virtualCards != null) return virtualCards;
        var parts = new List<Part>();
        var occupied = new HashSet<string>();
        string kind = null;
        Action flush = () =>
        {
            if (parts.Count != 0) records.Add(Build(kind, parts));
            parts.Clear();
            occupied.Clear();
            kind = null;
        };
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int row = 0; row < lines.Length; row++)
        {
            string raw = lines[row];
            if (String.IsNullOrWhiteSpace(raw)) { flush(); continue; }
            if (raw.Length > 16384)
            {
                flush();
                records.Add(Fallback(raw, "单行过长，已保留原文"));
                continue;
            }
            string line = raw.TrimStart();
            if (kind == "电子邮箱")
            {
                var pair = Regex.Match(line, @"^([^:：=]{1,24})[:：=]\s*(.*)$");
                string key = pair.Success ? ProfileKey(pair.Groups[1].Value) : null;
                string value = pair.Groups[2].Value.Trim();
                string profileSource = raw;
                if (key == "完整地址" && value == "" && row + 1 < lines.Length)
                {
                    string next = lines[row+1].Trim();
                    if (next.Length > 0 && next.Length <= 16384 && !BareAddress.IsMatch(next) &&
                        !Url.IsMatch(next) && !Regex.IsMatch(next, @"^[^:：=]{1,32}[:：=]"))
                    {
                        value = next;
                        profileSource += Environment.NewLine + lines[++row];
                    }
                }
                if (pair.Groups[1].Value.Trim() == "邮箱" && BareAddress.IsMatch(value) &&
                    occupied.Contains("姓名") && occupied.Contains("电话号码") && !occupied.Contains("备用邮箱") &&
                    (row+1 == lines.Length || ProfileKey(Regex.Split(lines[row+1], "[:：=]")[0]) != null))
                    key = "备用邮箱";
                if (key == null && parts.Last().Key == "详细地址" && !Label.IsMatch(line) &&
                    Regex.IsMatch(line.Trim(), @"^[\p{L}.'’-]+(?: +[\p{L}.'’-]+){1,4}$"))
                { key = "姓名"; value = line.Trim(); }
                if (key != null && value.Length > 0)
                {
                    parts.Add(new Part { Key = key, Text = value, Source = profileSource, NewLine = true, Review = true });
                    occupied.Add(key);
                    continue;
                }
            }
            // A Microsoft login can use a third-party email address.
            var provider = Regex.Match(line, @"^(?i:micsoft|microsoft|微软|outlook)(?:\s*(?i:邮箱|账号|账户|account))?\s*(?:[:：=]\s*(.*))?$");
            if (provider.Success)
            {
                string login = provider.Groups[1].Value.Trim();
                string source = raw;
                if (login == "" && row + 1 < lines.Length && BareAddress.IsMatch(lines[row+1].Trim()))
                {
                    login = lines[++row].Trim();
                    source += Environment.NewLine + lines[row];
                }
                if (BareAddress.IsMatch(login))
                {
                    flush();
                    kind = "电子邮箱";
                    parts.Add(new Part { Key = kind, Text = login, Source = source, NewLine = true,
                        Prefix = "Outlook邮箱", Review = true });
                    occupied.Add(kind);
                    continue;
                }
            }
            if (kind == "电子邮箱" && !occupied.Contains("密码") && parts.Last().Key == "电子邮箱" &&
                Email.IsMatch(parts.Last().Text) && IsBareMailPassword(line))
            {
                parts.Add(new Part { Key = "密码", Text = raw, Source = raw, NewLine = true, Review = true });
                occupied.Add("密码");
                continue;
            }
            if (parts.Count == 0 && IsLoginBlock(lines, row))
            {
                parts.Add(Bare(line));
                parts.Add(new Part { Key = "账号", Text = lines[row + 1], Source = lines[row + 1], NewLine = true });
                parts.Add(new Part { Key = "密码", Text = lines[row + 2], Source = lines[row + 2], NewLine = true, Review = true });
                kind = "网站后台";
                flush();
                row += 2;
                continue;
            }
            foreach (Part part in ReadLine(line))
            {
                if (part.NewLine && raw.Length != line.Length)
                    part.Source = raw.Substring(0, raw.Length - line.Length) + part.Source;
                // A field label can stand alone with its value on the next line.
                if (part.Key == "内容" && parts.Count > 0 && parts.Last().Text == "")
                {
                    part.Key = parts.Last().Key;
                    part.Review = true;
                }
                if ((kind == null || kind == "电子邮箱") && part.Key == "账号" && BareAddress.IsMatch(part.Text.Trim()))
                {
                    part.Key = "电子邮箱";
                    part.Text = part.Text.Trim();
                    part.Review = true;
                }
                part.Kind = Category(part.Key);
                if (parts.Count != 0 && Separate(kind, occupied, part)) flush();
                if (part.Kind == "电子邮箱" && (kind == "网站后台" || kind == "GitHub" && part.NewLine))
                    part.Review = true;
                if (kind == null || part.Kind == "信用卡") kind = part.Kind;
                parts.Add(part);
                if (part.Text.Length > 0) occupied.Add(part.Key);
            }
        }
        flush();
        return records;
    }

    private static SmartRecord Fallback(string source, string reason)
    {
        return new SmartRecord { Type = "自定义", Title = "未分类资料",
            Values = new[] { source, "" }, Source = source, NeedsReview = true, Reason = reason };
    }

    private static string Translate(string type, string key)
    {
        if (key == "账号")
        {
            switch (type)
            {
                case "GitHub": return "用户名";
                case "QQ": return "QQ号";
                case "微信": return "微信号";
                case "电子邮箱": return "电子邮箱";
                case "银行卡": return "银行卡号";
                case "信用卡": return "信用卡账号／卡号";
            }
        }
        if (type == "信用卡" && key == "银行卡号") return "信用卡账号／卡号";
        if (type == "信用卡" && key == "银行名称") return "发卡行";
        if (type == "微信" && key == "电话号码") return "绑定手机";
        if (type == "网站后台" && key == "电子邮箱") return "账号";
        return key;
    }

    private static SmartRecord Build(string type, List<Part> parts)
    {
        string source = String.Concat(parts.Select((part, index) =>
            (index != 0 && part.NewLine ? Environment.NewLine : "") + part.Source));
        if (!parts[0].NewLine) source = source.TrimStart(' ', '\t', ',', ';', '，', '；', '、', '|');
        if (type == null && parts.Any(p => p.Key == "账号" && Email.IsMatch(p.Text)))
        {
            type = "电子邮箱";
            parts[0].Review = true;
        }
        if (type == null || type == "自定义")
            return Fallback(source, "未识别出明确的资料类型，已保留原文");
        var fields = Desk.Types[type].ToDictionary(key => key, key => "");
        var extraPasswords = new List<string>();
        string title = null;
        bool review = parts.Any(p => p.Review);
        foreach (Part part in parts)
        {
            string key = Translate(type, part.Key);
            string value = part.Text;
            if (!String.IsNullOrEmpty(part.Prefix))
            {
                if (IsCard(type) && part.Prefix.EndsWith("银行"))
                    fields[Translate(type, "银行名称")] = part.Prefix;
                else title = part.Prefix;
            }
            if (String.IsNullOrEmpty(value)) continue;
            if (key == "名称" && String.IsNullOrEmpty(title)) { title = value; continue; }
            if (type == "电子邮箱" && key == "密码" && fields["密码"] != "" &&
                part.Source.TrimStart().StartsWith("本身密码", StringComparison.Ordinal))
            {
                extraPasswords.Add("本身密码：" + value);
                continue;
            }
            if (!fields.ContainsKey(key) || fields[key] != "")
                return Fallback(source, "存在重复字段或额外内容，请核对原文");

            if (key == "银行卡号" || key == "信用卡账号／卡号")
            {
                var issuer = Issuer.Match(value);
                string bankField = Translate(type, "银行名称");
                if (issuer.Success && fields[bankField] == "")
                {
                    fields[bankField] = issuer.Groups["bank"].Value;
                    value = issuer.Groups["number"].Value;
                }
            }
            var card = CreditLine.Match(value);
            var columns = Columns.Match(value);
            if (key == "信用卡账号／卡号" && card.Success)
            {
                if (fields["有效期（月/年）"] != "" || fields["安全码"] != "")
                    return Fallback(source, "检测到重复的卡片信息，请核对");
                value = card.Groups["card"].Value;
                fields["有效期（月/年）"] = card.Groups["expiry"].Value;
                fields["安全码"] = card.Groups["cvv"].Value;
                review = true;
            }
            else if (columns.Success && key == "管理地址" && Url.IsMatch(columns.Groups[1].Value))
            {
                if (fields["账号"] != "" || fields["密码"] != "")
                    return Fallback(source, "存在多组登录信息，请核对");
                fields["账号"] = columns.Groups[2].Value;
                fields["密码"] = columns.Groups[3].Value;
                value = columns.Groups[1].Value;
                review = true;
            }
            else if (columns.Success && (key == "用户名" || key == "QQ号" ||
                key == "微信号" || (key == "电子邮箱" && type == "电子邮箱")))
            {
                if (fields["密码"] != "") return Fallback(source, "存在多组登录信息，请核对");
                fields["密码"] = value.Substring(columns.Groups[2].Index);
                value = columns.Groups[1].Value;
                review = true;
            }
            fields[key] = value;
        }
        if (fields.Values.All(String.IsNullOrWhiteSpace)) return Fallback(source, "缺少内容，请补充");
        if (type == "QQ" && !Regex.IsMatch(fields["QQ号"], @"^\d{5,12}$"))
            return Fallback(source, "未找到完整的 QQ 号");
        if (type == "GitHub" && !Regex.IsMatch(fields["用户名"], @"^[a-zA-Z0-9_\-]+$") &&
            !Email.IsMatch(fields["用户名"]) && !Email.IsMatch(fields["电子邮箱"]))
            return Fallback(source, "请检查 GitHub 用户名或邮箱");
        if (IsCard(type) && String.IsNullOrWhiteSpace(fields[Translate(type, "银行卡号")]))
            return Fallback(source, "未找到卡号，请核对原文");
        if (type == "电子邮箱" && !Email.IsMatch(fields["电子邮箱"])) review = true;
        if (type == "电话" && !Phone.IsMatch(fields["电话号码"])) review = true;
        if (IsCard(type) && !Card.IsMatch(fields[Translate(type, "银行卡号")])) review = true;
        if (type == "网站后台" && !Url.IsMatch(fields["管理地址"])) review = true;
        string reason = review ? "请确认识别出的字段和内容" : "已按字段识别";
        if (extraPasswords.Count > 0)
        {
            if (fields["备注"] != "") extraPasswords.Add(fields["备注"]);
            fields["备注"] = String.Join(Environment.NewLine, extraPasswords);
            review = true;
            reason = "检测到多个密码，第一项放在密码栏，本身密码保留在备注中，请核对。";
        }
        var resultValues = Desk.Types[type].Select(key => fields[key]).ToArray();
        if (type == "电子邮箱") ExpandAddress(resultValues);
        return new SmartRecord { Type = type, Title = title ?? type, Source = source,
            Values = resultValues, NeedsReview = review,
            Reason = reason };
    }
}
