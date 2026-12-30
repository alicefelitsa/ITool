using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace ITool;

internal record UpdatePlan(byte[] Index,UpdateFile[] Files,string Original,ExePatch? Patch)
{
    internal long Size=>Files.Sum(f=>Patch!=null&&f.Name=="ITool.exe"?Patch.Size:f.Packed);
    internal string Label=>Patch!=null?"二进制差分":"文件增量";
}
internal record Transfer(long Size,int Percent,string Label);

public sealed record ReleaseUpdate(Version Version, string? Download, string? Digest=null,long Size=0)
{
    internal string? IndexDigest { get; init; }
    internal UpdatePlan? Plan { get; init; }
    const string Repo = "alicefelitsa/ITool";
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    public static readonly Version Current = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));

    public static ReleaseUpdate Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag is null || !Version.TryParse(tag.TrimStart('v','V'), out var version) ||
            version.Build < 0 || version.Revision >= 0 || (tag != $"v{version}" && tag != $"V{version}" && tag != version.ToString()))
            throw new JsonException();

        var file = $"ITool-{version}-win-x64.zip";
        var assets=root.GetProperty("assets").EnumerateArray();
        string? indexDigest=null;
        foreach(var item in assets)
        {
            if(item.GetProperty("name").GetString()==Path.ChangeExtension(file,"json")&&
               item.GetProperty("state").GetString()=="uploaded"&&item.TryGetProperty("digest",out var hash)&&
               hash.ValueKind==JsonValueKind.String&&hash.GetString() is {Length:71} value&&
               value.StartsWith("sha256:")&&value[7..].All(Uri.IsHexDigit))indexDigest=value[7..];
        }
        foreach(var asset in assets)
        {
            if(asset.GetProperty("name").GetString()!=file || asset.GetProperty("state").GetString()!="uploaded")continue;
            var digest=asset.TryGetProperty("digest",out var d)?d.GetString():null;
            long size=asset.TryGetProperty("size",out var s)?s.GetInt64():0;
            return new(version,$"https://github.com/{Repo}/releases/download/{tag}/{file}",
                digest?.StartsWith("sha256:")==true?digest[7..]:null,size){IndexDigest=indexDigest};
        }
        return new(version,null);
    }

    public static async Task<ReleaseUpdate> LatestAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        request.Headers.CacheControl=new(){NoCache=true};
        request.Headers.UserAgent.ParseAdd($"ITool/{Current}");
        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var release=Parse(await response.Content.ReadAsStringAsync());
        if(release.Version<=Current||release.IndexDigest==null)return release;
        return await Task.Run(()=>release.PrepareAsync(Client,AppContext.BaseDirectory));
    }

    static bool CanFallback(Exception ex)=>ex is HttpRequestException or IOException or InvalidDataException
        or UnauthorizedAccessException or OperationCanceledException or JsonException;

    internal async Task<ReleaseUpdate> PrepareAsync(HttpClient client,string root)
    {
        if(IndexDigest==null||Download==null)return this;
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var request=new HttpRequestMessage(HttpMethod.Get,Download[..^4]+".json");
            request.Headers.UserAgent.ParseAdd($"ITool/{Current}");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(UpdateManifest.MaxBytes,timeout.Token);
            var bytes=await response.Content.ReadAsByteArrayAsync(timeout.Token);
            using var stream=new MemoryStream(bytes);
            var index=UpdateManifest.Read(stream,IndexDigest,Version);
            if(index.ZipSize!=Size||!string.Equals(index.ZipHash,Digest,StringComparison.OrdinalIgnoreCase))return this;
            var changed=index.Changed(root);
            if(changed.FirstOrDefault(f=>f.Name=="ITool.exe") is not {} exe)return this;
            string original=Path.Combine(root,"ITool.exe");
            var patch=index.Patch?.Applicable(original,exe.Packed)==true?index.Patch:null;
            var plan=new UpdatePlan(bytes,changed,original,patch);
            if(plan.Size<Size)return this with {Plan=plan};
        }
        catch(Exception ex) when(CanFallback(ex)) { System.Diagnostics.Debug.WriteLine(ex); }
        return this;
    }

    internal async Task<string> DownloadAsync(string work,IProgress<Transfer> progress,CancellationToken token,HttpClient? client=null)
    {
        client??=Client;
        if(Download==null || Digest?.Length!=64 || Size is <=0 or >400_000_000)
            throw new InvalidDataException("缺少有效的安装包校验信息。");
        File.WriteAllText(Path.Combine(work,"version"),Version.ToString());
        if(Plan!=null)
        {
            try
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromMinutes(15));
                await File.WriteAllBytesAsync(Path.Combine(work,"index.json"),Plan.Index,limit.Token);
                long done=0;
                var active=Plan;
                int previous=-1;
                void Report(long bytes)
                {
                    int percent=(int)(bytes*100/active.Size);
                    if(previous==percent)return;
                    previous=percent;
                    progress.Report(new(active.Size,percent,active.Label));
                }
                Report(0);
                foreach(var file in Plan.Files)
                {
                    if(file.Name=="ITool.exe"&&active.Patch is {} patch)
                    {
                        try
                        {
                            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                            attempt.CancelAfter(TimeSpan.FromMinutes(2));
                            await patch.Restore(client,Download[..^4]+".patch",active.Original,work,file,attempt.Token);
                            done+=patch.Size;
                            Report(done);
                            continue;
                        }
                        catch(Exception ex) when(!limit.IsCancellationRequested&&CanFallback(ex))
                        {
                            System.Diagnostics.Debug.WriteLine(ex);
                            active=active with {Patch=null};
                            previous=-1;
                            Report(done);
                        }
                    }
                    await file.Fetch(client,this,work,n=>Report(done+n),limit.Token);
                    done+=file.Packed;
                }
                return "delta:"+IndexDigest;
            }
            catch(Exception ex) when(!token.IsCancellationRequested&&CanFallback(ex))
            {
                System.Diagnostics.Debug.WriteLine(ex);
                PortableUpdate.Cleanup(Path.Combine(work,"parts"));
            }
        }
        token.ThrowIfCancellationRequested();
        progress.Report(new(Size,0,"完整包"));
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var request=new HttpRequestMessage(HttpMethod.Get,Download);
        request.Headers.UserAgent.ParseAdd($"ITool/{Current}");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input=await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var output=new FileStream(Path.Combine(work,"package.zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true);
        var buffer=new byte[81920];
        int last=-1;
        int count;
        while((count=await input.ReadAsync(buffer,timeout.Token))>0)
        {
            if(output.Position+count>Size)throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0,count),timeout.Token);
            int percent=(int)(output.Position*100/Size);
            if(percent!=last)progress.Report(new(Size,last=percent,"完整包"));
        }
        if(output.Position!=Size)throw new InvalidDataException();
        output.Position=0;
        PortableUpdate.Verify(output,Digest);
        return Digest;
    }
}

public partial class MainWindow
{
    ReleaseUpdate? offered;
    CancellationTokenSource? download;
    bool installing, closeAfterCancel;

    void UpdateDialog(string heading,string message,ReleaseUpdate? offer=null)
    {
        offered=offer;
        SetBusy(true);
        Cursor=null;
        UpdateButton.IsEnabled=false;
        UpdateButton.Content="检查更新";
        UpdateHeading.Text=heading;
        UpdateMessage.Text=message;
        LaterButton.Visibility=Show(offer!=null);
        ConfirmUpdate.Content=offer==null?"确定":"更新并重启";
        ConfirmUpdate.IsEnabled=true;
        UpdatePanel.Visibility=Visibility.Visible;
        if(offer==null)ConfirmUpdate.Focus();else LaterButton.Focus();
    }

    void ClosingUpdate(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(download==null)return;
        e.Cancel=true;
        if(installing)return;
        closeAfterCancel=true;
        download.Cancel();
    }

    void DismissUpdate(object sender,RoutedEventArgs e)
    {
        if(installing)return;
        if(download!=null){download.Cancel();return;}
        UpdatePanel.Visibility=Visibility.Collapsed;
        UpdateButton.IsEnabled=true;
        SetBusy(false);
        UpdateButton.Focus();
    }

    ReleaseUpdate? pendingOffer;
    bool checking,manualRequested;

    void CheckUpdates(object sender,RoutedEventArgs e)
    {
        if(busy||!UpdateButton.IsEnabled)return;
        _=CheckReleaseAsync(false,ReleaseUpdate.LatestAsync);
    }

    internal async Task CheckReleaseAsync(bool automatic,Func<Task<ReleaseUpdate>> fetch)
    {
        if(!automatic)
        {
            manualRequested=true;
            UpdateButton.IsEnabled=false;
            UpdateButton.Content="检查中…";
        }
        if(checking)return;
        checking=true;
        ReleaseUpdate latest;
        bool report;
        try { latest=await fetch(); report=manualRequested; }
        catch(Exception ex)
        {
            if(manualRequested&&IsVisible&&!busy)UpdateDialog("无法检查更新",ex switch
            {
                OperationCanceledException=>"连接超时，请稍后重试。",
                HttpRequestException=>"暂时无法访问 GitHub，请检查网络或稍后重试。",
                _=>"无法读取版本信息，请稍后重试。"
            });
            return;
        }
        finally
        {
            checking=manualRequested=false;
            UpdateButton.Content="检查更新";
            UpdateButton.IsEnabled=!UpdatePanel.IsVisible;
        }
        if(!IsVisible)return;
        if(latest.Version<=ReleaseUpdate.Current)
        {
            if(report&&!busy)UpdateDialog("已是最新版本",$"当前版本为 ITool {ReleaseUpdate.Current}，暂无可用更新。");
        }
        else if(latest.Download==null||latest.Digest?.Length!=64||!latest.Digest.All(Uri.IsHexDigit)||latest.Size is <=0 or >400_000_000)
        {
            if(report&&!busy)UpdateDialog("更新包尚未就绪",$"发现 ITool {latest.Version}，请稍后再试。");
        }
        else
        {
            pendingOffer=latest;
            ShowPendingOffer();
        }
    }

    static string TransferSize(long bytes)=>bytes<1048576?$"{bytes/1024d:F1} KB":$"{bytes/1048576d:F1} MB";

    void ShowPendingOffer()
    {
        if(!IsVisible||busy||pendingOffer is not {} latest)return;
        pendingOffer=null;
        var size=latest.Plan is {} plan?$"{plan.Label}下载约 {TransferSize(plan.Size)}（失败时最多回退至 {TransferSize(latest.Size)} 完整包）":$"完整下载 {TransferSize(latest.Size)}";
        UpdateDialog($"发现新版本 {latest.Version}",$"当前版本 {ReleaseUpdate.Current}，{size}。\n更新完成后将自动替换程序并重启。"+
                (Queue.Items.Count>0?"\n重启会清空图片队列，未导出的编辑会丢失。请先导出需要保留的图片。":""),latest);
    }

    async void AcceptUpdate(object sender,RoutedEventArgs e)
    {
        if(download!=null){DismissUpdate(sender,e);return;}
        if(offered is not {} release){DismissUpdate(sender,e);return;}
        using var cts=new CancellationTokenSource();
        download=cts;
        LaterButton.Visibility=Visibility.Collapsed;
        ConfirmUpdate.Content="取消下载";
        UpdateHeading.Text=$"正在下载 ITool {release.Version}";
        UpdateProgress.Visibility=Visibility.Visible;
        UpdateProgress.Value=0;
        UpdateMessage.Text="正在连接 GitHub…";
        var progress=new Progress<Transfer>(value=>{
            if(download!=cts||installing)return;
            UpdateProgress.Value=value.Percent;
            UpdateMessage.Text=$"{value.Label} {TransferSize(value.Size)}   ·   {value.Percent}%";
        });
        string? work=null;
        bool started=false;
        try
        {
            while(!started)
            {
                work=PortableUpdate.CreateWorkspace();
                var digest=await Task.Run(()=>release.DownloadAsync(work,progress,cts.Token));
                cts.Token.ThrowIfCancellationRequested();
                installing=true;
                ConfirmUpdate.IsEnabled=false;
                UpdateHeading.Text="正在准备更新";
                UpdateMessage.Text="正在校验文件，完成后将自动重启。";
                UpdateProgress.IsIndeterminate=true;
                try
                {
                    await Task.Run(()=>PortableUpdate.StartAsync(work,digest,cts.Token));
                    started=true;
                }
                catch(InvalidDataException) when(digest.StartsWith("delta:",StringComparison.Ordinal))
                {
                    PortableUpdate.Cleanup(work);
                    release=release with {Plan=null};
                    installing=false;
                    ConfirmUpdate.IsEnabled=true;
                    UpdateProgress.IsIndeterminate=false;
                    UpdateHeading.Text="增量校验失败，正在下载完整包";
                }
            }
        }
        catch(OperationCanceledException) when(cts.IsCancellationRequested) {}
        catch(Exception ex)
        {
            UpdateDialog("更新未完成",ex switch
            {
                InvalidDataException=>"安装包校验未通过，当前版本未更改。",
                HttpRequestException or OperationCanceledException=>"下载失败，请检查网络后重试。",
                UnauthorizedAccessException=>"当前目录不可写，请将软件移到有写入权限的文件夹。",
                IOException when ex.Message.StartsWith("请先关闭")=>ex.Message,
                _=>"请检查磁盘空间、目录权限和文件占用后重试。"
            });
        }
        finally
        {
            download=null;
            installing=false;
            UpdateProgress.IsIndeterminate=false;
            UpdateProgress.Visibility=Visibility.Collapsed;
            if(!started&&work!=null)PortableUpdate.Cleanup(work);
        }
        if(started||closeAfterCancel)Close();
        else if(cts.IsCancellationRequested)DismissUpdate(sender,e);
    }
}
