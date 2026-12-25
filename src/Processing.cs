using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace ITool;

public partial class MainWindow
{
    readonly Stopwatch jobClock=new();
    DispatcherTimer? jobTimer;

    CancellationToken BeginProcessing(string title,int total)
    {
        cancel=new CancellationTokenSource();
        Cancel.IsEnabled=true;
        JobTitle.Text=title;
        Stage.Text="准备处理…";
        Elapsed.Text="00:00";
        BatchProgress.Visibility=Show(total>1);
        Overall.Maximum=total;
        Overall.Value=0;
        CompletedCount.Text=$"已处理 0 / {total} 张";
        Activity.IsIndeterminate=true;
        Processing.Visibility=Visibility.Visible;
        Cancel.Focus();
        Cursor=null;
        jobClock.Restart();
        jobTimer=new DispatcherTimer(TimeSpan.FromMilliseconds(250),DispatcherPriority.Background,
            (_,_)=>Elapsed.Text=$"{(int)jobClock.Elapsed.TotalMinutes:00}:{jobClock.Elapsed.Seconds:00}",Dispatcher);
        return cancel.Token;
    }

    Action<int,string> FileProgress(string name,bool ai=true)
    {
        var owner=cancel;
        JobFile.Text=name;
        Stage.Text="准备处理…";
        return (step,message)=>Dispatcher.InvokeAsync(()=>{
            if(cancel==owner&&owner is {IsCancellationRequested:false}&&JobFile.Text==name)
                Stage.Text=ai?$"阶段 {step}/5   ·   {message}":message;
        });
    }

    void Stop(object sender,RoutedEventArgs e)
    {
        if(cancel==null||cancel.IsCancellationRequested)return;
        Cancel.IsEnabled=false;
        Status.Text=Stage.Text="正在取消，请稍候…";
        cancel.Cancel();
    }

    void EndProcessing()
    {
        jobTimer?.Stop();
        jobTimer=null;
        jobClock.Stop();
        Activity.IsIndeterminate=false;
        Processing.Visibility=Visibility.Collapsed;
        cancel?.Dispose();
        cancel=null;
        SetBusy(false);
    }
}
