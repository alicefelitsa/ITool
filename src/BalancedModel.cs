using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace ITool;

internal sealed class BalancedModel(string directory)
{
    const string Url="https://github.com/alicefelitsa/ITool/releases/download/models-u2net-v1/ITool-U2Net-v1.zip";
    const string PackageHash="6D1BF2C83A57683EE75D0FFF17CC32DC48E38F167E445CE9062E1BCBA0FBBCDF";
    const string ModelHash="8D10D2F3BB75AE3B6D527C77944FC5E7DCD94B29809D47A739A7A728A912B491";
    const long PackageSize=164654882,ModelSize=175997641;
    static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(30)};
    readonly SemaphoreSlim gate=new(1,1);
    long verified;
    internal string FilePath {get;}=Path.Combine(directory,"u2net.onnx");
    internal bool Installed=>new FileInfo(FilePath) is {Exists:true,Length:ModelSize};

    // Called on worker threads only. Never use the network while rendering history or estimating size.
    internal bool Valid()
    {
        if(!Installed)return false;
        long stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;
        if(stamp==Interlocked.Read(ref verified))return true;
        using var file=File.OpenRead(FilePath);
        if(Convert.ToHexString(SHA256.HashData(file))!=ModelHash)return false;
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
                using var request=new HttpRequestMessage(HttpMethod.Get,Url);
                request.Headers.UserAgent.ParseAdd($"ITool/{ReleaseUpdate.Current}");
                using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                response.EnsureSuccessStatusCode();
                await using var input=await response.Content.ReadAsStreamAsync(ct);
                await using var package=new FileStream(temp+".zip",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true);
                var buffer=new byte[81920];
                int last=-1,count;
                while((count=await input.ReadAsync(buffer,ct))>0)
                {
                    if(package.Position+count>PackageSize)throw new InvalidDataException();
                    await package.WriteAsync(buffer.AsMemory(0,count),ct);
                    int percent=(int)(package.Position*100/PackageSize);
                    if(percent!=last)progress(last=percent);
                }
                if(package.Position!=PackageSize)throw new InvalidDataException();
                package.Position=0;
                if(Convert.ToHexString(await SHA256.HashDataAsync(package,ct))!=PackageHash)throw new InvalidDataException();
                package.Position=0;
                using var archive=new ZipArchive(package,ZipArchiveMode.Read,true);
                if(archive.GetEntry("u2net.onnx") is not {Length:ModelSize} entry)throw new InvalidDataException();
                await using(var model=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true))
                {
                    using var data=entry.Open();
                    await data.CopyToAsync(model,ct);
                    model.Position=0;
                    if(Convert.ToHexString(await SHA256.HashDataAsync(model,ct))!=ModelHash)throw new InvalidDataException();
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
            throw new IOException("均衡模型下载失败，请检查网络后重试，或使用极速模式。");
        }
        catch(InvalidDataException){throw new InvalidDataException("均衡模型包校验失败，请重试。");}
        finally{gate.Release();}
    }
}
