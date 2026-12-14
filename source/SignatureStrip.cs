using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Ocr;

// Some cards print the final four digits and the three-digit code together
// on patterned paper immediately above the signature caption.
internal static class SignatureStrip
{
    internal static bool HasCaption(OcrResult page)
    {
        return page.Lines.Any(IsSignatureLabel);
    }

    internal static void Complete(SmartRecord card, BitmapSource image, OcrResult page, BitmapSource view = null)
    {
        if (card.Type != "信用卡" || card.CodeConflict || card.Values[4].Length != 0) return;
        string pan = card.Values[2];
        var anchors = page.Lines.Where(IsSignatureLabel).ToArray();
        if (anchors.Length == 0) return;
        if (anchors.Length > 4 || !CardParser.IsValidNumber(pan))
        {
            card.Reason = "卡号或签名栏需要核对，请对照原图填写安全码。";
            return;
        }
        // OCR may split the Chinese and English signature captions into separate lines.
        // Map every crop to the original resolution instead of magnifying a thumbnail.
        var codes = new HashSet<string>();
        double scale = view == null ? 1 : image.PixelWidth / (double)view.PixelWidth;
        var areas = anchors.Select(line => StripBounds(line, image, scale))
            .Where(area => !area.IsEmpty).Distinct().ToArray();
        foreach (var region in areas)
        {
            string value = ReadCode(image, region, pan, page, scale);
            if (value != "") codes.Add(value);
        }
        if (codes.Count != 1)
        {
            if (codes.Count > 1) card.CodeConflict = true;
            card.Reason += " 签名栏数字未能确认，请对照照片补充安全码。";
            return;
        }
        card.Values[4] = codes.Single();
        card.Reason += " 已从签名栏识别安全码，请核对。";
    }

    static bool IsSignatureLabel(OcrLine line)
    {
        string text = Regex.Replace(line.Text, @"\s+", "").ToUpperInvariant();
        return text.Contains("持卡人签名") || text.Contains("签名栏") || text.Contains("持卡人簽名") ||
            text.Contains("AUTHORIZEDSIGNATURE") || text.Contains("AUTHORISEDSIGNATURE") ||
            text == "签名" || text == "簽名" || text == "SIGNATURE" || text == "SIGNHERE";
    }

    internal static Int32Rect StripBounds(OcrLine line, BitmapSource source, double scale)
    {
        var words = line.Words;
        if (words.Count == 0) return Int32Rect.Empty;
        double x = scale * words.Min(w => w.BoundingRect.X);
        double y = scale * words.Min(w => w.BoundingRect.Y);
        double right = scale * words.Max(w => w.BoundingRect.X + w.BoundingRect.Width);
        double height = scale * words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height) - y;
        if (height < 5 || height > source.PixelHeight / 10.0) return Int32Rect.Empty;
        int x0 = Math.Max(0, (int)(x - 2 * height));
        int y0 = Math.Max(0, (int)(y - 9 * height));
        int x1 = Math.Min(source.PixelWidth, (int)Math.Max(right + 12 * height, x + 26 * height));
        int y1 = Math.Min(source.PixelHeight, (int)y);
        if (x1 - x0 < 48 || y1 - y0 < 16) return Int32Rect.Empty;
        return new Int32Rect(x0, y0, x1 - x0, y1 - y0);
    }

    // A dark, neutral digit remains dark in all three channels. A coloured
    // security pattern usually has at least one bright channel.
    internal static BitmapSource InkView(BitmapSource source, int cutoff)
    {
        int width = source.PixelWidth, height = source.PixelHeight;
        var color = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        var rgb = new byte[width*height*3];
        var ink = new byte[width*height];
        try
        {
            color.CopyPixels(rgb, width*3, 0);
            for (int i=0, j=0; i<ink.Length; i++, j+=3)
            {
                int max = Math.Max((int)rgb[j], Math.Max((int)rgb[j+1], rgb[j+2]));
                ink[i] = (byte)Math.Min(255, Math.Max(0, 128+5*(max-cutoff)));
            }
            var output = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, ink, width);
            output.Freeze();
            return output;
        }
        finally { Array.Clear(rgb, 0, rgb.Length); Array.Clear(ink, 0, ink.Length); }
    }

    static string ReadCode(BitmapSource source, Int32Rect region, string pan, OcrResult page, double scale)
    {
        var readings = new HashSet<string>();
        foreach (var line in page.Lines)
        {
            if (line.Words.Count == 0) continue;
            var first = line.Words[0].BoundingRect;
            if (first.Y*scale < region.Y || first.Y*scale >= region.Y + region.Height ||
                first.X*scale < region.X || first.X*scale >= region.X + region.Width) continue;
            string candidate = CardParser.SignatureCode(line.Text, pan);
            if (candidate != "") readings.Add(candidate);
        }
        if (readings.Count > 1) return "";
        int width = region.Width, height = region.Height;
        byte[] pixels = new byte[width * height];
        try
        {
            var crop = new CroppedBitmap(source, region);
            var gray = new FormatConvertedBitmap(crop, PixelFormats.Gray8, null, 0);
            gray.CopyPixels(pixels, width, 0);
            int votes = readings.Count;
            // A signature line can contain joined digits or a watermark, so
            // try reading the enlarged strip before counting connected strokes.
            foreach (int limit in new[] { 96, 148 })
            {
                double zoom = Math.Min(3, 1240.0/Math.Max(width, height));
                var large = new TransformedBitmap(InkView(crop, limit), new ScaleTransform(zoom, zoom));
                large.Freeze();
                var candidates = CardParser.VerifiedCodes(NativeOcr.CardText(NativeOcr.Scan(large)), pan);
                if (candidates.Length == 0) continue;
                readings.UnionWith(candidates);
                if (readings.Count > 1) return "";
                votes++;
            }
            if (votes >= 2) return readings.Single();
            foreach (int threshold in new[] { 44, 52, 72, 96, 128 })
            {
                var letters = Components(pixels, width, height, threshold);
                var group = FindGroup(letters);
                if (group == null) continue;
                // Each pass changes the input mask, so a single plausible reading
                // cannot fill a field just because one OCR pass found seven digits.
                foreach (double shear in new[] { 0.0, 0.25, 0.30 })
                {
                    var strip = Align(pixels, width, group, threshold, shear);
                    string candidate = CardParser.SignatureCode(NativeOcr.Read(strip).Trim(), pan);
                    if (candidate.Length == 0) continue;
                    readings.Add(candidate);
                    if (readings.Count > 1) return "";
                    votes++;
                    break;
                }
                if (votes >= 3) break;
            }
            return votes >= 2 ? readings.Single() : "";
        }
        finally { Array.Clear(pixels, 0, pixels.Length); }
    }

    // Isolate dark ink from the watermark. Ignore regions touching the crop
    // boundary, including the background of the card itself.
    internal static List<Int32Rect> Components(byte[] pixels, int width, int height, int threshold)
    {
        var letters = new List<Int32Rect>();
        var seen = new bool[pixels.Length];
        var queue = new int[pixels.Length];
        for (int start = 0; start < pixels.Length; start++)
        {
            if (seen[start] || pixels[start] >= threshold) continue;
            int left = width, right = 0, top = height, bottom = 0;
            int count = 1;
            queue[0] = start;
            seen[start] = true;
            for (int p = 0; p < count; p++)
            {
                int x = queue[p] % width, y = queue[p] / width;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                for (int dy = Math.Max(0, y - 1); dy <= Math.Min(height - 1, y + 1); dy++)
                for (int dx = Math.Max(0, x - 1); dx <= Math.Min(width - 1, x + 1); dx++)
                {
                    int next = dy * width + dx;
                    if (seen[next] || pixels[next] >= threshold) continue;
                    queue[count++] = next;
                    seen[next] = true;
                }
            }
            if (left == 0 || top == 0 || right == width - 1 || bottom == height - 1) continue;
            int h = bottom - top + 1, w = right - left + 1;
            if (h >= Math.Max(8, height / 15) && h <= height / 2 && w >= h / 9 && w <= h && count >= h)
                letters.Add(new Int32Rect(left, top, w, h));
        }
        return letters;
    }

    internal static Int32Rect[] FindGroup(List<Int32Rect> letters)
    {
        if (letters.Count < 7 || letters.Count > 150) return null;
        Int32Rect[] selected = null;
        foreach (var pivot in letters)
        {
            var group = letters.Where(b => Math.Abs(b.Height - pivot.Height) <= pivot.Height * .32 &&
                Math.Abs(b.Y + b.Height / 2 - pivot.Y - pivot.Height / 2) <= pivot.Height * .38)
                .OrderBy(b => b.X).ToArray();
            if (group.Length != 7) continue;
            bool spaced = true;
            for (int j = 1; j < group.Length; j++)
            {
                int gap = group[j].X - group[j-1].X - group[j-1].Width;
                if (gap < -1 || gap > pivot.Height) spaced = false;
            }
            if (!spaced) continue;
            if (selected != null && !selected.SequenceEqual(group)) return null;
            selected = group;
        }
        return selected;
    }

    // Normalize narrow, slanted print into a single horizontal line for local OCR.
    internal static BitmapSource Align(byte[] pixels, int stride, Int32Rect[] letters, int threshold, double shear)
    {
        const int size = 48, height = 96;
        const double stretch = 1.45;
        int width = 40 + letters.Sum(b => (int)(b.Width * (double)size / b.Height * stretch) + 9);
        byte[] output = Enumerable.Repeat((byte)255, width * height).ToArray();
        int offset = 20;
        foreach (var box in letters)
        {
            double scale = (double)size / box.Height;
            int span = (int)(box.Width * scale * stretch);
            for (int y = 0; y < size; y++)
            for (int x = -12; x < span + 12; x++)
            {
                int col = (int)Math.Round((x / stretch + shear * (y - size / 2)) / scale);
                if (col < 0 || col >= box.Width) continue;
                int index = (box.Y + (int)(y / scale)) * stride + box.X + col;
                int level = 128 + (pixels[index] - threshold) * 8;
                output[(y + 24) * width + offset + x] = (byte)Math.Min(255, Math.Max(0, level));
            }
            offset += span + 9;
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, output, width);
        result.Freeze();
        Array.Clear(output, 0, output.Length);
        return result;
    }
}
