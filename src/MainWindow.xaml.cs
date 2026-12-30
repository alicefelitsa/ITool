using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ITool;

public partial class MainWindow : Window
{
    static Cursor Palm(string name)
    {
        using var stream=Application.GetResourceStream(new Uri($"/ITool;component/{name}.cur",UriKind.Relative)).Stream;
        return new Cursor(stream,true);
    }
    readonly Cursor grab=Palm("Grab"), grabbing=Palm("Grabbing");
    sealed record History(Edit[] Steps,Edit[] Redo)
    {
        public static readonly History Empty=new([],[]);
        public Dictionary<int,MarkJournal> Journals {get;init;}=new();
        public History Append(Edit edit)=>new([..Steps,edit],[])
        {
            Journals=Journals.Where(pair=>pair.Key<Steps.Length).ToDictionary()
        };
        public History Undo()=>Steps.Length==0?this:new(Steps[..^1],[..Redo,Steps[^1]]){Journals=Journals};
        public History Replay()=>Redo.Length==0?this:new([..Steps,Redo[^1]],Redo[..^1]){Journals=Journals};
    }
    readonly Dictionary<FileInfo,History> histories=new();
    readonly Dictionary<FileInfo,(int Aspect,Crop Box)> drafts=new();
    History HistoryOf(FileInfo? file)=>file==null?History.Empty:histories.GetValueOrDefault(file,History.Empty);
    bool changingQueue;
    IEnumerable<QueueEntry> Entries=>Queue.Items.Cast<QueueEntry>();
    FileInfo[] SelectedFiles()=>Entries.Where(row=>row.IsChecked).Select(row=>row.File).ToArray();
    FileInfo[] ExportFiles(bool batch)=>batch?SelectedFiles():Current is {} file?[file]:[];
    bool ready, updating, busy, autoFit=true, heightFirst, original, encoded;
    double zoom=1;
    Point? start;
    Crop? selection, dragCrop;
    (int X,int Y) resize;
    Point? panStart, cropPress;
    Vector initialOffset;
    MouseButton dragButton;
    int BackgroundMode=>AiBackground.IsChecked==true?2:SampleBackground.IsChecked==true?1:0;
    CutoutQuality SelectedCutoutQuality=>PreciseCutout.IsChecked==true?CutoutQuality.Precise:
        BalancedCutout.IsChecked==true?CutoutQuality.Balanced:CutoutQuality.Fast;
    bool Drawing=>!original&&!encoded&&(Tools.SelectedIndex is 1 or 4||Tools.SelectedIndex==3&&BackgroundMode==1);
    CancellationTokenSource? cancel;
    BitmapSource? Bitmap=>Picture.Source as BitmapSource;
    int PW=>Bitmap?.PixelWidth??0;
    int PH=>Bitmap?.PixelHeight??0;
    FileInfo? Current=>(Queue.SelectedItem as QueueEntry)?.File;
    Output Settings=>new((string)Format.SelectedItem,(int)Quality.Value,PreserveJpeg.IsChecked==true);
    static Visibility Show(bool v)=>v?Visibility.Visible:Visibility.Collapsed;
    public MainWindow():this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ITool","window.json"))
    {
        ContentRendered+=FirstDisplay;
    }
    void FirstDisplay(object? sender,EventArgs e)
    {
        ContentRendered-=FirstDisplay;
        if(!ModelStore.Current.MigrateLegacyModels())
            Status.ToolTip=Status.Text="部分模型迁移或清理未完成。请检查 Models 写入权限和磁盘空间后重启。";
        DesktopShortcut.Ensure(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
        if(!PortableUpdate.RolledBack)_=CheckReleaseAsync(true,ReleaseUpdate.LatestAsync);
    }
    public MainWindow(string settingsFile)
    {
        InitializeComponent();
        Title = $"ITool {ReleaseUpdate.Current}";
        ConnectIntegerInput(Percent,PercentValue);
        ConnectIntegerInput(Quality,QualityValue);
        Loaded+=(_,_)=>FitChrome();
        StateChanged+=(_,_)=>FitChrome();
        SizeChanged+=(_,_)=>FitChrome();
        DpiChanged+=(_,_)=>Dispatcher.InvokeAsync(FitChrome);
        RememberWindow(settingsFile);
        CanvasBox.AddHandler(Mouse.QueryCursorEvent,new QueryCursorEventHandler(CropCursor),true);
        PreviewKeyUp+=(_,e)=>{if(e.Key==Key.Space)RefreshPointer();};
        Activated+=(_,_)=>RefreshPointer();
        Empty.Cursor=Cursors.Arrow;
        for(int i=0;i<8;i++)
            Handles.Children.Add(new Border { Background=Brushes.White, BorderBrush=(Brush)FindResource("Accent"),
                BorderThickness=new Thickness(1.5), CornerRadius=new CornerRadius(2) });
        Closed+=(_,_)=>{grab.Dispose();grabbing.Dispose();};
        Format.ItemsSource=Processor.Formats.Prepend(Output.Original);
        Format.SelectedIndex=0;
        qualityDelay.Tick+=PreviewQuality;
        Closing+=(_,_)=>{qualityDelay.Stop();cancel?.Cancel();estimateCancellation?.Cancel();};
        Tolerance.ValueChanged+=(_,_)=>CutoutSettingsChanged();
        Percent.ValueChanged+=(_,_)=>{percentPending=Percent.Value!=100;UpdateEstimate();};
        ready=true;
        UpdatePanels();
        UpdateState();
        Loaded+=(_,_)=>Add(Environment.GetCommandLineArgs().Skip(1));
        if(PortableUpdate.RolledBack)
            Loaded+=(_,_)=>UpdateDialog("已恢复原版本","更新未完成，请关闭占用程序文件的其他窗口后重试。");
        Closing+=ClosingUpdate;
        ContentRendered+=(_,_)=>PortableUpdate.CleanRunner();
    }

    void UpdatePreviewControls()
    {
        bool hasImage=Current!=null&&Bitmap!=null;
        Shrink.IsEnabled=Enlarge.IsEnabled=FitButton.IsEnabled=hasImage;
        PanHint.Visibility=Show(hasImage);
        if(!hasImage)Zoom.Text="";
        Viewport.Cursor=hasImage?grab:Cursors.Arrow;
        CanvasBox.Cursor=hasImage&&Drawing?Cursors.Cross:Viewport.Cursor;
    }

    void UpdateState()
    {
        int n=Queue.Items.Count;
        Empty.Visibility=Show(n==0);
        CanvasBox.Visibility=Show(Bitmap!=null);
        int selected=Entries.Count(row=>row.IsChecked);
        bool singleTool=Tools.SelectedIndex is 1 or 4;
        Count.Text=singleTool?$"图片队列  {n} · 单选":$"图片队列  {selected}/{n}";
        updatingHeader=true;
        try{SelectAllButton.IsChecked=n>0&&selected==n;}
        finally{updatingHeader=false;}
        SelectAllButton.IsEnabled=ClearQueue.IsEnabled=n>0;
        RemoveImage.IsEnabled=singleTool?Current!=null:selected>0;
        RemoveImage.ToolTip=singleTool?"移除当前图片":"移除勾选图片";
        Batch.Content=$"导出选中图片（{selected} 张）";
        Batch.IsEnabled=selected>0;
        Single.IsEnabled=Original.IsEnabled=Bitmap!=null&&Current!=null;
        var history=HistoryOf(Current);
        TransformButtons.IsEnabled=Single.IsEnabled&&!original&&!encoded;
        Original.Content=original||encoded?"返回编辑":"查看原图";

        Steps.Text=$"已应用 {history.Steps.Length} 步";
        Steps.Visibility=Show(history.Steps.Length>0);
        UpdatePanels();
    }

    void UpdatePanels()
    {
        if(!ready)return;
        int i=Tools.SelectedIndex;
        Heading.Text=new[]{"调整尺寸","图片裁剪","格式转换","去除背景","去除水印"}[i];
        Sizing.Visibility=Show(i==0);
        Cropping.Visibility=Show(i==1);
        Converting.Visibility=Show(i==2);
        Removing.Visibility=Show(i==3);
        Dimensions.Visibility=Show(PixelMode.IsChecked==true);
        Scaling.Visibility=Show(PercentMode.IsChecked==true);
        Picker.Visibility=Show(BackgroundMode==1);
        AiChoice.Visibility=Show(BackgroundMode==2);
        Threshold.Visibility=Show(BackgroundMode!=2);
        var targets=SelectedFiles();
        Commit.IsEnabled=Bitmap!=null&&!original&&!encoded&&(i is 1 or 2||targets.Length>0);
        UpdateRepair();
        Hint.Text=BackgroundMode switch
        {
            0=>"自动从图片四角取色。",
            1=>"点击图片取色或输入 #RRGGBB。",
            _ when ModelStore.Current.ForCutout(SelectedCutoutQuality) is {} model=>model.Installed?
                $"{model.Name} 已就绪，可离线使用。":$"{model.Name} 首次应用下载 {model.DownloadSize}。",
            _=>"内置极速模型，可离线使用。"
        };
        Commit.Content=i switch{
            4=>"修复当前图片",1=>"裁剪当前图片",2=>"预览导出效果",
            _=>$"应用到选中图片（{targets.Length} 张）"};
        UpdateHistoryButtons();
        ResetButton.ToolTip="重置当前图片的编辑记录";
        Warning.Text=Settings.Format switch{
            Output.Original when HistoryOf(Current).Steps.Any(x=>x is Cutout)||targets.Any(f=>HistoryOf(f).Steps.Any(x=>x is Cutout))=>"JPG、BMP 透明区域将填白",
            Output.Original=>"",
            "JPG" or "BMP"=>"透明区域将填充白色","ICO"=>"最长边自动限制在 256 像素",_=>""};
        Warning.Visibility=Show(Warning.Text.Length>0);
        UpdateQualityOptions(targets);
        UpdatePreviewControls();
        DrawBox();
        UpdateEstimate();
    }
    void UpdateQualityOptions(FileInfo[] targets)
    {
        var output=Settings;
        static bool Jpeg(FileInfo f)=>f.Extension.ToUpperInvariant() is ".JPG" or ".JPEG";
        bool originalFormat=output.Format==Output.Original;
        var files=Current is {} current?targets.Append(current):targets.AsEnumerable();
        bool hasJpeg=(originalFormat||output.Format=="JPG")&&files.Any(Jpeg);
        bool NeedsManualQuality(FileInfo file)
        {
            if(output.CopiesOriginal(file.FullName,HistoryOf(file).Steps))return false;
            return output.Resolve(file.FullName).Format switch
            {
                "WEBP"=>true,
                "JPG"=>!output.PreserveJpegQuality||!Jpeg(file),
                _=>false
            };
        }
        PreserveJpeg.Visibility=Show(hasJpeg);
        bool manual=Current==null?output.Format is "JPG" or "WEBP" or Output.Original:files.Any(NeedsManualQuality);
        QualityPanel.Visibility=Show(Tools.SelectedIndex==2||Current!=null&&(hasJpeg||manual));
        ManualQuality.IsEnabled=manual;
        ManualQuality.Visibility=Show(manual);
        QualityHint.Text=output.Format switch
        {
            Output.Original when hasJpeg&&!output.PreserveJpegQuality=>"未编辑的 JPG 也会重新压缩。",
            Output.Original when hasJpeg&&manual=>"仅调整已编辑的 WebP 质量。",
            Output.Original when hasJpeg=>"取消勾选可手动调节质量。",
            Output.Original=>"未编辑的图片直接复制。",
            "JPG" when hasJpeg&&output.PreserveJpegQuality=>manual
                ?"质量值仅用于非 JPG 源图。"
                :"沿用估算质量，大小可能变化。",
            "PNG"=>"PNG 使用无损压缩。",
            _=>""
        };
        QualityHint.Visibility=Show(QualityHint.Text.Length>0);
    }

    void JpegOptionChanged(object sender,RoutedEventArgs e)
    {
        if(!RememberOutput())return;
        UpdatePanels();
        if(encoded&&!busy)Refresh(preview:true);
    }

    const int CutoutTool=3;
    readonly Dictionary<int,Output> toolOutputs=new();
    bool restoringOutput;
    Output OutputFor(int tool)=>toolOutputs.TryGetValue(tool,out var output)?output:new Output(Output.Original,100);

    bool RememberOutput()
    {
        if(!ready||restoringOutput||Tools.SelectedIndex<0||Format.SelectedItem is not string)return false;
        toolOutputs[Tools.SelectedIndex]=Settings;
        return true;
    }

    void SetCutoutFormat(string format)
    {
        // Undo and redo can be invoked from another tool.
        toolOutputs[CutoutTool]=OutputFor(CutoutTool) with {Format=format};
        if(Tools.SelectedIndex==CutoutTool)Format.SelectedItem=format;
    }

    void SwitchTool(object s,SelectionChangedEventArgs e)
    {
        if(!ready)return;
        // A Ctrl-click can clear a single-selection ListBox.
        if(Tools.SelectedIndex<0)
        {
            Tools.SelectedItem=e.RemovedItems.Count>0?e.RemovedItems[0]:Tools.Items[0];
            return;
        }
        if(selection is {} rect&&displayed!=null)drafts[displayed]=(aspectIndex,rect);
        ParameterScroll.ScrollToTop();
        // Keep the queue header and filenames aligned when single-image mode hides the checkboxes.
        Queue.Tag=SelectAllButton.Visibility=Tools.SelectedIndex is 1 or 4?Visibility.Hidden:Visibility.Visible;
        Batch.Visibility=Show(Tools.SelectedIndex is not (1 or 4));
        qualityDelay.Stop();
        var output=OutputFor(Tools.SelectedIndex);
        // Restore all three controls before estimating or remembering any change.
        restoringOutput=true;
        try
        {
            Format.SelectedItem=output.Format;
            Quality.Value=output.Quality;
            PreserveJpeg.IsChecked=output.PreserveJpegQuality;
        }
        finally { restoringOutput=false; }
        UpdateState();
        if(encoded||original)Refresh();
    }
    void FormatChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!RememberOutput())return;
        UpdatePanels();
        if(encoded&&Tools.SelectedIndex==2)Refresh(preview:true);
    }

    // Wait for the slider to settle before encoding so the drag keeps its mouse capture.
    readonly System.Windows.Threading.DispatcherTimer qualityDelay=new(){Interval=TimeSpan.FromMilliseconds(220)};
    void QualityChanged(object s,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!RememberOutput())return;
        qualityDelay.Stop();
        UpdateEstimate();
        if(encoded&&!busy)
        {
            qualityDelay.Interval=TimeSpan.FromMilliseconds(QualityValue.IsKeyboardFocused?650:220);
            qualityDelay.Start();
        }
    }
    void PreviewQuality(object? sender,EventArgs e)
    {
        if(Quality.IsMouseCaptureWithin||QualityValue.Text.Length==0)return;
        qualityDelay.Stop();
        if(encoded&&!busy&&Tools.SelectedIndex==2)Refresh(preview:true);
    }
    void ModeChanged(object sender,RoutedEventArgs e)
    {
        if(ready&&Tools.SelectedIndex==CutoutTool)cutoutPending=true;
        UpdatePanels();
    }
    void Open(object s,RoutedEventArgs e)
    {
        var dlg=new OpenFileDialog{Multiselect=true,Filter="图片|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.ico;*.tif;*.tiff"};
        if(dlg.ShowDialog()==true)Add(dlg.FileNames);
    }
    void Dropped(object s,DragEventArgs e)
    {
        if(!busy&&e.Data.GetData(DataFormats.FileDrop) is string[] files)Add(files);
    }
    readonly List<string> pendingImports=new();
    internal void Reopen(string[] paths)
    {
        if(WindowState==WindowState.Minimized)SystemCommands.RestoreWindow(this);
        Activate();
        if(paths.Length==0)return;
        if(busy)pendingImports.AddRange(paths);
        else Add(paths);
    }
    void Add(IEnumerable<string> paths)
    {
        var known=Entries.Select(x=>x.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string path in paths)
            if(File.Exists(path)&&new[]{".png",".jpg",".jpeg",".webp",".bmp",".ico",".tif",".tiff"}.Contains(Path.GetExtension(path).ToLowerInvariant())&&known.Add(Path.GetFullPath(path)))
                Queue.Items.Add(new QueueEntry(new FileInfo(path),ChecksChanged));
        UpdateState();
        if(Current==null&&Queue.Items.Count>0) Queue.SelectedIndex=0;
    }
    void SelectFile(object s,SelectionChangedEventArgs e)
    {
        if(!ready||changingQueue||busy)return;
        if(Current==null&&Queue.Items.Count>0)
        {
            Queue.SelectedItem=e.RemovedItems.Count>0&&Queue.Items.Contains(e.RemovedItems[0])?e.RemovedItems[0]:Queue.Items[0];
            return;
        }
        if(displayed==Current&&Bitmap!=null){UpdateState();return;}
        Refresh();
    }
    void ChecksChanged()
    {
        if(!changingQueue)UpdateState();
    }
    bool updatingHeader;
    void ToggleAll(object s,RoutedEventArgs e)
    {
        if(updatingHeader||!ready)return;
        changingQueue=true;
        try
        {
            foreach(var row in Entries)row.IsChecked=SelectAllButton.IsChecked==true;
        }
        finally{changingQueue=false;}
        UpdateState();
    }
    void RemoveFile(object s,RoutedEventArgs e)
    {
        int i=Queue.SelectedIndex;
        var removed=Entries.Where(row=>Tools.SelectedIndex is 1 or 4?row.File==Current:row.IsChecked).ToArray();
        changingQueue=true;
        try
        {
            foreach(var row in removed)
            {
                histories.Remove(row.File);drafts.Remove(row.File);marks.Remove(row.File);Queue.Items.Remove(row);
            }
            if(Current==null&&Queue.Items.Count>0)Queue.SelectedIndex=Math.Clamp(i,0,Queue.Items.Count-1);
        }
        finally{changingQueue=false;}
        if(Current==null||Current!=displayed)Refresh();
        else UpdateState();
    }
    void ClearFiles(object s,RoutedEventArgs e)
    {
        histories.Clear();drafts.Clear();marks.Clear();
        changingQueue=true;
        try{Queue.Items.Clear();}finally{changingQueue=false;}
        Refresh();
    }
    void SetBusy(bool value)
    {
        busy=value;
        Workspace.IsEnabled=!value;
        UpdateEstimate();
        Cursor=value?Cursors.Wait:null;
        if(!value&&pendingImports.Count>0)
        {
            var paths=pendingImports.ToArray();
            pendingImports.Clear();
            Dispatcher.InvokeAsync(()=>Reopen(paths));
        }
        if(!value&&pendingOffer!=null)Dispatcher.InvokeAsync(ShowPendingOffer);
    }

    void ClearPreview()
    {
        displayed=null;
        original=encoded=false;
        Picture.Source=null;
        Info.Text="";
        Info.ToolTip=null;
        updating=true;
        W.Text=H.Text=CX.Text=CY.Text=CW.Text=CH.Text="";
        updating=false;
        heightFirst=false;
    }

    FileInfo? displayed;
    async void Refresh(bool source=false,bool preview=false,Edit? append=null,bool replay=false,bool undo=false,bool reset=false)
    {
        if(busy)return;
        qualityDelay.Stop();
        if(displayed!=null&&Entries.Any(row=>row.File==displayed)&&selection is Crop rect)
            drafts[displayed]=(aspectIndex,rect);
        bool restoreQualityFocus=preview&&QualityValue.IsKeyboardFocused;
        bool wasOriginal=original,wasEncoded=encoded;
        original=source;
        encoded=preview;
        if(Current is not {} file)
        {
            ClearPreview();Status.ToolTip=Status.Text="就绪";UpdateState();return;
        }
        FileInfo[] targets=append is Resize or Cutout?SelectedFiles():[file];
        if(targets.Length==0)return;
        bool includeCurrent=targets.Contains(file);
        if(file!=displayed||append is Cutout||undo||replay||reset)cutoutPending=false;
        if(file!=displayed||append is Repair||undo||replay||reset)repairPending=false;
        SetBusy(true);
        Status.Text="正在处理…";
        var history=HistoryOf(file);
        var next=undo?history.Undo():replay?history.Replay():reset?History.Empty:includeCurrent&&append!=null?history.Append(append):history;
        var steps=source?Array.Empty<Edit>():next.Steps;
        var others=targets.Where(f=>f!=file).ToArray();
        var pending=others.Select(f=>(File:f,State:HistoryOf(f).Append(append!))).ToArray();
        bool show=append is Repair or Cutout {Mode:2}||targets.Length>1;
        var token=show?BeginProcessing(append is Repair repair?(repair.Ai?"AI 去水印":"普通去水印"):append is Cutout {Mode:2}?"AI智能抠图":"处理选中图片",targets.Length):CancellationToken.None;
        var output=preview?Settings:null;
        var processing=file;
        try
        {
            var package=(append as Cutout)?.Package??(append as Repair)?.Package;
            if(package!=null)
            {
                JobFile.Text=package.Name;
                Stage.Text="正在检查本地模型…";
                void Progress(int percent)=>Dispatcher.InvokeAsync(()=>{
                    if(cancel?.Token!=token||token.IsCancellationRequested||JobFile.Text!=package.Name)return;
                    Activity.IsIndeterminate=percent==100;
                    Activity.Value=percent;
                    Stage.Text=percent==100?"正在校验并安装模型…":$"正在下载模型 · {percent}%  /  {package.DownloadSize}";
                });
                await Task.Run(()=>package.EnsureAsync(Progress,token),token);
                token.ThrowIfCancellationRequested();
                Activity.IsIndeterminate=true;
            }
            Preview? result=null;
            int done=0;
            if(includeCurrent)
            {
                var progress=show?FileProgress(file.Name,steps.Any(IsAi)):null;
                result=await Task.Run(()=>Processor.View(file.FullName,steps,output,token,progress),token);
                done++;
            }
            foreach(var item in pending)
            {
                token.ThrowIfCancellationRequested();
                processing=item.File;
                Overall.Value=done;
                CompletedCount.Text=$"已处理 {done} / {targets.Length} 张";
                var report=show?FileProgress(processing.Name,item.State.Steps.Any(IsAi)):null;
                done++;
                await Task.Run(()=>Processor.CheckEdits(item.File.FullName,item.State.Steps,token,report),token);
            }
            token.ThrowIfCancellationRequested();
            // Commit only when every selected file rendered successfully.
            if(next!=history||reset)
            {
                CommitHistory(file,next,undo||replay);
            }
            foreach(var item in pending)CommitHistory(item.File,item.State,false);
            if(undo&&history.Steps.LastOrDefault() is Cutout removed)
                SetCutoutFormat(removed.PreviousFormat);
            else if(append is Cutout||replay&&history.Redo.LastOrDefault() is Cutout)
                SetCutoutFormat("PNG");
            if(result==null)
            {
                Status.ToolTip=Status.Text=$"已处理 {targets.Length} 张勾选图片，当前预览未勾选。";
                return;
            }
            bool keepFields=displayed==file&&next==history&&!reset;
            displayed=file;
            Picture.Source=result.Bitmap;
            encodedSize=(output,result.Bytes);
            Status.Text=(source?"原图  ·  ":preview?"导出预览  ·  ":"编辑预览  ·  ")+file.Name;
            Info.Text=$"{PW} × {PH} px    |    原文件 {FormatSize(file.Length)}";
            Info.ToolTip=$"{file.Length:N0} 字节";
            if(!keepFields)
            {
                updating=true;
                W.Text=PW.ToString();H.Text=PH.ToString();heightFirst=false;
                pixelPending=false;
                // A return to an already resized image must not forecast the same resize twice.
                percentPending=Percent.Value!=100&&next.Steps.OfType<Resize>().LastOrDefault()?.Percent!=(int)Percent.Value;
                updating=false;
            }
            if(!source&&!preview&&drafts.TryGetValue(file,out var draft))
            {
                ((RadioButton)Aspect.Children[draft.Aspect]).IsChecked=true;
                SetCrop(draft.Box.X,draft.Box.Y,draft.Box.Width,draft.Box.Height);
            }
            else ClearCrop();
            if(others.Length>0)Status.Text=$"已处理 {targets.Length} 张  ·  当前预览 {file.Name}";
            Status.ToolTip=Status.Text;
            SetZoom(null);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        {
            original=wasOriginal;encoded=wasEncoded;
            if(displayed!=null&&Entries.FirstOrDefault(row=>row.File==displayed) is {} previous)Queue.SelectedItem=previous;
            else if(displayed!=file)ClearPreview();
            Status.Text="已取消处理，未应用本次操作。";
            Status.ToolTip=Status.Text;
        }
        catch(Exception ex)
        {
            original=wasOriginal;encoded=wasEncoded;
            if(displayed!=file)ClearPreview();
            Status.Text=$"{processing.Name}  ·  {ex.GetBaseException().Message}"+(others.Length>0?" 本次选中图片均未修改。":"");
            Status.ToolTip=Status.Text;
        }
        finally
        {
            EndProcessing();
            UpdateState();
            if(restoreQualityFocus&&IsActive&&QualityValue.IsVisible)QualityValue.Focus();
        }
    }

    static bool IsAi(Edit step)=>step is Cutout {Mode:2} or Repair {Ai:true};
    void UpdateHistoryButtons()
    {
        var history=HistoryOf(Current);
        bool back=CanNavigateMark(false),forward=CanNavigateMark(true);
        Back.IsEnabled=back||history.Steps.Length>0;
        Forward.IsEnabled=forward||history.Redo.Length>0;
        ResetButton.IsEnabled=back||forward||history.Steps.Length+history.Redo.Length>0;
        Back.ToolTip=back?"撤销水印标记（Ctrl+Z）":"撤销当前图片的上一步";
        Forward.ToolTip=forward?"重做水印标记（Ctrl+Y）":"重做当前图片的上一步";
    }
    void Undo(object s,RoutedEventArgs e)=>NavigateHistory(false);
    void Redo(object s,RoutedEventArgs e)=>NavigateHistory(true);
    void Reset(object s,RoutedEventArgs e)=>Refresh(reset:true);
    void Compare(object s,RoutedEventArgs e)=>Refresh(!original&&!encoded);
    void Rotate(object s,RoutedEventArgs e){if(!original&&!encoded)Refresh(append:new Transform((string)((Button)s).Tag));}
    static int Number(TextBox t,int min=1,int max=32768)=>int.TryParse(t.Text,out var v)&&v>=min&&v<=max?v:throw new ArgumentException($"请输入 {min} 到 {max} 之间的整数。");
    Color SelectedColor()=>Hex.Text.Length==7&&Hex.Text.StartsWith('#')&&uint.TryParse(Hex.Text[1..],System.Globalization.NumberStyles.HexNumber,null,out _)?(Color)ColorConverter.ConvertFromString(Hex.Text):throw new ArgumentException("颜色格式应为 #RRGGBB");
    void SamplePixel(Point p)
    {
        if(Bitmap==null)return;
        byte[] data=new byte[4];
        Bitmap.CopyPixels(new Int32Rect((int)p.X,(int)p.Y,1,1),data,4,0);
        Hex.Text=$"#{data[2]:X2}{data[1]:X2}{data[0]:X2}";
    }
    void Swatch(object s,TextChangedEventArgs e)
    {
        try{Sample.Background=new SolidColorBrush(SelectedColor());}catch{Sample.Background=null;}
        CutoutSettingsChanged();
    }
    Cutout ReadCutout()=>new(BackgroundMode,BackgroundMode==1?SelectedColor():Colors.White,Tolerance.Value,Settings.Format,
        BackgroundMode==2?SelectedCutoutQuality:CutoutQuality.Fast);
    void Apply(object s,RoutedEventArgs e)
    {
        try
        {
            if(Tools.SelectedIndex==2){Refresh(preview:true);return;}
            if(Tools.SelectedIndex==1&&selection==null)return;
            Edit edit=Tools.SelectedIndex switch{
                0=>ReadResize(),
                1=>new Crop(Number(CX,0),Number(CY,0),Number(CW),Number(CH)),
                4=>CreateRepair(),
                _=>ReadCutout()};
            if(edit is Crop {X:0,Y:0} crop&&crop.Width==PW&&crop.Height==PH)
            {
                Status.ToolTip=Status.Text="裁剪框覆盖整张图片，已保留原尺寸。";
                return;
            }
            if(edit is Resize {Percent:100})
            {
                Status.ToolTip=Status.Text="缩放比例为 100%，已保留当前尺寸和已有编辑。";
                return;
            }
            Refresh(append:edit);
        }
        catch(Exception ex){Status.Text=ex.Message;}
    }

    async void Export(object s,RoutedEventArgs e)
    {
        var files=ExportFiles(s==Batch);
        if(files.Length==0)return;
        var dlg=new OpenFolderDialog{Title="选择导出文件夹（文件名加“_已处理”，重名自动编号）"};
        if(dlg.ShowDialog()!=true)return;
        await ExportToFolder(files,dlg.FolderName);
    }

    async Task ExportToFolder(FileInfo[] files,string folder)
    {
        var output=Settings;
        var plans=files.ToDictionary(f=>f,f=>HistoryOf(f).Steps);
        int copies=plans.Count(plan=>output.CopiesOriginal(plan.Key.FullName,plan.Value));
        var failures=new List<string>();
        int done=0;
        string? saved=null;
        SetBusy(true);
        bool ai=plans.Values.Any(list=>list.Any(IsAi));
        bool show=ai||files.Length>1;
        var token=show?BeginProcessing(ai?"AI 图片导出":"批量导出",files.Length):CancellationToken.None;
        try
        {
            foreach(var file in files)
            {
                if(token.IsCancellationRequested)break;
                var steps=plans[file];
                var progress=show?FileProgress(file.Name,steps.Any(IsAi)):null;
                Status.Text=$"正在导出 {done+failures.Count+1} / {files.Length}  ·  {file.Name}";
                try {saved=await Task.Run(()=>Processor.Save(file.FullName,steps,output,folder,token,progress),token);done++;}
                catch(OperationCanceledException) when(token.IsCancellationRequested){break;}
                catch(Exception ex){failures.Add(file.Name+"   "+ex.GetBaseException().Message);}
                Overall.Value=done+failures.Count;
                CompletedCount.Text=$"已处理 {done+failures.Count} / {files.Length} 张  ·  成功 {done}  ·  失败 {failures.Count}";
            }
            Status.Text=token.IsCancellationRequested&&done+failures.Count<files.Length?$"已取消，已导出 {done} / {files.Length} 张  ·  {folder}":
                files.Length==1&&saved!=null?$"已导出  ·  {Path.GetFileName(saved)}  ·  {folder}":$"已导出 {done} / {files.Length} 张  ·  {folder}";
            if(done==files.Length&&copies>0)
                Status.Text=$"已导出 {done} 张（直接复制 {copies} 张）  ·  "+(files.Length==1?Path.GetFileName(saved)+"  ·  ":"")+folder;
            Status.ToolTip=Status.Text;
            if(failures.Count>0)MessageBox.Show(this,string.Join("\n",failures.Take(12)),$"{failures.Count} 张图片导出失败（最多显示 12 条）");
        }
        finally{EndProcessing();}
    }
    static void ConnectIntegerInput(Slider slider,TextBox input)
    {
        void SyncText()
        {
            string text=((int)slider.Value).ToString();
            if(input.Text==text)return;
            input.Text=text;
            input.CaretIndex=text.Length;
        }
        SyncText();
        slider.ValueChanged+=(_,_)=>SyncText();
        input.TextChanged+=(_,_)=>
        {
            if(input.Text.Length==0)return;
            if(int.TryParse(input.Text,out int value))
                slider.Value=Math.Clamp(value,(int)slider.Minimum,(int)slider.Maximum);
            SyncText();
        };
        input.LostFocus+=(_,_)=>SyncText();
        input.KeyDown+=(_,e)=>
        {
            if(e.Key!=Key.Enter)return;
            slider.Focus();
            e.Handled=true;
        };
    }
    void Preset(object s,RoutedEventArgs e)
    {
        string width=(string)((Button)s).Content;
        if(W.Text==width)Fields(W,null!);
        else W.Text=width;
    }
    void LockChanged(object s,RoutedEventArgs e)
    {
        if(!ready)return;
        if(Ratio.IsChecked==true&&pixelPending)Fields(heightFirst?H:W,null!);
        else UpdateEstimate();
    }
    static readonly double[] AspectRatios=[0d,1,4d/3,16d/9,3d/4,9d/16];
    int aspectIndex;
    double AspectValue=>AspectRatios[aspectIndex];
    static int Round(double v)=>Math.Max(1,(int)Math.Round(v));
    void Fields(object s,TextChangedEventArgs e)
    {
        if(!ready||updating||PW==0)return;
        updating=true;
        if(s==W||s==H)
        {
            heightFirst=s==H;
            if(Ratio.IsChecked==true&&int.TryParse(((TextBox)s).Text,out int v)&&v is >0 and <=32768)
            {
                if(heightFirst)W.Text=Resize.Scale(PW,v,PH).ToString();
                else H.Text=Resize.Scale(PH,v,PW).ToString();
            }
        }
        else if(AspectValue>0&&int.TryParse(((TextBox)s).Text,out int value)&&value is >0 and <=32768)
        {
            if(s==CW)CH.Text=Round(value/AspectValue).ToString();
            if(s==CH)CW.Text=Round(value*AspectValue).ToString();
        }
        updating=false;
        if(s==W||s==H)pixelPending=true;
        DrawBox();
        UpdateEstimate();
    }
    void AspectChanged(object sender,RoutedEventArgs e)
    {
        if(!ready)return;
        aspectIndex=Aspect.Children.IndexOf((RadioButton)sender);
        if(AspectValue==0)ClearCrop(discardDraft:true);
        else ResetCrop();
    }
    void ClearCrop(bool discardDraft=false)
    {
        if(discardDraft&&displayed!=null)drafts.Remove(displayed);
        updating=true;
        CX.Text=CY.Text=PW>0?"0":"";
        CW.Text=CH.Text="";
        updating=false;
        DrawBox();
        if(Tools.SelectedIndex==1)UpdateEstimate();
    }
    void ResetCrop()
    {
        if(PW==0)return;
        int w=PW,h=PH;
        if(AspectValue>0){w=Math.Min(w,Round(h*AspectValue));h=Math.Min(h,Round(w/AspectValue));}
        SetCrop((PW-w)/2,(PH-h)/2,w,h);
    }
    void SetCrop(int x,int y,int w,int h)
    {
        updating=true;
        CX.Text=x.ToString();CY.Text=y.ToString();CW.Text=w.ToString();CH.Text=h.ToString();
        updating=false;
        DrawBox();
        if(Tools.SelectedIndex==1)UpdateEstimate();
    }
    void DrawBox()
    {
        selection=null;
        Handles.Visibility=Visibility.Collapsed;
        Box.Visibility=Visibility.Collapsed;
        DrawMarkBox();
        if(Tools.SelectedIndex==1)Commit.IsEnabled=false;
        if(PW==0||Tools.SelectedIndex!=1||original||encoded)return;
        if(!int.TryParse(CX.Text,out int x)||!int.TryParse(CY.Text,out int y)||!int.TryParse(CW.Text,out int w)||!int.TryParse(CH.Text,out int h)||w<=0||h<=0)return;
        if(x>=0&&y>=0&&w<=PW-x&&h<=PH-y)
        {
            selection=new Crop(x,y,w,h);
            Commit.IsEnabled=w!=PW||h!=PH;
            DrawHandles(selection);

        }
        Canvas.SetLeft(Box,x*zoom);Canvas.SetTop(Box,y*zoom);
        Box.Width=w*zoom;Box.Height=h*zoom;Box.Visibility=Visibility.Visible;
    }
    void DrawHandles(Crop rect)
    {
        var (x,y,w,h)=rect;
        Handles.Visibility=Visibility.Visible;
        int index=0;
        double size=Math.Min(9,Math.Min(w,h)*zoom/3);
        for(int row=0;row<3;row++)
        for(int col=0;col<3;col++)
        {
            if(row==1&&col==1)continue;
            var handle=(Border)Handles.Children[index++];
            handle.Width=handle.Height=size;
            Canvas.SetLeft(handle,Math.Clamp((x+col*w/2d)*zoom-size/2,0,PW*zoom-size));
            Canvas.SetTop(handle,Math.Clamp((y+row*h/2d)*zoom-size/2,0,PH*zoom-size));
        }
    }
    Point Pixel(MouseEventArgs e)
    {
        var p=e.GetPosition(CanvasBox);
        return new(Math.Clamp(Math.Floor(p.X/zoom),0,PW-1),Math.Clamp(Math.Floor(p.Y/zoom),0,PH-1));
    }
    void Down(object s,MouseButtonEventArgs e)
    {
        if(Bitmap==null||CanvasBox.IsMouseCaptured)return;
        if(e.ChangedButton is MouseButton.Middle or MouseButton.Right ||
           e.ChangedButton==MouseButton.Left&&(!Drawing||Keyboard.IsKeyDown(Key.Space)))
        {
            if(!CanvasBox.CaptureMouse())return;
            dragButton=e.ChangedButton;
            panStart=e.GetPosition(Viewport);
            initialOffset=new(Pan.X-Viewport.HorizontalOffset,Pan.Y-Viewport.VerticalOffset);
            CanvasBox.Cursor=grabbing;
            HidePen(s,e);
            e.Handled=true;
            return;
        }
        if(e.ChangedButton!=MouseButton.Left)return;
        var p=Pixel(e);
        if(Tools.SelectedIndex==4&&CanvasBox.CaptureMouse())
        {
            dragButton=MouseButton.Left;
            BeginMark(RectangleMode?CropPoint(e):p);
            e.Handled=true;
        }
        else if(Tools.SelectedIndex==1&&CanvasBox.CaptureMouse())
        {
            BeginCrop(CropPoint(e));
            if(dragCrop==null)cropPress=e.GetPosition(Viewport);
            e.Handled=true;
        }
        else if(Tools.SelectedIndex==3&&BackgroundMode==1)
        {
            SamplePixel(p);
            e.Handled=true;
        }
    }
    void MovePointer(object s,MouseEventArgs e)
    {
        ShowPen(e.GetPosition(CanvasBox));
        if(panStart is Point origin)
        {
            MoveImage(initialOffset+(e.GetPosition(Viewport)-origin));
            return;
        }
        if(markStart!=null&&e.LeftButton==MouseButtonState.Pressed)ContinueMark(RectangleMode?CropPoint(e):Pixel(e));
        if(start!=null&&e.LeftButton==MouseButtonState.Pressed)
        {
            if(cropPress is Point press)
            {
                var delta=e.GetPosition(Viewport)-press;
                if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance&&
                   Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                cropPress=null;
            }
            DragCrop(resize==default?Pixel(e):CropPoint(e));
        }
    }
    void BeginCrop(Point p)
    {
        resize=HitEdges(p);
        start=resize==default?new Point(Math.Floor(p.X),Math.Floor(p.Y)):p;
        dragButton=MouseButton.Left;
        dragCrop=resize!=default||Inside(p)?selection:null;
        if(dragCrop==null)ClearCrop(discardDraft:true);
        CanvasBox.Cursor=resize!=default?ResizeCursor(resize):dragCrop!=null?grabbing:Cursors.Cross;
    }
    void DragCrop(Point b)
    {
        if(start is not Point a)return;
        if(dragCrop is Crop c)
        {
            if(resize!=default)
            {
                var result=ResizeSelection(c,b-a);
                SetCrop(result.X,result.Y,result.Width,result.Height);
                return;
            }
            int x=Math.Clamp(c.X+(int)(b.X-a.X),0,PW-c.Width);
            int y=Math.Clamp(c.Y+(int)(b.Y-a.Y),0,PH-c.Height);
            SetCrop(x,y,c.Width,c.Height);
            return;
        }
        int w=(int)Math.Abs(a.X-b.X)+1,h=(int)Math.Abs(a.Y-b.Y)+1;
        if(AspectValue>0){w=Math.Min(w,Round(h*AspectValue));h=Math.Min(h,Round(w/AspectValue));}
        SetCrop((int)a.X-(b.X<a.X?w-1:0),(int)a.Y-(b.Y<a.Y?h-1:0),w,h);
    }
    void Up(object s,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=dragButton)return;
        if(markStart!=null)FinishMark(RectangleMode?CropPoint(e):Pixel(e));
        CanvasBox.ReleaseMouseCapture();
    }
    void ReleaseDrag(object s,MouseEventArgs e)
    {
        CancelMarkDrag();
        start=panStart=cropPress=null;
        dragCrop=null;
        resize=default;
        UpdatePreviewControls();
        RefreshPointer();
    }
    void RefreshPointer()
    {
        if(Bitmap==null||!CanvasBox.IsMouseOver)return;
        ShowPen(Mouse.GetPosition(CanvasBox));
        Mouse.UpdateCursor();
    }
    void MoveImage(Vector offset)
    {
        // A fitting axis has no scroll range. Move it inside the free space instead.
        double dx=Math.Max(0,(Viewport.ViewportWidth-CanvasBox.Width)/2);
        double dy=Math.Max(0,(Viewport.ViewportHeight-CanvasBox.Height)/2);
        Pan.X=Math.Clamp(offset.X,-dx,dx);
        Pan.Y=Math.Clamp(offset.Y,-dy,dy);
        Viewport.ScrollToHorizontalOffset(Math.Clamp(-offset.X,0,Viewport.ScrollableWidth));
        Viewport.ScrollToVerticalOffset(Math.Clamp(-offset.Y,0,Viewport.ScrollableHeight));
    }
    void SetZoom(double? value,Point? anchor=null)
    {
        if(PW==0)return;
        var focus=anchor??new Point(Viewport.ViewportWidth/2,Viewport.ViewportHeight/2);
        var pixel=Viewport.TranslatePoint(focus,CanvasBox);
        double oldZoom=zoom;
        CanvasBox.ReleaseMouseCapture();
        autoFit=value==null;
        zoom=value==null?Math.Clamp(Math.Min((Viewport.ActualWidth-36)/PW,(Viewport.ActualHeight-36)/PH),.001,1):Math.Clamp(value.Value,.001,32);
        CanvasBox.Width=PW*zoom;CanvasBox.Height=PH*zoom;
        Pan.X=Pan.Y=0;
        if(value==null)Viewport.ScrollToHome();
        else
        {
            Viewport.UpdateLayout();
            MoveImage(new Vector(
                focus.X-pixel.X*zoom/oldZoom-Math.Max(0,(Viewport.ViewportWidth-CanvasBox.Width)/2),
                focus.Y-pixel.Y*zoom/oldZoom-Math.Max(0,(Viewport.ViewportHeight-CanvasBox.Height)/2)));
        }
        Zoom.Text=$"{100*zoom:0.#}%";
        DrawBox();
    }
    void ZoomIn(object s,RoutedEventArgs e)=>SetZoom(zoom*1.25);
    void ZoomOut(object s,RoutedEventArgs e)=>SetZoom(zoom/1.25);
    void Fit(object s,RoutedEventArgs e)=>SetZoom(null);
    void Fitted(object s,SizeChangedEventArgs e)
    {
        if(autoFit)SetZoom(null);
        else Pan.X=Pan.Y=0;
    }
    void Wheel(object s,MouseWheelEventArgs e){SetZoom(zoom*(e.Delta>0?1.15:1/1.15),e.GetPosition(Viewport));e.Handled=true;}
    void Keys(object s,KeyEventArgs e)
    {
        if(UpdatePanel.IsVisible)
        {
            if(e.Key==Key.Escape){DismissUpdate(s,e);e.Handled=true;}
            return;
        }
        if(cancel!=null&&e.Key==Key.Escape){Stop(s,e);e.Handled=true;return;}
        if(e.Key==Key.Delete&&!busy&&!e.IsRepeat&&Keyboard.Modifiers==ModifierKeys.None&&
           Keyboard.FocusedElement is not TextBox&&DeleteSelectedMark())
        {
            e.Handled=true;
            return;
        }
        if(e.Key==Key.Space&&CanvasBox.IsMouseOver&&Bitmap!=null)
        {
            if(!e.IsRepeat)RefreshPointer();
            e.Handled=true;
            return;
        }
        if(busy||Keyboard.Modifiers!=ModifierKeys.Control)return;
        if(Keyboard.FocusedElement is TextBox&&e.Key is Key.Z or Key.Y)return;
        switch(e.Key)
        {
            case Key.O:Open(s,e);break;
            case Key.Z:Undo(s,e);break;
            case Key.Y:Redo(s,e);break;
            case Key.S when Single.IsEnabled:Export(Single,e);break;
            default:return;
        }
        e.Handled=true;
    }
}




