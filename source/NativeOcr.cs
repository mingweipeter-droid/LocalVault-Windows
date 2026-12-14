using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

internal static class NativeOcr
{
    static int LanguageRank(string tag)
    {
        if (tag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
            tag.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) return 0;
        if (tag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return 1;
        return 2;
    }

    static OcrEngine CreateEngine()
    {
        var languages = OcrEngine.AvailableRecognizerLanguages.OrderBy(l => LanguageRank(l.LanguageTag));
        foreach (var language in languages)
        {
            var engine = OcrEngine.TryCreateFromLanguage(language);
            if (engine != null) return engine;
        }
        throw Unavailable();
    }

    static InputProblem Unavailable()
    {
        return new InputProblem("无法使用 Windows 文字识别。请在系统语言选项中安装中文或英语的 OCR 组件，再重试。");
    }

    // The .NET Framework compiler can use the operating system's split WinMD
    // metadata directly. Complete the WinRT operation on the worker, off the UI thread.
    static OcrResult Recognize(OcrEngine engine, SoftwareBitmap bitmap)
    {
        var operation = engine.RecognizeAsync(bitmap);
        var done = new TaskCompletionSource<OcrResult>();
        operation.Completed = (request, status) =>
        {
            try { done.SetResult(request.GetResults()); }
            catch (Exception error) { done.SetException(error); }
        };
        try { return done.Task.GetAwaiter().GetResult(); }
        finally { operation.Close(); }
    }

    static SoftwareBitmap ConvertPixels(BitmapSource source)
    {
        if (source.Format != PixelFormats.Pbgra32)
            source = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        int stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        try
        {
            source.CopyPixels(pixels, stride, 0);
            using (var writer = new DataWriter())
            {
                writer.WriteBytes(pixels);
                return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
                    source.PixelWidth, source.PixelHeight, BitmapAlphaMode.Premultiplied);
            }
        }
        finally { Array.Clear(pixels, 0, pixels.Length); }
    }

    internal static string ReadDigits(BitmapSource source)
    {
        var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l =>
            l.LanguageTag.StartsWith("en",StringComparison.OrdinalIgnoreCase));
        if (language == null) return Read(source);
        var engine = OcrEngine.TryCreateFromLanguage(language);
        if (engine == null) return Read(source);
        using (var bitmap = ConvertPixels(source))
            return String.Join("\n", Recognize(engine,bitmap).Lines.Select(l=>l.Text));
    }

    internal static string Read(BitmapSource source)
    {
        return String.Join("\n", Scan(source).Lines.Select(line => line.Text));
    }

    // OCR sometimes places the last group of a card number in a different text
    // block, even though both blocks lie on the same printed line.
    internal static string CardText(OcrResult page)
    {
        var text = page.Lines.Select(l => l.Text).ToArray();
        var blocks = page.Lines.Select((line, index) => new { line, index })
            .Where(b => b.line.Words.Count != 0 &&
                Regex.IsMatch(Regex.Replace(b.line.Text, @"[\s-]", ""), @"^(?:[0-9]{4}){1,3}$"))
            .Select(b => new {
                b.index, Left = b.line.Words.Min(w => w.BoundingRect.X),
                Right = b.line.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width),
                Top = b.line.Words.Min(w => w.BoundingRect.Y),
                Height = b.line.Words.Max(w => w.BoundingRect.Height)
            }).OrderBy(b => b.Left).ToArray();
        foreach (var first in blocks)
        {
            if (text[first.index] == null) continue;
            double right = first.Right;
            foreach (var next in blocks)
            {
                if (text[next.index] == null || next.Left < right || next.Left - right > first.Height * 2.2 ||
                    Math.Abs(next.Top - first.Top) > first.Height * .4 ||
                    Math.Abs(next.Height - first.Height) > first.Height * .35) continue;
                text[first.index] += " " + text[next.index];
                text[next.index] = null;
                right = next.Right;
            }
        }
        return String.Join("\n", text.Where(line => line != null));
    }

    internal static OcrResult Scan(BitmapSource source)
    {
        try
        {
            var engine = CreateEngine();
            if (Math.Max(source.PixelWidth, source.PixelHeight) > OcrEngine.MaxImageDimension)
                throw new InputProblem("图片尺寸超过 Windows 文字识别上限，请裁剪到卡片区域再试。");
            using (var bitmap = ConvertPixels(source)) return Recognize(engine, bitmap);
        }
        catch (InputProblem) { throw; }
        catch (TypeLoadException) { throw Unavailable(); }
        catch (System.Runtime.InteropServices.COMException) { throw Unavailable(); }
    }
}

