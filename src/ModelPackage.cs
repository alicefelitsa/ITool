using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace ITool;

internal sealed class ModelStore(string directory)
{
    internal static ModelStore Current {get;set;}=new(Path.Combine(AppContext.BaseDirectory,"Models"));
    internal bool MigrateLegacyModels()
    {
        if(!Path.GetFullPath(directory).Equals(Path.Combine(AppContext.BaseDirectory,"Models"),StringComparison.OrdinalIgnoreCase))
            return true;
        return MigrateFrom(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ITool","Models"));
    }
    internal bool MigrateFrom(string legacy)
    {
        bool complete=true;
        foreach(var model in new[]{isnet,fp16,fp32})
        {
            try { model.MigrateFrom(legacy); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                complete=false;
            }
        }
        // Remove only the retired standard weights, never the bundled u2netp.onnx.
        foreach(var folder in new[]{directory,legacy})
        {
            try { RemoveRetiredModel(folder); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){complete=false;}
        }
        return complete;
    }
    static void RemoveRetiredModel(string folder)
    {
        var file=new FileInfo(Path.Combine(folder,"u2net.onnx"));
        if(!file.Exists||file.Length!=175997641||file.Attributes.HasFlag(FileAttributes.ReparsePoint)||
            file.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
        using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(Convert.ToHexString(SHA256.HashData(stream))=="8D10D2F3BB75AE3B6D527C77944FC5E7DCD94B29809D47A739A7A728A912B491")
            file.Delete();
    }
    readonly ModelPackage isnet=new(directory,"IS-Net","models-isnet-v1/ITool-ISNet-v1.zip",
        163784269,"2D7066B7E9C7DD57216B705D86B1F464A5931BB0643838735F6F5E4F1D3E3C48",
        "isnet-general-use.onnx",178648008,"60920E99C45464F2BA57BEE2AD08C919A52BBF852739E96947FBB4358C0D964A");
    readonly ModelPackage lite=new(directory,"BiRefNet Lite","models-birefnet-lite-v1/BiRefNet-Lite-v1.zip",
        164882452,"79B97E9FFB5424BCE55614704158D9200D29843E158591CDF53BFF0ABF140058",
        "birefnet-lite.onnx",224005088,"5600024376F572A557870A5EB0AFB1E5961636BEF4E1E22132025467D0F03333");
    internal ModelPackage? ForCutout(CutoutQuality quality)=>quality switch
    {
        CutoutQuality.Balanced=>isnet, CutoutQuality.Precise=>lite, CutoutQuality.Fast=>null,
        _=>throw new ArgumentOutOfRangeException(nameof(quality))
    };
    readonly ModelPackage fp16=new(directory,"LaMa FP16","models-lama-fp16-v1/lama_512_fp16-v1.zip",
        94892082,"E99E7DE8279381147546491CC6344C3AD78106C0DCB33F3B6C459875F006CAC9",
        "lama_512_fp16.onnx",106559381,"1FA042EAF30A6660B9190F0A1512D27BDCEFF90FAB172AF295303CDF2905E516");
    readonly ModelPackage fp32=new(directory,"LaMa FP32","models-lama-fp32-v1/lama_fp32-v1.zip",
        189951637,"045BA1C3BE69991AD8F7C13075DADEBC5973F28A4A2C088EFB00C1DFBEA32E3C",
        "lama_fp32.onnx",208044816,"C4DADF60A359CEB3EC7C4C8EEAA222FA41098B227738CC0D3F9DCE4B8AD8A3C7");
    internal ModelPackage? ForRepair(RepairPrecision precision)=>precision switch
    {
        RepairPrecision.FP16=>fp16, RepairPrecision.FP32=>fp32, _=>null
    };
}

internal sealed class ModelPackage(string directory,string name,string asset,long packageSize,
    string packageHash,string filename,long modelSize,string modelHash)
{
    internal string Name=>name;
    internal string DownloadSize=>$"{packageSize/1048576d:F1} MB";
    readonly string url="https://github.com/alicefelitsa/ITool/releases/download/"+asset;
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(30)};
    readonly SemaphoreSlim gate=new(1,1);
    long verified;
    internal string FilePath {get;}=Path.Combine(directory,filename);
    internal bool Installed=>new FileInfo(FilePath) is {Exists:true} file && file.Length==modelSize;

    internal void MigrateFrom(string legacy)
    {
        var source=new FileInfo(Path.Combine(legacy,filename));
        if(!source.Exists || source.FullName.Equals(Path.GetFullPath(FilePath),StringComparison.OrdinalIgnoreCase))return;
        if(source.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            source.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
        bool Matches(Stream stream)=>stream.Length==modelSize && Convert.ToHexString(SHA256.HashData(stream))==modelHash;
        var folder=Directory.CreateDirectory(directory);
        if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        using(var input=source.OpenRead())
        {
            if(!Matches(input))throw new InvalidDataException();
            if(!Valid())
            {
                var temp=Path.Combine(directory,Path.GetRandomFileName());
                try
                {
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                    {
                        input.Position=0;
                        input.CopyTo(output);
                        output.Position=0;
                        if(!Matches(output))throw new InvalidDataException();
                    }
                    File.Move(temp,FilePath,true);
                }
                finally { File.Delete(temp); }
            }
        }
        // Keep the verified destination open while removing the legacy copy.
        using var installed=File.OpenRead(FilePath);
        if(File.GetAttributes(FilePath).HasFlag(FileAttributes.ReparsePoint) || !Matches(installed))throw new InvalidDataException();
        source.Delete();
    }

    // Called on worker threads only. Never use the network while rendering history or estimating size.
    internal bool Valid()
    {
        if(!Installed)return false;
        long stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;
        if(stamp==Interlocked.Read(ref verified))return true;
        using var file=File.OpenRead(FilePath);
        if(Convert.ToHexString(SHA256.HashData(file))!=modelHash)return false;
        Interlocked.Exchange(ref verified,stamp);
        return true;
    }

    internal async Task EnsureAsync(Action<int> progress,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if(Valid())return;
            Directory.CreateDirectory(directory);
            var temp=Path.Combine(directory,Guid.NewGuid().ToString("N"));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));
            var ct=timeout.Token;
            try
            {
                await using var package=new FileStream(temp+".zip",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true);
                using var request=new HttpRequestMessage(HttpMethod.Get,url);
                request.Headers.UserAgent.ParseAdd($"ITool/{ReleaseUpdate.Current}");
                using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                response.EnsureSuccessStatusCode();
                await using var input=await response.Content.ReadAsStreamAsync(ct);
                var buffer=new byte[81920];
                int last=-1,count;
                while((count=await input.ReadAsync(buffer,ct))>0)
                {
                    if(package.Position+count>packageSize)throw new InvalidDataException();
                    await package.WriteAsync(buffer.AsMemory(0,count),ct);
                    int percent=(int)(package.Position*100/packageSize);
                    if(percent!=last)progress(last=percent);
                }
                if(package.Position!=packageSize)throw new InvalidDataException();
                package.Position=0;
                if(Convert.ToHexString(await SHA256.HashDataAsync(package,ct))!=packageHash)throw new InvalidDataException();
                package.Position=0;
                using var archive=new ZipArchive(package,ZipArchiveMode.Read,true);
                if(archive.GetEntry(filename) is not {} entry || entry.Length!=modelSize)throw new InvalidDataException();
                await using(var model=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true))
                {
                    using var data=entry.Open();
                    await data.CopyToAsync(model,ct);
                    model.Position=0;
                    if(Convert.ToHexString(await SHA256.HashDataAsync(model,ct))!=modelHash)throw new InvalidDataException();
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temp,FilePath,true);
                Interlocked.Exchange(ref verified,File.GetLastWriteTimeUtc(FilePath).Ticks);
            }
            finally
            {
                File.Delete(temp+".zip");
                File.Delete(temp);
            }
        }
        catch(Exception e) when(!token.IsCancellationRequested && e is HttpRequestException or OperationCanceledException)
        {
            throw new IOException($"{name} 下载失败，请检查网络后重试，或使用极速模式。");
        }
        catch(InvalidDataException){throw new InvalidDataException($"{name} 模型包校验失败，请重试。");}
        catch(UnauthorizedAccessException){throw new IOException("无法写入 Models，请将 ITool 移至可写目录。");}
        finally{gate.Release();}
    }
}
