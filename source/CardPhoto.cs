using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class CardPhoto
{
    const int MaxEdge = 2150;

    static void CheckSize(BitmapSource source)
    {
        long pixels = (long)source.PixelWidth * source.PixelHeight;
        if (pixels > 65000000 || Math.Max(source.PixelWidth, source.PixelHeight) > 16000)
            throw new InputProblem("照片尺寸太大，请先裁剪到银行卡区域。");
        if (Math.Max(source.PixelWidth, source.PixelHeight) < 240)
            throw new InputProblem("照片分辨率太低，请换一张能看清完整卡号的照片。");
    }

    static int Orientation(BitmapFrame frame)
    {
        try
        {
            var metadata = frame.Metadata as BitmapMetadata;
            if (metadata == null) return 1;
            object value = metadata.GetQuery("/app1/ifd/{ushort=274}") ?? metadata.GetQuery("/ifd/{ushort=274}");
            return value == null ? 1 : Convert.ToInt32(value);
        }
        catch (NotSupportedException) { return 1; }
        catch (System.Runtime.InteropServices.COMException) { return 1; }
    }

    public static BitmapSource Decode(Stream stream)
    {
        try
        {
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            CheckSize(frame);
            int orientation = Orientation(frame);
            stream.Position = 0;
            var decoded = new BitmapImage();
            decoded.BeginInit();
            decoded.StreamSource = stream;
            decoded.CacheOption = BitmapCacheOption.OnLoad;
            decoded.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (Math.Max(frame.PixelWidth, frame.PixelHeight) > MaxEdge)
            {
                if (frame.PixelWidth > frame.PixelHeight) decoded.DecodePixelWidth = MaxEdge;
                else decoded.DecodePixelHeight = MaxEdge;
            }
            decoded.EndInit();
            decoded.Freeze();
            BitmapSource view = decoded;
            if (orientation == 2 || orientation == 4 || orientation == 5 || orientation == 7)
                view = Transform(view, new ScaleTransform(-1, 1));
            if (orientation == 3 || orientation == 4) return Transform(view, new RotateTransform(180));
            if (orientation == 6 || orientation == 7) return Transform(view, new RotateTransform(90));
            if (orientation == 5 || orientation == 8) return Transform(view, new RotateTransform(270));
            return view;
        }
        catch (InputProblem) { throw; }
        catch (Exception) { throw new InputProblem("无法解码图片，请换用 JPG 或 PNG。HEIC 照片需要系统安装对应的图片解码器。"); }
    }

    static BitmapSource Transform(BitmapSource source, Transform transform)
    {
        var result = new TransformedBitmap(source, transform);
        result.Freeze();
        return result;
    }

    // A second pass helps with pale lettering on dark cards and uneven light.
    static BitmapSource Contrast(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        var gray = new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0);
        byte[] pixels = new byte[w * h];
        gray.CopyPixels(pixels, w, 0);
        var bins = new int[256];
        foreach (byte b in pixels) bins[b]++;
        int lo = 0, hi = 255, count = 0;
        while (lo < 254 && (count += bins[lo]) < pixels.Length / 200) lo++;
        count = 0;
        while (hi > lo + 1 && (count += bins[hi]) < pixels.Length / 200) hi--;
        int dark = 0;
        for (int i = 0; i < (lo + hi) / 2; i++) dark += bins[i];
        bool invert = dark > pixels.Length / 2;
        for (int i = 0; i < pixels.Length; i++)
        {
            int value = Math.Max(0, Math.Min(255, (pixels[i] - lo) * 255 / (hi - lo)));
            pixels[i] = (byte)(invert ? 255 - value : value);
        }
        var adjusted = BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, pixels, w);
        adjusted.Freeze();
        Array.Clear(pixels, 0, pixels.Length);
        return adjusted;
    }

    static IEnumerable<BitmapSource> Orientations(BitmapSource source)
    {
        yield return source;
        if (source.PixelHeight > source.PixelWidth)
        {
            yield return Transform(source, new RotateTransform(270));
            yield return Transform(source, new RotateTransform(90));
        }
        yield return Transform(source, new RotateTransform(180));
        if (source.PixelHeight <= source.PixelWidth)
        {
            yield return Transform(source, new RotateTransform(270));
            yield return Transform(source, new RotateTransform(90));
        }
    }

    static IEnumerable<BitmapSource> Enhancements(BitmapSource source)
    {
        yield return Transform(source, new ScaleTransform(.65, .65));
        var contrast = Contrast(source);
        yield return contrast;
        yield return Transform(contrast, new ScaleTransform(.4,.4));
    }

    // Keep the draft independent of the source file or clipboard.
    internal static BitmapSource Stage(BitmapSource source)
    {
        CheckSize(source);
        return CopyAtMost(source, MaxEdge);
    }

    static BitmapSource CopyAtMost(BitmapSource source, int edge)
    {
        int dimension = Math.Max(source.PixelWidth, source.PixelHeight);
        if (dimension > edge)
        {
            double scale = edge / (double)dimension;
            source = Transform(source, new ScaleTransform(scale, scale));
        }
        var copy = new CachedBitmap(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        copy.Freeze();
        return copy;
    }

    static BitmapSource ForOcr(BitmapSource source)
    {
        CheckSize(source);
        int longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longest > MaxEdge || longest < 1100)
        {
            double scale = (longest > MaxEdge ? MaxEdge : 1300) / (double)longest;
            return Transform(source, new ScaleTransform(scale, scale));
        }
        return source;
    }

    sealed class Side
    {
        internal BitmapSource Source, View;
        internal Windows.Media.Ocr.OcrResult Page;
        internal SmartRecord Record;
        internal string Text;
        internal int Score;
        internal List<Side> Views;
        internal bool Verified { get { return Record != null && CardParser.IsValidNumber(Record.Values[2]); } }
    }

    static Side Scan(BitmapSource source, BitmapSource view, bool pair)
    {
        var page = NativeOcr.Scan(view);
        string text = NativeOcr.CardText(page);
        var scan = new Side { Source = source, View = view, Page = page, Text = text };
        if (String.IsNullOrWhiteSpace(text)) return scan;
        try
        {
            if (pair) scan.Record = CardParser.Front(text);
            else
            {
                try { scan.Record = CardParser.Parse(text); }
                catch (NoCardNumber) { }
                if (!scan.Verified) scan.Record = CardParser.Incomplete(text);
            }
        }
        catch (NoCardNumber) { scan.Record = null; }
        string compact = Regex.Replace(text, @"\s+", "").ToUpperInvariant();
        scan.Score = 1 + Math.Min(8, compact.Length / 10);
        if (scan.Record != null)
        {
            scan.Score += 20;
            if (scan.Record.Values[0] != "") scan.Score += 30;
            if (scan.Record.Values[1] != "") scan.Score += 15;
            if (scan.Record.Type == "信用卡") scan.Score += 10;
            if (scan.Record.Values[3] != "") scan.Score += 12;
        }
        if (Regex.IsMatch(compact, @"签名|簽名|SIGNATURE|SIGNHERE|CVV|CVC|安全码")) scan.Score += 26;
        if (Regex.IsMatch(compact, @"客服|热线|HOTLINE|CUSTOMER|有效期|VALIDTHRU|UNIONPAY")) scan.Score += 12;
        if (Regex.IsMatch(compact, @"(?:CV[VCN]2?|安全[码碼]|SECURITYCODE)[:：]?[0-9]{3,4}(?![0-9])")) scan.Score += 28;
        if (Regex.IsMatch(text, @"(?m)^[ \t]*[0-9](?:[ \t-]*[0-9]){6}[ \t]*\r?$")) scan.Score += 16;
        if (Regex.IsMatch(compact, @"^[0-9]{3}$")) scan.Score += 6;
        return scan;
    }

    static Side ScanSide(BitmapSource input, bool pair)
    {
        var views = new List<Side>();
        foreach (var source in Orientations(ForOcr(input)))
        {
            var scan = Scan(source, source, pair);
            // The stripe still gives the back an orientation when small print is unreadable.
            if (pair && ReverseReader.HasMagneticStripe(source)) scan.Score += 18;
            if (scan.Verified) { scan.Views = new List<Side> { scan }; return scan; }
            views.Add(scan);
        }
        var best = views.OrderByDescending(v => v.Score).First();
        if (best.Score > 0 && best.Score < 20)
        {
            foreach (var raw in views.ToArray())
            {
                var scan = Scan(raw.Source, Transform(raw.Source,new ScaleTransform(.8,.8)), pair);
                views.Add(scan);
                if (scan.Verified) { scan.Views = views; return scan; }
                if (scan.Score > best.Score) best = scan;
            }
        }
        foreach (var candidate in views.OrderByDescending(v => v.Score).GroupBy(v => v.Source).Select(g => g.First()).Where(v => v.Source.PixelWidth >= v.Source.PixelHeight))
        {
            string number = EmbossedReader.Read(candidate.Source);
            if (number != null)
            {
                best = candidate;
                best.Record = pair ? CardParser.Front(best.Text, number) :
                    CardParser.FromVerifiedNumber(best.Text, number);
                best.Views = views;
                return best;
            }
        }
        if (best.Score > 0)
        {
            foreach (var view in Enhancements(best.Source))
            {
                var scan = Scan(best.Source, view, pair);
                views.Add(scan);
                if (scan.Verified) { scan.Views = views; return scan; }
                if (scan.Score > best.Score) best = scan;
            }
        }
        best.Views = views;
        return best;
    }

    // Assign roles by what is printed, not by image size or import order.
    // On a tie the user-supplied first photo is the front.
    static int FrontScore(Side side)
    {
        if (side.Verified) return SignatureStrip.HasCaption(side.Page) ? 900 : 1000;
        int points = ReverseReader.HasMagneticStripe(side.Source) ? -42 : 0;
        if (side.Record != null)
        {
            points += 12;
            if (side.Record.Values[0] != "") points += 18;
            if (side.Record.Values[1] != "") points += 8;
            if (side.Record.Type == "信用卡" && side.Record.Values[3] != "") points += 24;
        }
        string compact = Regex.Replace(side.Text, @"\s+", "").ToUpperInvariant();
        if (Regex.IsMatch(compact, @"有效期|THRU|THROUGH|EXPIR|MONTH/YEAR")) points += 18;
        if (Regex.IsMatch(compact, @"签名|簽名|SIGNATURE|SIGNHERE")) points -= 65;
        if (Regex.IsMatch(compact, @"CVV|CVC|CVN|SECURITYCODE|安全[码碼]")) points -= 45;
        if (ReverseReader.TextCodes(side.Text, false).Length > 0) points -= 36;
        return points;
    }

    static IEnumerable<Side> SameAngle(Side chosen)
    {
        return chosen.Views.Where(v => v.Source == chosen.Source).OrderByDescending(v => v.Score);
    }

    static string[] ReadCode(Side side, bool single)
    {
        var candidates = new HashSet<string>();
        var views = SameAngle(side).ToArray();
        foreach (var view in views)
        {
            // A shrunken view can be useful when finding orientation, but a few
            // pixels per digit are insufficient evidence for a security code.
            if (view.View.PixelWidth < view.Source.PixelWidth &&
                view.Page.Lines.Any(l => l.Words.Any(w => w.BoundingRect.Height < 12 && w.Text.Any(Char.IsDigit))))
                continue;
            candidates.UnionWith(ReverseReader.TextCodes(view.Text, single));
        }
        if (candidates.Count == 0)
        {
            var raw = views.FirstOrDefault(v => v.Source == v.View);
            if (raw != null) candidates.UnionWith(ReverseReader.Read(raw.Source, raw.Page, raw.Text, single));
            if (candidates.Count == 0 && side.Source != side.View && SignatureStrip.HasCaption(side.Page))
                candidates.UnionWith(ReverseReader.Read(side.View, side.Page, side.Text, single));
        }
        return candidates.ToArray();
    }

    static string ReadExpiry(Side face)
    {
        var result = face.Record;
        if (result != null && result.Type == "信用卡" && result.Values[3] != "")
            return result.Values[3];
        var raw = SameAngle(face).FirstOrDefault(v => v.Source == v.View);
        return ExpiryReader.Read(face.Source, SameAngle(face).Select(v => v.Text), raw == null ? null : raw.Page);
    }

    static SmartRecord CompleteFront(Side face, bool single)
    {
        var card = face.Record;
        if (card == null && single) throw new NoCardNumber();
        if (card == null)
            card = new SmartRecord { Type = "信用卡", Title = "信用卡", Values = new[]{"","","","","",""},
                Source = face.Text, NeedsReview = true };
        if (card.Type == "信用卡" || !Regex.IsMatch(face.Text, @"(?i)DEBIT|借\s*记|储\s*蓄"))
        {
            string expiry;
            try { expiry = ReadExpiry(face); }
            catch (InputProblem) { expiry = ""; }
            catch (System.Runtime.InteropServices.COMException) { expiry = ""; }
            if (card.Type == "银行卡" && (expiry != "" || !single))
            {
                card.Type = "信用卡";
                card.Title = card.Title.Replace("银行卡", "信用卡");
                card.Values = new[]{ card.Values[0], card.Values[1], card.Values[2], expiry, "", card.Values[3] };
            }
            else if (card.Type == "信用卡") card.Values[3] = expiry;
        }
        card.Photo = CopyAtMost(face.Source, 1450);
        return card;
    }

    public static SmartRecord Recognize(BitmapSource source)
    {
        var side = ScanSide(source, false);
        var card = CompleteFront(side, true);
        if (card.Type == "信用卡" && !card.CodeConflict && card.Values[4] == "")
        {
            if (side.Verified) SignatureStrip.Complete(card, side.Source, side.Page, side.View);
            if (card.Values[4] == "" && !card.CodeConflict)
            {
                var codes = ReadCode(side, true);
                if (codes.Length == 1) card.Values[4] = codes[0];
                if (codes.Length > 1) card.CodeConflict = true;
            }
        }
        if (card.Type == "信用卡")
            card.Reason = "单张识别，请核对卡片信息。" + (card.CodeConflict ? "安全码读数冲突，已留空。" : "");
        return card;
    }

    static bool DifferentTail(Side reverse, string pan)
    {
        if (!CardParser.IsValidNumber(pan)) return false;
        foreach (var view in SameAngle(reverse))
        {
            if (!SignatureStrip.HasCaption(view.Page)) continue;
            foreach (string line in view.Text.Split('\n'))
            {
                var match = Regex.Match(line.Trim(), @"^([0-9](?:[ \t]*[0-9]){3})[ \t·•-]+[0-9](?:[ \t]*[0-9]){2}$");
                if (!match.Success) continue;
                string tail = Regex.Replace(match.Groups[1].Value, @"\s", "");
                if (pan.EndsWith(tail, StringComparison.Ordinal)) return false;
                if (view.View == view.Source) return true;
            }
        }
        return false;
    }

    internal static SmartRecord RecognizePair(BitmapSource first, BitmapSource second)
    {
        var a = ScanSide(first, true);
        var b = ScanSide(second, true);
        if (a.Verified && b.Verified && a.Record.Values[2] != b.Record.Values[2])
            throw new InputProblem("两张照片的卡号不一致。请核对照片，或取消勾选「同一张卡的正反面」。");
        var front = FrontScore(b) > FrontScore(a) ? b : a;
        var back = front == a ? b : a;
        // The reverse reader receives only the reverse image and its own OCR.
        // A missing number or an unreadable month can never discard its result.
        string[] codes;
        try { codes = ReadCode(back, false); }
        catch (InputProblem) { codes = new string[0]; }
        if (front.Record == null && codes.Length == 0 && back.Record == null)
            throw new NoCardNumber();
        var card = CompleteFront(front, false);
        card.OtherPhoto = CopyAtMost(back.Source, 1450);
        card.NeedsReview = true;
        card.Reason = "正反面已分别识别，请核对卡片信息。";
        if (card.Type == "信用卡")
        {
            card.CodeConflict = codes.Length > 1 || DifferentTail(back, card.Values[2]);
            card.Values[4] = !card.CodeConflict && codes.Length == 1 ? codes[0] : "";
            if (card.CodeConflict) card.Reason += " 背面读数有冲突，请核对照片并补填安全码。";
            else if (codes.Length == 0) card.Reason += " 背面未读到安全码，请对照照片补填。";
        }
        return card;
    }
}



