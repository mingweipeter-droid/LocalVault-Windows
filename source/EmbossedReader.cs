using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// A second, offline reader for raised, grouped 16-digit and continuous 19-digit card numbers.
// The layout is located from the photograph, independently of any issuer.
internal sealed class EmbossedReader
{
    const int ScanWidth = 960;
    const int CellWidth = 24, CellHeight = 38, Margin = 4;
    const int PatchWidth = CellWidth + Margin * 2, PatchHeight = CellHeight + Margin * 2;
    readonly int width, height;
    readonly byte[] bgr;
    bool continuous;
    double centerX, centerY, pitch, slope;
    static readonly double[][] Templates = MakeTemplates(false), ContinuousTemplates = MakeTemplates(true);

    EmbossedReader(BitmapSource source)
    {
        width = source.PixelWidth;
        height = source.PixelHeight;
        bgr = new byte[width * height * 3];
        new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0).CopyPixels(bgr, width * 3, 0);
    }

    internal static string Read(BitmapSource source)
    {
        if (source.PixelWidth < 500 || source.PixelWidth < source.PixelHeight) return null;
        var reader = new EmbossedReader(source);
        try
        {
            if (reader.Locate())
            {
                var number = reader.Recognize() ?? reader.PrintedRow(source);
                if (number != null) return number;
            }
            reader.continuous=true;
            if(reader.Locate(true)) {
                var result=reader.Recognize();
                if(result!=null) return result;
            }
            reader.continuous=false;
            return reader.Locate(true) ? reader.PrintedRow(source) : null;
        }
        finally { Array.Clear(reader.bgr, 0, reader.bgr.Length); }
    }

    // Some cards use a regular font instead of the geometric raised digits.
    // Read the located row in isolation; never repair a checksum by substitution.
    string PrintedRow(BitmapSource image)
    {
        int left = Math.Max(0,(int)(centerX-10.1*pitch));
        int right = Math.Min(width,(int)(centerX+10.1*pitch));
        int top = Math.Max(0,(int)(centerY-pitch));
        int bottom = Math.Min(height,(int)(centerY+pitch));
        if (right-left<200 || bottom-top<24) return null;
        var crop = new CroppedBitmap(image,new Int32Rect(left,top,right-left,bottom-top));
        crop.Freeze();
        string prior = null;
        foreach (int filter in new[]{0,1,2,8,9})
        {
            string line = NativeOcr.ReadDigits(ExpiryReader.Enhance(crop,filter));
            string candidate = String.Concat(line.Where(ch=>!Char.IsWhiteSpace(ch) && ch!='-'));
            if (candidate.Length!=16 || !CardParser.IsValidNumber(candidate)) continue;
            if (prior!=null) return candidate==prior ? candidate : null;
            prior=candidate;
        }
        return null;
    }

    // Relative to the detected number baseline, search the smaller embossed
    // line below it even if both printed date captions were missed.
    internal static Int32Rect DateArea(BitmapSource image)
    {
        if (image.PixelWidth < image.PixelHeight || image.PixelWidth < 500) return Int32Rect.Empty;
        var reader = new EmbossedReader(image);
        try
        {
            if (!reader.Locate()) return Int32Rect.Empty;
            int left = Math.Max(0,(int)(reader.centerX - 7.5*reader.pitch));
            int top = Math.Max(0,(int)(reader.centerY + 1.52*reader.pitch));
            int right = Math.Min(reader.width,(int)(reader.centerX + 4*reader.pitch));
            int bottom = Math.Min(reader.height,(int)(reader.centerY + 3.25*reader.pitch));
            return bottom-top < 24 || right-left < 64 ? Int32Rect.Empty :
                new Int32Rect(left,top,right-left,bottom-top);
        }
        finally { Array.Clear(reader.bgr,0,reader.bgr.Length); }
    }

    static double Clamp(double value) { return Math.Min(1, Math.Max(0, value)); }

    int Luma(int i)
    {
        return (bgr[i] * 29 + bgr[i+1] * 150 + bgr[i+2] * 77 + 128) >> 8;
    }

    static double Sum(double[,] table, int x, int y, int w, int h)
    {
        return table[y+h,x+w] - table[y,x+w] - table[y+h,x] + table[y,x];
    }

    // Use local light/dark transitions instead of thresholding the whole card.
    // An integral image makes it cheap to compare candidate rows against
    // their three separator gaps and the blank bands above and below.
    bool Locate(bool faint = false)
    {
        double unit = width / (double)ScanWidth;
        int rows = (int)(height / unit);
        var gray = new byte[rows * ScanWidth];
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < ScanWidth; x++)
        {
            int px = (int)(x * unit), py = (int)(y * unit);
            int idx = (py * width + px) * 3;
            if (unit < 1.5) gray[y*ScanWidth+x] = (byte)Luma(idx);
            else
            {
                int below = idx + width * 3;
                gray[y*ScanWidth+x] = (byte)((Luma(idx) + Luma(idx+3) + Luma(below) + Luma(below+3) + 2) / 4);
            }
        }
        var table = new double[rows+1, ScanWidth+1];
        for (int y = 0; y < rows; y++)
        {
            double line = 0;
            for (int x = 0; x < ScanWidth; x++)
            {
                int high = 0, low = 255;
                for (int v = Math.Max(y-2, 0); v <= Math.Min(rows-1, y+2); v++)
                for (int u = Math.Max(x-2, 0); u <= Math.Min(ScanWidth-1, x+2); u++)
                {
                    int level = gray[v*ScanWidth+u];
                    high = Math.Max(high, level);
                    low = Math.Min(low, level);
                }
                line += faint ? Clamp((high-low-34) / 88.0) : Clamp((high-low-70) / 120.0);
                table[y+1,x+1] = table[y,x+1] + line;
            }
        }

        double best = continuous ? .02 : .085;
        int start = 0, middle = 0, step = 0;
        for (int p = 15; p * 19 <= ScanWidth; p++)
        {
            int size = (int)Math.Round(p*1.35);
            int top = (2*p-size)/2;
            for (int y = faint ? rows/3 : 0; y+2*p <= rows; y += 2)
            for (int x = 0; x+19*p <= ScanWidth; x++)
            {
                double main = Sum(table,x,y+top,19*p,size);
                double gap = Sum(table,x+4*p,y+top,p,size) + Sum(table,x+9*p,y+top,p,size) +
                    Sum(table,x+14*p,y+top,p,size);
                double blank = Sum(table,x,y,19*p,2*p) - main;
                double score = continuous ? (main-1.75*blank)/(19*size*p) : (main - 3.4*gap - 1.25*blank)/(16*p*size);
                // Continuous rows have narrow valleys at every digit boundary.
                if (continuous && score > best) {
                    if(x<2 || x+19*p+2>ScanWidth) continue;
                    double cuts=0;
                    for(int j=0;j<=19;j++) cuts+=Sum(table,x+j*p-2,y+top,4,size);
                    score-=cuts/(20*4*size)*.95;
                }
                if (score <= best) continue;
                best = score;
                start = x;
                middle = y+p;
                step = p;
            }
        }
        if (step == 0) return false;

        // Find the baseline of each block and fit a small tilt across the four.
        double weighted = 0, total = 0;
        int band = (int)Math.Round(step*1.36);
        for (int group = 0; group < 4; group++)
        {
            double maximum = -1;
            int pos = middle;
            for (int i = middle-step/3; i <= middle+step/3; i++)
            {
                if (i-band/2 < 0 || i-band/2+band > rows) continue;
                double strength = Sum(table, start+5*step*group, i-band/2, step*4, band);
                if (strength > maximum) { maximum = strength; pos = i; }
            }
            total += pos;
            weighted += (group-1.5)*pos;
        }
        centerX = unit*(start + 9.5*step);
        if(continuous) centerX-=step*unit*.08;
        centerY = unit*total/4;
        slope = weighted/(25*step);
        pitch = unit*step;
        return true;
    }

    // Compute two views of each digit: luminance contrast and highlights
    // common to different color channels. The latter suppresses colored artwork.
    double Ink(int x, int y, int radius, bool color)
    {
        int minL = 255, maxL = 0, minB = 255, maxB = 0, minR = 255, maxR = 0;
        for (int v=Math.Max(0,y-radius); v<=Math.Min(height-1,y+radius); v++)
        for (int u=Math.Max(0,x-radius); u<=Math.Min(width-1,x+radius); u++)
        {
            int i = (v*width+u)*3;
            int l = Luma(i);
            minL=Math.Min(minL,l); maxL=Math.Max(maxL,l);
            minB=Math.Min(minB,(int)bgr[i]); maxB=Math.Max(maxB,(int)bgr[i]);
            minR=Math.Min(minR,(int)bgr[i+2]); maxR=Math.Max(maxR,(int)bgr[i+2]);
        }
        if(continuous) return Clamp((maxL-minL- (color?18:12))/(color?80.0:90.0));
        double luma = Clamp((maxL-minL-80)/130.0);
        double highlight = Clamp((maxB-86)/70.0)*Clamp((86-minL)/45.0);
        double neutral = Clamp((Math.Min(maxR-minR,maxB-minB)-43)/83.0);
        double warm = Clamp((maxB-96)/76.0)*Clamp((150-minR)/100.0);
        if (!color) return (luma+warm+highlight+neutral)/4;
        return (luma+warm+highlight+neutral+Clamp((maxB-minB-64)/100.0)+
                Clamp((maxB-88)/110.0)+Clamp((95-minR)/50.0))/6;
    }

    double[] Sample(int position, double spacing, bool color)
    {
        double cx = centerX + (position + (continuous ? 0 : position/4) - 9)*spacing;
        double cy = centerY + slope*(cx-centerX);
        double scale = spacing/CellWidth;
        int radius = Math.Max(1,(int)Math.Round(spacing/15));
        var patch = new double[PatchWidth*PatchHeight];
        for (int j=0; j<PatchHeight; j++)
        for (int i=0; i<PatchWidth; i++)
        {
            double fx=cx+(i-(PatchWidth-1)*.5)*scale;
            double fy=cy+(j-(PatchHeight-1)*.5)*scale;
            int x=(int)Math.Floor(fx), y=(int)Math.Floor(fy);
            double a=fx-x, b=fy-y;
            patch[j*PatchWidth+i] =
                (1-b)*((1-a)*Ink(x,y,radius,color)+a*Ink(x+1,y,radius,color))+
                b*((1-a)*Ink(x,y+1,radius,color)+a*Ink(x+1,y+1,radius,color));
        }
        return patch;
    }

    // Geometric digit strokes, normalized to unit length for correlation.
    static double[][] MakeTemplates(bool extended)
    {
        int[,] segments = {
            {-10,-19,10,-19}, {10,-19,10,0}, {10,0,10,19}, {-10,19,10,19},
            {-10,0,-10,19}, {-10,-19,-10,0}, {-10,0,10,0}, {0,-19,0,19}, {-8,-15,0,-15}, {-8,19,8,19}
        };
        string[] shapes = { "012345",extended ? "789" : "7","01643","01623","5612","05623","56432","012","0123456","056123" };
        var templates = new double[10][];
        for (int digit=0; digit<10; digit++)
        {

            var data = new double[CellWidth*CellHeight];
            for (int j=0; j<CellHeight; j++)
            for (int i=0; i<CellWidth; i++)
            {
                double x=(i-(CellWidth-1)*.5)*1.5, y=(j-(CellHeight-1)*.5)*1.5;
                foreach (char ch in shapes[digit])
                {
                    int s=ch-'0';
                    double px=extended && digit==0 ? x*1.16 : x;
                    double dx=px-Math.Max(segments[s,0],Math.Min(px,segments[s,2]));
                    double dy=y-Math.Max(segments[s,1],Math.Min(y,segments[s,3]));
                    double alpha=Clamp((5.5-Math.Sqrt(dx*dx+dy*dy))/4);
                    int ix=j*CellWidth+i;
                    data[ix]=Math.Max(data[ix],alpha);
                }
            }
            double mean=data.Average();
            double norm=Math.Sqrt(data.Sum(v=>(v-mean)*(v-mean)));
            templates[digit]=data.Select(v=>(v-mean)/norm).ToArray();
        }
        return templates;
    }

    double[] Scores(double[] patch)
    {
        var scores=new double[10];
        for (int dy=0; dy<=2*Margin; dy++)
        for (int dx=0; dx<=2*Margin; dx++)
        {
            double sum=0, squares=0;
            for (int y=0; y<CellHeight; y++)
            for (int x=0; x<CellWidth; x++)
            {
                double v=patch[(y+dy)*PatchWidth+x+dx];
                sum+=v;
                squares+=v*v;
            }
            double variance=squares-sum*sum/(CellWidth*CellHeight);
            if (variance < 1) continue;
            double norm=Math.Sqrt(variance);
            for (int digit=0; digit<10; digit++)
            {
                double dot=0;
                var mask=(continuous ? ContinuousTemplates : Templates)[digit];
                for (int y=0; y<CellHeight; y++)
                {
                    int offset=(y+dy)*PatchWidth+dx;
                    for (int x=0; x<CellWidth; x++) dot+=mask[y*CellWidth+x]*patch[offset+x];
                }
                scores[digit]=Math.Max(scores[digit],dot/norm);
            }
        }
        return scores;
    }

    string Recognize()
    {
        var votes = new Dictionary<string,int>();
        foreach (double factor in (continuous ? new[]{1.0,.99,.98,1.01} : new[]{1.0, .98, 1.02}))
        foreach (bool color in new[]{false,true})
        {
            var chars=new char[continuous ? 19 : 16];
            double total=0;
            for (int i=0; i<chars.Length; i++)
            {
                double[] scores=Scores(Sample(i,pitch*factor,color));
                double max=scores.Max();
                if(max<.34) break;
                chars[i]=(char)('0'+Array.IndexOf(scores,max));
                total+=max;
            }
            if (total/chars.Length < .58 || chars[chars.Length-1]==0) continue;
            string result=new string(chars);
            int count;
            votes.TryGetValue(result,out count);
            votes[result]=count+1;
        }
        // The checksum only rejects a result. It never supplies or changes a digit.
        if (votes.Count==0) return null;
        var ranked=votes.OrderByDescending(v=>v.Value).ToArray();
        var first=ranked[0];
        if (continuous && first.Value<3) return null;
        if (first.Value<2 || (ranked.Length>1 && first.Value==ranked[1].Value)) return null;
        return CardParser.IsValidNumber(first.Key) ? first.Key : null;
    }
}



