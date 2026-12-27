using System.IO;
using System.IO.Compression;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ITool;

public partial class MainWindow
{
    // Boxes are immutable. Share the compressed brush bitmap across rectangle-only edits.
    sealed record MarkState(Crop[] Boxes,Crop? Selected,byte[] Pixels,int Count);
    sealed class MarkJournal(int width,int height)
    {
        public readonly int Width=width,Height=height;
        public readonly Stack<MarkState> Past=new(),Future=new();
        public MarkState Now=new([],null,[],0);
    }

    sealed class MarkLayer(int width,int height)
    {
        public int Width=>width;
        public int Height=>height;
        public readonly byte[] Data=new byte[width*height];
        public readonly List<Crop> Boxes=new();
        public Crop? Selected;
        public MarkJournal Journal {get;}=new(width,height);
        bool dirty;

        public MarkLayer(MarkJournal journal):this(journal.Width,journal.Height)
        {
            Journal=journal;
            Restore(journal.Now);
        }

        void Restore(MarkState state)
        {
            Boxes.Clear();
            Boxes.AddRange(state.Boxes);
            Selected=state.Selected;
            Count=state.Count;
            if(Count==0)Array.Clear(Data);
            else
            {
                using var input=new MemoryStream(state.Pixels);
                using var stream=new DeflateStream(input,CompressionMode.Decompress);
                stream.ReadExactly(Data);
            }
            dirty=false;
        }

        public bool SaveStep()
        {
            var previous=Journal.Now;
            var pixels=previous.Pixels;
            if(dirty)
            {
                if(Count==0)pixels=[];
                else
                {
                    using var buffer=new MemoryStream();
                    using(var stream=new DeflateStream(buffer,CompressionLevel.Fastest,true))stream.Write(Data);
                    pixels=buffer.ToArray();
                }
                dirty=false;
            }
            var state=new MarkState(Boxes.ToArray(),Selected,pixels,Count);
            Journal.Now=state;
            if(previous.Boxes.SequenceEqual(Boxes)&&previous.Pixels.AsSpan().SequenceEqual(pixels))return false;
            Journal.Past.Push(previous);
            Journal.Future.Clear();
            return true;
        }

        public void Navigate(bool redo)
        {
            var from=redo?Journal.Future:Journal.Past;
            var to=redo?Journal.Past:Journal.Future;
            to.Push(Journal.Now);
            Journal.Now=from.Pop();
            Restore(Journal.Now);
        }

        public void Clear()
        {
            Boxes.Clear();
            Selected=null;
            Array.Clear(Data);
            Count=0;
            dirty=true;
        }
        public void RemoveBox(Crop box)
        {
            // Rectangles with identical coordinates are still separate marks.
            Boxes.RemoveAt(Boxes.FindIndex(item=>ReferenceEquals(item,box)));
            if(ReferenceEquals(Selected,box))Selected=null;
        }
        public bool HasMarks=>Count>0||Boxes.Count>0;
        public byte[] Compose()
        {
            if(Boxes.Count==0)return Data;
            var result=(byte[])Data.Clone();
            foreach(var box in Boxes)
                for(int y=box.Y;y<box.Y+box.Height;y++)Array.Fill(result,(byte)1,y*width+box.X,box.Width);
            return result;
        }
        int Count;
        public void Paint(int x,int y,bool erase)
        {
            // Only a rectangle actually touched by the eraser becomes a freehand mask.
            if(erase)
            {
                for(int i=Boxes.Count-1;i>=0;i--)
                {
                    var box=Boxes[i];
                    if(x<box.X||x>=box.X+box.Width||y<box.Y||y>=box.Y+box.Height)continue;
                    RemoveBox(box);
                    for(int v=box.Y;v<box.Y+box.Height;v++)
                    for(int u=box.X;u<box.X+box.Width;u++)Paint(u,v,false);
                }
            }
            int index=y*width+x;
            byte value=erase?(byte)0:(byte)1;
            if(Data[index]==value)return;
            dirty=true;
            Data[index]=value;
            Count+=erase?-1:1;
        }
    }

    readonly Dictionary<FileInfo,MarkLayer> marks=new();
    MarkLayer? visibleLayer;

    void RecordMark()
    {
        if(Current==null||visibleLayer==null)return;
        if(visibleLayer.SaveStep()&&HistoryOf(Current) is {Redo.Length:>0} history)
        {
            histories[Current]=history with {Redo=[]};
            foreach(int depth in history.Journals.Keys.Where(n=>n>history.Steps.Length).ToArray())
                history.Journals.Remove(depth);
        }
        UpdateHistoryButtons();
        EstimateMarks();
    }

    void EstimateMarks()
    {
        repairPending=visibleLayer?.HasMarks==true;
        UpdateEstimate();
    }

    bool CanNavigateMark(bool redo)
    {
        if(Tools.SelectedIndex!=4||!Drawing||visibleLayer==null)return false;
        var journal=visibleLayer.Journal;
        return (redo?journal.Future:journal.Past).Count>0;
    }

    void NavigateHistory(bool redo)
    {
        if(busy||markStart!=null)return;
        if(CanNavigateMark(redo))
        {
            visibleLayer!.Navigate(redo);
            PaintOverlay(0,0,PW-1,PH-1);
            UpdateRepair();
            UpdateHistoryButtons();
            EstimateMarks();
            Mouse.UpdateCursor();
            return;
        }
        var history=HistoryOf(Current);
        if((redo?history.Redo:history.Steps).Length>0)Refresh(undo:!redo,replay:redo);
    }

    // Stash only compressed states when crossing an applied image edit.
    void CommitHistory(FileInfo file,History next,bool navigating)
    {
        var prior=HistoryOf(file);
        histories[file]=next;
        drafts.Remove(file);
        if(next==History.Empty){marks.Remove(file);return;}
        if(marks.Remove(file,out var layer))
            next.Journals[prior.Steps.Length]=layer.Journal;
        if(navigating&&next.Journals.Remove(next.Steps.Length,out var journal))
            marks[file]=new MarkLayer(journal);
    }
    Point? markStart;
    Crop? movingMark,markPreview;
    (int X,int Y) markEdge;
    bool RectangleMode=>Tools.SelectedIndex==4&&Drawing&&RectangleTool.IsChecked==true;

    (Crop? Box,(int X,int Y) Edge) MarkHit(Point p)
    {
        if(visibleLayer is not {} layer)return default;
        for(int i=layer.Boxes.Count-1;i>=0;i--)
        {
            var box=layer.Boxes[i];
            var edge=EdgesAt(box,p);
            if(edge!=default||(p.X>=box.X&&p.X<box.X+box.Width&&p.Y>=box.Y&&p.Y<box.Y+box.Height))
                return (box,edge);
        }
        return default;
    }

    void DrawMarkBox()
    {
        MarkRect.Visibility=Visibility.Collapsed;
        if(Tools.SelectedIndex!=4)return;
        Handles.Visibility=Visibility.Collapsed;
        if(!RectangleMode||visibleLayer==null)return;
        var box=markPreview??visibleLayer.Selected;
        if(box==null)return;
        MarkRect.Visibility=Visibility.Visible;
        MarkRect.Fill=markPreview!=null?DragFill:Brushes.Transparent;
        Canvas.SetLeft(MarkRect,box.X*zoom);Canvas.SetTop(MarkRect,box.Y*zoom);
        MarkRect.Width=box.Width*zoom;MarkRect.Height=box.Height*zoom;
        DrawHandles(box);
    }

    readonly Brush DragFill=new SolidColorBrush(Color.FromArgb(130,255,48,70));

    void RepaintBox(Crop box)=>PaintOverlay(box.X,box.Y,box.X+box.Width-1,box.Y+box.Height-1);

    void CancelMarkDrag()
    {
        if(markStart==null)return;
        var old=movingMark;
        markStart=null;
        movingMark=markPreview=null;
        if(old!=null&&visibleLayer!=null)RepaintBox(old);
        if(!RectangleMode)RecordMark();
        DrawMarkBox();
    }

    void DragMarkBox(Point a,Point p,bool finish,MarkLayer layer)
    {
        if(movingMark is {} box)
        {
            var delta=p-a;
            markPreview=markEdge!=default?ResizeBox(box,delta,markEdge,0):
                box with { X=Math.Clamp(box.X+(int)Math.Round(delta.X),0,PW-box.Width),
                           Y=Math.Clamp(box.Y+(int)Math.Round(delta.Y),0,PH-box.Height) };
        }
        else
        {
            int x=Math.Clamp((int)a.X,0,PW-1),y=Math.Clamp((int)a.Y,0,PH-1);
            int u=Math.Clamp((int)p.X,0,PW-1),v=Math.Clamp((int)p.Y,0,PH-1);
            markPreview=new(Math.Min(x,u),Math.Min(y,v),Math.Abs(x-u)+1,Math.Abs(y-v)+1);
        }
        if(finish)
        {
            if(movingMark!=null&&markPreview==movingMark)
            {
                // A click selects a box without consuming an undo step.
                layer.Selected=movingMark;
                var clicked=movingMark;
                movingMark=markPreview=null;
                RepaintBox(clicked);
                DrawMarkBox();
                return;
            }
            if(movingMark!=null)layer.RemoveBox(movingMark);
            layer.Boxes.Add(markPreview);
            layer.Selected=markPreview;
            var final=markPreview;
            movingMark=markPreview=null;
            RepaintBox(final);
            UpdateRepair();
        }
        DrawMarkBox();
    }
    static readonly BitmapPalette MarkPalette=new(new[]{Colors.Transparent,Color.FromArgb(130,255,48,70)});

    void HidePen(object sender,System.Windows.Input.MouseEventArgs e)=>PenRing.Visibility=Visibility.Collapsed;
    void ShowPen(Point position)
    {
        if(Tools.SelectedIndex!=4||!Drawing||RectangleTool.IsChecked==true||panStart!=null||!CanvasBox.IsMouseOver)
        {
            PenRing.Visibility=Visibility.Collapsed;
            return;
        }
        double size=Math.Max(2,PenSize.Value*zoom);
        PenRing.Width=PenRing.Height=size;
        Canvas.SetLeft(PenRing,position.X-size/2);
        Canvas.SetTop(PenRing,position.Y-size/2);
        PenRing.Visibility=Visibility.Visible;
    }

    RepairPrecision SelectedPrecision=>PreciseRepair.IsChecked==true?RepairPrecision.FP32:
        BalancedRepair.IsChecked==true?RepairPrecision.FP16:RepairPrecision.INT8;

    void RepairOptionChanged(object sender,RoutedEventArgs e)
    {
        if(!ready)return;
        UpdateRepair();
        if(sender==AiRepair||sender==NormalRepair||sender==FastRepair||sender==BalancedRepair||sender==PreciseRepair)EstimateMarks();
    }

    void UpdateRepair()
    {
        bool active=Tools.SelectedIndex==4;
        RepairPanel.Visibility=Show(active);
        bool editable=active&&!original&&!encoded&&Bitmap!=null&&Current==displayed;
        var layer=editable&&Current!=null?marks.GetValueOrDefault(Current):null;
        if(layer!=null&&(layer.Width!=PW||layer.Height!=PH))
        {
            marks.Remove(Current!);
            layer=null;
        }
        if(layer!=visibleLayer)
        {
            visibleLayer=layer;
            MarkOverlay.Source=layer==null?null:new WriteableBitmap(PW,PH,96,96,PixelFormats.Indexed8,MarkPalette);
            if(layer!=null)PaintOverlay(0,0,PW-1,PH-1);
        }
        DrawMarkBox();
        if(!active||!editable||RectangleTool.IsChecked==true)PenRing.Visibility=Visibility.Collapsed;
        if(!active)return;
        bool ai=AiRepair.IsChecked==true;
        RepairModes.Visibility=Show(ai);
        var package=ModelStore.Current.ForRepair(SelectedPrecision);
        bool available=package!=null||File.Exists(Inpaint.ModelPath);
        ChooseModel.Visibility=Show(ai&&!available);
        ChooseModel.ToolTip=Inpaint.ModelPath;
        RepairHint.Text=!ai?"适合纯色或渐变背景。":
            package!=null?(package.Installed?$"{package.Name} 已就绪，可离线使用。":$"{SelectedPrecision} 首次修复下载 {package.DownloadSize}。"):
            available?"内置 LaMa INT8，可离线使用。":"缺少模型，请选择模型文件。";
        RepairHint.ToolTip=ai&&SelectedPrecision==RepairPrecision.FP32?"最多分 8 区，自动调整每区的参考范围，只修改标记内的像素。":
            ai&&SelectedPrecision==RepairPrecision.FP16?"自动调整参考范围。多处标记一起修复，相距较远时建议使用高精度。":
            ai?$"使用本地 LaMa {SelectedPrecision} 模型。":"普通修复无需模型。";
        PenOptions.Visibility=Show(RectangleTool.IsChecked!=true);
        MarkHint.Text=RectangleTool.IsChecked==true?"选中矩形后按 Delete 删除。":
            EraserTool.IsChecked==true?"擦除红色标记，保留原图。":"涂红要修复的区域。";
        EraseMarks.IsEnabled=layer?.HasMarks==true;
        Commit.IsEnabled=editable&&layer?.HasMarks==true&&(!ai||available);
    }

    void BrowseModel(object sender,RoutedEventArgs e)
    {
        var picker=new OpenFileDialog{Title="选择 LaMa INT8 修复模型",Filter="LaMa INT8|lama_512_int8.onnx"};
        if(picker.ShowDialog(this)!=true)return;
        Inpaint.ModelPath=picker.FileName;
        UpdateRepair();
    }

    Repair CreateRepair()
    {
        if(visibleLayer==null||!visibleLayer.HasMarks)throw new ArgumentException("请先标记要修复的水印。");
        return new Repair(PW,PH,visibleLayer.Compose(),AiRepair.IsChecked==true,SelectedPrecision);
    }

    bool DeleteSelectedMark()
    {
        if(!RectangleMode||markStart!=null||panStart!=null||visibleLayer?.Selected is not {} box)return false;
        visibleLayer.RemoveBox(box);
        RecordMark();
        RepaintBox(box);
        UpdateRepair();
        Mouse.UpdateCursor();
        return true;
    }

    void ClearMarks(object sender,RoutedEventArgs e)
    {
        if(visibleLayer==null||!visibleLayer.HasMarks)return;
        visibleLayer.Clear();
        RecordMark();
        PaintOverlay(0,0,PW-1,PH-1);
        UpdateRepair();
    }

    void BeginMark(Point p)
    {
        if(Current==null||Tools.SelectedIndex!=4||!Drawing||Bitmap==null)return;
        if(!marks.ContainsKey(Current))marks[Current]=new(PW,PH);
        UpdateRepair();
        estimateCancellation?.Cancel();
        markStart=p;
        if(RectangleMode)
        {
            (movingMark,markEdge)=MarkHit(p);
            if(movingMark!=null)RepaintBox(movingMark);
            CanvasBox.Cursor=markEdge!=default?ResizeCursor(markEdge):movingMark!=null?grabbing:Cursors.Cross;
        }
        ContinueMark(p);
    }

    void PaintOverlay(int l,int t,int r,int b)
    {
        var bitmap=(WriteableBitmap)MarkOverlay.Source;
        var layer=visibleLayer!;
        bitmap.WritePixels(new Int32Rect(l,t,r-l+1,b-t+1),layer.Data,PW,l,t);
        foreach(var box in layer.Boxes)
        {
            if(ReferenceEquals(box,movingMark))continue;
            int x=Math.Max(l,box.X),y=Math.Max(t,box.Y);
            int w=Math.Min(r+1,box.X+box.Width)-x,h=Math.Min(b+1,box.Y+box.Height)-y;
            if(w<=0||h<=0)continue;
            var strip=new byte[w*Math.Min(h,32)];
            Array.Fill(strip,(byte)1);
            for(int line=0;line<h;line+=32)
                bitmap.WritePixels(new Int32Rect(0,0,w,Math.Min(32,h-line)),strip,w,x,y+line);
        }
    }

    void ContinueMark(Point p,bool finish=false)
    {
        if(markStart is not Point a||visibleLayer is not {} layer)return;
        int l=(int)Math.Min(a.X,p.X),r=(int)Math.Max(a.X,p.X);
        int t=(int)Math.Min(a.Y,p.Y),b=(int)Math.Max(a.Y,p.Y);
        if(RectangleMode)
        {
            DragMarkBox(a,p,finish,layer);
            return;
        }
        {
            bool erase=EraserTool.IsChecked==true;
            double radius=PenSize.Value/2;
            int pad=(int)Math.Ceiling(radius);
            l=Math.Max(0,l-pad);r=Math.Min(PW-1,r+pad);
            t=Math.Max(0,t-pad);b=Math.Min(PH-1,b+pad);
            Vector line=p-a;
            double length=line.LengthSquared;
            for(int y=t;y<=b;y++)
            for(int x=l;x<=r;x++)
            {
                Vector offset=new Point(x,y)-a;
                double k=length==0?0:Math.Clamp(Vector.Multiply(offset,line)/length,0,1);
                if((offset-line*k).LengthSquared<=radius*radius)layer.Paint(x,y,erase);
            }
            markStart=p;
        }
        PaintOverlay(l,t,r,b);
        UpdateRepair();
    }

    void FinishMark(Point p)
    {
        ContinueMark(p,true);
        markStart=null;
        RecordMark();
    }
}
