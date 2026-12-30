using ITool;
using ImageMagick;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class Smoke
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window,int msg,int param,int point);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetWindowRgn(IntPtr hwnd,IntPtr region);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern bool PtInRegion(IntPtr region,int x,int y);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr handle);

    static bool Rounded(IntPtr hwnd)
    {
        var region=CreateRectRgn(0,0,0,0);
        try { return GetWindowRgn(hwnd,region)==3&&!PtInRegion(region,0,0)&&PtInRegion(region,50,50); }
        finally { DeleteObject(region); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--quality",var folderPath,var qualityMode])return QualityCases.Run(folderPath,qualityMode);
        try
        {
            var workspace=Directory.CreateTempSubdirectory("ITool-test-");
            try { return Run(args,workspace.FullName); }
            finally { workspace.Delete(recursive:true); }
        }
        catch(Exception e){Console.WriteLine(e);return 1;}
    }

    static int Run(string[] args,string folder)
    {
        var app=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try
        {
            app.InitializeComponent();
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
            var settingsFile=Path.Combine(folder,"window.json");
            var win=new MainWindow(settingsFile);
            win.ShowInTaskbar=false;
            win.Left=-5000;win.Top=-5000;
            win.WindowStartupLocation=WindowStartupLocation.Manual;
            win.Show();win.UpdateLayout();
            var bmp=new RenderTargetBitmap((int)win.ActualWidth,(int)win.ActualHeight,96,96,PixelFormats.Pbgra32);
            bmp.Render(win);
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using(var output=new MemoryStream())enc.Save(output);

            var modelFolder=Path.Combine(folder,"模型缓存");
            ModelStore.Current=new ModelStore(modelFolder);
            ReleaseCases.Run(folder,Check);
            var startupPanel=(FrameworkElement)win.FindName("UpdatePanel");
            var same=new ReleaseUpdate(ReleaseUpdate.Current,null);
            var newer=new ReleaseUpdate(new Version(99,0,0),"https://example.invalid",new string('a',64),100);
            win.CheckReleaseAsync(true,()=>Task.FromResult(same)).GetAwaiter().GetResult();
            Check(!startupPanel.IsVisible,"silent startup with current version");
            win.CheckReleaseAsync(true,()=>Task.FromException<ReleaseUpdate>(new TimeoutException())).GetAwaiter().GetResult();
            Check(!startupPanel.IsVisible,"silent offline startup");
            win.CheckReleaseAsync(true,()=>Task.FromResult(newer with {Digest=null})).GetAwaiter().GetResult();
            Check(!startupPanel.IsVisible,"silent incomplete release");
            win.CheckReleaseAsync(true,()=>Task.FromResult(newer)).GetAwaiter().GetResult();
            Check(startupPanel.IsVisible&&((System.Windows.Controls.Button)win.FindName("LaterButton")).IsVisible,"startup update offer");
            Click("LaterButton");
            win.CheckReleaseAsync(false,()=>Task.FromResult(same)).GetAwaiter().GetResult();
            Check(startupPanel.IsVisible,"manual check reports current version");
            Click("ConfirmUpdate");
            var path=Path.Combine(folder,"测试.png");
            using(var im=new MagickImage(MagickColors.White,400,300))
            {
                new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Red).Circle(200,150,285,150).Draw(im);
                im.Write(path);
            }
            static void Check(bool ok,string message)
            {
                if(!ok)throw new Exception(message);
                Console.WriteLine(message+" OK");
            }
            if(args.Contains("--repair"))
            {
                Check(File.Exists(Inpaint.ModelPath),"bundled LaMa INT8");
                var samplePath=Path.Combine(folder,"stamp.png");
                using(var im=new MagickImage(MagickColors.White,400,300))
                {
                    new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Black).Rectangle(185,145,215,155).Draw(im);
                    im.Write(samplePath);
                }
                var mask=new byte[400*300];
                for(int y=140;y<=160;y++)Array.Fill(mask,(byte)1,y*400+180,41);
                foreach(bool ai in new[]{false,true})
                {
                    var edit=new Repair(400,300,mask,ai);
                    var view=Processor.View(samplePath,[edit]);
                    var bytes=new byte[400*300*4];
                    view.Bitmap.CopyPixels(bytes,1600,0);
                    Check(bytes[4*(150*400+200)]>200&&bytes[0]==255&&bytes[3]==255,"repair stamp AI="+ai);
                    var dest=Processor.Save(samplePath,[edit],new Output("PNG",90),folder,default,(i,msg)=>{if(i==3)throw new Exception("repeat inference");});
                    Check(new MagickImageInfo(dest).Width==400,"repair export AI="+ai);
                }
            }
            var appAssembly = typeof(MainWindow).Assembly.GetName();
            const string release = """{"tag_name":"v1.5.10","draft":false,"prerelease":false,"assets":[{"name":"ITool-1.5.10-win-x64.zip","state":"uploaded"}]}""";
            var update = ReleaseUpdate.Parse(release);
            Check(update.Version > new Version(1,5,9) && update.Download=="https://github.com/alicefelitsa/ITool/releases/download/v1.5.10/ITool-1.5.10-win-x64.zip","numeric update and portable package");
            Check(ReleaseUpdate.Current==new Version(appAssembly.Version!.ToString(3)) && win.FindName("UpdateButton") is System.Windows.Controls.Button {IsEnabled:true},"current version and update button");
            Check(ReleaseUpdate.Parse(release.Replace("uploaded","starter")).Download==null,"skip pending upload");
            foreach(var invalid in new[]{release.Replace("false","true"),release.Replace("v1.5.10","v1.5.10-beta"),"{"})
            {
                bool rejected=false;
                try { ReleaseUpdate.Parse(invalid); } catch(System.Text.Json.JsonException) { rejected=true; }
                Check(rejected,"reject draft, preview or invalid update");
            }
            Check(appAssembly.Name=="ITool" && win.Title==$"ITool {appAssembly.Version!.ToString(3)}","ITool window title includes version");
            var combo=(System.Windows.Controls.ComboBox)win.FindName("Format");
            var widthInput=(System.Windows.Controls.TextBox)win.FindName("W");
            Check(combo.Items.Cast<string>().SequenceEqual(Processor.Formats.Prepend(Output.Original))&&
                (string)combo.SelectedItem==Output.Original&&combo.ActualHeight==36&&widthInput.ActualHeight==36,"export dropdown and default format");
            win.Activate();
            win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            combo.IsDropDownOpen=true;
            win.UpdateLayout();
            var popup=(System.Windows.Controls.Primitives.Popup)combo.Template.FindName("PART_Popup",combo);
            // WPF lays out the popup in its own window.
            popup.Child.UpdateLayout();
            Console.WriteLine($"dropdown open={popup.IsOpen} width={popup.Child.RenderSize.Width}/{combo.ActualWidth}");
            Check(popup.IsOpen&&Math.Abs(popup.Child.RenderSize.Width-combo.ActualWidth)<1,"export dropdown width");
            combo.IsDropDownOpen=false;
            void ChooseFormat(string name)
            {
                combo.SelectedItem=name;
                win.UpdateLayout();
                Check((string)combo.SelectedItem==name&&
                    ((FrameworkElement)win.FindName("Quality")).IsEnabled==(name is "JPG" or "WEBP" or Output.Original),"export selection "+name);
            }
            foreach(string name in Processor.Formats)ChooseFormat(name);
            win.Activate();
            win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var ratio=(System.Windows.Controls.CheckBox)win.FindName("Ratio");
            var toggle=(System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(ratio);
            var mark=(FrameworkElement)ratio.Template.FindName("CheckMark",ratio);
            toggle.Toggle();Check(!mark.IsVisible&&ratio.IsChecked==false,"uncheck ratio");
            toggle.Toggle();Check(mark.IsVisible&&ratio.IsChecked==true,"check ratio");
            var panels=(System.Windows.Controls.ListBox)win.FindName("Tools");
            foreach(string name in new[]{"Quality","Tolerance"})
            {
                panels.SelectedIndex=name=="Quality"?2:3;
                var slider=(System.Windows.Controls.Slider)win.FindName(name);
                if(name=="Quality")
                {
                    ChooseFormat("PNG");Check(!slider.IsEnabled,"PNG quality disabled");
                    ChooseFormat("JPG");
                }
                win.UpdateLayout();
                var track=(System.Windows.Controls.Primitives.Track)slider.Template.FindName("PART_Track",slider);
                var thumb=track.Thumb;
                double initial=slider.Value;
                thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(-track.ActualWidth/10,0)
                    {RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragDeltaEvent});
                double moved=slider.Value;
                Check(moved<initial&&moved==Math.Round(moved),name+" drag");
                slider.Focus();
                slider.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(slider)!,Environment.TickCount,System.Windows.Input.Key.Right)
                    { RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent });
                Check(slider.Value==moved+1,name+" key increment");
                slider.Value=initial;
            }
            panels.SelectedIndex=0;
            ChooseFormat(Output.Original);
            win.UpdateLayout();
            var statusBar=(FrameworkElement)win.FindName("StatusBar");
            Console.WriteLine($"bottom height {statusBar.ActualHeight}");
            var title=(FrameworkElement)win.FindName("TitleBar");
            var maximize=(System.Windows.Controls.Button)win.FindName("MaximizeButton");
            Check(title.ActualHeight==36&&statusBar.ActualHeight==title.ActualHeight&&maximize.ActualWidth==46&&maximize.ActualHeight==36,"caption layout");
            double LeftOf(string name)=>((FrameworkElement)win.FindName(name)).TranslatePoint(new Point(),win).X;
            Check(Math.Abs(LeftOf("TitleIcon")-LeftOf("AddImages"))<1,"toolbar left alignment");
            var toolbar=(FrameworkElement)win.FindName("TopToolbar");
            Check(toolbar.ActualHeight==50,"toolbar height");
            foreach(string id in new[]{"AddImages","Back","Forward","Original","ResetButton"})
            {
                var button=(FrameworkElement)win.FindName(id);
                Check(button.ActualHeight==34&&button.TranslatePoint(new Point(0,17),toolbar).Y==25,id+" centered");
            }
            var outline=(System.Windows.Controls.Border)win.FindName("WindowOutline");
            Check(!outline.IsHitTestVisible&&outline.BorderThickness==new Thickness(1)&&
                outline.ActualWidth==win.ActualWidth&&outline.ActualHeight==win.ActualHeight,"window outline");
            var hwnd=new System.Windows.Interop.WindowInteropHelper(win).Handle;
            Check(outline.IsVisible&&outline.CornerRadius==new CornerRadius(8)&&Rounded(hwnd),"rounded window region");
            CheckCorners();
            void CheckCorners()
            {
                var region=CreateRectRgn(0,0,0,0);
                try
                {
                    var dpi=VisualTreeHelper.GetDpi(win);
                    int width=(int)Math.Round(win.ActualWidth*dpi.DpiScaleX);
                    int height=(int)Math.Round(win.ActualHeight*dpi.DpiScaleY);
                    double radius=outline.CornerRadius.TopLeft*dpi.DpiScaleX;
                    Check(GetWindowRgn(hwnd,region)==3,"native rounded outline");
                    foreach(int x0 in new[]{0,width-1})
                    foreach(int y0 in new[]{0,height-1})
                    for(int row=0;row<radius;row++)
                    {
                        int inset=0;
                        while(inset<radius+4&&!PtInRegion(region,Math.Abs(x0-inset),Math.Abs(y0-row)))inset++;
                        double distance=Math.Sqrt(Math.Pow(radius-inset,2)+Math.Pow(radius-row-.5,2));
                        if(Math.Abs(distance-radius)>1.6)
                            throw new Exception($"Corner {x0},{y0} row {row} inset {inset} differs from radius {radius}");
                    }
                    Console.WriteLine("four corners match outline OK");
                }
                finally{DeleteObject(region);}
            }
            int Location(double x,double y)
            {
                var pos=win.PointToScreen(new Point(x,y));
                return ((int)pos.Y<<16)|((int)pos.X&65535);
            }
            int Hit(double x,double y)=>(int)SendMessage(hwnd,0x84,0,Location(x,y));
            Check(Hit(300,20)==2&&Hit(300,37)==1,"caption drag region");
            Check(Hit(1,200)==10&&Hit(300,1)==12&&Hit(win.ActualWidth-1,300)==11,"resize edges");
            Check(Hit(win.ActualWidth-23,20)==1,"close button hit");
            if(args.Contains("--cancel-ai"))
            {
                string staging=Directory.CreateDirectory(Path.Combine(folder,"cancel")).FullName;
                foreach(string phase in new[]{"加载模型","识别主体","保存文件"})
                {
                    using var cts=new CancellationTokenSource();
                    var start=System.Diagnostics.Stopwatch.StartNew();
                    bool reached=false;
                    try
                    {
                        Processor.Save(path,[new Cutout(2,Colors.White,0)],new Output("PNG",90),staging,cts.Token,(_,msg)=>{
                            if(!msg.StartsWith(phase))return;
                            reached=true;
                            start.Restart();
                            cts.Cancel();
                        });
                        throw new Exception("not cancelled "+phase);
                    }
                    catch(OperationCanceledException) when(cts.IsCancellationRequested)
                    {
                        Check(reached&&!Directory.EnumerateFiles(staging).Any(),$"cancel {phase} {start.Elapsed.TotalSeconds:F2}s");
                    }
                }
                var retry=Processor.View(path,[new Cutout(2,Colors.White,0)]);
                Check(retry.Bitmap.PixelWidth==400,"inference retry after cancel");
            }
            foreach(int mode in new[]{0,1,2})
            {
                var timerAi=System.Diagnostics.Stopwatch.StartNew();
                var view=Processor.View(path,[new Cutout(mode,mode==1?Colors.Red:Colors.White,10)],new Output("PNG",90));
                var data=new byte[400*300*4];view.Bitmap.CopyPixels(data,1600,0);
                int center=data[(150*400+200)*4+3];
                Console.WriteLine($"mode {mode} {timerAi.Elapsed.TotalSeconds:F2}s alpha: {data[3]} {center}");
                Check(mode==1?data[3]==255&&center==0:data[3]<30&&center>225,"mask");
            }
            int predictions=0;
            void TrackInference(int stage,string message){if(stage==3)predictions++;}
            Processor.View(path,[new Crop(0,0,320,300),new Cutout(2,Colors.White,0)],report:TrackInference);
            Processor.View(path,[new Cutout(2,Colors.White,0)],report:TrackInference);
            Check(predictions==1,"changed input runs AI and previous input reuses mask");
            Edit[] steps=[new Resize(200,0),new Crop(5,5,120,100),new ITool.Transform("right")];
            foreach(var format in Processor.Formats)
            {
                var settings=new Output(format,88);
                var dest=Processor.Save(path,steps,settings,folder);
                Check(Path.GetFileName(dest)==Path.GetFileNameWithoutExtension(path)+"_已处理."+format.ToLowerInvariant(),"auto rename "+format);
                var info=new MagickImageInfo(dest);
                Check(info.Width==100&&info.Height==120&&dest!=path,format);
                var preview=Processor.View(path,steps,settings);
                Check(preview.Bytes==new FileInfo(dest).Length,"preview");
            }
            Check(Processor.View(path,[new Resize(0,0,25)]).Bitmap.PixelHeight==75,"percent");
            var stem=Path.GetFileNameWithoutExtension(path)+"_已处理";
            var first=File.ReadAllBytes(Path.Combine(folder,stem+".png"));
            foreach(int n in new[]{2,3})
                Check(Path.GetFileName(Processor.Save(path,[],new Output("PNG",90),folder))==$"{stem} ({n}).png","collision "+n);
            Check(first.SequenceEqual(File.ReadAllBytes(Path.Combine(folder,stem+".png")))&&new MagickImageInfo(path).Width==400,"preserve earlier export and original");
            var other=Directory.CreateDirectory(Path.Combine(folder,"other")).FullName;
            Check(Path.GetFileName(Processor.Save(path,[],new Output(Output.Original,90),other))==stem+".png","auto rename in empty folder");
            var second=Path.Combine(folder,"second.jpg");
            using(var photo=new MagickImage(MagickColors.Blue,600,400))photo.Write(second);
            var keep=new Output(Output.Original,85);
            foreach(var input in new[]{path,second,Path.ChangeExtension(second,"JPEG"),Path.ChangeExtension(path,"tif")})
            {
                if(!File.Exists(input))
                {
                    using var copy=new MagickImage(path);
                    copy.Write(input);
                }
                var saved=Processor.Save(input,steps,keep,folder);
                Check(Path.GetExtension(input)==Path.GetExtension(saved)&&
                    new MagickImageInfo(input).Format==new MagickImageInfo(saved).Format&&
                    Processor.View(input,steps,keep).Bytes==new FileInfo(saved).Length,"original "+Path.GetExtension(input));
            }
            var copies=Directory.CreateDirectory(Path.Combine(folder,"copies")).FullName;
            var fullSize=new Resize(0,0,100);
            foreach(var input in new[]{path,second,Path.ChangeExtension(second,"JPEG")})
            {
                foreach(var edits in new Edit[][]{[],[fullSize],[fullSize,fullSize]})
                {
                    var saved=Processor.Save(input,edits,keep,copies);
                    Check(File.ReadAllBytes(saved).SequenceEqual(File.ReadAllBytes(input))&&
                        Processor.View(input,edits,keep).Bytes==new FileInfo(input).Length,"byte exact original "+Path.GetExtension(input)+" "+edits.Length);
                }
            }
            using(var abort=new CancellationTokenSource())
            {
                int count=Directory.GetFiles(copies).Length;
                try
                {
                    Processor.Save(path,[],keep,copies,abort.Token,(_,_)=>abort.Cancel());
                    throw new Exception("raw copy cancellation ignored");
                }
                catch(OperationCanceledException){Check(Directory.GetFiles(copies).Length==count,"cancel original copy cleanup");}
            }
            void TestJpeg(string input)
            {
                var originalBytes=File.ReadAllBytes(input);
                var copied=Processor.Save(input,[fullSize],keep,copies);
                Check(originalBytes.SequenceEqual(File.ReadAllBytes(copied)),"identical JPEG copy "+originalBytes.Length+" bytes");
                using var source=new MagickImage(input);
                var qualityOnly=new Output(Output.Original,61,false);
                var compressed=Processor.Save(input,[fullSize],qualityOnly,copies);
                using(var changed=new MagickImage(compressed))
                {
                    source.AutoOrient();
                    Check(changed.Quality==61&&changed.Width==source.Width&&changed.Height==source.Height,"quality only JPEG at 100 percent");
                    Check(Processor.View(input,[],qualityOnly).Bytes==new FileInfo(compressed).Length,"quality only preview matches export");
                }
                foreach(var requested in new[]{Output.Original,"JPG"})
                {
                    var settings=new Output(requested,53,true);
                    Edit[] change=[new Resize(120,0),fullSize];
                    var saved=Processor.Save(input,change,settings,copies);
                    using var encoded=new MagickImage(saved);
                    Check(encoded.Width==120&&encoded.Quality==source.Quality,"keep JPEG quality "+source.Quality+" -> "+encoded.Quality);
                    Check(encoded.GetAttribute("jpeg:sampling-factor")==source.GetAttribute("jpeg:sampling-factor"),"preserve JPEG sampling "+encoded.GetAttribute("jpeg:sampling-factor"));
                    Check(Processor.View(input,change,settings).Bytes==new FileInfo(saved).Length,"JPEG preview size matches export");
                    using var manual=new MagickImage(Processor.Save(input,change,settings with {PreserveJpegQuality=false},copies));
                    Check(manual.Quality==53,"manual quality override");
                }
                Check(File.ReadAllBytes(input).SequenceEqual(originalBytes),"source JPEG unchanged");
            }
            foreach(uint quality in new uint[]{72,96})
            {
                string input=Path.Combine(folder,quality+".JPEG");
                using(var generated=new MagickImage(path))
                {
                    generated.Quality=quality;
                    generated.SetAttribute("comment","ITool test");
                    generated.Write(input);
                }
                TestJpeg(input);
            }
            const string verifyPrefix="--verify-jpeg=";
            foreach(string arg in args.Where(arg=>arg.StartsWith(verifyPrefix)))TestJpeg(arg[verifyPrefix.Length..]);
            using(var converted=new MagickImage(Processor.Save(path,[],new Output("JPG",64,true),copies)))
                Check(converted.Quality==64,"non JPEG uses slider");
            using(var recompressed=new MagickImage(Processor.Save(second,[],new Output("JPG",60,false),copies)))
                Check(recompressed.Quality==60,"explicit JPEG recompression");
            var removed=Processor.View(second,[new Cutout(0,Colors.White,20)],new Output("PNG",90));
            var sample=new byte[4];
            removed.Bitmap.CopyPixels(new Int32Rect(50,50,1,1),sample,4,0);
            Check(sample[3]==0,"JPEG to transparent PNG");
            var white=Processor.View(second,[new Cutout(0,Colors.White,20)],new Output("JPG",90));
            white.Bitmap.CopyPixels(new Int32Rect(50,50,1,1),sample,4,0);
            Check(sample.Min()>250,"flatten alpha on white");
            // Use a non-symmetric image so a swapped flip axis or rotation direction is detectable.
            var asymmetric=Path.Combine(folder,"边缘 图标🖼.png");
            using(var im=new MagickImage(MagickColors.White,9,5))
            {
                new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Blue).Rectangle(0,0,2,1).Draw(im);
                im.Write(asymmetric);
            }
            byte[] PixelAt(BitmapSource source,int x,int y)
            {
                byte[] value=new byte[4];
                source.CopyPixels(new Int32Rect(x,y,1,1),value,4,0);
                return value;
            }
            foreach(var (action,x,y) in new[]{("left",0,8),("right",4,0),("flip",8,0),("vertical",0,4)})
            {
                var transformed=Processor.View(asymmetric,[new ITool.Transform(action)]).Bitmap;
                Check(PixelAt(transformed,x,y).SequenceEqual(new byte[]{255,0,0,255}),"pixel mapping "+action);
            }
            foreach(var invalid in new Edit[]{new Crop(-1,0,20,10),new Crop(399,299,2,2),new Resize(32769,2),new Resize(10000,10000)})
            {
                try{Processor.View(path,[invalid]);throw new Exception("invalid edit accepted");}
                catch(ArgumentException){Check(true,"reject "+invalid);}
            }
            foreach(var fmt in Processor.Formats)
            {
                var result=Processor.Save(asymmetric,[new Cutout(1,Colors.White,5)],new Output(fmt,90),other);
                var reopenedBitmap=Processor.View(result,[]).Bitmap;
                byte[] corner=PixelAt(reopenedBitmap,8,4);
                Check(fmt is "JPG" or "BMP"?corner.Min()>235:corner[3]==0,"alpha on disk "+fmt);
                var roundTrip=Processor.Save(result,[],keep,other);
                Check(new MagickImageInfo(result).Format==new MagickImageInfo(roundTrip).Format,"round trip "+fmt);
            }
            var onePixel=Processor.View(asymmetric,[new Crop(8,4,1,1),new Resize(0,0,1)]).Bitmap;
            Check(onePixel.PixelWidth==1&&onePixel.PixelHeight==1,"minimum percent result");
            var batchOutputs=Directory.CreateDirectory(Path.Combine(folder,"concurrent")).FullName;
            var sameNames=Enumerable.Range(0,4).Select(_=>Task.Run(()=>Processor.Save(path,[],keep,batchOutputs))).ToArray();
            Task.WaitAll(sameNames);
            Check(sameNames.Select(t=>t.Result).Distinct().Count()==4&&Directory.GetFiles(batchOutputs).Length==4,"safe simultaneous export collisions");
            var boxes=(System.Windows.Controls.ListBox)win.FindName("Queue");
            void Import(params string[] paths)=>typeof(MainWindow).GetMethod("Add",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[paths]);
            int Marked()=>boxes.Items.Cast<QueueEntry>().Count(row=>row.IsChecked);
            void Finish(int timeoutSeconds=10)
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                while(!((UIElement)win.FindName("Workspace")).IsEnabled&&timer.Elapsed.TotalSeconds<timeoutSeconds)
                {
                    win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
                    System.Threading.Thread.Sleep(10);
                }
            }
            int Width()=>((BitmapSource)((System.Windows.Controls.Image)win.FindName("Picture")).Source).PixelWidth;
            void Click(string name)
            {
                ((System.Windows.Controls.Button)win.FindName(name)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Finish();
            }
            void CheckZoomButtons(bool enabled,string stage)
            {
                foreach(string id in new[]{"Shrink","Enlarge","FitButton"})
                    Check(((FrameworkElement)win.FindName(id)).IsEnabled==enabled,stage+" zoom button "+id);
                if(!enabled)Check(((System.Windows.Controls.TextBlock)win.FindName("Zoom")).Text=="",stage+" empty zoom");
            }
            void CheckArrow(string stage)
            {
                CheckZoomButtons(false,stage);
                foreach(string id in new[]{"Viewport","Empty","CanvasBox"})
                    Check(((FrameworkElement)win.FindName(id)).Cursor==System.Windows.Input.Cursors.Arrow,stage+" arrow "+id);
            }
            CheckArrow("no selection");
            var tools=(System.Windows.Controls.ListBox)win.FindName("Tools");
            var queueTitle=(FrameworkElement)win.FindName("Count");
            Point Position(UIElement element)=>element.TranslatePoint(new Point(),win);
            win.UpdateLayout();
            var headerPosition=Position(queueTitle);
            var listPosition=Position(boxes);
            foreach(int tool in new[]{1,2,3,0})
            {
                tools.SelectedIndex=tool;
                win.UpdateLayout();
                Check(Position(queueTitle)==headerPosition&&Position(boxes)==listPosition,"stable empty queue layout "+tool);
            }
            string[] toolFormats=["WEBP","TIFF","JPG","BMP","ICO"];
            for(int tool=0;tool<toolFormats.Length;tool++)
            {
                tools.SelectedIndex=tool;
                combo.SelectedItem=toolFormats[tool];
            }
            foreach(int tool in new[]{2,4,1,3,0})
            {
                tools.SelectedIndex=tool;
                Check((string)combo.SelectedItem==toolFormats[tool],"independent format for tool "+tool);
                combo.SelectedItem=Output.Original;
            }
            ChooseFormat(Output.Original);
            Import(path,second);Finish();
            Check(boxes.SelectedIndex==0&&Marked()==0,"auto preview first without checks");
            Check(!((FrameworkElement)win.FindName("Batch")).IsEnabled&&!((FrameworkElement)win.FindName("Commit")).IsEnabled,"batch disabled after import");
            Check(Width()==400,"UI load");
            CheckZoomButtons(true,"loaded");
            Check((string)combo.SelectedItem==Output.Original,"default format");
            var viewport=(System.Windows.Controls.ScrollViewer)win.FindName("Viewport");
            var imageArea=(System.Windows.Controls.Grid)win.FindName("CanvasBox");
            Check(viewport.Cursor!=System.Windows.Input.Cursors.Arrow&&viewport.Cursor!=null&&viewport.Cursor==imageArea.Cursor&&imageArea.Cursor!=System.Windows.Input.Cursors.Hand,"open palm cursor");
            var pan=(TranslateTransform)win.FindName("Pan");
            void PanTo(double x,double y)
            {
                typeof(MainWindow).GetMethod("MoveImage",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                    .Invoke(win,[new Vector(x,y)]);
                win.UpdateLayout();
            }
            win.UpdateLayout();
            PanTo(20,25);
            Check(pan.X==20&&pan.Y==25,"pan when fitted");
            for(int i=0;i<5;i++){Click("Enlarge");win.UpdateLayout();}
            PanTo(-80,-75);
            Check(viewport.HorizontalOffset==80&&viewport.VerticalOffset==75,"pan when zoomed");
            void CheckSlimBar(System.Windows.Controls.Primitives.ScrollBar bar,string name)
            {
                var thumb=bar.Track.Thumb;
                var grip=(FrameworkElement)thumb.Template.FindName("Grip",thumb);
                bool vertical=bar.Orientation==System.Windows.Controls.Orientation.Vertical;
                Check(grip.IsVisible&&(vertical?grip.ActualWidth:grip.ActualHeight)==3&&
                      (vertical?thumb.ActualWidth:thumb.ActualHeight)==11&&
                      (vertical?grip.ActualHeight:grip.ActualWidth)>3,name+" slim grip and hit area");
            }
            System.Windows.Controls.ScrollViewer? FindScroll(DependencyObject node)
            {
                if(node is System.Windows.Controls.ScrollViewer scroll)return scroll;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                    if(FindScroll(VisualTreeHelper.GetChild(node,i)) is {} nested)return nested;
                return null;
            }
            boxes.MaxHeight=44;
            win.UpdateLayout();
            var queueScroll=FindScroll(boxes)!;
            CheckSlimBar((System.Windows.Controls.Primitives.ScrollBar)queueScroll.Template.FindName("PART_VerticalScrollBar",queueScroll),"queue");
            queueScroll.ScrollToBottom();win.UpdateLayout();
            Check(queueScroll.VerticalOffset>0,"queue scroll");
            boxes.MaxHeight=double.PositiveInfinity;
            win.UpdateLayout();
            foreach(var part in new[]{"PART_HorizontalScrollBar","PART_VerticalScrollBar"})
            {
                var bar=(System.Windows.Controls.Primitives.ScrollBar)viewport.Template.FindName(part,viewport);
                CheckSlimBar(bar,part);
                Check(bar.IsVisible&&Math.Min(bar.ActualHeight,bar.ActualWidth)==11,part);
            }
            bmp.Clear();bmp.Render(win);
            var zoomed=new PngBitmapEncoder();
            zoomed.Frames.Add(BitmapFrame.Create(bmp));
            using(var output=new MemoryStream())zoomed.Save(output);
            Click("FitButton");win.UpdateLayout();
            Check(viewport.HorizontalOffset==0&&viewport.VerticalOffset==0&&pan.X==0&&pan.Y==0,"fit resets pan");

            tools.SelectedIndex=1;
            var panelScroll=(System.Windows.Controls.ScrollViewer)win.FindName("ParameterScroll");
            void CheckPanelFits(string scenario)
            {
                win.UpdateLayout();
                Console.WriteLine($"panel {scenario} {panelScroll.ExtentHeight}/{panelScroll.ViewportHeight}");
                Check(panelScroll.ScrollableHeight==0&&panelScroll.ComputedVerticalScrollBarVisibility!=Visibility.Visible,
                    "panel fits "+scenario);
            }
            CheckPanelFits("crop");
            panelScroll.MaxHeight=350;
            win.UpdateLayout();
            var panelBar=(System.Windows.Controls.Primitives.ScrollBar)panelScroll.Template.FindName("PART_VerticalScrollBar",panelScroll);
            CheckSlimBar(panelBar,"parameter");
            panelScroll.ScrollToBottom();win.UpdateLayout();
            Check(panelScroll.VerticalOffset>0,"parameter panel scroll");
            panelScroll.ScrollToTop();panelScroll.MaxHeight=double.PositiveInfinity;win.UpdateLayout();
            void InvokeCrop(string method,int x,int y)=>
                typeof(MainWindow).GetMethod(method,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                    .Invoke(win,[new Point(x,y)]);
            int Field(string name)=>int.Parse(((System.Windows.Controls.TextBox)win.FindName(name)).Text);
            Crop Selection()=>new(Field("CX"),Field("CY"),Field("CW"),Field("CH"));
            var estimate=(System.Windows.Controls.TextBlock)win.FindName("SizeEstimate");
            var sizeChange=(System.Windows.Controls.TextBlock)win.FindName("SizeChange");
            void CheckEstimate(string prefix,string expectedPath)
            {
                var wait=System.Diagnostics.Stopwatch.StartNew();
                while(estimate.Text=="正在估算…"&&wait.ElapsedMilliseconds<5000)
                {
                    win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
                    System.Threading.Thread.Sleep(10);
                }
                var info=new MagickImageInfo(expectedPath);
                long bytes=new FileInfo(expectedPath).Length;
                Check(estimate.Text.StartsWith($"{prefix} {info.Width} × {info.Height} px")&&
                    estimate.ToolTip?.ToString()?.Contains($"{bytes:N0} 字节")==true,"estimate matches export "+estimate.Text);
                long originalBytes=((QueueEntry)boxes.SelectedItem).File.Length;
                var color=((SolidColorBrush)sizeChange.Foreground).Color;
                double percent=Math.Abs(bytes-originalBytes)*100d/originalBytes;
                string expected=bytes==originalBytes?"无变化":(bytes<originalBytes?"缩小 ":"增大 ")+$"{percent:F2}%";
                Check(sizeChange.IsVisible&&sizeChange.Text==expected&&
                    (bytes==originalBytes?sizeChange.Foreground==win.FindResource("Muted"):
                    bytes<originalBytes?color.G>color.R:color.R>color.G),"size change "+sizeChange.Text);
            }
            Check(MainWindow.FormatSize(1024*1024-1).EndsWith(" KB")&&MainWindow.FormatSize(1024*1024).EndsWith(" MB"),"estimate KB MB boundary");
            CheckEstimate("预计导出",path);
            bool NoCrop()=>!((FrameworkElement)win.FindName("Box")).IsVisible&&!Enabled("Commit")&&
                ((System.Windows.Controls.TextBox)win.FindName("CW")).Text==""&&
                ((System.Windows.Controls.TextBox)win.FindName("CH")).Text=="";
            Check(NoCrop(),"crop starts empty");
            InvokeCrop("BeginCrop",30,40);
            InvokeCrop("DragCrop",129,119);
            Check(Selection()==new Crop(30,40,100,80),"initial crop");
            InvokeCrop("BeginCrop",45,70);
            InvokeCrop("DragCrop",75,80);
            Check(Selection()==new Crop(60,50,100,80),"move with grab offset");
            InvokeCrop("DragCrop",399,299);
            Check(Selection()==new Crop(300,220,100,80),"bottom right clamp");
            InvokeCrop("DragCrop",0,0);
            Check(Selection()==new Crop(0,0,100,80),"top left clamp");
            InvokeCrop("BeginCrop",250,175);
            InvokeCrop("DragCrop",150,100);
            Check(Selection()==new Crop(150,100,101,76),"redraw outside selection");
            var expectedCrop=Processor.Save(path,[Selection()],keep,other);
            CheckEstimate("裁剪后",expectedCrop);
            Click("Commit");Check(Width()==101,"apply crop");
            CheckEstimate("预计导出",expectedCrop);
            Click("Back");
            for(int sy=-1;sy<=1;sy++)
            for(int sx=-1;sx<=1;sx++)
            {
                if(sx==0&&sy==0)continue;
                typeof(MainWindow).GetMethod("SetCrop",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                    .Invoke(win,[60,70,200,140]);
                int px=160+sx*100,py=140+sy*70;
                InvokeCrop("BeginCrop",px,py);
                var expected=sx==0?System.Windows.Input.Cursors.SizeNS:sy==0?System.Windows.Input.Cursors.SizeWE:
                    sx==sy?System.Windows.Input.Cursors.SizeNWSE:System.Windows.Input.Cursors.SizeNESW;
                Check(imageArea.Cursor==expected,$"cursor {sx},{sy}");
                InvokeCrop("DragCrop",px+sx*20,py+sy*15);
                Check(Selection()==new Crop(sx<0?40:60,sy<0?55:70,sx==0?200:220,sy==0?140:155),$"resize {sx},{sy}");
            }
            InvokeCrop("DragCrop",500,500);
            Check(Selection()==new Crop(60,70,340,230),"clamp resized corner");
            InvokeCrop("DragCrop",0,0);
            Check(Selection()==new Crop(60,70,1,1),"minimum size");
            win.UpdateLayout();
            var ratios=((System.Windows.Controls.Panel)win.FindName("Aspect")).Children.Cast<System.Windows.Controls.RadioButton>().ToArray();
            Check(ratios.Length==6&&ratios[0].IsChecked==true&&ratios.All(b=>b.IsVisible&&Math.Abs(b.ActualWidth-ratios[0].ActualWidth)<=1)&&
                Enumerable.Range(0,6).All(i=>Position(ratios[i]).X==Position(ratios[i%3]).X&&Position(ratios[i]).Y==Position(ratios[i/3*3]).Y)&&
                Position(ratios[3]).Y>Position(ratios[0]).Y&&Position(ratios[2]).X>Position(ratios[1]).X&&Position(ratios[1]).X>Position(ratios[0]).X,"crop grid two rows by three");
            void ChooseAspect(int i)
            {
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(ratios[i])).Select();
                Check(ratios.Count(b=>b.IsChecked==true)==1&&ratios[i].IsChecked==true,"exclusive crop ratio "+i);
            }
            double[] expectedRatios=[0,1,4d/3,16d/9,3d/4,9d/16];
            foreach(int i in new[]{2,3,4,5,1})
            {
                ChooseAspect(i);
                Check(Math.Abs(Selection().Width-Selection().Height*expectedRatios[i])<=1,"crop ratio dimensions "+i);
            }
            InvokeCrop("BeginCrop",350,150);
            InvokeCrop("DragCrop",250,150);
            Check(Selection()==new Crop(50,50,200,200),"locked side");
            InvokeCrop("BeginCrop",50,50);
            InvokeCrop("DragCrop",100,100);
            Check(Selection()==new Crop(100,100,150,150),"locked corner");
            ChooseAspect(0);
            Check(NoCrop(),"free crop starts empty");
            tools.SelectedIndex=0;
            win.UpdateLayout();
            Toggle(RowCheck(boxes.ItemContainerGenerator.ContainerFromIndex(0))!);
            ((System.Windows.Controls.TextBox)win.FindName("W")).Text="150";
            var pixelMode=(System.Windows.Controls.RadioButton)win.FindName("PixelMode");
            var percentMode=(System.Windows.Controls.RadioButton)win.FindName("PercentMode");
            var percentInput=(System.Windows.Controls.TextBox)win.FindName("PercentValue");
            var scaleSlider=(System.Windows.Controls.Slider)win.FindName("Percent");
            Check(pixelMode.IsChecked==true&&pixelMode.IsVisible&&percentMode.IsVisible&&
                Position(pixelMode).Y==Position(percentMode).Y&&Position(pixelMode).X<Position(percentMode).X&&
                Math.Abs(pixelMode.ActualWidth-percentMode.ActualWidth)<=1,"aligned resize buttons default to pixels");
            void ChooseSize(bool percent)
            {
                var option=percent?percentMode:pixelMode;
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(option)).Select();
                win.UpdateLayout();
                Check(percentMode.IsChecked==percent&&pixelMode.IsChecked==!percent&&
                    percentInput.IsVisible==percent&&widthInput.IsVisible==!percent,"resize panel switch");
            }
            ChooseSize(true);
            Check(scaleSlider.IsVisible&&scaleSlider.Value==100&&percentInput.Text=="100"&&scaleSlider.Orientation==System.Windows.Controls.Orientation.Horizontal,"horizontal percent slider default");
            var scaleTrack=(System.Windows.Controls.Primitives.Track)scaleSlider.Template.FindName("PART_Track",scaleSlider);
            foreach(int direction in new[]{-1,1})
            {
                var previous=scaleSlider.Value;
                scaleTrack.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(direction*scaleTrack.ActualWidth/10,0)
                    {RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragDeltaEvent});
                Check((scaleSlider.Value-previous)*direction>0&&percentInput.Text==scaleSlider.Value.ToString(),"scale drag "+direction);
            }
            percentInput.Text="200";
            Check(scaleSlider.Maximum==100&&scaleSlider.Value==100&&percentInput.Text=="100","upper percentage bound");
            percentInput.Text="0";
            Check(scaleSlider.Minimum==1&&scaleSlider.Value==1&&percentInput.Text=="1","lower percentage bound");
            percentInput.Text="50";
            Check(scaleSlider.Maximum==100&&scaleSlider.Value==50,"scale range reset");
            scaleSlider.Value=25;
            ChooseSize(false);
            Check(widthInput.Text=="150","preserve pixel input");
            ChooseSize(true);
            Check(percentInput.Text=="25","preserve percent input");
            int initialWidth=Width();
            var estimatedPng=Processor.Save(path,[new Resize(0,0,25)],keep,other);
            CheckEstimate("应用后",estimatedPng);
            Check(Width()==initialWidth,"estimate keeps original preview");
            Click("Commit");
            Check(Width()==(int)Math.Round(initialWidth*.25),"UI percentage resize");
            CheckEstimate("预计导出",estimatedPng);
            boxes.SelectedIndex=1;Finish();
            boxes.SelectedIndex=0;Finish();
            CheckEstimate("预计导出",estimatedPng);
            Click("Back");
            ChooseSize(false);
            widthInput.Text="150";
            Click("Commit");
            Check(Width()==150,"UI resize");
            boxes.SelectedIndex=1;Finish();
            Check(Width()==600,"single resize leaves unselected original");
            var third=new FileInfo(Path.ChangeExtension(path,"tif"));
            Import(third.FullName);
            Check(boxes.SelectedIndex==1&&Marked()==1,"append preserves preview and checks");
            win.UpdateLayout();
            System.Windows.Controls.CheckBox? RowCheck(DependencyObject parent)
            {
                if(parent is System.Windows.Controls.CheckBox cb)return cb;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                    if(RowCheck(VisualTreeHelper.GetChild(parent,i)) is {} child)return child;
                return null;
            }
            var firstCheck=RowCheck(boxes.ItemContainerGenerator.ContainerFromIndex(0))!;
            Check(firstCheck.IsVisible,"multi-select checkbox visible");
            void Toggle(System.Windows.Controls.CheckBox box)
            {
                ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(box)).Toggle();
                Finish();win.UpdateLayout();
            }
            Check(firstCheck.IsChecked==true&&Marked()==1,"preview change preserves checks");
            var secondCheck=RowCheck(boxes.ItemContainerGenerator.ContainerFromIndex(1))!;
            Toggle(secondCheck);
            Check(Marked()==2&&boxes.SelectedIndex==1,"queue checkbox selects subset");
            boxes.SelectedIndex=2;Finish();
            Check(Marked()==2&&Width()==400,"unchecked preview independent");
            ((System.Windows.Controls.TextBox)win.FindName("W")).Text="150";
            Click("Commit");
            Check(Width()==400&&Marked()==2&&boxes.SelectedIndex==2,"apply skips unchecked preview");
            boxes.SelectedIndex=1;Finish();
            Check(Width()==150&&Marked()==2,"apply selection");
            win.UpdateLayout();
            var fileLabel=(UIElement)VisualTreeHelper.GetChild(VisualTreeHelper.GetParent(firstCheck),1);
            var labelPosition=Position(fileLabel);
            headerPosition=Position(queueTitle);
            tools.SelectedIndex=1;Finish();
            win.UpdateLayout();
            Check(Position(fileLabel)==labelPosition&&Position(queueTitle)==headerPosition,"stable populated queue layout");
            Check(!firstCheck.IsVisible&&!((FrameworkElement)win.FindName("Batch")).IsVisible,"hide multi-select for crop");
            Check(boxes.SelectionMode==System.Windows.Controls.SelectionMode.Single&&boxes.SelectedItems.Count==1,"crop single only");
            InvokeCrop("BeginCrop",10,10);InvokeCrop("DragCrop",99,79);
            Check(Selection()==new Crop(10,10,90,70),"crop draft");
            boxes.SelectedIndex=0;Finish();
            Check(Width()==150,"first independent resize");
            ChooseAspect(5);
            boxes.SelectedIndex=1;Finish();
            Check(ratios[0].IsChecked==true&&Selection()==new Crop(10,10,90,70),"free draft restored after ratio change");
            boxes.SelectedIndex=0;Finish();
            Check(ratios[5].IsChecked==true,"portrait ratio restored with draft");
            ChooseAspect(0);
            InvokeCrop("BeginCrop",20,15);InvokeCrop("DragCrop",99,64);
            Click("Commit");Check(Width()==80,"first local crop");
            Check(NoCrop(),"crop cleared after application");
            boxes.SelectedIndex=1;Finish();
            Check(Width()==150&&Selection()==new Crop(10,10,90,70),"second draft restored and uncropped");
            tools.SelectedIndex=0;Finish();
            Check(Marked()==2&&firstCheck.IsVisible,"restore checks");
            var exports=(FileInfo[])typeof(MainWindow).GetMethod("ExportFiles",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[true])!;
            Check(exports.Length==2&&exports.All(f=>f.FullName!=third.FullName),"only checked export targets");
            var batchDir=Directory.CreateDirectory(Path.Combine(folder,"selected")).FullName;
            var exportTask=(Task)typeof(MainWindow).GetMethod("ExportToFolder",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[exports,batchDir])!;
            Finish();exportTask.GetAwaiter().GetResult();
            var widths=Directory.GetFiles(batchDir).Select(f=>new MagickImageInfo(f).Width).Order().ToArray();
            Check(widths.Length==2&&widths[0]==80&&widths[1]==150,"export preserves individual crops");
            boxes.SelectedIndex=2;Finish();
            Check(Width()==400,"unselected file unchanged");
            Toggle((System.Windows.Controls.CheckBox)win.FindName("SelectAllButton"));
            Check(Marked()==3,"select all");
            Toggle((System.Windows.Controls.CheckBox)win.FindName("SelectAllButton"));
            Check(Marked()==0&&boxes.SelectedIndex==2,"deselect all");
            boxes.SelectedIndex=1;Finish();
            Check(Marked()==0&&!((FrameworkElement)win.FindName("Commit")).IsEnabled,"preview alone does not enable batch edits");
            Toggle(secondCheck);
            Click("Back");Check(Width()==600,"UI undo");
            Click("Forward");Check(Width()==150,"UI redo");
            tools.SelectedIndex=3;
            var modes=new[]{"SolidBackground","SampleBackground","AiBackground"}.Select(id=>(System.Windows.Controls.RadioButton)win.FindName(id)).ToArray();
            win.UpdateLayout();
            Check(modes.All(b=>b.IsVisible&&Position(b).Y==Position(modes[0]).Y&&Math.Abs(b.ActualWidth-modes[0].ActualWidth)<=1)&&
                Position(modes[0]).X<Position(modes[1]).X&&Position(modes[1]).X<Position(modes[2]).X,"aligned background buttons");
            void CheckMode(int index)
            {
                if(index!=0)((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(modes[index])).Select();
                win.UpdateLayout();
                Check(modes[index].IsChecked==true&&modes.Count(b=>b.IsChecked==true)==1&&
                    ((FrameworkElement)win.FindName("Picker")).IsVisible==(index==1)&&
                    ((FrameworkElement)win.FindName("Threshold")).IsVisible==(index!=2),"background mode "+index);
            }
            CheckMode(0);
            CheckMode(1);
            CheckPanelFits("color picker");
            var hex=(System.Windows.Controls.TextBox)win.FindName("Hex");
            hex.Text="#7365B3";
            Check(((System.Windows.Controls.Border)win.FindName("Sample")).Background.ToString()=="#FF7365B3","manual color swatch");
            var pixel=new byte[4];
            ((BitmapSource)((System.Windows.Controls.Image)win.FindName("Picture")).Source).CopyPixels(new Int32Rect(30,20,1,1),pixel,4,0);
            var expectedHex=$"#{pixel[2]:X2}{pixel[1]:X2}{pixel[0]:X2}";
            InvokeCrop("SamplePixel",30,20);
            Check(hex.Text==expectedHex,"direct pixel sample");
            CheckMode(2);
            win.UpdateLayout();
            var commit=(System.Windows.Controls.Button)win.FindName("Commit");
            var fast=(System.Windows.Controls.RadioButton)win.FindName("FastCutout");
            var balanced=(System.Windows.Controls.RadioButton)win.FindName("BalancedCutout");
            var precise=(System.Windows.Controls.RadioButton)win.FindName("PreciseCutout");
            Check(commit.IsEnabled&&fast.IsVisible&&balanced.IsVisible&&fast.IsChecked==true,"built-in fast model");
            balanced.IsChecked=true;
            win.UpdateLayout();
            Check(fast.IsChecked==false&&modes[2].IsChecked==true&&Position(fast).Y==Position(balanced).Y,"balanced and fast model choices");
            Check(!Directory.Exists(modelFolder),"selecting balanced does not download");
            var hint=(System.Windows.Controls.TextBlock)win.FindName("Hint");
            Check(hint.Text.StartsWith("IS-Net")&&win.FindName("LegacyCutout")==null,
                "balanced uses only IS-Net and has no legacy switch");
            commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Click("Cancel");
            Check((string)combo.SelectedItem==Output.Original&&(!Directory.Exists(modelFolder)||!Directory.EnumerateFiles(modelFolder).Any()),"cancel balanced download without changes");
            precise.IsChecked=true;
            win.UpdateLayout();
            Check(precise.IsVisible&&balanced.IsChecked==false&&fast.IsChecked==false&&Position(precise).Y==Position(fast).Y&&
                Position(precise).X>Position(balanced).X,"three aligned cutout tiers");
            Check(!ModelStore.Current.ForCutout(CutoutQuality.Precise)!.Installed,"precise selection does not download");
            Check(hint.Text.StartsWith("BiRefNet Lite"),"precise selects BiRefNet Lite");
            commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Click("Cancel");
            Check((string)combo.SelectedItem==Output.Original&&(!Directory.Exists(modelFolder)||!Directory.EnumerateFiles(modelFolder).Any()),"cancel precise download without changes");
            fast.IsChecked=true;
            var before=((System.Windows.Controls.Image)win.FindName("Picture")).Source;
            var panel=(FrameworkElement)win.FindName("Processing");
            commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Check(panel.IsVisible&&((System.Windows.Controls.ProgressBar)win.FindName("Activity")).IsIndeterminate,"AI progress");
            Check((string)combo.SelectedItem==Output.Original,"cutout keeps original while processing");
            Click("Cancel");
            Check(!panel.IsVisible&&before==((System.Windows.Controls.Image)win.FindName("Picture")).Source&&
                ((System.Windows.Controls.TextBlock)win.FindName("Steps")).Text.Contains("1 步"),"cancel leaves image and history unchanged");
            Check((string)combo.SelectedItem==Output.Original,"cancelled cutout keeps original immediately");
            tools.SelectedIndex=2;
            Check((string)combo.SelectedItem==Output.Original,"menu retains original after cancelled cutout");
            tools.SelectedIndex=3;
            Toggle(firstCheck);
            if(args.Contains("--balanced")||args.Contains("--precise"))
            {
                var quality=args.Contains("--precise")?CutoutQuality.Precise:CutoutQuality.Balanced;
                var selectedModel=ModelStore.Current.ForCutout(quality)!;
                (quality==CutoutQuality.Precise?precise:balanced).IsChecked=true;
                commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Finish(900);
                Console.WriteLine(((System.Windows.Controls.TextBlock)win.FindName("Status")).Text);
                Check(selectedModel.Valid()&&Directory.GetFiles(modelFolder).Length==1,$"{quality} package installed");
                var stamp=File.GetLastWriteTimeUtc(selectedModel.FilePath);
                ModelStore.Current=new ModelStore(modelFolder);
                var reloadedModel=ModelStore.Current.ForCutout(quality)!;
                Task.Run(()=>reloadedModel.EnsureAsync(_=>throw new Exception("unexpected download"),default)).GetAwaiter().GetResult();
                Check(stamp==File.GetLastWriteTimeUtc(reloadedModel.FilePath),$"{quality} offline reuse");
                int runs=0;
                var operation=new Cutout(2,Colors.White,0,Quality:quality);
                var b=Processor.View(path,[operation],report:(stage,msg)=>{if(stage==3)runs++;});
                byte[] alpha=new byte[400*300*4];b.Bitmap.CopyPixels(alpha,1600,0);
                Console.WriteLine($"{quality} mask alpha {alpha[3]} / {alpha[(150*400+200)*4+3]}");
                Check(runs==1&&alpha[3]<30&&alpha[(150*400+200)*4+3]>225,$"{quality} mask distinct from fast cache");
                fast.IsChecked=true;
                var savedCutout=Processor.Save(path,[operation],new Output("PNG",90),folder,default,(i,msg)=>{if(i==3)throw new Exception("repeat inference");});
                Check(new MagickImageInfo(savedCutout).Width==400,$"{quality} export after switching");
            }
            else
            Click("Commit");
            Check(((System.Windows.Controls.TextBlock)win.FindName("Steps")).Text.Contains("2 步"),"UI cutout");
            Check((string)combo.SelectedItem=="PNG","successful batch cutout selects PNG immediately");
            tools.SelectedIndex=2;
            Check((string)combo.SelectedItem==Output.Original,"conversion tool keeps format after cutout");
            tools.SelectedIndex=3;
            Check((string)combo.SelectedItem=="PNG","cutout menu keeps PNG after successful cutout");
            foreach(int index in new[]{0,1})
            {
                boxes.SelectedIndex=index;
                Check(!panel.IsVisible,"switch processed preview without AI dialog");
                Finish();
                Check(Width()==(index==0?80:150),"processed preview dimensions");
                Click("Back");
                Check((string)combo.SelectedItem==Output.Original,"batch cutout undo format "+index);
                Click("Forward");
                Check((string)combo.SelectedItem=="PNG","batch cutout redo format "+index);
            }
            Click("ClearQueue");
            CheckArrow("cleared");
            tools.SelectedIndex=4;
            Import(path,second);Finish();
            var normalRepair=(System.Windows.Controls.RadioButton)win.FindName("NormalRepair");
            var aiRepair=(System.Windows.Controls.RadioButton)win.FindName("AiRepair");
            win.UpdateLayout();
            Check(normalRepair.IsVisible&&aiRepair.IsVisible&&normalRepair.IsChecked==true&&aiRepair.IsChecked==false&&
                Position(normalRepair).Y==Position(aiRepair).Y&&Position(normalRepair).X<Position(aiRepair).X&&
                Math.Abs(normalRepair.ActualWidth-aiRepair.ActualWidth)<=1,"aligned repair buttons default to normal");
            void ChooseRepair(bool ai)
            {
                var button=ai?aiRepair:normalRepair;
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(button)).Select();
                win.UpdateLayout();
                Check(aiRepair.IsChecked==ai&&normalRepair.IsChecked==!ai&&((System.Windows.Controls.RadioButton)win.FindName("BrushTool")).IsChecked==true,"exclusive repair mode keeps brush");
            }
            var markTools=new[]{"RectangleTool","BrushTool","EraserTool"}.Select(id=>(System.Windows.Controls.RadioButton)win.FindName(id)).ToArray();
            win.UpdateLayout();
            Check(markTools[0].IsChecked==true&&markTools.All(b=>b.IsVisible&&b.ActualWidth>=60&&Position(b).Y==Position(markTools[0]).Y)
                &&Position(markTools[0]).X<Position(markTools[1]).X&&Position(markTools[1]).X<Position(markTools[2]).X,"three aligned marking buttons");
            void ChooseTool(int index)
            {
                ((System.Windows.Automation.Provider.ISelectionItemProvider)new System.Windows.Automation.Peers.RadioButtonAutomationPeer(markTools[index])).Select();
                win.UpdateLayout();
                Check(markTools.Count(b=>b.IsChecked==true)==1&&markTools[index].IsChecked==true&&
                    ((FrameworkElement)win.FindName("PenOptions")).IsVisible==(index!=0),"exclusive marking tool "+index);
            }
            var overlay=(System.Windows.Controls.Image)win.FindName("MarkOverlay");
            byte MarkAt(int x,int y)
            {
                var value=new byte[1];
                ((BitmapSource)overlay.Source!).CopyPixels(new Int32Rect(x,y,1,1),value,1,0);
                return value[0];
            }
            CheckPanelFits("watermark rectangle");
            Click("Enlarge");
            var panHint=(FrameworkElement)win.FindName("PanHint");
            Check(panHint.IsVisible,"show pan shortcut after zoom");
            for(int i=0;i<3;i++)
            {
                ChooseTool(i);
                void RightMouse(RoutedEvent routedEvent)=>imageArea.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,System.Windows.Input.MouseButton.Right){RoutedEvent=routedEvent});
                RightMouse(System.Windows.Input.Mouse.MouseDownEvent);
                Check(imageArea.IsMouseCaptured&&imageArea.Cursor!=System.Windows.Input.Cursors.Cross,"right drag pans in marking tool "+i);
                RightMouse(System.Windows.Input.Mouse.MouseUpEvent);
                Check(!imageArea.IsMouseCaptured&&!((FrameworkElement)win.FindName("EraseMarks")).IsEnabled,"pan leaves no marks "+i);
            }
            Click("FitButton");
            Check(panHint.IsVisible,"pan hint stays in place after fit");
            ChooseTool(1);
            CheckPanelFits("watermark brush");
            ChooseTool(0);
            Check(!commit.IsEnabled&&Marked()==0,"watermark starts without selection");
            InvokeCrop("BeginMark",240,160);InvokeCrop("FinishMark",195,140);
            Check(commit.IsEnabled&&MarkAt(200,150)==1&&MarkAt(0,0)==0,"rectangle overlay");
            var expectedMask=new byte[400*300];
            for(int row=140;row<=160;row++)Array.Fill(expectedMask,(byte)1,row*400+195,46);
            CheckEstimate("修复后",Processor.Save(path,[new Repair(400,300,expectedMask,false)],keep,other));
            void MarkDrag(int x,int y,int u,int v)
            {
                InvokeCrop("BeginMark",x,y);
                InvokeCrop("FinishMark",u,v);
            }
            Click("Back");
            Check(!commit.IsEnabled&&MarkAt(215,150)==0,"undo initial rectangle");
            CheckEstimate("预计导出",path);
            Click("Forward");
            Check(commit.IsEnabled&&MarkAt(215,150)==1,"redo initial rectangle");
            MarkDrag(215,150,115,100);
            Click("Back");
            Check(MarkAt(215,150)==1&&MarkAt(115,100)==0,"undo moved rectangle");
            Click("Forward");
            Check(MarkAt(215,150)==0&&MarkAt(115,100)==1,"move watermark restores old region");
            MarkDrag(115,100,215,150);
            for(int sx=-1;sx<=1;sx++)
            for(int sy=-1;sy<=1;sy++)
            {
                if(sx==0&&sy==0)continue;
                int x=sx<0?195:sx>0?241:218,y=sy<0?140:sy>0?161:150;
                MarkDrag(x,y,x+sx*10,y+sy*10);
                Check(MarkAt(x+sx*8,y+sy*8)==1,$"watermark handle {sx},{sy}");
                MarkDrag(x+sx*10,y+sy*10,x,y);
                Check(MarkAt(x+sx*8,y+sy*8)==0,"watermark reverse resize");
            }
            MarkDrag(215,150,-100,-50);
            Check(MarkAt(0,0)==1&&MarkAt(45,20)==1&&MarkAt(46,21)==0,"watermark clamp");
            MarkDrag(20,10,215,150);
            MarkDrag(150,80,205,145);
            MarkDrag(170,100,70,100);
            Check(MarkAt(200,143)==1&&MarkAt(170,100)==0&&MarkAt(70,100)==1,"overlap preserves other rectangle");
            void DeleteMark()
            {
                win.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(win)!,Environment.TickCount,System.Windows.Input.Key.Delete)
                    {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            }
            ChooseTool(1);
            MarkDrag(200,150,202,150);
            DeleteMark();
            Check(MarkAt(70,100)==1,"Delete ignored outside rectangle mode");
            ChooseTool(0);
            MarkDrag(225,150,225,150);
            DeleteMark();
            Click("Back");
            Check(MarkAt(225,150)==1&&MarkAt(70,100)==1&&((FrameworkElement)win.FindName("MarkRect")).IsVisible,"undo delete selects restored rectangle");
            Click("Forward");
            Check(MarkAt(225,150)==0&&MarkAt(70,100)==1&&MarkAt(200,150)==1,"Delete only clicked rectangle preserves brush");
            DeleteMark();
            Check(MarkAt(70,100)==1&&!((FrameworkElement)win.FindName("MarkRect")).IsVisible,"Delete without selection leaves remaining marks");
            Click("EraseMarks");
            Click("Back");
            Check(MarkAt(70,100)==1&&MarkAt(200,150)==1,"undo clear restores both kinds");
            Click("Forward");
            Check(!commit.IsEnabled,"redo clear marks");
            MarkDrag(195,140,240,160);
            DeleteMark();
            Check(!commit.IsEnabled&&MarkAt(200,150)==0,"Delete last rectangle disables repair");
            MarkDrag(195,140,240,160);
            ChooseTool(2);
            InvokeCrop("BeginMark",200,150);InvokeCrop("FinishMark",200,150);
            Click("Back");
            ChooseTool(0);
            Check(MarkAt(200,150)==1&&((FrameworkElement)win.FindName("MarkRect")).IsVisible,"undo eraser restores editable rectangle");
            Click("Forward");
            Check(MarkAt(200,150)==0&&MarkAt(230,150)==1,"eraser mask");
            ChooseTool(1);
            InvokeCrop("BeginMark",195,150);InvokeCrop("FinishMark",225,150);
            Check(MarkAt(200,150)==1,"brush mask");
            boxes.SelectedIndex=1;Finish();
            Check(!commit.IsEnabled&&overlay.Source==null,"separate watermark drafts");
            boxes.SelectedIndex=0;Finish();
            Check(MarkAt(200,150)==1,"restore watermark draft");
            Click("Back");
            Check(MarkAt(200,150)==0&&MarkAt(220,150)==1,"undo entire brush after image switch");
            Click("Forward");
            Check(MarkAt(200,150)==1,"redo brush");
            Click("Back");
            MarkDrag(195,150,225,150);
            Check(!((FrameworkElement)win.FindName("Forward")).IsEnabled,"new stroke discards redo");
            var model=Inpaint.ModelPath;
            Inpaint.ModelPath=Path.Combine(folder,"missing.onnx");
            ChooseRepair(true);
            Check(!commit.IsEnabled,"no model disables only AI repair");
            ChooseRepair(false);
            Check(commit.IsEnabled,"ordinary repair works offline without model");
            Click("Commit");
            Check(overlay.Source==null&&!commit.IsEnabled&&Width()==400,"ordinary repair UI");
            Click("Back");
            Check(MarkAt(200,150)==1&&commit.IsEnabled,"undo repair restores draft");
            Click("Back");
            Check(MarkAt(200,150)==0,"undo stroke before repair");
            Click("Forward");Click("Forward");
            Check(overlay.Source==null&&!commit.IsEnabled,"redo stroke then repair");
            Inpaint.ModelPath=model;
            if(args.Contains("--repair"))
            {
                ChooseRepair(true);
                InvokeCrop("BeginMark",200,150);InvokeCrop("FinishMark",215,150);
                commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(panel.IsVisible,"AI repair progress");
                Click("Cancel");
                Check(commit.IsEnabled&&overlay.Source!=null,"cancel retains repair mask");
                Click("Commit");
                Check(overlay.Source==null&&Width()==400,"AI repair UI");
                Click("Back");Click("Forward");
                Check(((System.Windows.Controls.TextBlock)win.FindName("Steps")).Text.Contains("2 步"),"repair undo redo");
                var choices=new[]{"FastRepair","BalancedRepair","PreciseRepair"}.Select(id=>(System.Windows.Controls.RadioButton)win.FindName(id)).ToArray();
                win.UpdateLayout();
                Check(choices.All(b=>b.IsVisible&&Position(b).Y==Position(choices[0]).Y)&&choices[0].IsChecked==true,"three LaMa tiers default to INT8");
                foreach(var precision in new[]{RepairPrecision.FP16,RepairPrecision.FP32})
                {
                    Click("Back");
                    var package=ModelStore.Current.ForRepair(precision)!;
                    choices[(int)precision].IsChecked=true;
                    win.UpdateLayout();
                    Check(!package.Installed&&commit.IsEnabled&&aiRepair.IsChecked==true,"LaMa selection no download "+precision);
                    commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Click("Cancel");
                    Check(!package.Installed&&overlay.Source!=null&&commit.IsEnabled,"LaMa cancel preserves mask "+precision);
                    if(!args.Contains("--repair-models"))
                    {
                        choices[0].IsChecked=true;
                        Click("Forward");
                        continue;
                    }
                    commit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Finish(900);
                    Console.WriteLine(((System.Windows.Controls.TextBlock)win.FindName("Status")).Text);
                    Check(package.Valid()&&overlay.Source==null,"LaMa first use "+precision);
                    if(precision==RepairPrecision.FP16)Check(!ModelStore.Current.ForRepair(RepairPrecision.FP32)!.Installed,"FP16 does not fetch FP32");
                    ModelStore.Current=new ModelStore(modelFolder);
                    var reloaded=ModelStore.Current.ForRepair(precision)!;
                    Task.Run(()=>reloaded.EnsureAsync(_=>throw new Exception("redownload"),default)).GetAwaiter().GetResult();
                    Check(reloaded.Valid(),"LaMa offline reuse "+precision);
                    choices[0].IsChecked=true;
                    Click("Back");Click("Forward");
                    Check(overlay.Source==null&&Width()==400,"LaMa redo after switching "+precision);
                    var sourcePath=Path.Combine(folder,"gray-"+precision+".png");
                    using(var im=new MagickImage(new MagickColor("#808080"),400,300))
                    {
                        new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Black).Rectangle(190,145,210,155).Draw(im);
                        im.Write(sourcePath);
                    }
                    var region=new byte[400*300];
                    for(int y=140;y<=160;y++)Array.Fill(region,(byte)1,y*400+180,41);
                    var correction=new Repair(400,300,region,true,precision);
                    var repaired=Processor.View(sourcePath,[correction]);
                    var rgb=new byte[400*300*4];
                    repaired.Bitmap.CopyPixels(rgb,1600,0);
                    Check(rgb[4*(150*400+200)] is >90 and <165&&Enumerable.Range(0,region.Length).All(i=>region[i]!=0||
                        rgb[i*4]==128&&rgb[i*4+1]==128&&rgb[i*4+2]==128&&rgb[i*4+3]==255),"LaMa gray levels and unmarked pixels "+precision);
                    var saved=Processor.Save(sourcePath,[correction],new Output("PNG",90),folder,default,(i,msg)=>{if(i==3)throw new Exception("repeat inference");});
                    Check(new MagickImageInfo(saved).Width==400,"LaMa export "+precision);
                }
            }
            Click("ClearQueue");
            Import(path);Finish();
            Check(boxes.SelectedIndex==0&&Marked()==0,"single import without checks");
            tools.SelectedIndex=1;
            Click("RemoveImage");
            CheckArrow("last removed");
            boxes.Items.Add(new QueueEntry(new FileInfo(Path.Combine(folder,"missing.png")),()=>{}));
            boxes.SelectedIndex=0;Finish();
            CheckZoomButtons(false,"failed load");
            Click("ClearQueue");
            tools.SelectedIndex=0;
            Import(second);Finish();
            ChooseSize(true);
            combo.SelectedItem=Output.Original;
            win.UpdateLayout();
            var preserve=(System.Windows.Controls.CheckBox)win.FindName("PreserveJpeg");
            var resizeQuality=(System.Windows.Controls.Slider)win.FindName("Quality");
            Check(Marked()==0&&preserve.IsVisible&&preserve.IsChecked==true&&!resizeQuality.IsVisible,"resize JPEG original without checked files");
            var qualityInput=(System.Windows.Controls.TextBox)win.FindName("QualityValue");
            Check(!qualityInput.IsVisible,"quality input hidden with preserve");
            CheckEstimate("应用后",Processor.Save(second,[new Resize(0,0,25)],keep,other));
            scaleSlider.Value=100;
            CheckEstimate("预计导出",second);
            tools.SelectedIndex=1;
            Click("Commit");
            Check(!Enabled("Back"),"whole image crop preserves original");
            tools.SelectedIndex=0;
            ChooseSize(false);
            Toggle(ratio);
            CheckEstimate("预计导出",second);
            ((System.Windows.Controls.TextBox)win.FindName("H")).Text="200";
            Toggle(ratio);
            Check(widthInput.Text=="300","relock uses last changed height");
            ChooseSize(true);
            void VisitTool(int index)
            {
                int previous=tools.SelectedIndex;
                tools.SelectedIndex=index;
                win.UpdateLayout();
                tools.SelectedIndex=previous;
                win.UpdateLayout();
            }
            tools.SelectedIndex=2;
            ((QueueEntry)boxes.Items[0]).IsChecked=true;
            VisitTool(3);
            Check(preserve.IsVisible&&preserve.IsChecked==true&&(string)combo.SelectedItem==Output.Original,"conversion menu retains quality with checked JPG");
            ((QueueEntry)boxes.Items[0]).IsChecked=false;
            tools.SelectedIndex=0;
            VisitTool(3);
            Check((string)combo.SelectedItem==Output.Original&&preserve.IsVisible&&preserve.IsChecked==true&&!qualityInput.IsVisible,
                "menu returns to original format with JPEG preserve");
            Toggle(preserve);win.UpdateLayout();
            Check(resizeQuality.IsVisible&&resizeQuality.IsEnabled,"resize JPEG manual quality without edits");
            Check(qualityInput.IsVisible&&qualityInput.Text=="100"&&resizeQuality.Value==100,"quality input default");
            percentInput.Text="100";
            qualityInput.Text="125";
            Check(qualityInput.Text=="100"&&resizeQuality.Value==100,"quality input upper bound");
            qualityInput.Text="0";
            Check(qualityInput.Text=="1"&&resizeQuality.Value==1,"quality input lower bound");
            qualityInput.Text="73";
            Check(resizeQuality.Value==73&&percentInput.Text=="100","quality input independent of resize");
            CheckEstimate("预计导出",Processor.Save(second,[],new Output(Output.Original,73,false),other));
            foreach(int menu in new[]{1,2,3,4})
            {
                VisitTool(menu);
                Check((string)combo.SelectedItem==Output.Original&&preserve.IsVisible&&preserve.IsChecked==false&&
                    resizeQuality.IsVisible&&qualityInput.IsVisible&&qualityInput.Text=="73","menu preserves manual quality "+menu);
            }
            qualityInput.Text="";
            qualityInput.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Check(qualityInput.Text=="73","quality input restores empty field");
            var qualityTrack=(System.Windows.Controls.Primitives.Track)resizeQuality.Template.FindName("PART_Track",resizeQuality);
            foreach(int direction in new[]{-1,1})
            {
                double previousQuality=resizeQuality.Value;
                qualityTrack.Thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(direction*qualityTrack.ActualWidth/10,0)
                    {RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragDeltaEvent});
                Check((resizeQuality.Value-previousQuality)*direction>0&&qualityInput.Text==resizeQuality.Value.ToString(),"quality input drag "+direction);
            }
            qualityInput.Text="73";
            tools.SelectedIndex=2;win.UpdateLayout();
            Check(!resizeQuality.IsVisible&&preserve.IsChecked==true&&qualityInput.Text=="100","conversion independent from resize JPEG quality");
            Toggle(preserve);win.UpdateLayout();
            ChooseFormat("WEBP");
            qualityInput.Text="78";
            Check(qualityInput.IsVisible&&resizeQuality.Value==78,"WebP quality input");
            CheckEstimate("预计导出",Processor.Save(second,[],new Output("WEBP",78,false),other));
            qualityInput.Text="43";
            CheckEstimate("预计导出",Processor.Save(second,[],new Output("WEBP",43,false),other));
            qualityInput.Text="78";
            VisitTool(3);
            Check((string)combo.SelectedItem=="WEBP"&&qualityInput.IsVisible&&qualityInput.Text=="78","conversion menu restores WebP quality");
            tools.SelectedIndex=3;
            combo.SelectedItem="JPG";
            tools.SelectedIndex=2;win.UpdateLayout();
            Check((string)combo.SelectedItem=="WEBP"&&qualityInput.IsVisible,"conversion menu unaffected by explicit change in cutout");
            combo.SelectedItem="JPG";
            VisitTool(3);
            Check((string)combo.SelectedItem=="JPG"&&qualityInput.IsVisible&&qualityInput.Text=="78","menu restores explicit JPG");
            combo.SelectedItem="PNG";
            VisitTool(3);
            Check((string)combo.SelectedItem=="PNG"&&!qualityInput.IsVisible,"menu keeps user selected PNG");
            CheckEstimate("预计导出",Processor.Save(second,[],new Output("PNG",78),other));
            ChooseFormat(Output.Original);
            qualityInput.Text="69";
            Toggle(preserve);
            CheckEstimate("预计导出",second);
            Toggle(preserve);
            CheckEstimate("预计导出",Processor.Save(second,[],new Output(Output.Original,69,false),other));
            foreach(int tool in new[]{1,3,4})
            {
                tools.SelectedIndex=tool;
                var previousFormat=combo.SelectedItem;
                Check(preserve.IsChecked==true&&qualityInput.Text=="100",$"tool {tool} independent defaults");
                Toggle(preserve);
                ChooseFormat(Output.Original);
                Check(preserve.IsVisible&&qualityInput.IsVisible&&resizeQuality.IsVisible,$"tool {tool} manual JPEG controls");
                Toggle(preserve);win.UpdateLayout();
                Check(preserve.IsVisible&&!qualityInput.IsVisible&&!resizeQuality.IsVisible,$"tool {tool} preserve JPEG");
                Toggle(preserve);win.UpdateLayout();
                qualityInput.Text="62";
                Check(resizeQuality.Value==62,$"tool {tool} JPEG input");
                CheckEstimate("预计导出",Processor.Save(second,[],new Output(Output.Original,62,false),other));
                ChooseFormat("PNG");
                Check(!preserve.IsVisible&&!qualityInput.IsVisible&&!resizeQuality.IsVisible,$"tool {tool} lossless format");
                ChooseFormat("WEBP");
                resizeQuality.Value=81+tool;
                Check(qualityInput.IsVisible&&qualityInput.Text==(81+tool).ToString()&&!preserve.IsVisible,$"tool {tool} WebP slider");
                CheckEstimate("预计导出",Processor.Save(second,[],new Output("WEBP",81+tool,false),other));
                combo.SelectedItem=previousFormat;
                if(tool==3)Toggle(preserve);
            }
            int[] expectedQuality=[73,82,69,84,85];
            foreach(int tool in new[]{4,0,3,1,2})
            {
                tools.SelectedIndex=tool;win.UpdateLayout();
                Check(resizeQuality.Value==expectedQuality[tool]&&qualityInput.Text==expectedQuality[tool].ToString()&&
                    preserve.IsChecked==(tool==3)&&qualityInput.IsVisible==(tool!=3),$"independent quality restored {tool}");
                CheckEstimate("预计导出",Processor.Save(second,[],new Output((string)combo.SelectedItem,expectedQuality[tool],tool==3),other));
            }
            var manualFolder=Directory.CreateDirectory(Path.Combine(folder,"manualQuality")).FullName;
            var manualExport=(Task)typeof(MainWindow).GetMethod("ExportToFolder",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[new[]{((QueueEntry)boxes.Items[0]).File},manualFolder])!;
            Finish();manualExport.GetAwaiter().GetResult();
            using(var manualResult=new MagickImage(Directory.GetFiles(manualFolder).Single()))
                Check(manualResult.Quality==69&&manualResult.Width==600,"restored conversion quality used for JPEG export");
            Toggle(preserve);
            tools.SelectedIndex=0;
            Toggle(preserve);
            ((QueueEntry)boxes.Items[0]).IsChecked=true;
            scaleSlider.Value=100;
            Click("Commit");
            Check(!((FrameworkElement)win.FindName("Back")).IsEnabled&&Width()==600,"100 percent creates no edit");
            scaleSlider.Value=50;
            Click("Commit");
            scaleSlider.Value=100;
            Click("Commit");
            Check(Width()==300&&((System.Windows.Controls.TextBlock)win.FindName("Steps")).Text.Contains("1 步"),"100 percent keeps earlier edits");
            ChooseSize(false);
            CheckPanelFits("resize preserve JPG");
            Toggle(preserve);
            CheckPanelFits("resize manual JPG");
            combo.SelectedItem="WEBP";
            CheckPanelFits("resize WebP");
            widthInput.Text="200";
            CheckEstimate("应用后",Processor.Save(second,[new Resize(0,0,50),new Resize(200,0)],new Output("WEBP",73,false),other));
            widthInput.Text="300";
            combo.SelectedItem="JPG";
            CheckPanelFits("resize explicit JPG");
            double previousHeight=win.Height;
            win.Height=720;
            CheckPanelFits("720 explicit JPG");
            combo.SelectedItem="WEBP";
            CheckPanelFits("720 WebP");
            combo.SelectedItem=Output.Original;
            CheckPanelFits("720 manual JPG");
            Toggle(preserve);
            win.Height=previousHeight;
            tools.SelectedIndex=2;
            combo.SelectedItem=Output.Original;
            CheckPanelFits("conversion");
            win.UpdateLayout();
            Check(preserve.IsVisible&&preserve.IsChecked==true&&!Enabled("Quality"),"default JPEG preserve option");
            Click("Commit");
            Toggle(preserve);Finish();
            Check(Enabled("Quality")&&((System.Windows.Controls.TextBlock)win.FindName("Status")).Text.Contains("导出预览"),"manual JPEG refresh");
            Toggle(preserve);Finish();
            Click("Original");
            Import(path);Finish();
            ((QueueEntry)boxes.Items[1]).IsChecked=true;
            var mixedDir=Directory.CreateDirectory(Path.Combine(folder,"mixed")).FullName;
            var mixedFiles=boxes.Items.Cast<QueueEntry>().Select(row=>row.File).ToArray();
            var mixedTask=(Task)typeof(MainWindow).GetMethod("ExportToFolder",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[mixedFiles,mixedDir])!;
            Finish();mixedTask.GetAwaiter().GetResult();
            Check(File.ReadAllBytes(Directory.GetFiles(mixedDir,"*.png").Single()).SequenceEqual(File.ReadAllBytes(path))&&
                new MagickImageInfo(Directory.GetFiles(mixedDir,"*.jpg").Single()).Width==300,"mixed batch copy and encode");
            Click("ClearQueue");
            tools.SelectedIndex=1;
            // Cross-tool workflows: preview, change format, switch pictures and return.
            bool Enabled(string id)=>((FrameworkElement)win.FindName(id)).IsEnabled;
            string TextOf(string id)=>((System.Windows.Controls.TextBox)win.FindName(id)).Text;
            Import(path,path.ToUpperInvariant(),second,folder,Path.Combine(folder,"missing.png"));Finish();
            Check(boxes.Items.Count==2&&Marked()==0,"duplicate and missing imports skipped");
            combo.SelectedItem=Output.Original;
            Check(!Enabled("Quality"),"original PNG ignores lossy quality");
            ((QueueEntry)boxes.Items[1]).IsChecked=true;
            Check(Enabled("Quality")&&preserve.IsChecked==false&&resizeQuality.Value==82,"crop retains manual JPEG after queue change");
            Toggle(preserve);
            Check(!Enabled("Quality"),"unmodified mixed original bypasses quality");
            ((QueueEntry)boxes.Items[1]).IsChecked=false;
            ChooseAspect(0);
            InvokeCrop("BeginCrop",40,35);InvokeCrop("DragCrop",159,104);
            var cropDraft=Selection();
            Click("Original");Click("Original");
            Check(Selection()==cropDraft,"compare keeps crop");
            InvokeCrop("BeginCrop",80,60);InvokeCrop("DragCrop",95,65);
            cropDraft=Selection();
            tools.SelectedIndex=0;
            boxes.SelectedIndex=1;Finish();
            boxes.SelectedIndex=0;Finish();
            tools.SelectedIndex=1;
            Check(Selection()==cropDraft,"crop survives tool and image switches");
            InvokeCrop("BeginCrop",5,5);
            Check(NoCrop(),"outside click cancels draft");
            boxes.SelectedIndex=1;Finish();
            boxes.SelectedIndex=0;Finish();
            Check(NoCrop(),"cancelled crop stays cleared after image switch");
            tools.SelectedIndex=0;
            widthInput.Text="233";
            Click("Original");Click("Original");
            Check(widthInput.Text=="233","compare preserves pending resize");
            tools.SelectedIndex=2;
            ChooseFormat("ICO");
            var icoEstimate=Processor.Save(path,[],new Output("ICO",69),other);
            CheckEstimate("预计导出",icoEstimate);
            Check(Width()==400,"conversion estimate ignores pending resize");
            Click("Commit");
            CheckEstimate("预计导出",icoEstimate);
            Check(Width()==256&&((System.Windows.Controls.Button)win.FindName("Original")).Content.ToString()=="返回编辑","ICO preview scaled");
            combo.SelectedItem="JPG";Finish();
            bool previewOpen=((System.Windows.Controls.Button)win.FindName("Original")).Content.ToString()=="返回编辑";
            Check(previewOpen&&Width()==400,"format change keeps export preview");
            if(previewOpen)
            {
                var qualitySlider=(System.Windows.Controls.Slider)win.FindName("Quality");
                var lastImage=((System.Windows.Controls.Image)win.FindName("Picture")).Source;
                qualitySlider.Value=65;
                Check(qualityInput.Text=="65","quality input follows preview slider");
                qualityInput.Text="75";
                var wait=System.Diagnostics.Stopwatch.StartNew();
                while(wait.ElapsedMilliseconds<500)
                {
                    win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
                    System.Threading.Thread.Sleep(10);
                }
                Finish();
                Check(lastImage!=((System.Windows.Controls.Image)win.FindName("Picture")).Source&&
                    ((System.Windows.Controls.TextBlock)win.FindName("Status")).Text.Contains("导出预览"),"quality slider refreshes preview");
                Click("Original");
            }
            tools.SelectedIndex=3;
            Check((string)combo.SelectedItem=="JPG","opening cutout keeps JPG");
            tools.SelectedIndex=1;
            boxes.SelectedIndex=-1;Finish();
            Check(boxes.SelectedIndex==0,"preview cannot accidentally deselect");
            if(boxes.SelectedIndex<0){boxes.SelectedIndex=0;Finish();}
            Click("ClearQueue");
            Check(new[]{"W","H","CX","CY","CW","CH"}.All(id=>TextOf(id)==""),"clear removes stale pixel fields");
            var corrupt=Path.Combine(folder,"corrupt.png");
            File.WriteAllText(corrupt,"invalid PNG");
            Import(corrupt,path);Finish();
            Check(!Enabled("Single")&&!Enabled("Original")&&!Enabled("Commit")&&!Enabled("TransformButtons"),"corrupt preview disables actions");
            boxes.SelectedIndex=1;Finish();
            Check(Width()==400&&Enabled("Single"),"recover after corrupt input");
            tools.SelectedIndex=0;
            Toggle((System.Windows.Controls.CheckBox)win.FindName("SelectAllButton"));
            tools.SelectedIndex=3;
            modes[0].IsChecked=true;
            Click("Commit");
            Check((string)combo.SelectedItem=="JPG"&&!Enabled("Back")&&
                ((System.Windows.Controls.TextBlock)win.FindName("Status")).Text.Contains("均未修改"),"failed batch cutout keeps JPG");
            tools.SelectedIndex=0;
            widthInput.Text="120";
            Click("Commit");
            Check(Width()==400&&!Enabled("Back")&&((System.Windows.Controls.TextBlock)win.FindName("Status")).Text.Contains("均未修改"),"bad batch member prevents partial edits");
            ((QueueEntry)boxes.Items[0]).IsChecked=false;
            Click("Commit");
            Check(Width()==120,"retry batch with good input");
            Click("ResetButton");
            Check(Width()==400&&!Enabled("Back")&&!Enabled("Forward"),"reset clears history");
            combo.SelectedItem="WEBP";
            tools.SelectedIndex=3;
            Check((string)combo.SelectedItem=="JPG","cutout tool keeps format after resize change");
            combo.SelectedItem="WEBP";
            CheckEstimate("预计导出",Processor.Save(path,[],new Output("WEBP",84),other));
            ((System.Windows.Controls.Slider)win.FindName("Tolerance")).Value=35;
            var expectedCutout=Processor.Save(path,[new Cutout(0,Colors.White,35)],new Output("PNG",84),other);
            CheckEstimate("去底后 PNG",expectedCutout);
            Check((string)combo.SelectedItem=="WEBP","estimate preserves format before cutout");
            Click("Commit");
            CheckEstimate("预计导出",expectedCutout);
            Check((string)combo.SelectedItem=="PNG"&&Enabled("Back"),"single color cutout selects PNG on success");
            combo.SelectedItem="JPG";
            Click("Commit");
            tools.SelectedIndex=2;
            combo.SelectedItem="TIFF";
            Click("Back");
            Check((string)combo.SelectedItem=="TIFF","conversion tool keeps format on cutout undo");
            tools.SelectedIndex=3;
            Check((string)combo.SelectedItem=="JPG","nested cutout undo format JPG");
            Click("Back");
            Check((string)combo.SelectedItem=="WEBP","first cutout undo format WebP");
            Check(resizeQuality.Value==84&&preserve.IsChecked==true,"cutout undo keeps quality");
            tools.SelectedIndex=2;
            Click("Forward");
            Check((string)combo.SelectedItem=="TIFF","conversion tool keeps format on cutout redo");
            tools.SelectedIndex=3;
            Check((string)combo.SelectedItem=="PNG","cutout redo format PNG");
            Check(resizeQuality.Value==84&&preserve.IsChecked==true,"cutout redo keeps quality");
            tools.SelectedIndex=0;
            Check((string)combo.SelectedItem=="WEBP","resize tool keeps WebP after cutout history");
            widthInput.Text="100";
            Click("Commit");
            combo.SelectedItem="TIFF";
            Click("Back");
            Check((string)combo.SelectedItem=="TIFF"&&Width()==400,"resize undo format unchanged");
            Click("Forward");
            Check((string)combo.SelectedItem=="TIFF"&&Width()==100,"resize redo format unchanged");
            tools.SelectedIndex=1;
            Click("ClearQueue");
            tools.SelectedIndex=-1;Check(tools.SelectedIndex==1,"tool stays selected");
            win.Width=win.MinWidth;win.Height=win.MinHeight;win.UpdateLayout();
            Check(!sizeChange.IsVisible,"size change hidden after clear");
            Import(path,second);Finish();
            tools.SelectedIndex=2;
            combo.SelectedItem="BMP";
            CheckEstimate("预计导出",Processor.Save(path,[],new Output("BMP",100),other));
            win.UpdateLayout();
            Check(Position(sizeChange).X>=Position(estimate).X+estimate.ActualWidth&&
                Position(sizeChange).X+sizeChange.ActualWidth<=win.ActualWidth,"size change fits minimum width");
            combo.SelectedItem="TIFF";
            for(int mode=0;mode<5;mode++)
            {
                tools.SelectedIndex=mode;win.UpdateLayout();
                panelScroll.ScrollToBottom();win.UpdateLayout();
                Check(Position(commit).Y>=Position(panelScroll).Y&&
                    Position(commit).Y+commit.ActualHeight<=Position(panelScroll).Y+panelScroll.ActualHeight+1&&
                    Position(combo).Y>Position(commit).Y&&Position(boxes).Y+boxes.ActualHeight<=Position((FrameworkElement)win.FindName("RemoveImage")).Y,
                    "minimum window controls reachable tool "+mode);
            }
            tools.SelectedIndex=0;
            Toggle((System.Windows.Controls.CheckBox)win.FindName("SelectAllButton"));
            ChooseSize(false);
            var heightInput=(System.Windows.Controls.TextBox)win.FindName("H");
            heightInput.Text="150";Click("Commit");
            Check(Width()==200,"batch locks height first image");
            boxes.SelectedIndex=1;Finish();
            Check(Width()==225,"batch locks height second aspect");
            Click("ResetButton");
            Check(Width()==600,"current reset only");
            boxes.SelectedIndex=0;Finish();
            Check(Width()==200,"reset leaves other edits alone");
            ((QueueEntry)boxes.Items[0]).IsChecked=false;
            Click("RemoveImage");
            Check(boxes.Items.Count==1&&Width()==200&&Marked()==0,"remove checked keeps unchecked preview");
            Click("ClearQueue");
            Import(path,second);Finish();
            Toggle((System.Windows.Controls.CheckBox)win.FindName("SelectAllButton"));
            var cancelOutput=Directory.CreateDirectory(Path.Combine(folder,"cancelExport")).FullName;
            var exportFiles=boxes.Items.Cast<QueueEntry>().Select(row=>row.File).ToArray();
            var cancelling=(Task)typeof(MainWindow).GetMethod("ExportToFolder",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(win,[exportFiles,cancelOutput])!;
            win.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,PresentationSource.FromVisual(win)!,Environment.TickCount,System.Windows.Input.Key.Escape)
                {RoutedEvent=System.Windows.Input.Keyboard.PreviewKeyDownEvent});
            Finish();cancelling.GetAwaiter().GetResult();
            Check(!panel.IsVisible&&Directory.GetFiles(cancelOutput).Length<2&&!Directory.EnumerateFiles(cancelOutput,"*.tmp").Any(),"escape cancels batch export without temporary files");
            Click("ClearQueue");
            for(int round=0;round<12;round++)
            {
                Import(path,second);Finish();
                Check(Marked()==0&&boxes.SelectedIndex==0&&Width()==400,"queue cycle fresh "+round);
                tools.SelectedIndex=2;
                for(int n=0;n<24;n++)combo.SelectedItem=Processor.Formats[n%6];
                combo.SelectedItem=Output.Original;
                boxes.SelectedIndex=1;Finish();
                Check(Width()==600&&estimate.Text.StartsWith("预计导出 600 × 400")&&sizeChange.Text=="无变化","queue cycle latest preview "+round);
                Click("ClearQueue");
                Check(estimate.Text==""&&!sizeChange.IsVisible&&!Enabled("Single"),"queue cycle cleanup "+round);
            }
            win.Width=981;win.Height=653;win.UpdateLayout();
            var location=Location(300,20);
            SendMessage(hwnd,0xA3,2,location);
            win.UpdateLayout();
            Check(win.WindowState==WindowState.Maximized,"double click maximize");
            Check(!outline.IsVisible&&!Rounded(hwnd),"square maximized region without outline");
            Console.WriteLine($"Maximized origin {title.PointToScreen(new Point())} size {win.ActualWidth} x {win.ActualHeight}, work {SystemParameters.WorkArea}");
            if(SystemParameters.IsRemoteSession==false&&SystemParameters.VirtualScreenWidth==SystemParameters.PrimaryScreenWidth)
                Check(Math.Abs(((FrameworkElement)win.FindName("WindowFrame")).ActualWidth-SystemParameters.WorkArea.Width)<1,"maximized content width");
            Click("MaximizeButton");
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(win.WindowState==WindowState.Normal,"caption restore");
            Check(outline.IsVisible&&Rounded(hwnd),"restored rounded window and outline");
            CheckCorners();
            Click("MinimizeButton");
            win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(win.WindowState==WindowState.Minimized,"caption minimize");
            Click("CloseButton");
            win.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Check(!win.IsVisible,"caption close");
            var reopened=new MainWindow(settingsFile);
            Check(Math.Abs(reopened.Width-981)<1&&Math.Abs(reopened.Height-653)<1,"restore window dimensions");
            reopened.Close();
            File.WriteAllText(settingsFile,"bad json");
            var recoveredWindow=new MainWindow(settingsFile);
            Check(recoveredWindow.Width>=recoveredWindow.MinWidth&&recoveredWindow.Height>=recoveredWindow.MinHeight,"recover corrupt window settings");
            recoveredWindow.Close();
            File.WriteAllText(settingsFile,"{\"Width\":981,\"Height\":653,\"Maximized\":true}");
            var maximized=new MainWindow(settingsFile);
            Check(maximized.WindowState==WindowState.Maximized,"restore maximized state");
            maximized.Close();
            return 0;
        }
        finally { app.Shutdown(); }
    }
}














