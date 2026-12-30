using ITool;
using ImageMagick;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Diagnostics;
using System.IO.Compression;

static class ReleaseCases
{
    static void TestUpdate(string root,Action<bool,string> check)
    {
        string target=Directory.CreateDirectory(Path.Combine(root,"绿色 版")).FullName;
        string source=Directory.CreateDirectory(Path.Combine(root,"stage")).FullName;
        string backup=Path.Combine(root,"backup");
        var exe=Path.Combine(target,"ITool.exe");
        var custom=Path.Combine(target,"我的照片.png");
        var extra=Path.Combine(target,"new.dll");
        string legacy=Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName;
        string models=Path.Combine(target,"Models");
        byte[] bytes=[1,2,3,4];
        var package=new ModelPackage(models,"test","test",0,"","u2net.onnx",bytes.Length,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        string old=Path.Combine(legacy,"u2net.onnx");
        File.WriteAllBytes(old,bytes);
        File.WriteAllText(models,"blocked");
        try {package.MigrateFrom(legacy);} catch(IOException){}
        check(File.Exists(old),"migration preserves source on write failure");
        File.Delete(models);
        package.MigrateFrom(legacy);
        check(!File.Exists(old)&&package.Valid(),"migrate verified model");
        package.MigrateFrom(models);
        File.WriteAllBytes(old,[4,3,2,1]);
        try {package.MigrateFrom(legacy);} catch(InvalidDataException){}
        check(File.Exists(old)&&package.Valid(),"preserve invalid legacy file and valid destination");
        File.WriteAllBytes(old,bytes);
        package.MigrateFrom(legacy);
        check(!File.Exists(old)&&package.Valid(),"remove verified duplicate");
        var store=new ModelStore(models);
        File.WriteAllText(old,"custom");
        check(store.MigrateFrom(legacy)&&File.ReadAllText(old)=="custom"&&package.Valid(),
            "preserve unrelated files named u2net.onnx in both locations");
        check(Enum.GetValues<CutoutQuality>().Length==3&&store.ForCutout(CutoutQuality.Balanced)?.Name=="IS-Net",
            "three cutout tiers with IS-Net even when an old filename exists");
        File.WriteAllText(exe,"old");
        File.WriteAllText(custom,"untouched");
        void Stage()
        {
            Directory.CreateDirectory(Path.Combine(source,"Models"));
            File.WriteAllText(Path.Combine(source,"Models","u2net.onnx"),"unexpected");
            File.WriteAllText(Path.Combine(source,"Models","u2netp.onnx"),"new");
            File.WriteAllText(Path.Combine(source,"ITool.exe"),"new");
            File.WriteAllText(Path.Combine(source,"new.dll"),"dependency");
        }
        Stage();
        bool failed=false;
        try { PortableUpdate.ReplaceFiles(source,target,backup,()=>throw new IOException("failed restart")); }
        catch(IOException){failed=true;}
        check(failed&&File.ReadAllText(exe)=="old"&&!File.Exists(extra),"rollback on failed restart");
        check(File.ReadAllBytes(package.FilePath).SequenceEqual(bytes),"rollback retains downloaded model");
        Stage();
        failed=false;
        using(var locked=File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            try { PortableUpdate.ReplaceFiles(source,target,backup,()=>{}); }
            catch(IOException){failed=true;}
        }
        check(failed&&File.ReadAllText(exe)=="old"&&!File.Exists(extra),"locked executable preserves installation");
        Stage();
        bool restarted=false;
        PortableUpdate.ReplaceFiles(source,target,backup,()=>restarted=true);
        check(File.ReadAllBytes(package.FilePath).SequenceEqual(bytes)&&File.ReadAllText(Path.Combine(models,"u2netp.onnx"))=="new","update retains optional weights and refreshes builtins");
        check(restarted&&File.ReadAllText(exe)=="new"&&File.ReadAllText(custom)=="untouched"&&File.Exists(extra),"in-place update keeps personal files");
        using var bad=new MemoryStream();
        using(var zip=new ZipArchive(bad,ZipArchiveMode.Create,true))zip.CreateEntry("ITool/../outside.dll");
        bad.Position=0;
        failed=false;
        try {PortableUpdate.Verify(bad,new string('0',64));} catch(InvalidDataException){failed=true;}
        check(failed,"reject bad update digest");
        bad.Position=0;
        failed=false;
        try {PortableUpdate.Extract(bad,source,new Version(1,5,3),default);} catch(InvalidDataException){failed=true;}
        check(failed&&!File.Exists(Path.Combine(root,"outside.dll")),"reject path traversal in update");
    }

    static void TestMatte(Action<bool,string> check)
    {
        foreach(var quality in Enum.GetValues<CutoutQuality>())
        {
            foreach(byte a in new byte[]{0,5,127,250,255})
            {
                byte[] mask=[a];
                MatteEdges.Refine([10,20,30,255],mask,1,1,quality,default);
                int expected=quality is CutoutQuality.Fast or CutoutQuality.Balanced?
                    a switch {5=>0,250=>255,_=>a}:a;
                check(mask[0]==expected,$"matte {quality} single pixel {a}");
            }
            byte[] edge=[0,0,0,64,255,255,255,255,255];
            byte[] horizontal=[..edge],vertical=[..edge];
            var pixels=new byte[edge.Length*4];
            MatteEdges.Refine(pixels,horizontal,9,1,quality,default);
            MatteEdges.Refine(pixels,vertical,1,9,quality,default);
            check(horizontal.SequenceEqual(vertical)&&horizontal[3]==115
                &&horizontal.Where((_,i)=>i!=3).SequenceEqual(edge.Where((_,i)=>i!=3)),
                $"matte {quality} symmetric filtering and unchanged endpoints");
        }
        bool cancelled=false;
        try{MatteEdges.Refine(new byte[4],[100],1,1,CutoutQuality.Fast,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled,"cancel matte refinement");
    }

    static void TestSingleInstance(string root,Action<bool,string> check)
    {
        string name="ITool-test-"+Guid.NewGuid().ToString("N");
        string file=Path.Combine(root,"中文 图片.png");
        File.WriteAllBytes(file,[]);
        using(var first=new SingleInstance(name))
        {
            check(first.IsPrimary,"first launch owns window");
            var received=new List<string[]>();
            var listener=first.ListenAsync(received.Add);
            var sender=Task.Run(()=>
            {
                using var second=new SingleInstance(name);
                if(second.IsPrimary)return false;
                second.Forward([]);
                second.Forward([file]);
                return true;
            });
            var watch=Stopwatch.StartNew();
            while((!sender.IsCompleted||received.Count<2)&&watch.ElapsedMilliseconds<8000&&!listener.IsCompleted)
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},
                    System.Windows.Threading.DispatcherPriority.Background);
                Thread.Sleep(10);
            }
            check(sender.IsCompletedSuccessfully&&sender.Result,"second launch reuses first window");
            check(received.Count==2&&received[0].Length==0&&received[1].SequenceEqual([file]),"forward activation and file");
        }
        using var next=new SingleInstance(name);
        check(next.IsPrimary,"normal exit permits restart");
    }

    public static void Run(string root,Action<bool,string> check)
    {
        TestMatte(check);
        var compact=new Inpaint.Region(245,538,352,663);
        byte[] scene=new byte[960*1280*4],selection=new byte[960*1280];
        int Side(Inpaint.Region box)=>Inpaint.ContextSide(box,960,1280,scene,selection);
        check(Side(compact)==504,"all AI repair modes use fourfold context on compact marks");
        int Context(int w,int h)=>Side(new(0,0,w-1,h-1));
        check(Context(104,32)==156&&Context(32,104)==156,"long marks keep original context in both directions");
        check(Context(120,60)==300&&Context(120,40)==180&&Context(120,100)==480,
            "padding tapers with aspect ratio");
        check(Context(500,10)==750&&Context(200,190)==512,"large marks keep existing resolution");
        check(Context(1,1)==128&&Inpaint.ContextSide(new(0,0,20,20),32,60,scene,selection)==60,
            "context handles tiny images");
        for(int y=500;y<700;y++)
        for(int x=210;x<390;x++)scene[(y*960+x)*4]=(byte)((x+y)%2*255);
        check(Side(compact)==189,"preserve textured surroundings");
        Array.Fill(selection,(byte)1);
        check(Side(compact)==189,"no visible context keeps original scale");
        for(int y=500;y<700;y++)
        for(int x=210;x<390;x++)
            if(x<245||x>352||y<538||y>663)scene[(y*960+x)*4]=0;
        Array.Clear(selection);
        for(int y=538;y<=663;y++)Array.Fill(selection,(byte)1,y*960+245,108);
        check(Side(compact)==504,"marked texture cannot change context");
        const int width=1200;
        byte[] marks=new byte[width*800];
        var regions=new List<Inpaint.Region>();
        void Partition()
        {
            regions.Clear();
            Inpaint.Split(marks,width,new(0,0,width-1,799),regions,3,default);
        }
        marks[0]=marks[799*width+1199]=marks[1199]=255;
        Partition();
        check(regions.Count==3&&regions.All(r=>r.Left==r.Right&&r.Top==r.Bottom),"separate distant marks at image edges");
        Array.Clear(marks);
        Array.Fill(marks,(byte)255,0,width);
        Partition();
        check(regions.Count==1&&regions[0].Right==1199,"do not split a continuous stroke");
        Array.Clear(marks);
        for(int y=0;y<800;y+=180)
            for(int x=0;x<width;x+=180)marks[y*width+x]=255;
        Partition();
        check(regions.Count<=8&&Enumerable.Range(0,marks.Length).Where(i=>marks[i]!=0).All(i=>
            regions.Count(r=>i%width>=r.Left&&i%width<=r.Right&&i/width>=r.Top&&i/width<=r.Bottom)==1),
            "bounded partitions cover every marked pixel exactly once");
        TestSingleInstance(root,check);
        Task.Run(()=>IncrementalCases.Run(root,check)).GetAwaiter().GetResult();
        TestUpdate(root,check);
        var desktop=Directory.CreateDirectory(Path.Combine(root,"测试桌面")).FullName;
        var app=Path.Combine(root,"ITool.exe");
        var lnk=Path.Combine(desktop,"ITool.lnk");
        File.Copy(Environment.ProcessPath!,app);
        var shared=Directory.CreateDirectory(Path.Combine(root,"公共桌面")).FullName;
        void EnsureLink()=>DesktopShortcut.Ensure(desktop,app,shared);
        EnsureLink();
        check(File.Exists(lnk),"desktop shortcut created");
        var initial=File.ReadAllBytes(lnk);
        var stamp=File.GetLastWriteTimeUtc(lnk);
        EnsureLink();
        check(File.GetLastWriteTimeUtc(lnk)==stamp&&Directory.GetFiles(desktop).Length==1,"desktop shortcut reused");
        var moved=Path.Combine(desktop,"ITool.exe");
        File.Move(app,moved);
        DesktopShortcut.Ensure(desktop,moved,shared);
        check(!initial.SequenceEqual(File.ReadAllBytes(lnk)),"desktop shortcut refreshed after move");
        File.Delete(lnk);
        DesktopShortcut.Ensure(desktop,moved,shared);
        check(File.Exists(lnk),"desktop shortcut recreated on restart");
        File.Delete(lnk);
        File.Move(moved,app);
        EnsureLink();
        check(File.Exists(lnk),"desktop shortcut recreated after upgrade");
        var renamed=Path.Combine(desktop,"图片工具.lnk");
        File.Move(lnk,renamed);
        EnsureLink();
        check(!File.Exists(lnk)&&File.Exists(renamed),"renamed desktop shortcut reused");
        File.Move(renamed,Path.Combine(shared,"公共工具.lnk"));
        EnsureLink();
        check(Directory.GetFiles(desktop).Length==0,"public desktop shortcut reused");
        File.Delete(Path.Combine(shared,"公共工具.lnk"));
        File.WriteAllText(lnk,"custom");
        EnsureLink();
        EnsureLink();
        check(File.ReadAllText(lnk)=="custom"&&Directory.GetFiles(desktop,"*.lnk").Length==2,
            "custom desktop entry preserved with one working alternative");
        string folder=Directory.CreateDirectory(Path.Combine(root,"验收 数据 🖼")).FullName;
        string files=Directory.CreateDirectory(Path.Combine(folder,"生成")).FullName;
        string sample=Path.Combine(folder,"源 图.png");
        using(var image=new MagickImage(MagickColors.White,173,119))
        {
            new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Blue).Rectangle(0,0,50,40)
                .FillColor(MagickColors.Red).Rectangle(110,60,172,118).Draw(image);
            image.Write(sample);
        }
        var formats=new Dictionary<string,MagickFormat> {["JPG"]=MagickFormat.Jpeg,["PNG"]=MagickFormat.Png,
            ["WEBP"]=MagickFormat.WebP,["TIFF"]=MagickFormat.Tiff,["ICO"]=MagickFormat.Ico,["BMP"]=MagickFormat.Bmp};
        foreach(string from in formats.Keys)
        {
            string input=Processor.Save(sample,[],new Output(from,92),folder);
            byte[] source=File.ReadAllBytes(input);
            foreach(var (to,format) in formats)
            {
                var output=new Output(to,87,false);
                Edit[] edits=[new Crop(1,2,160,110),new Resize(0,0,50),new ITool.Transform("right")];
                var preview=Processor.View(input,edits,output);
                var dest=Processor.Save(input,edits,output,files);
                using var saved=new MagickImage(dest);
                check(saved.Width==55&&saved.Height==80&&saved.Format==format&&
                    preview.Bytes==new FileInfo(dest).Length&&preview.Bitmap.PixelWidth==55&&preview.Bitmap.PixelHeight==80,
                    $"matrix {from} -> {to} dimensions codec bytes");
                if(to!="WEBP")
                {
                    using var stream=File.OpenRead(dest);
                    var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
                    var converted=new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
                    var pixel=new byte[4];
                    converted.CopyPixels(new System.Windows.Int32Rect(49,5,1,1),pixel,4,0);
                    check(frame.PixelWidth==55&&frame.PixelHeight==80&&pixel[0]>170&&pixel[2]<85&&pixel[3]==255,
                        $"Windows decoder {from} -> {to} blue corner");
                }
            }
            check(source.SequenceEqual(File.ReadAllBytes(input)),"matrix unchanged input "+from);
        }
        string oriented=Path.Combine(folder,"方向.JPEG");
        using(var im=new MagickImage(sample))
        {
            var exif=new ExifProfile();
            exif.SetValue(ExifTag.Orientation,(ushort)6);
            im.SetProfile(exif);
            im.Orientation=Orientation.RightTop;
            im.Write(oriented);
        }
        using(var probe=new MagickImage(oriented))
            check(probe.Orientation==Orientation.RightTop,"EXIF orientation tag recorded");
        var view=Processor.View(oriented,[]);
        check(view.Bitmap.PixelWidth==119&&view.Bitmap.PixelHeight==173,"EXIF portrait preview");
        var rotated=Processor.Save(oriented,[new Resize(0,100)],new Output(Output.Original,96),files);
        using(var im=new MagickImage(rotated))
            check(im.Width==69&&im.Height==100&&im.GetExifProfile()==null,"EXIF normalized once on export");

        var boundary=Processor.View(sample,[new Crop(0,0,45,45),new Resize(0,0,70)]);
        check(boundary.Bitmap.PixelWidth==32&&boundary.Bitmap.PixelHeight==32,"45 px at 70 percent rounds to 32");
        var rng=new Random(406);
        var watch=Stopwatch.StartNew();
        for(int i=0;i<120;i++)
        {
            int w=rng.Next(1,174),h=rng.Next(1,120);
            int x=rng.Next(174-w),y=rng.Next(120-h),percent=rng.Next(1,101);
            var result=Processor.Save(sample,[new Crop(x,y,w,h),new Resize(0,0,percent)],new Output("PNG",95),files);
            var info=new MagickImageInfo(result);
            long W=Math.Max(1,(long)Math.Round(w*percent/100m)),H=Math.Max(1,(long)Math.Round(h*percent/100m));
            check(info.Width==W&&info.Height==H,$"repeat {i+1} {w}x{h} at {percent}% want {W}x{H} got {info.Width}x{info.Height}");
        }
        Console.WriteLine($"120 repeated exports {watch.ElapsedMilliseconds} ms");
        var locked=Path.Combine(folder,"禁止写入");
        File.WriteAllText(locked,"unchanged");
        try { Processor.Save(sample,[],new Output("PNG",75),locked);throw new Exception("accepted file as destination"); }
        catch(IOException){check(File.ReadAllText(locked)=="unchanged","failed destination left intact");}
        check(!Directory.EnumerateFiles(folder,"*.tmp",SearchOption.AllDirectories).Any(),"no temporary files after matrix");
    }
}
