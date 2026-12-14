using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Ocr;

// Read only security codes from one already-oriented image. No fields from
// another picture are supplied to this reader, even when both faces are present.
internal static class ReverseReader
{
    static readonly Regex Support = new Regex(
        @"客服|客户服务|客戶服務|热线|熱線|咨询|电话|電話|拨打|撥打|服务热线|境外|CALL|CUSTOMER|HOTLINE|SERVICE|SUPPORT|PHONE|TEL|FAX|TOLLFREE|WWW\.|HTTPS?://");
    static readonly Regex Caption = new Regex(@"签名|簽名|SIGNATURE|SIGNHERE");
    static readonly Regex Label = new Regex(
        @"(?<![A-Z])(?:C\s*V\s*[VCN](?:\s*2(?=[\s:：]|$))?|安\s*全\s*[码碼]|SECURITY\s*CODE)\s*[:：]?\s*");
    static readonly Regex Triple = new Regex(@"^[0-9](?:\s*[0-9]){2}$");
    static readonly Regex Four = new Regex(@"^[0-9](?:\s*[0-9]){3}[·•|:./-]?$");
    static readonly Regex Strip = new Regex(@"^[0-9](?:\s*[0-9]){3}[\s·•|:./-]*(?<code>[0-9](?:\s*[0-9]){2})$");
    static readonly Regex ContactFormat = new Regex(@"^[0-9]{3}[\s.-]+[0-9]{4}$");

    static string Compact(string value)
    {
        return Regex.Replace(value, @"\s+", "");
    }

    static string CodeGroup(string value)
    {
        if (ContactFormat.IsMatch(value)) return "";
        var m = Strip.Match(value);
        return m.Success ? Compact(m.Groups["code"].Value) : "";
    }

    internal static string[] TextCodes(string text, bool single)
    {
        return Extract(text, single, false).ToArray();
    }

    static HashSet<string> Extract(string text, bool single, bool insideStrip)
    {
        var result = new HashSet<string>();
        if (String.IsNullOrWhiteSpace(text)) return result;
        string normalized = (text ?? "").Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        var lines = Regex.Replace(normalized, @"[‐‑‒–—−]", "-")
            .Split(new[] {'\n','\r'}, StringSplitOptions.RemoveEmptyEntries)
            .Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();
        var words = lines.Select(Compact).ToArray();
        bool justDigits = !single && Regex.IsMatch(String.Concat(words), @"^[0-9]{3}$");
        if (justDigits) result.Add(String.Concat(words));
        int phoneLength = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            string raw = lines[i], current = words[i];
            string prior = i == 0 ? "" : words[i-1];
            string next = i+1 < lines.Length ? words[i+1] : "";
            if (Support.IsMatch(current))
            {
                phoneLength = current.Count(Char.IsDigit);
                continue;
            }
            if (phoneLength >= 0 && phoneLength < 8 && phoneLength != 5 &&
                Regex.IsMatch(current, @"^[+0-9.()/-]+$"))
            {
                phoneLength += current.Count(Char.IsDigit);
                continue;
            }
            phoneLength = -1;
            bool caption = Caption.IsMatch(current);
            bool near = insideStrip || caption || Caption.IsMatch(prior) || Caption.IsMatch(next);
            // A labelled value can also be printed on the line after the label.
            foreach (Match marker in Label.Matches(raw))
            {
                string after = raw.Substring(marker.Index + marker.Length).Trim();
                if (after.Length == 0 && i+1 < lines.Length) after = lines[i+1];
                string strip = CodeGroup(after);
                if (strip != "") result.Add(strip);
                else if (Regex.IsMatch(after, @"^[0-9](?:\s*[0-9]){2,3}(?![\s./-]*[0-9])"))
                    result.Add(Compact(Regex.Match(after, @"^[0-9](?:\s*[0-9]){2,3}").Value));
            }
            if (caption)
            {
                var section = Regex.Match(raw, @"^[^\d]*([0-9][0-9 \t·•|:./-]*[0-9])[^\d]*$");
                if (section.Success) raw = section.Groups[1].Value.Trim();
            }
            if (Triple.IsMatch(raw))
            {
                bool split = Four.IsMatch(prior) &&
                    (i < 2 || !Regex.IsMatch(words[i-2], @"^(?:[0-9]{4}){1,3}$"));
                if (near || (split && !single)) result.Add(Compact(raw));
                continue;
            }
            string code = CodeGroup(raw);
            if (code == "") continue;
            // On a one-picture card, an arbitrary seven-digit number elsewhere
            // is not sufficient evidence. Look for a signature or a code label.
            if (near || (!single && (lines.Length == 1 || Regex.IsMatch(raw, @"^[0-9](?:\s*[0-9]){3}[\s·•|:.-]+[0-9](?:\s*[0-9]){2}$"))))
                result.Add(code);
        }
        return result;
    }

    static string[] Consensus(IEnumerable<HashSet<string>> observations)
    {
        var counts = new Dictionary<string,int>();
        foreach (var pass in observations)
        {
            foreach (string code in pass)
            {
                int n;
                counts.TryGetValue(code, out n);
                counts[code] = n+1;
            }
            if (counts.Count > 1 || counts.Values.Any(n => n >= 2)) return counts.Keys.ToArray();
        }
        return new string[0];
    }

    // A reverse may carry only three digits on the strip, without a label.
    // Require isolated large type and two separate image passes. Never use
    // this shortcut for a single picture containing the account details.
    static void IsolatedTriples(OcrResult page, BitmapSource image, HashSet<string> values)
    {
        var blocks = page.Lines.Where(l => l.Words.Count != 0).Select(l => new {
            Text = Compact(l.Text.ToUpperInvariant()),
            Left = l.Words.Min(w => w.BoundingRect.X),
            Right = l.Words.Max(w => w.BoundingRect.X + w.BoundingRect.Width),
            Top = l.Words.Min(w => w.BoundingRect.Y),
            Bottom = l.Words.Max(w => w.BoundingRect.Y + w.BoundingRect.Height)
        }).ToArray();
        foreach (var row in blocks)
        {
            if (!Triple.IsMatch(row.Text)) continue;
            double height = row.Bottom-row.Top, y = (row.Top+row.Bottom)/2;
            if (height < Math.Max(11, Math.Max(image.PixelWidth,image.PixelHeight)*.009) ||
                y < image.PixelHeight*.14 || y > image.PixelHeight*.72 ||
                row.Right < image.PixelWidth*.28 || row.Right-row.Left > height*4.5) continue;
            if (blocks.Any(b => b != row && b.Top < row.Bottom+height*.5 &&
                b.Bottom > row.Top-height*.5)) continue;
            if (blocks.Any(b => b.Bottom <= row.Top && row.Top-b.Bottom < 4*height &&
                (Support.IsMatch(b.Text) || Regex.IsMatch(b.Text, @"^[0-9()+.-]+$")))) continue;
            values.Add(row.Text);
        }
    }

    static IEnumerable<HashSet<string>> Enhanced(BitmapSource source, bool single, bool region)
    {
        // At very low thresholds a small caption can disappear before its
        // darker digits. Include an intermediate pass for the separate reverse.
        var limits = !single && !region ? new[] {110, 144, 92} : new[] {92, 144};
        foreach (int cutoff in limits)
        {
            BitmapSource image = SignatureStrip.InkView(source, cutoff);
            if (region)
            {
                double factor = Math.Min(4, 1320.0 / Math.Max(source.PixelWidth,source.PixelHeight));
                image = new TransformedBitmap(image, new ScaleTransform(factor, factor));
                image.Freeze();
            }
            var page = NativeOcr.Scan(image);
            var codes = Extract(NativeOcr.CardText(page), single, region);
            if (!single && !region && codes.Count == 0) IsolatedTriples(page, image, codes);
            if (!single && !region && codes.Count==0)
                codes.UnionWith(FromCaptions(source,page));
            yield return codes;
        }
        if (!region) yield break;

        // Reassemble individual strokes on slanted signature paper. The clipped
        // region is small and the component scan never runs on the entire frame.
        int width = source.PixelWidth, height = source.PixelHeight;
        if (width * (long)height > 1300000) yield break;
        var pixels = new byte[width * height];
        try
        {
            new FormatConvertedBitmap(source, PixelFormats.Gray8, null, 0).CopyPixels(pixels, width, 0);
            foreach (int threshold in new[] {44, 60, 86, 124})
            {
                var boxes = SignatureStrip.Components(pixels, width, height, threshold);
                var group = SignatureStrip.FindGroup(boxes);
                if (group == null && boxes.Count == 3)
                {
                    var triple = boxes.OrderBy(b => b.X).ToArray();
                    int h = triple.Max(b => b.Height);
                    if (triple.All(b => b.Height >= .68*h && Math.Abs(b.Y - triple[0].Y) <= .38*h)
                        && triple[2].X + triple[2].Width - triple[0].X <= 4*h)
                        group = triple;
                }
                if (group == null) continue;
                foreach (double shear in new[] {0.0, .25, .30})
                {
                    var img = SignatureStrip.Align(pixels, width, group, threshold, shear);
                    string raw = NativeOcr.Read(img).Trim();
                    string value = group.Length == 7 ? CodeGroup(raw) :
                        Triple.IsMatch(raw) ? Compact(raw) : "";
                    if (value == "") continue;
                    yield return new HashSet<string> { value };
                    break;
                }
            }
        }
        finally { Array.Clear(pixels, 0, pixels.Length); }
    }

    // Banks may use tiny captions underneath a wide signature strip. A
    // caption's right edge is not an estimate of where the digits end.
    static readonly Regex StripCaption = new Regex(
        @"签名|簽名|SIGNATURE|SIGNHERE|LESSSIGNED|HOR[A-Z0-9]{2,6}GNAT[A-Z0-9]{0,3}RE|签字栏");

    static Int32Rect WideBand(OcrLine line, BitmapSource photo, out double size)
    {
        size = 0;
        if (line.Words.Count == 0) return Int32Rect.Empty;
        var heights = line.Words.Select(w => w.BoundingRect.Height).OrderBy(h => h).ToArray();
        size = heights[heights.Length/2];
        if (size < 5 || size > photo.PixelHeight*.09) return Int32Rect.Empty;
        int left = Math.Max(0, (int)(line.Words.Min(w=>w.BoundingRect.X) - 2*size));
        double top = line.Words.Min(w => w.BoundingRect.Y);
        int bottom = Math.Min(photo.PixelHeight,(int)top);
        int y = Math.Max(0, (int)(top - 11*size));
        int wBand = photo.PixelWidth-left;
        if (wBand < 6*size || bottom-y < 2*size || (long)wBand*(bottom-y) > 1300000)
            return Int32Rect.Empty;
        return new Int32Rect(left,y,wBand,bottom-y);
    }

    static Int32Rect[] DigitBoxes(byte[] ink, int stride, int rows, int limit, double height)
    {
        var boxes = SignatureStrip.Components(ink,stride,rows,limit);
        if (boxes.Count < 3 || boxes.Count > 150) return null;
        Int32Rect[] found = null;
        foreach (var pivot in boxes)
        {
            double h = pivot.Height;
            if (h < height*1.14 || h > height*4.5) continue;
            var line = boxes.Where(b => Math.Abs(b.Height-h) < h*.27 &&
                Math.Abs(b.Y+b.Height*.5-pivot.Y-h*.5)<h*.52).OrderBy(b=>b.X).ToArray();
            if (line.Length!=3 && line.Length!=7) continue;
            if (line.Any(b=>b.Width > h*.98)) continue;
            int end = line.Last().X + line.Last().Width;
            // Disallow fragments of longer lines and telephone-sized groupings.
            if (boxes.Any(b=>!line.Contains(b) && b.Height>h*.49 &&
                Math.Abs(b.Y+b.Height*.5-pivot.Y-h*.5)<h*.57 &&
                b.X<end+2*h && b.X+b.Width>line[0].X-2*h)) continue;
            bool spaced = true;
            for (int j=1;j<line.Length;j++)
            {
                int gap=line[j].X-line[j-1].X-line[j-1].Width;
                if (gap<-h*.27 || gap>(j==4?2.0:.64)*h) spaced=false;
            }
            if (!spaced) continue;
            var last = line.Skip(line.Length-3).ToArray();
            if (found!=null && !found.SequenceEqual(last)) return null;
            found=last;
        }
        return found;
    }

    // Rectify the complete strip before splitting it: slanted adjacent
    // digits can occupy overlapping rectangular bounding boxes.
    static BitmapSource Rectify(byte[] ink,int stride,Int32Rect[] letters,int limit,double shear,double stretch)
    {
        const int size=48;
        int left=letters[0].X, right=letters.Last().X+letters.Last().Width;
        double pitch=(right-left)/3.0, height=letters.Average(b=>(double)b.Height);
        double sy=size/height, sx=sy*stretch;
        int cell=(int)(pitch*sx)+8,w=cell*3+44,h=size+44;
        var dst=Enumerable.Repeat((byte)255,w*h).ToArray();
        for(int j=0;j<3;j++)
        {
            var box=letters[j];
            double cx=left+pitch*(j+.5);
            for(int y=0;y<size;y++)
            {
                double row=(y+.5)*box.Height/size-.5;
                int yy=Math.Max(0,Math.Min(box.Height-1,(int)Math.Round(row)));
                double shift=shear*(row-(box.Height-1)*.5);
                for(int x=0;x<cell;x++)
                {
                    double px=(x-(cell-1)*.5)/sx;
                    if (Math.Abs(px)>pitch*.49) continue;
                    int xx=(int)Math.Round(cx-.5+px+shift);
                    if(xx<box.X || xx>=box.X+box.Width) continue;
                    int index=(box.Y+yy)*stride+xx;
                    dst[(y+22)*w+22+j*cell+x]=(byte)Math.Max(0,Math.Min(255,128+(ink[index]-limit)*4));
                }
            }
        }
        var img=BitmapSource.Create(w,h,96,96,PixelFormats.Gray8,null,dst,w);
        img.Freeze(); Array.Clear(dst,0,dst.Length);return img;
    }

    static double Lean(byte[] ink,int stride,Int32Rect[] letters,int limit)
    {
        var results=new List<double>();
        foreach(var b in letters)
        {
            int n=0; double xSum=0,ySum=0,xy=0,ySq=0;
            for(int y=0;y<b.Height;y++)
            for(int x=0;x<b.Width;x++)
            {
                if(ink[(b.Y+y)*stride+b.X+x]>=limit) continue;
                n++; xSum+=x; ySum+=y; xy+=x*y; ySq+=y*y;
            }
            if(n*ySq>ySum*ySum) results.Add((n*xy-xSum*ySum)/(n*ySq-ySum*ySum));
        }
        return results.Count==3 ? results.OrderBy(s=>s).ElementAt(1) : 0;
    }

    static string[] ReadBand(BitmapSource image, Int32Rect box, double height)
    {
        int stride=box.Width;
        var rgb=new byte[stride*box.Height*3];
        var ink=new byte[stride*box.Height];
        try
        {
            var color=new FormatConvertedBitmap(new CroppedBitmap(image,box),PixelFormats.Bgr24,null,0);
            color.CopyPixels(rgb,stride*3,0);
            for(int i=0,p=0;i<ink.Length;i++,p+=3)
                ink[i]=Math.Max(rgb[p],Math.Max(rgb[p+1],rgb[p+2]));

            // Ignore the four-digit prefix. Only the same three glyphs seen
            // at multiple contrast levels can confirm a code.
            string prior=null;
            Int32Rect[] first=null;
            // First undo tightly spaced oblique lettering as one row. If a
            // stroke overlaps its neighbour an individual crop can cut it off.
            bool oblique=false;
            foreach(int limit in new[]{126,134,116,96})
            {
                var letters=DigitBoxes(ink,stride,box.Height,limit,height);
                if(letters==null || Lean(ink,stride,letters,limit)>-.11) continue;
                oblique=true;
                if(first!=null && (Math.Abs(letters[0].Y-first[0].Y)>height*.5 ||
                    Math.Abs(letters[0].X-first[0].X)>height*.5)) return new string[0];
                var aligned=Rectify(ink,stride,letters,limit,-.30,1.25);
                string digits=Compact(NativeOcr.ReadDigits(aligned));
                if(!Triple.IsMatch(digits)) continue;
                if(prior != null)
                    return prior==digits ? new[]{digits} : new[]{prior,digits};
                prior=digits;
                first=letters;
            }
            if(oblique) return new string[0];
            foreach(int limit in new[]{77,122,66,103})
            {
                var letters=DigitBoxes(ink,stride,box.Height,limit,height);
                if(letters==null) continue;
                if(first!=null && (Math.Abs(letters[0].Y-first[0].Y)>height*.5 ||
                    Math.Abs(letters[0].X-first[0].X)>height*.5)) return new string[0];
                foreach(double shear in new[]{0,.18,-.18,.10,-.10,.25,-.25})
                {
                    var aligned=SignatureStrip.Align(ink,stride,letters,limit,shear);
                    string digits=Compact(NativeOcr.ReadDigits(aligned));
                    if(!Triple.IsMatch(digits)) continue;
                    if(prior != null)
                        return prior==digits ? new[]{digits} : new[]{prior,digits};
                    prior=digits;
                    first=letters;
                    break;
                }
            }
            return new string[0];
        }
        finally
        {
            Array.Clear(ink,0,ink.Length);
            Array.Clear(rgb,0,rgb.Length);
        }
    }

    // The stripe is often still visible when reflections obscure every label.
    // Locate a long dark band with similar thickness at three cross sections;
    // the estimated card width then sets the scale for the signature paper.
    static Int32Rect MagneticBand(BitmapSource source, out double unit)
    {
        unit = 0;
        double scale = Math.Min(1, 512.0/Math.Max(source.PixelWidth,source.PixelHeight));
        var small = new TransformedBitmap(source,new ScaleTransform(scale,scale));
        var gray = new FormatConvertedBitmap(small,PixelFormats.Gray8,null,0);
        int w=gray.PixelWidth,h=gray.PixelHeight;
        byte[] p = new byte[w*h];
        try
        {
            gray.CopyPixels(p,w,0);
            int widest=0, left=0, baseY=0;
            for (int y=1; y<h*.55; y++)
            {
                int start=0;
                for (int x=0; x<=w; x++)
                {
                    if (x<w && p[y*w+x] < 104) continue;
                    int span=x-start;
                    if (span>widest && span>w*.30 && span>h*.15)
                    {
                        int min=Int32.MaxValue,max=0,mid=0;
                        bool valid=true;
                        for(int k=1;k<=3;k++)
                        {
                            int col=start+k*span/4, top=y,bottom=y;
                            while (top>0 && p[(top-1)*w+col]<104) top--;
                            while (bottom<h-1 && p[(bottom+1)*w+col]<104) bottom++;
                            int depth=bottom-top+1;
                            if (top==0 || bottom>=h-1 || depth<span*.044 || depth>span*.21 ||
                                bottom+span*.20>=h || (top+bottom)*.5>h*.54) {valid=false; break;}
                            min=Math.Min(min,depth); max=Math.Max(max,depth);
                            if (k==2) mid=bottom;
                        }
                        if(valid && max<min*1.45) { widest=span;left=start;baseY=mid; }
                    }
                    start=x+1;
                }
            }
            if (widest==0) return Int32Rect.Empty;
            double card=widest/scale;
            unit=card*.013;
            int x0=Math.Max(0,(int)((left+widest*.20)/scale));
            int x1=Math.Min(source.PixelWidth,(int)((left+widest)/scale));
            int y0=Math.Max(0,(int)((baseY-widest*.01)/scale));
            int y1=Math.Min(source.PixelHeight,(int)((baseY+widest*.181)/scale));
            if (x1-x0<60 || y1-y0<24) return Int32Rect.Empty;
            return new Int32Rect(x0,y0,x1-x0,y1-y0);
        }
        finally { Array.Clear(p,0,p.Length); }
    }

    internal static bool HasMagneticStripe(BitmapSource source)
    {
        double unit;
        return !MagneticBand(source,out unit).IsEmpty;
    }

    static string[] FromCaptions(BitmapSource source,OcrResult page)
    {
        var codes=new HashSet<string>();
        var captions=page.Lines.Where(l=>StripCaption.IsMatch(Compact(l.Text.ToUpperInvariant())) &&
            !Support.IsMatch(Compact(l.Text.ToUpperInvariant()))).Take(2);
        foreach(var label in captions)
        {
            double height;
            var area=WideBand(label,source,out height);
            if(!area.IsEmpty) codes.UnionWith(ReadBand(source,area,height));
        }
        return codes.ToArray();
    }

    internal static string[] Read(BitmapSource image, OcrResult page, string text, bool single)
    {
        var direct = Extract(text, single, false);
        if (direct.Count > 0 || image == null || page == null) return direct.ToArray();

        if (!single)
        {
            direct.UnionWith(FromCaptions(image,page));
            if (direct.Count==0)
            {
                double unit;
                var band=MagneticBand(image,out unit);
                if (!band.IsEmpty) direct.UnionWith(ReadBand(image,band,unit));
            }
            if (direct.Count > 0) return direct.ToArray();
        }
        var regions = page.Lines.Where(l => Caption.IsMatch(Compact(l.Text.ToUpperInvariant())))
            .Select(l => SignatureStrip.StripBounds(l, image, 1))
            .Where(r => !r.IsEmpty).Distinct().Take(2);
        foreach (var rect in regions)
        {
            var crop = new CroppedBitmap(image, rect);
            crop.Freeze();
            direct.UnionWith(Consensus(Enhanced(crop, single, true)));
        }
        if (direct.Count > 0) return direct.ToArray();

        // Filter out coloured background patterns, including uncaptioned strips
        // on a dedicated reverse. An ordinary front needs no further scans.
        if (single && !Label.IsMatch(text ?? "") && !SignatureStrip.HasCaption(page))
            return new string[0];
        return Consensus(Enhanced(image, single, false));
    }
}




