using System.Diagnostics;
using System.IO;
using ITool;

static class QualityCases
{
    public static int Run(string folder,string mode)
    {
        ModelStore.Current=new ModelStore(folder);
        for(int k=0;k<10;k++)
        {
            var path=Path.Combine(folder,k+".png");
            var original=Processor.View(path,[]).Bitmap;
            int w=original.PixelWidth,h=original.PixelHeight;
            byte[] reference=new byte[w*h*4],actual=new byte[w*h*4],mask=new byte[w*h];
            bool compact=mode is "compact" or "compact16" or "compact8";
            bool repair=compact||mode is "single" or "multi";
            Edit operation;
            if(repair)
            {
                original.CopyPixels(reference,w*4,0);
                void Mark(int x,int y)
                {
                    var (mw,mh)=compact?(108,126):(104,32);
                    for(int j=0;j<mh;j++)Array.Fill(mask,(byte)255,(y+j)*w+x,mw);
                }
                Mark(w/6,h/4);
                if(mode=="multi")Mark(w*3/4,h*3/4);
                operation=new Repair(w,h,mask,true,mode switch
                {
                    "compact8"=>RepairPrecision.INT8,
                    "compact16"=>RepairPrecision.FP16,
                    _=>RepairPrecision.FP32
                });
            }
            else
            {
                Processor.View(Path.Combine(folder,k+"_alpha.png"),[]).Bitmap.CopyPixels(reference,w*4,0);
                operation=new Cutout(2,default,0,Quality:Enum.Parse<CutoutQuality>(mode));
            }
            var sw=Stopwatch.StartNew();
            Processor.View(path,[operation]).Bitmap.CopyPixels(actual,w*4,0);
            sw.Stop();
            long error=0,n=0,soft=0,ns=0;
            for(int i=0;i<mask.Length;i++)
            {
                int p=i*4;
                if(repair)
                {
                    for(int c=0;c<3;c++)
                    {
                        int d=Math.Abs(reference[p+c]-actual[p+c]);
                        if(mask[i]!=0){error+=d;n++;}
                        else if(d!=0)throw new Exception("Changed unmarked pixel");
                    }
                }
                else
                {
                    int a=reference[p],d=Math.Abs(actual[p+3]-a);
                    error+=d;n++;
                    if(a>10&&a<245){soft+=d;ns++;}
                }
            }
            Console.WriteLine(FormattableString.Invariant($"{mode} {k} {error/(double)n:F4} {soft/(double)Math.Max(1,ns):F4} {sw.ElapsedMilliseconds} {Process.GetCurrentProcess().PeakWorkingSet64/1048576}"));
        }
        return 0;
    }
}
