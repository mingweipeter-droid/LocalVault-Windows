using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Raised numbers reflect the light on one edge and cast a shadow on the
// opposite edge. Re-align the two edges before testing geometric strokes.
// This fallback only runs near an expiry caption after regular OCR abstains.
internal static class ReliefDate
{
    const int W=34, H=51, P=42, Margin=5;
    static readonly double[][] Shapes = Templates();
    static double Unit(double x) { return Math.Min(1,Math.Max(0,x)); }
    static double[][] Templates()
    {
        // Normalized single-line outlines for 0..9, slash, and a rounded 3.
        string[] paths = {
            "25,0 75,0 100,15 100,85 75,100 25,100 0,85 0,15 25,0",
            "50,0 50,100",
            "0,18 15,4 40,0 80,0 100,12 100,31 0,91 0,100 100,100",
            "0,0 100,0 45,43 75,43 100,58 100,82 80,98 24,100 0,86",
            "75,98 75,0 0,67 100,67",
            "100,0 0,0 0,45 80,45 100,60 100,86 80,100 0,100",
            "92,0 48,5 0,50 0,85 18,100 85,100 100,86 100,58 80,48 0,48",
            "0,0 100,0 28,100",
            "20,48 0,36 0,12 20,0 80,0 100,12 100,36 80,48 20,48 0,60 0,86 20,100 80,100 100,86 100,60 80,48",
            "5,100 48,96 100,50 100,15 82,0 15,0 0,14 0,42 20,52 100,52",
            "100,0 0,100",
            "0,9 18,0 82,0 100,15 100,35 75,48 36,48 75,48 100,62 100,85 82,100 20,100 0,90"
        };
        var result=new double[paths.Length][];
        for(int c=0;c<paths.Length;c++)
        {
            var points=paths[c].Split(' ').Select(s=>s.Split(',')).Select(p=>
                new Point(6+.21*Int32.Parse(p[0]),5+.40*Int32.Parse(p[1]))).ToArray();
            var values=new double[W*H];
            for(int y=0;y<H;y++)
            for(int x=0;x<W;x++)
            for(int j=1;j<points.Length;j++)
            {
                var delta=points[j]-points[j-1];
                var diff=new Point(x,y)-points[j-1];
                double t=Unit(Vector.Multiply(diff,delta)/delta.LengthSquared);
                double weight=Unit((5.65-(diff-t*delta).Length)/4);
                values[y*W+x]=Math.Max(values[y*W+x],weight);
            }
            double mean=values.Average();
            double norm=Math.Sqrt(values.Sum(v=>(v-mean)*(v-mean)));
            result[c]=values.Select(v=>(v-mean)/norm).ToArray();
        }
        return result;
    }

    static double[] Scores(double[] band,int stride,int index)
    {
        var scores = new double[11];
        for(int y0=0;y0<=2*Margin;y0++)
        for(int x0=0;x0<=2*Margin;x0++)
        {
            double sum=0,sq=0;
            for(int y=0;y<H;y++)
            {
                int baseIndex=(y+y0)*stride+index*P+x0;
                for(int x=0;x<W;x++){double v=band[baseIndex+x]; sum+=v;sq+=v*v;}
            }
            double variance=sq-sum*sum/(W*H);
            if (variance<3) continue;
            double norm=Math.Sqrt(variance);
            for(int c=0;c<Shapes.Length;c++)
            {
                var path=Shapes[c];
                double dot=0;
                for(int y=0;y<H;y++)
                {
                    int off=(y+y0)*stride+index*P+x0;
                    for(int x=0;x<W;x++) dot+=path[y*W+x]*band[off+x];
                }
                int key=c==11 ? 3 : c;
                scores[key]=Math.Max(scores[key],dot/norm);
            }
        }
        return scores;
    }

    static double[] Relief(byte[] rgb,int w,int h,double cx,double cy,double pitch,
        int light,int shade,int dx,int dy,int radius)
    {
        const int width=W+4*P+2*Margin,height=H+2*Margin;
        var mask=new double[width*height];
        var band=new double[width*height];
        double scale=pitch/P;
        for(int y=0;y<height;y++)
        for(int x=0;x<width;x++)
        {
            int col=(int)Math.Round(cx+(x-(width-1)*.5)*scale);
            int row=(int)Math.Round(cy+(y-height/2)*scale);
            int u=(int)Math.Round(col-dx*scale),v=(int)Math.Round(row+dy*scale);
            double a=(col>=0 && col<w && row>=0 && row<h) ?
                Unit((rgb[3*(row*w+col)]-light)/55.0) : 0;
            double b=(u>=0 && u<w && v>=0 && v<h) ?
                Unit((shade-rgb[3*(v*w+u)+2])/38.0) : 0;
            mask[y*width+x]=Math.Max(a,b);
        }
        for(int y=0;y<height;y++)
        for(int x=0;x<width;x++)
        {
            double peak=0;
            for(int j=Math.Max(0,y-radius);j<=Math.Min(height-1,y+radius);j++)
            for(int i=Math.Max(0,x-radius);i<=Math.Min(width-1,x+radius);i++)
                peak=Math.Max(peak,mask[j*width+i]);
            band[y*width+x]=peak;
        }
        for(int y=2;y<height-2;y++)
        for(int x=2;x<width-2;x++)
        {
            double sum=0;
            for(int j=-2;j<=2;j++)
            for(int i=-2;i<=2;i++)
                sum+=band[(y+j)*width+x+i]*(3-Math.Abs(i))*(3-Math.Abs(j));
            mask[y*width+x]=sum/81;
        }
        return mask;
    }

    static string Decode(byte[] rgb,int w,int h,double cx,double cy,double pitch)
    {
        int[,] settings={{72,80,2,9,1},{60,80,3,10,1},{72,75,0,8,2},{90,85,3,8,2},{78,95,1,11,2}};
        var votes=new Dictionary<string,int>();
        for(int n=0;n<settings.GetLength(0);n++)
        {
            var band=Relief(rgb,w,h,cx,cy,pitch,settings[n,0],settings[n,1],settings[n,2],settings[n,3],settings[n,4]);
            var chars=new char[5];
            double strength=0, margin=0;
            for(int j=0;j<5;j++)
            {
                var s=Scores(band,W+4*P+2*Margin,j);
                int k=Array.IndexOf(s,s.Max());
                if((j==2)!=(k==10) || s[k]<.47) break;
                double distance=s[k]-s.Where((v,i)=>i!=k).Max();
                if(distance<.013) break;
                chars[j]=k==10 ? '/' : (char)('0'+k);
                strength+=s[k]; margin+=distance;
            }
            if(chars[4]==0 || strength<2.90 || margin<.32) continue;
            int month=(chars[0]-'0')*10+chars[1]-'0';
            if(month<1 || month>12) continue;
            string value=new string(chars);
            int seen; votes.TryGetValue(value,out seen); votes[value]=seen+1;
        }
        return votes.Count==1 && votes.First().Value>=3 ? votes.First().Key : "";
    }

    // Downsampling may remove the small caption entirely. Within the area
    // just below the detected number row, require five evenly spaced marks
    // and a distinct slash. Never infer the date from the card number.
    static string Unlabelled(BitmapSource face)
    {
        var region=EmbossedReader.DateArea(face);
        if(region.IsEmpty || region.Height<28) return "";
        int w=region.Width,h=region.Height;
        var rgb=new byte[w*h*3];
        try
        {
            var area=new CroppedBitmap(face,region);
            new FormatConvertedBitmap(area,PixelFormats.Bgr24,null,0).CopyPixels(rgb,w*3,0);
            var projection=new double[w+1];
            for(int y=(int)(h*.19);y<h*.92;y++)
            for(int x=0;x<w;x++)
            {
                int p=3*(y*w+x);
                projection[x]+=Unit(Math.Max((rgb[p]-72)/45.0,(72-rgb[p+2])/40.0));
            }
            var answers=new HashSet<string>();
            var tried=new List<Point>();
            foreach(double threshold in new[]{.066,.043,.081,.105})
            {
                var centers=new List<double>();
                int start=-1;
                for(int x=0;x<=w;x++)
                {
                    if(projection[x]>=threshold*h)
                    {
                        if(start<0) start=x;
                        continue;
                    }
                    if(start<0) continue;
                    double span=x-start;
                    if(span>=h*.057 && span<=h*.44) centers.Add((x+start-1)*.5);
                    start=-1;
                }
                for(int i=0;i+4<centers.Count;i++)
                {
                    double pitch=(centers[i+4]-centers[i])/4;
                    if(pitch<h*.30 || pitch>h*.54) continue;
                    double cx=centers.Skip(i).Take(5).Average();
                    if(Enumerable.Range(0,5).Any(j=>Math.Abs(centers[i+j]-cx-(j-2)*pitch)>pitch*.19)) continue;
                    if(tried.Any(t=>Math.Abs(t.X-cx)<.7 && Math.Abs(t.Y-pitch)<.25)) continue;
                    if(tried.Count>=5) break;
                    tried.Add(new Point(cx,pitch));
                    string value=Decode(rgb,w,h,cx,h*.51,pitch);
                    if(value!="") answers.Add(value);
                }
            }
            return answers.Count==1 ? answers.Single() : "";
        }
        finally { Array.Clear(rgb,0,rgb.Length); }
    }

    internal static string Read(BitmapSource face,Windows.Media.Ocr.OcrResult page)
    {
        var results=new HashSet<string>();
        foreach(var line in page.Lines.Where(l=>l.Words.Count>0))
        {
            string caption=String.Concat(line.Text.Where(Char.IsLetterOrDigit)).ToUpperInvariant();
            if(!caption.StartsWith("MONTH") && !caption.StartsWith("M0NTH")) continue;
            double left=line.Words.Min(v=>v.BoundingRect.X),top=line.Words.Min(v=>v.BoundingRect.Y);
            double right=line.Words.Max(v=>v.BoundingRect.X+v.BoundingRect.Width);
            double size=line.Words.Max(v=>v.BoundingRect.Height);
            if(size<8 || size>face.PixelHeight/10 || right-left<4*size) continue;
            double step=(right-left)/3.8;
            if(step<1.3*size || step>2.6*size) step=1.85*size;
            int x0=Math.Max(0,(int)(left-step)),y0=Math.Max(0,(int)(top+.87*size));
            int w=Math.Min(face.PixelWidth-x0,(int)Math.Ceiling(7.6*step));
            int h=Math.Min(face.PixelHeight-y0,(int)Math.Ceiling(2.1*step));
            if(w<5*step || h<1.6*step) continue;
            var area=new CroppedBitmap(face,new Int32Rect(x0,y0,w,h));
            var rgb=new byte[w*h*3];
            try
            {
                new FormatConvertedBitmap(area,PixelFormats.Bgr24,null,0).CopyPixels(rgb,w*3,0);
                double cx=left-x0+step*2.65,cy=top+size-y0+.82*step;
                string answer=Decode(rgb,w,h,cx,cy,step);
                if(answer!="") results.Add(answer);
            }
            finally {Array.Clear(rgb,0,rgb.Length);}
        }
        if (results.Count > 1) return "";
        return results.Count==1 ? results.Single() : Unlabelled(face);
    }
}
