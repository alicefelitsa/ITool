using System.IO;
using ImageMagick;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ITool;

public abstract record Edit;
public record Resize(int Width, int Height, int Percent = 0) : Edit
{
    public static long Scale(long side,int numerator,long denominator)=>
        Math.Max(1,(long)Math.Round((decimal)side*numerator/denominator));
}
public record Crop(int X, int Y, int Width, int Height) : Edit;
public record Transform(string Kind) : Edit;
public enum CutoutQuality { Fast, Balanced, Precise, Legacy }
public record Cutout(int Mode, Color Color, double Tolerance, string PreviousFormat = Output.Original,
    CutoutQuality Quality = CutoutQuality.Fast) : Edit
{
    internal ModelPackage? Package=>Mode==2?ModelStore.Current.ForCutout(Quality):null;
    internal int MaskSize=>Quality is CutoutQuality.Fast or CutoutQuality.Legacy?320:1024;
}
public record Output(string Format, int Quality, bool PreserveJpegQuality = true)
{
    public const string Original = "原格式";
    public bool CopiesOriginal(string path,Edit[] edits)=>Format==Original&&
        (PreserveJpegQuality||Resolve(path).Format!="JPG")&&
        edits.All(edit=>edit is Resize {Width:0,Height:0,Percent:100});

    public Output Resolve(string path)
    {
        if(Format!=Original)return this;
        var ext=Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        var format=ext switch {"JPEG"=>"JPG","TIF"=>"TIFF",_=>ext};
        if(!Processor.Formats.Contains(format))throw new ArgumentException("不支持此原始格式。");
        return this with { Format=format };
    }
}
public record Preview(BitmapSource Bitmap, long Bytes);

public static class Processor
{
    public static readonly string[] Formats = ["PNG","JPG","WEBP","BMP","ICO","TIFF"];
    static void Validate(long w,long h)
    {
        if (w < 1 || h < 1 || w > 32768 || h > 32768 || w*h > 60000000)
            throw new ArgumentException("尺寸超出范围。单边最多 32768 像素，总计最多 6000 万像素。");
    }

    readonly record struct JpegSource(uint Quality,string? Sampling);

    static MagickImage Render(string path, IEnumerable<Edit> edits,CancellationToken token,Action<int,string>? report,out JpegSource jpeg)
    {
        token.ThrowIfCancellationRequested();
        report?.Invoke(1,"读取图片");
        var info = new MagickImageInfo(path);
        Validate(info.Width,info.Height);
        var im = new MagickImage(path);
        try
        {
            // Capture the per-file estimate before orientation, metadata removal or pixel replacement.
            jpeg=im.Format==MagickFormat.Jpeg?new(im.Quality,im.GetAttribute("jpeg:sampling-factor")):default;
            im.AutoOrient();
            im.ColorSpace = ColorSpace.sRGB;
            im.Strip();
            foreach (var step in edits)
            {
                token.ThrowIfCancellationRequested();
                switch(step)
                {
                    case Resize {Width:0,Height:0,Percent:100}: break;
                    case Resize r:
                        long w = r.Percent>0?Resize.Scale(im.Width,r.Percent,100):
                            r.Width>0?r.Width:Resize.Scale(im.Width,r.Height,im.Height);
                        long h = r.Percent>0?Resize.Scale(im.Height,r.Percent,100):
                            r.Height>0?r.Height:Resize.Scale(im.Height,r.Width,im.Width);
                        Validate(w,h);
                        im.FilterType = FilterType.Lanczos;
                        im.Resize(new MagickGeometry((uint)w,(uint)h){IgnoreAspectRatio=true});
                        break;
                    case Crop c:
                        if(c.X<0 || c.Y<0 || c.Width<1 || c.Height<1 ||
                           (long)c.X+c.Width>im.Width || (long)c.Y+c.Height>im.Height)
                            throw new ArgumentException("裁剪框超出图片范围，请重新框选。");
                        im.Crop(new MagickGeometry(c.X,c.Y,(uint)c.Width,(uint)c.Height));
                        im.ResetPage();
                        break;
                    case Transform t:
                        if(t.Kind=="flip") im.Flop();
                        else if(t.Kind=="vertical") im.Flip();
                        else im.Rotate(t.Kind=="left" ? -90 : 90);
                        break;
                    case Repair repair: Inpaint.Run(im,repair,token,report); break;
                    case Cutout cut: Remove(im,cut,token,report); break;
                }
            }
            return im;
        }
        catch { im.Dispose(); throw; }
    }

    public static void CheckEdits(string path,Edit[] edits,CancellationToken token,Action<int,string>? report)
    {
        using var image=Render(path,edits,token,report,out _);
    }

    static byte[] Pixels(MagickImage im)
    {
        using var px = im.GetPixels();
        return px.ToByteArray(PixelMapping.BGRA)!;
    }

    static void Remove(MagickImage im,Cutout cut,CancellationToken token,Action<int,string>? report)
    {
        int w=(int)im.Width,h=(int)im.Height;
        var data=Pixels(im);
        if(cut.Mode==2)
        {
            var gray=AiMask.Predict(im,cut,token,report);
            token.ThrowIfCancellationRequested();
            report?.Invoke(4,"合成透明背景");
            uint size=(uint)cut.MaskSize;
            using var mask=new MagickImage(gray,new PixelReadSettings(size,size,StorageType.Char,"I"));
            mask.Resize(new MagickGeometry(im.Width,im.Height){IgnoreAspectRatio=true});
            using var mp=mask.GetPixels();
            var alpha=mp.ToByteArray("R")!;
            MatteEdges.Refine(data,alpha,w,h,cut.Quality,token);
            for(int i=0;i<w*h;i++) data[i*4+3]=(byte)((data[i*4+3]*alpha[i]+127)/255);
        }
        else
        {
            Color At(int i)=>Color.FromArgb(data[i+3],data[i+2],data[i+1],data[i]);
            var bg=cut.Color;
            if(cut.Mode==0)
            {
                var corners=new[]{At(0),At(4*w-4),At(data.Length-4*w),At(data.Length-4)};
                bg=corners.Where(c=>c.A>0).GroupBy(c=>c).OrderByDescending(g=>g.Count()).FirstOrDefault()?.Key ?? Colors.White;
            }
            for(int i=0;i<data.Length;i+=4)
            {
                int d=Math.Max(Math.Abs(data[i]-bg.B),Math.Max(Math.Abs(data[i+1]-bg.G),Math.Abs(data[i+2]-bg.R)));
                double opacity=Math.Clamp((d-cut.Tolerance)/8,0,1);
                data[i+3]=(byte)Math.Round(data[i+3]*opacity);
            }
        }
        im.ReadPixels(data,new PixelReadSettings(im.Width,im.Height,StorageType.Char,"BGRA"));
    }

    static byte[] Encode(MagickImage im,Output output,JpegSource jpeg)
    {
        if(output.Format is "JPG" or "BMP")
        {
            im.BackgroundColor=MagickColors.White;
            im.Alpha(AlphaAction.Remove);
            im.Alpha(AlphaAction.Off);
        }
        if(output.Format=="ICO" && Math.Max(im.Width,im.Height)>256)
            im.Resize(256,256);
        if(output.Format=="JPG"&&output.PreserveJpegQuality&&jpeg.Quality is >=1 and <=100)
        {
            im.Quality=jpeg.Quality;
            if(!string.IsNullOrEmpty(jpeg.Sampling))
                im.Settings.SetDefine(MagickFormat.Jpeg,"sampling-factor",jpeg.Sampling);
        }
        else if(output.Format is "JPG" or "WEBP")im.Quality=(uint)output.Quality;
        return im.ToByteArray(output.Format switch {
            "JPG"=>MagickFormat.Jpeg,"WEBP"=>MagickFormat.WebP,"ICO"=>MagickFormat.Ico,
            "TIFF"=>MagickFormat.Tiff,"BMP"=>MagickFormat.Bmp,_=>MagickFormat.Png });
    }

    internal static (int Width,int Height,long Bytes) MeasureExport(string path,Edit[] edits,Output output,CancellationToken token)
    {
        using var im=Render(path,edits,token,null,out var jpeg);
        token.ThrowIfCancellationRequested();
        var bytes=Encode(im,output.Resolve(path),jpeg);
        return ((int)im.Width,(int)im.Height,bytes.LongLength);
    }

    public static Preview View(string path,Edit[] edits,Output? output=null,CancellationToken token=default,Action<int,string>? report=null)
    {
        using var im=Render(path,edits,token,report,out var jpeg);
        token.ThrowIfCancellationRequested();
        report?.Invoke(5,"生成预览");
        long size=0;
        if(output?.CopiesOriginal(path,edits)==true)size=new FileInfo(path).Length;
        else if(output!=null)
        {
            output=output.Resolve(path);
            var bytes=Encode(im,output,jpeg);
            size=bytes.Length;
            if(output.Format=="ICO") im.Read(bytes,MagickFormat.Ico);
            else im.Read(bytes);
        }
        int w=(int)im.Width,h=(int)im.Height;
        var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,Pixels(im),w*4);
        token.ThrowIfCancellationRequested();
        bitmap.Freeze();
        return new(bitmap,size);
    }

    public static string Save(string path,Edit[] edits,Output output,string folder,CancellationToken token=default,Action<int,string>? report=null)
    {
        string extension=output.Format==Output.Original?Path.GetExtension(path):"."+output.Format.ToLowerInvariant();
        token.ThrowIfCancellationRequested();
        var resolved=output.Resolve(path);
        string stem=Path.GetFileNameWithoutExtension(path);
        var temp=Path.Combine(folder,Guid.NewGuid()+".tmp");
        try
        {
            if(output.CopiesOriginal(path,edits))
            {
                // Validate the header even for a queued file that was never previewed.
                var info=new MagickImageInfo(path);
                Validate(info.Width,info.Height);
                report?.Invoke(5,"复制原文件");
                using var input=File.OpenRead(path);
                using var copy=new FileStream(temp,FileMode.CreateNew,FileAccess.Write);
                var buffer=new byte[81920];
                int read;
                while((read=input.Read(buffer))!=0)
                {
                    token.ThrowIfCancellationRequested();
                    copy.Write(buffer,0,read);
                }
            }
            else
            {
                using var im=Render(path,edits,token,report,out var jpeg);
                token.ThrowIfCancellationRequested();
                report?.Invoke(5,"编码图片");
                var bytes=Encode(im,resolved,jpeg);
                token.ThrowIfCancellationRequested();
                report?.Invoke(5,"保存文件");
                File.WriteAllBytes(temp,bytes);
            }
            for(int n=1;;n++)
            {
                token.ThrowIfCancellationRequested();
                string suffix=n==1 ? "_已处理" : $"_已处理 ({n})";
                int length=Math.Min(stem.Length,255-suffix.Length-extension.Length);
                if(length>0&&char.IsHighSurrogate(stem[length-1]))length--;
                string dest=Path.Combine(folder,stem[..length]+suffix+extension);
                if(Directory.Exists(dest))continue;
                try { File.Move(temp,dest); return dest; }
                catch(IOException) when(File.Exists(dest)) {}
            }
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
}


