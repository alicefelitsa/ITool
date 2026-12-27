using System.Windows;

namespace ITool;

public partial class MainWindow
{
    bool pixelPending,percentPending,cutoutPending,repairPending;
    public static string FormatSize(long bytes)=>bytes>=1024*1024
        ?$"{bytes/(1024d*1024):N2} MB":$"{bytes/1024d:N1} KB";

    void ShowSizeChange(long originalBytes,long estimatedBytes)
    {
        if(originalBytes<=0)return;
        long delta=estimatedBytes-originalBytes;
        double percent=Math.Abs(delta)*100d/originalBytes;
        string change=percent<0.01?"<0.01%":
            delta<0&&percent>99.99?">99.99%":$"{percent:F2}%";
        SizeChange.Text=delta==0?"无变化":(delta<0?"缩小 ":"增大 ")+change;
        SizeChange.Foreground=(System.Windows.Media.Brush)FindResource(
            delta<0?"SizeDecrease":delta>0?"SizeIncrease":"Muted");
        SizeChange.Visibility=Visibility.Visible;
    }

    void CutoutSettingsChanged()
    {
        if(!ready||Tools.SelectedIndex!=CutoutTool||busy)return;
        cutoutPending=true;
        UpdateEstimate();
    }
    (Output? Settings,long Bytes) encodedSize;
    CancellationTokenSource? estimateCancellation;
    readonly SemaphoreSlim estimateGate=new(1,1);

    Resize ReadResize()=>PercentMode.IsChecked==true
        ?new Resize(0,0,Number(PercentValue,(int)Percent.Minimum,(int)Percent.Maximum))
        :new Resize(Ratio.IsChecked==true&&heightFirst?0:Number(W),Ratio.IsChecked==true&&!heightFirst?0:Number(H));

    async void UpdateEstimate()
    {
        if(!ready)return;
        estimateCancellation?.Cancel();
        SizeChange.Visibility=Visibility.Collapsed;
        SizeEstimate.Text="";
        SizeEstimate.ToolTip=null;
        if(busy||original||Tools.SelectedIndex<0||Current is not {} file||file!=displayed||Bitmap==null)return;

        var edits=HistoryOf(file).Steps;
        var output=Settings;
        string? pending=null;
        bool repair=Tools.SelectedIndex==4&&repairPending&&visibleLayer?.HasMarks==true;
        try
        {
            switch(Tools.SelectedIndex)
            {
                case 0 when PercentMode.IsChecked==true?percentPending:pixelPending:
                    edits=[..edits,ReadResize()];
                    pending="应用后";
                    break;
                case 1:
                    if(CW.Text.Length==0&&CH.Text.Length==0)break;
                    if(selection is not {} crop){SizeEstimate.Text="请检查裁剪范围";return;}
                    if(crop.Width!=PW||crop.Height!=PH)
                    {
                        edits=[..edits,crop];
                        pending="裁剪后";
                    }
                    break;
                case CutoutTool when cutoutPending:
                    var cutout=ReadCutout();
                    if(cutout.Package is {Installed:false} model)
                    {
                        SizeEstimate.Text=$"下载 {model.Name} 模型后可估算";
                        return;
                    }
                    edits=[..edits,cutout];
                    output=output with {Format="PNG"};
                    pending="去底后 PNG";
                    break;
                case 4 when repair:
                    if(AiRepair.IsChecked==true&&ModelStore.Current.ForRepair(SelectedPrecision) is {Installed:false})
                    {
                        SizeEstimate.Text="下载修复模型后可估算";
                        return;
                    }
                    pending="修复后";
                    break;
            }
        }
        catch(ArgumentException ex)
        {
            SizeEstimate.Text=Tools.SelectedIndex==CutoutTool?"请检查色值":"请检查尺寸";
            SizeEstimate.ToolTip=ex.Message;
            return;
        }
        string label=pending??"预计导出";
        using var request=new CancellationTokenSource();
        estimateCancellation=request;
        var token=request.Token;
        try
        {
            (int Width,int Height,long Bytes) result;
            if(encoded)
            {
                // The full preview has already encoded this output.
                if(encodedSize.Settings!=output)
                {
                    SizeEstimate.Text="正在估算…";
                    return;
                }
                result=(PW,PH,encodedSize.Bytes);
            }
            else if(!repair&&output.CopiesOriginal(file.FullName,edits))
                result=(PW,PH,file.Length);
            else
            {
                SizeEstimate.Text="正在估算…";
                await Task.Delay(repair||cutoutPending&&Tools.SelectedIndex==CutoutTool?550:350,token);
                // Serialize encodes even when a previous encoder cannot stop mid-call.
                await estimateGate.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    if(repair)edits=[..edits,CreateRepair()];
                    result=await Task.Run(()=>Processor.MeasureExport(file.FullName,edits,output,token),token);
                }
                finally{estimateGate.Release();}
                token.ThrowIfCancellationRequested();
            }
            SizeEstimate.Text=$"{label} {result.Width} × {result.Height} px · {FormatSize(result.Bytes)}";
            SizeEstimate.ToolTip=$"{file.Name} · {output.Resolve(file.FullName).Format} · {result.Bytes:N0} 字节"+
                (pending!=null?"\n请先应用当前操作再导出。":"");
            ShowSizeChange(file.Length,result.Bytes);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(token.IsCancellationRequested)return;
            SizeEstimate.Text="暂无法估算";
            SizeEstimate.ToolTip=ex.GetBaseException().Message;
        }
        finally{if(estimateCancellation==request)estimateCancellation=null;}
    }
}
