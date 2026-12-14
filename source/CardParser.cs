using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

internal sealed class NoCardNumber : InputProblem
{
    internal NoCardNumber() : base("未读到完整卡号。请将卡片摆正，避开反光，拍清整行卡号后重试。") { }
}

internal static class CardParser
{
    static readonly Regex NumberRun = new Regex(@"[0-9]+(?:[ \t-]+[0-9]+)*");
    static readonly Regex Date = new Regex(
        @"(?<![0-9])(?<month>0[ \t]*[1-9]|1[ \t]*[0-2])[ \t]*[/.-][ \t]*(?:20)?(?<year>[0-9][ \t]*[0-9])(?![0-9])");
    static readonly Regex ExpiryLabel = new Regex(
        @"(?:有效期(?:至)?|到期(?:日)?|VALIDTHR(?:U|OUGH)|THRU|VALIDUNTIL|EXP(?:IRES|IRY|IRATION)?(?:DATE)?)[:：]?$");
    const string SecurityLabel =
        @"(?:C[ \t]*V[ \t]*[CVN](?:2(?=[ \t:：]|$)|[ \t]+2(?=[ \t]*:))?|安[ \t]*全[ \t]*[码碼]|SECURITY[ \t]*CODE)";
    static readonly Regex Code = new Regex(SecurityLabel + @"[ \t:：]*" +
        @"(?<code>[0-9](?:[ \t]*[0-9]){2,3})(?![ \t·•|/:.-]*[0-9])");
    static readonly Regex CodeLabel = new Regex(SecurityLabel + @":?$");
    static readonly Regex StripRun = new Regex(@"[0-9]+(?:[ \t·•|/:.-]+[0-9]+)*");
    static readonly Regex StripFormat = new Regex(@"^[0-9](?:[ \t]*[0-9]){3}[ \t·•|/:.-]*[0-9](?:[ \t]*[0-9]){2}$");
    static readonly Regex SupportLine = new Regex(@"(?:电话|热线|客服|TEL|PHONE|HOTLINE):?\+?[0-9]");
    static readonly Regex SupportCaption = new Regex(
        @"电话|電話|热线|熱線|客服|客户服务|客戶服務|咨询|TEL|PHONE|HOTLINE|CUSTOMER(?:SERVICE|SUPPORT|CARE)|CALL|TOLLFREE|FAX");
    static readonly Regex Signature = new Regex(@"签名|簽名|SIGNATURE|SIGNHERE");
    static readonly Regex Debit = new Regex(@"借记卡|储蓄卡|DEBIT");
    static readonly Regex CardMarker = new Regex(
        @"信用卡|借记卡|储蓄卡|贷记卡|银行卡|卡号|持卡人|银联|UNIONPAY|MASTERCARD|AMERICANEXPRESS|" +
        @"CREDITCARD|DEBITCARD|CARDHOLDER|CARDNUMBER|VALIDTHR(?:U|OUGH)|^VISA$|^CREDIT$|^DEBIT$");
    static readonly Regex HolderLabel = new Regex(
        @"^(?:持\s*卡\s*人(?:\s*姓\s*名)?|C\s*A\s*R\s*D\s*H\s*O\s*L\s*D\s*E\s*R(?:\s*N\s*A\s*M\s*E)?|" +
        @"N\s*A\s*M\s*E\s*O\s*N\s*C\s*A\s*R\s*D)\s*[:：]?\s*");
    static readonly Regex Honorific = new Regex(
        @"^(?<title>M\s*R\s*S|M\s*R|M\s*S|M\s*I\s*S\s*S|D\s*R)(?:\s*\.\s*|\s+)");
    static readonly Regex Disclaimer = new Regex(
        @"签|本卡|此卡|银行|授权|样卡|样本|使用|测试卡|仅供|须知|有效|无效|不得|请勿|专用|" +
        @"SIGNATURE|SIGNHERE|SIGNPANEL|SIGNED|AUTHORI[ZS]|CREDIT|DEBIT|BANK|CARD|VOID|VALID|" +
        @"NOTFOR|DONOT|SAMPLEONLY|TESTONLY|DEMOONLY|SPECIMEN|NONTRANSFER|PROPERTYOF|^SIGN$|^NAME$");

    static readonly string[] Banks = {
        "中国工商银行", "中国农业银行", "中国建设银行", "中国邮政储蓄银行", "中国民生银行",
        "中国光大银行", "上海浦东发展银行", "中国银行", "招商银行", "交通银行", "中信银行",
        "兴业银行", "广发银行", "平安银行", "浦发银行", "华夏银行", "浙商银行", "北京银行",
        "上海银行", "宁波银行", "工商银行", "农业银行", "建设银行", "邮储银行", "民生银行", "光大银行"
    };

    static string BankName(string compact)
    {
        if (compact.Contains("成都银行") || compact.Contains("BANKOFCHENGDU")) return "成都银行";
        if (compact.Contains("CHINAEVERBRIGHTBANK") || compact.Contains("光大信用卡")) return "中国光大银行";
        string bank = Banks.FirstOrDefault(compact.Contains);
        if (bank != null) return bank;
        if (compact.Contains("CHINAMERCHANTSBANK")) return "招商银行";
        if (compact.Contains("CHINACONSTRUCTIONBANK")) return "中国建设银行";
        if (compact.Contains("AGRICULTURALBANKOFCHINA")) return "中国农业银行";
        if (compact.Contains("COMMERCIALBANKOFCHINA") || compact.Contains("ICBC")) return "中国工商银行";
        if (compact.Contains("BANKOFCHINA")) return "中国银行";
        return "";
    }

    static string Digits(string text)
    {
        return new string(text.Where(c => c >= '0' && c <= '9').ToArray());
    }

    internal static string SignatureCode(string line, string pan)
    {
        if (String.IsNullOrEmpty(line) || String.IsNullOrEmpty(pan)) return "";
        // Restrict the match to one complete seven-digit strip with no other text.
        if (!Regex.IsMatch(line, @"\A[\p{Zs}\t]*[0-9](?:[\p{Zs}\t-]*[0-9]){6}[\p{Zs}\t]*\z")) return "";
        string number = Regex.Replace(pan, @"[\p{Zs}\t-]", "");
        if (!Regex.IsMatch(number, @"\A[0-9]{13,19}\z")) return "";
        string strip = Digits(line);
        return number.EndsWith(strip.Substring(0, 4), StringComparison.Ordinal) ? strip.Substring(4) : "";
    }

    static string HolderName(string line)
    {
        string value = line.Trim();
        var label = HolderLabel.Match(value);
        if (label.Success) value = value.Substring(label.Length);
        var title = Honorific.Match(value);
        if (!label.Success && !title.Success) return "";
        if (title.Success) value = value.Substring(title.Length);
        if (!Regex.IsMatch(value, @"^\p{L}[\p{L}·.' \t-]{1,49}$")) return "";
        string compact = Regex.Replace(value, @"[\s.-]", "");
        if (compact.Length < 2 || Disclaimer.IsMatch(compact)) return "";
        // Preserve word gaps, joining only adjacent, individually spaced OCR letters.
        value = Regex.Replace(value, @"(?<=\b[A-Z]) (?=[A-Z]\b)|(?<=[\u4e00-\u9fff])\s+(?=[\u4e00-\u9fff])", "");
        string prefix = title.Success ? Regex.Replace(title.Groups["title"].Value, @"\s", "") + "." : "";
        return prefix + Regex.Replace(value, @"\s+", " ");
    }

    internal static bool IsValidNumber(string number)
    {
        if (String.IsNullOrEmpty(number) || number.Length < 13 || number.Length > 19 ||
            number.Any(c => c < '0' || c > '9') || number.All(c => c == number[0])) return false;
        int sum = 0;
        for (int i = 0; i < number.Length; i++)
        {
            int value = number[number.Length - i - 1] - '0';
            if (i % 2 == 1) value *= 2;
            sum += value > 9 ? value - 9 : value;
        }
        return sum % 10 == 0;
    }

    static string CardNumber(string[] lines, bool verifiedOnly = false)
    {
        var candidates = new HashSet<string>();
        string pending = "";
        foreach (string raw in lines)
        {
            // Exclude dates and explicitly labelled security codes before grouping digits.
            string line = Date.Replace(Code.Replace(raw, "|"), "|").Trim();
            if (SupportLine.IsMatch(Regex.Replace(line, @"\s+", "")))
            {
                pending = "";
                continue;
            }
            MatchCollection runs = NumberRun.Matches(line);
            if (runs.Count == 1)
            {
                var run = runs[0];
                string digits = Digits(run.Value);
                // Only join adjacent rows of four-digit groups, never unrelated short numbers.
                if (digits.Length == 4 || digits.Length == 8 || digits.Length == 12)
                {
                    if (run.Index != 0) pending = "";
                    pending += digits;
                    if (pending.Length == 16 && pending.Any(c => c != pending[0])) candidates.Add(pending);
                    if (pending.Length >= 16 || run.Index + run.Length != line.Length) pending = "";
                    continue;
                }
            }
            pending = "";
            foreach (Match run in runs)
            {
                string digits = Digits(run.Value);
                if (digits.Length >= 13 && digits.Length <= 19 && digits.Any(c => c != digits[0]))
                    candidates.Add(digits);
            }
        }
        if (verifiedOnly) candidates.RemoveWhere(n => !IsValidNumber(n));
        if (candidates.Count == 0) throw new NoCardNumber();
        if (candidates.Count > 1)
            throw new InputProblem("照片里有多个可能的卡号。请裁剪到一张卡后重新导入。");
        return candidates.Single();
    }

    static string[] Lines(string text)
    {
        // Fold full-width ASCII, but do not guess missing digits or substitute letters.
        string normalized = new string((text ?? "").Select(c =>
            c >= '！' && c <= '～' ? (char)(c - 0xFEE0) : c).ToArray()).ToUpperInvariant();
        normalized = Regex.Replace(normalized, @"[‐‑‒–—−]", "-");
        normalized = Regex.Replace(normalized, @"\p{Zs}", " ");
        return normalized.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    internal static SmartRecord Parse(string text)
    {
        var lines = Lines(text);
        return WithNumber(text, lines, CardNumber(lines));
    }

    internal static SmartRecord FromVerifiedNumber(string text, string pan)
    {
        if (!IsValidNumber(pan)) throw new NoCardNumber();
        return WithNumber(text, Lines(text), pan);
    }

    internal static SmartRecord Incomplete(string text)
    {
        var lines = Lines(text);
        var card = ReadFields(text, lines, "", new HashSet<string>());
        // A date, name, or a handful of digits in an ordinary screenshot is not a card.
        if (card.Values[0] == "" && !lines.Any(line => CardMarker.IsMatch(Regex.Replace(line, @"\s+", ""))))
            throw new NoCardNumber();
        return card;
    }

    // A front-side pass has no security-code input. A labelled expiry is
    // useful even when the same OCR pass could not read a complete number.
    internal static SmartRecord Front(string text, string verified = null)
    {
        var lines = Lines(text);
        string number = verified ?? "";
        if (number == "")
        {
            try { number = CardNumber(lines, true); }
            catch (NoCardNumber) { }
        }
        var card = WithNumber(text, lines, number, true);
        if (number == "" && card.Values[0] == "" && card.Values[1] == "" &&
            (card.Type != "信用卡" || card.Values[3] == "") &&
            !lines.Any(line => CardMarker.IsMatch(Regex.Replace(line, @"\s+", ""))))
            throw new NoCardNumber();
        return card;
    }

    static SmartRecord WithNumber(string text, string[] lines, string number, bool frontOnly = false)
    {
        var card = ReadFields(text, lines, number, new HashSet<string>(), frontOnly);
        if (card.Values[1] == "" && number != "")
        {
            // Only infer an unlabelled name from one isolated line below the number.
            var names = lines.SkipWhile(line => !Digits(line).Contains(card.Values[2])).Skip(1)
                .Select(line => line.Trim())
                .Where(line => Regex.IsMatch(line, @"^[A-Z]{2,16}(?:[ -][A-Z]{2,16}){1,2}$") &&
                    !Disclaimer.IsMatch(line.Replace(" ", "")) &&
                    !Regex.IsMatch(line, @"\b(VISA|UNION|PAY|GOLD|PLATINUM|SILVER|INTERNATIONAL|WORLD|BUSINESS|CLASSIC|THRU|EXPIRES|MEMBER|SINCE|DEMO|TEST|ONLY|SERVICE|CONTACT|SECURITY|NAME|CUSTOMER|EXPRESS|SUPPORT)\b"))
                .Distinct().ToArray();
            if (names.Length == 1) card.Values[1] = names[0];
        }
        return card;
    }

    static string CardTitle(string bank, string type, string number, HashSet<string> codes)
    {
        string title = bank + type;
        if (String.IsNullOrEmpty(number) || number.Length < 13) return title;
        string tail = number.Substring(number.Length - 4);
        return codes.Any(tail.Contains) ? title : title + " · 尾号 " + tail;
    }

    static SmartRecord ReadFields(string text, string[] lines, string number, HashSet<string> codes, bool frontOnly = false)
    {
        number = number ?? "";
        if (!frontOnly) CollectStripCodes(lines, number, codes);
        string compact = Regex.Replace(String.Join("", lines), @"\s+", "");
        string bank = BankName(compact);
        var dates = new HashSet<string>();
        var labelled = new HashSet<string>();
        string holder = "";
        string prior = "";
        foreach (string line in lines)
        {
            string current = Regex.Replace(line, @"\s+", "");
            if (bank == "")
                bank = Regex.Match(current, @"^[\u4e00-\u9fff]{2,12}银行(?=$|信用卡|借记卡|储蓄卡)").Value;
            foreach (Match date in Date.Matches(line))
            {
                string value = Digits(date.Groups["month"].Value) + "/" + Digits(date.Groups["year"].Value);
                string prefix = Regex.Replace(line.Substring(0, date.Index), @"\s+", "");
                if (prefix.Length == 0) prefix = prior;
                if (ExpiryLabel.IsMatch(prefix)) labelled.Add(value);
                if (!prefix.EndsWith("FROM") && !prefix.EndsWith("起始日期")) dates.Add(value);
            }
            string name = HolderName(line);
            if (name.Length > 0) holder = name;
            prior = current;
        }
        if (labelled.Count > 0) dates = labelled;
        string expiry = dates.Count == 1 ? dates.Single() : "";
        string cvv = number.Length != 0 && codes.Count == 1 ? codes.Single() : "";
        bool debit = Debit.IsMatch(compact);
        bool credit = !debit && (compact.Contains("信用卡") || compact.Contains("贷记卡") ||
            compact.Contains("CREDIT") || expiry != "" || cvv != "");
        string type = credit ? "信用卡" : "银行卡";
        string title = CardTitle(bank, type, number, codes);
        string reason = IsValidNumber(number) ? "照片识别，请逐位核对卡号和卡片类型。" : "卡号校验未通过，请对照照片逐位核对。";
        if (number == "") reason = "未读到完整卡号，请对照照片补全卡号并核对其他字段。";
        if (codes.Count > 1 || dates.Count > 1) reason += "存在多个日期或安全码，请手动补充。";
        string notes = debit && expiry != "" ? "有效期：" + expiry : "";
        return new SmartRecord {
            Type = type, Title = title, Source = text, Reason = reason, NeedsReview = true, CodeConflict = codes.Count > 1,
            Values = credit ? new[] { bank, holder, number, expiry, cvv, "" }
                            : new[] { bank, holder, number, notes }
        };
    }

    // Tail-matched signature code within a single photograph only.
    internal static string[] VerifiedCodes(string text, string pan)
    {
        var codes = new HashSet<string>();
        CollectStripCodes(Lines(text), pan, codes);
        return codes.ToArray();
    }

    static void CollectStripCodes(string[] lines, string pan, HashSet<string> codes)
    {
        if (!IsValidNumber(pan)) return;
        string[] compact = lines.Select(line => Regex.Replace(line, @"\s+", "")).ToArray();
        int phoneDigits = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string prior = i > 0 ? compact[i - 1] : "";
            bool caption = Signature.IsMatch(compact[i]);
            // A phone label and its number can be split over several OCR lines.
            if (SupportCaption.IsMatch(compact[i]))
            {
                phoneDigits = Digits(compact[i]).Length;
                continue;
            }
            if (phoneDigits >= 0 && phoneDigits < 8 && phoneDigits != 5 &&
                Regex.IsMatch(compact[i], @"^[0-9+().:-]+$"))
            {
                phoneDigits += Digits(compact[i]).Length;
                continue;
            }
            phoneDigits = -1;
            if (CodeLabel.IsMatch(prior) && !SupportCaption.IsMatch(prior) && Regex.IsMatch(compact[i], @"^[0-9]{3,4}$"))
                codes.Add(compact[i]);
            foreach (Match code in Code.Matches(lines[i])) codes.Add(Digits(code.Groups["code"].Value));

            // Keep the last four and the code together when OCR splits the
            // strip. Do not merge the last line of a multi-line account number.
            bool splitTail = (Regex.IsMatch(prior, @"^[0-9]{4}[·•|/:.-]?$") &&
                (i < 2 || !Regex.IsMatch(compact[i - 2], @"^(?:[0-9]{4}){1,3}$"))) ||
                (Signature.IsMatch(prior) && !SupportCaption.IsMatch(prior) &&
                 Regex.IsMatch(prior, @"^[^0-9]*[0-9]{4}[·•|/:.-]?$"));
            foreach (Match run in StripRun.Matches(lines[i]))
            {
                string digits = Digits(run.Value);
                bool alone = run.Value == lines[i].Trim();
                if (digits.Length == 3 && Regex.IsMatch(run.Value, @"^[0-9 \t]+$") &&
                    (alone || caption || Regex.IsMatch(compact[i], @"^[·•|/:.-][0-9]{3}$")))
                {
                    if (splitTail) digits = Digits(prior) + digits;
                    else continue;
                }
                else if (!StripFormat.IsMatch(run.Value) ||
                    (!alone && !caption && !Regex.IsMatch(run.Value, @"^[0-9]{4}[ \t·•|/:.-]+[0-9]{3}$")) ||
                    Regex.IsMatch(run.Value, @"^[0-9]{3}[ \t-]+[0-9]{4}$")) continue;
                string code = SignatureCode(digits, pan);
                if (code != "") codes.Add(code);
            }
        }
    }
}

