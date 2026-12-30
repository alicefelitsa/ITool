using ITool;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

static class IncrementalCases
{
    sealed class Server(byte[] zip,byte[] index) : HttpMessageHandler
    {
        internal int Full, Ranges;
        internal string Mode="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.AbsolutePath.EndsWith(".json"))
                return Task.FromResult(new HttpResponseMessage {Content=new ByteArrayContent(index)});
            if(request.Headers.Range?.Ranges.Single() is not {} range)
            {
                Full++;
                return Task.FromResult(new HttpResponseMessage {Content=new ByteArrayContent(zip)});
            }
            Ranges++;
            if(Mode=="unsupported")return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            int start=(int)range.From!.Value,end=(int)range.To!.Value;
            var bytes=zip[start..(end+1)];
            if(Mode=="corrupt")Array.Fill<byte>(bytes,0);
            var data=new ByteArrayContent(bytes);
            data.Headers.ContentRange=new(start,end,zip.Length);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=data});
        }
    }

    static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    internal static async Task Run(string folder,Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(folder,"incremental")).FullName;
        string Work()=>Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        using var payload=new MemoryStream();
        var entries=new List<UpdateFile>();
        var version=ReleaseUpdate.Current;
        foreach(var name in PortableUpdate.Required)
        {
            byte[] bytes=name=="ITool.exe"?File.ReadAllBytes(typeof(ReleaseUpdate).Assembly.Location):new byte[256];
            var offset=payload.Position;
            using(var compressed=new DeflateStream(payload,CompressionLevel.Fastest,true))compressed.Write(bytes);
            entries.Add(new(name,offset,payload.Position-offset,bytes.Length,8,Hash(bytes)));
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(name!="ITool.exe")File.WriteAllBytes(path,bytes);
        }
        var zip=payload.ToArray();
        var manifest=new UpdateManifest(1,version.ToString(),zip.Length,Hash(zip),entries.ToArray());
        var index=JsonSerializer.SerializeToUtf8Bytes(manifest);
        using var server=new Server(zip,index);
        using var client=new HttpClient(server);
        var release=new ReleaseUpdate(version,"https://example.invalid/app.zip",Hash(zip),zip.Length){IndexDigest=Hash(index)};
        var plan=await release.PrepareAsync(client,root);
        check(plan.Plan?.Files is [{Name:"ITool.exe"}],"incremental skips identical libraries and models");
        var work=Work();
        var progress=new Progress<Transfer>();
        var digest=await plan.DownloadAsync(work,progress,default,client);
        check(digest=="delta:"+Hash(index)&&server.Full==0&&server.Ranges==1,"incremental only requests changed range");
        var stage=Work();
        UpdateManifest.Stage(work,root,stage,version,Hash(index));
        check(Directory.GetFiles(stage,"*",SearchOption.AllDirectories).Length==1&&entries[0].Matches(Path.Combine(stage,"ITool.exe")),
            "incremental helper stages verified replacement only");
        var stale=Work();
        await plan.DownloadAsync(stale,progress,default,client);
        File.Delete(Path.Combine(root,entries[1].Name));
        var damaged=new byte[256];damaged[32]=1;
        File.WriteAllBytes(Path.Combine(root,entries[2].Name),damaged);
        bool rejected=false;
        try {UpdateManifest.Stage(stale,root,Work(),version,Hash(index));}catch(InvalidDataException){rejected=true;}
        check(rejected,"incremental helper rejects changed local files");
        var repair=await release.PrepareAsync(client,root);
        check(repair.Plan?.Files.Length==3,"incremental detects missing and same-size corrupt model");
        var fixes=Work();
        await repair.DownloadAsync(fixes,progress,default,client);
        var fixedStage=Work();
        UpdateManifest.Stage(fixes,root,fixedStage,version,Hash(index));
        check(entries.Take(3).All(f=>f.Matches(Path.Combine(fixedStage,f.Name))),"incremental repairs both models");
        check((await (release with {IndexDigest=new string('0',64)}).PrepareAsync(client,root)).Plan==null,
            "incremental invalid index falls back");
        var unsafeIndex=JsonSerializer.SerializeToUtf8Bytes(manifest with {Files=[..entries,entries[0] with {Name="../other.dll"}]});
        rejected=false;
        try { UpdateManifest.Read(new MemoryStream(unsafeIndex),Hash(unsafeIndex),version); }catch(InvalidDataException){rejected=true;}
        check(rejected,"incremental rejects unsafe paths");
        foreach(string mode in new[]{"corrupt","unsupported"})
        {
            server.Mode=mode;
            var fallback=Work();
            int before=server.Full;
            var result=await plan.DownloadAsync(fallback,progress,default,client);
            check(result==release.Digest&&server.Full==before+1&&Hash(File.ReadAllBytes(Path.Combine(fallback,"package.zip")))==result,
                "incremental verified full fallback "+mode);
        }
        int full=server.Full;
        bool cancelled=false;
        try {await plan.DownloadAsync(Work(),progress,new CancellationToken(true),client);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&server.Full==full,"incremental cancel never triggers full download");
    }
}
