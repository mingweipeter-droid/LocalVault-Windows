using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class ExpiryReader
{
    static readonly Regex Marker = new Regex(@"(?:有效期(?:限|至)?|到期(?:日)?|VALIDTHR(?:U|OUGH)|THRU|VALIDUNTIL|EXP(?:IRES|IRY|IRATION)?(?:DATE)?|MONTH[/／]?YEAR|MM/YY)[:：]?$");
    static readonly Regex Printed = new Regex(@"(?<![0-9])(?<m>0[1-9]|1[0-2])[/／⁄∕╱\\.-](?:20)?(?<y>[0-9]{2})(?![0-9])");
    static string Clean(string text)
    {
        return Regex.Replace(text.Normalize(System.Text.NormalizationForm.FormKC), @"\s+", "").ToUpperInvariant();
    }

    static IEnumerable<string> Dates(string text, bool labelledOnly, bool cropped=false)
    {
        string previous = "";
        foreach (var line in text.Split(new[]{'\n','\r'},StringSplitOptions.RemoveEmptyEntries))
        {
            string current = Clean(line);
            if (current == "") continue;
            foreach (Match date in Printed.Matches(current))
            {
                string label = date.Index == 0 ? previous : current.Substring(0,date.Index);
                if (Regex.IsMatch(label, @"(?:VALIDFROM|ISSUED?|SINCE|起始日期|生效期|发卡日|出生日期)[:：]?$")) continue;
                if (Marker.IsMatch(label) || !labelledOnly && (date.Value == current || (cropped && !Regex.IsMatch(label, @"[0-9]"))))
                    yield return date.Groups["m"].Value+"/"+date.Groups["y"].Value;
            }
            var tight = Regex.Match(current, @"(?<![0-9])(?<m>0[1-9]|1[0-2])(?<y>[0-9]{2})$");
            if (tight.Success && Marker.IsMatch(tight.Index > 0 ? current.Substring(0,tight.Index) : previous))
                yield return tight.Groups["m"].Value+"/"+tight.Groups["y"].Value;
            previous = current;
        }
    }

    internal static string Read(BitmapSource face, IEnumerable<string> text, Windows.Media.Ocr.OcrResult page=null)
    {
        var source = text.ToArray();
        var labelled = source.SelectMany(t => Dates(t,true)).Distinct().ToArray();
        if (labelled.Length == 1) return labelled[0];
        if (labelled.Length > 1) return "";
        var plain = source.SelectMany(t => Dates(t,false)).Distinct().ToArray();
        if (plain.Length == 1) return plain[0];
        if (plain.Length > 1) return "";
        if (page==null) page=NativeOcr.Scan(face);
        string direct=Targeted(face,page);
        if (direct.Length != 0) return direct;
        return ReliefDate.Read(face,page);
    }

    // Use labels as landmarks even if the system could not read the small numbers.
    static IEnumerable<Int32Rect> Regions(BitmapSource image, Windows.Media.Ocr.OcrResult page)
    {
        int width=image.PixelWidth, height=image.PixelHeight;
        foreach(var line in page.Lines.Where(l=>l.Words.Count!=0))
        {
            string label=Clean(line.Text);
            bool above=Regex.IsMatch(label, @"^(MONTH[/\\]?YE|MM/YY)");
            bool beside=Regex.IsMatch(label, @"^(THR[UO]|有效期|到期日|EXPIRY)");
            if (!above && !beside) continue;
            double l=line.Words.Min(w=>w.BoundingRect.X), t=line.Words.Min(w=>w.BoundingRect.Y);
            double r=line.Words.Max(w=>w.BoundingRect.X+w.BoundingRect.Width);
            double h=line.Words.Max(w=>w.BoundingRect.Height);
            if (h < 6 || h>height/8) continue;
            double x = above ? l-1.65*h : r+.1*h;
            double y = above ? t+h*1.08 : t-2.7*h;
            int left=Math.Max(0,(int)x), top=Math.Max(0,(int)y);
            int right=Math.Min(width,(int)(x+h*16.4)), bottom=Math.Min(height,(int)(y+h*5.5));
            if (right-left>55 && bottom-top>18)
                yield return new Int32Rect(left,top,right-left,bottom-top);
        }
    }

    // Raised characters have bright bevels as well as dark outlines; a colour
    // channel can preserve one when the other vanishes in a grey conversion.
    internal static BitmapSource Enhance(BitmapSource crop, int mode)
    {
        int w=crop.PixelWidth, h=crop.PixelHeight;
        var rgb=new byte[w*h*3];
        var output=new byte[(w+32)*(h+32)];
        try
        {
            new FormatConvertedBitmap(crop,PixelFormats.Bgr24,null,0).CopyPixels(rgb,w*3,0);
            for(int i=0;i<output.Length;i++) output[i]=255;
            int rad=Math.Max(1,Math.Min(4,h/32));
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
            {
                int lo=255,hi=0,minR=255,maxB=0,minB=255;
                for(int v=Math.Max(0,y-rad);v<=Math.Min(h-1,y+rad);v++)
                for(int u=Math.Max(0,x-rad);u<=Math.Min(w-1,x+rad);u++)
                {
                    int p=(v*w+u)*3;
                    int gray=(rgb[p]+rgb[p+1]*2+rgb[p+2])/4;
                    lo=Math.Min(lo,gray); hi=Math.Max(hi,gray);
                    minR=Math.Min(minR,(int)rgb[p+2]); maxB=Math.Max(maxB,(int)rgb[p]); minB=Math.Min(minB,(int)rgb[p]);
                }
                int p0=(y*w+x)*3;
                int b=rgb[p0],g=rgb[p0+1];
                int ink = mode==0 ? (maxB-95)*5 : mode==1 ? (105-minR)*5 :
                    mode==2 ? (maxB-minB-42)*5 : mode==3 ? (hi-lo-68)*4 :
                    mode==4 ? (b-80)*5 : mode==5 ? (b-125)*6 :
                    mode==6 ? (g-179)*5 : mode==7 ? (b-77)*6 : mode==8 ? (g-155)*4 :
                    mode==9 ? (maxB-93)*4 : mode==10 ? (b-103)*6 :
                    mode==11 ? (80-lo)*5 : (90-lo)*6;
                output[(y+16)*(w+32)+x+16]=(byte)(255-Math.Max(0,Math.Min(255,ink)));
            }
            var mask=BitmapSource.Create(w+32,h+32,96,96,PixelFormats.Gray8,null,output,w+32);
            mask.Freeze();
            double z=Math.Min(3,Math.Min(180.0/h,1450.0/(w+32)));
            double sx = mode < 4 || mode >= 11 ? 1 : mode < 7 ? 1.3 : mode < 9 ? .64 : .85;
            double sy = mode < 4 || mode >= 11 ? 1 : mode < 7 ? .7 : mode < 9 ? .60 : .68;
            var view=new TransformedBitmap(mask,new ScaleTransform(z*sx,z*sy));
            view.Freeze();
            return view;
        }
        finally{Array.Clear(rgb,0,rgb.Length);Array.Clear(output,0,output.Length);}
    }

    static string Targeted(BitmapSource image, Windows.Media.Ocr.OcrResult page)
    {

        var boxes=Regions(image,page).Distinct().Take(2).ToList();
        if (boxes.Count==0)
        {
            Int32Rect guess=EmbossedReader.DateArea(image);
            if (!guess.IsEmpty) boxes.Add(guess);
        }
        var votes = new Dictionary<string,HashSet<int>>();
        for(int stage=0;stage<2;stage++)
        {
            // Extra shadow filters are reserved for faint embossing with fewer
            // than two readings. Similar dark masks must not outweigh clear text.
            if (stage==1 && (votes.Count > 1 || votes.Values.Any(v=>v.Count>=2))) break;
            foreach(var box in boxes)
            {
                var crop = new CroppedBitmap(image,box); crop.Freeze();
                for(int mode=stage==0 ? 0 : 11;mode<(stage==0 ? 11 : 13);mode++)
                {
                    var raw=NativeOcr.ReadDigits(Enhance(crop,mode));
                    foreach(var code in Dates(raw,false,true).Distinct())
                    {
                        HashSet<int> filters;
                        if (!votes.TryGetValue(code,out filters)) votes[code]=filters=new HashSet<int>();
                        filters.Add(mode);
                    }
                }
            }
        }
        // Repeated crops using the same filter only count once. Do not infer
        // a missing month digit or prefer a date solely because it is current.
        var ranked = votes.OrderByDescending(v => v.Value.Count).ToArray();
        if (ranked.Length == 0 || ranked[0].Value.Count < 2) return "";
        if (ranked.Length > 1 && ranked[0].Value.Count < 3*ranked.Skip(1).Sum(v=>v.Value.Count)) return "";
        return ranked[0].Key;
    }
}

