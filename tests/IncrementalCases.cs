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
        internal int Patches;
        internal string? PatchPath;
        internal byte[] Patch=[];
        internal string Mode="";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.AbsolutePath.EndsWith(".json"))
                return Task.FromResult(new HttpResponseMessage {Content=new ByteArrayContent(index)});
            if(request.RequestUri.AbsolutePath.EndsWith(".patch"))
            {
                PatchPath=request.RequestUri.AbsolutePath;
                Patches++;
                return Task.FromResult(new HttpResponseMessage {Content=new ByteArrayContent(Mode==""?Patch:new byte[Patch.Length])});
            }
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
        await CheckPatch(root,manifest,zip,release,Work,check);
    }

    static async Task CheckPatch(string root,UpdateManifest manifest,byte[] zip,ReleaseUpdate release,
        Func<string> work,Action<bool,string> check)
    {
        var target=File.ReadAllBytes(typeof(ReleaseUpdate).Assembly.Location);
        var original=(byte[])target.Clone();
        original[24]^=17;
        var path=Path.Combine(root,"ITool.exe");
        File.WriteAllBytes(path,original);
        foreach(var model in manifest.Files.Skip(1).Take(2))File.WriteAllBytes(Path.Combine(root,model.Name),new byte[256]);
        byte[] patch=PatchBuilder.Create(original,target);
        var data=new ExePatch(Hash(original),patch.Length,Hash(patch));
        var index=JsonSerializer.SerializeToUtf8Bytes(manifest with {Patch=data});
        using var server=new Server(zip,index){Patch=patch};
        using var client=new HttpClient(server);
        release=release with {IndexDigest=Hash(index)};
        var plan=await release.PrepareAsync(client,root);
        check(plan.Plan?.Size==patch.Length&&plan.Plan.Patch!=null,"binary patch preferred");
        var progress=new Progress<Transfer>();
        var other=data with {BaseHash=new string('0',64),From="1.11.0"};
        var candidates=Enumerable.Range(1,8).Select(i=>other with {From=$"1.12.{i}"}).ToArray();
        var direct=data with {From="1.9.3"};
        var cross=manifest with {Patch=other,Patches=[..candidates,direct]};
        check((cross with {Patches=[..candidates,other,direct]}).SelectPatch(path,zip.Length)==null,
            "cross-version eleventh base uses file fallback");
        check((cross with {Patches=[direct with {From="../bad"}]}).SelectPatch(path,zip.Length)==null,
            "cross-version unsafe suffix rejected");
        check((cross with {Patch=data}).SelectPatch(path,zip.Length)?.Suffix==".patch",
            "cross-version legacy asset remains compatible");
        var crossIndex=JsonSerializer.SerializeToUtf8Bytes(cross);
        using var multi=new Server(zip,crossIndex){Patch=patch};
        using var multiClient=new HttpClient(multi);
        var jump=await (release with {IndexDigest=Hash(crossIndex)}).PrepareAsync(multiClient,root);
        check(jump.Plan?.Patch?.From==direct.From,"cross-version tenth base selected by digest");
        foreach(string mode in new[]{"","broken patch","corrupt"})
        {
            multi.Mode=mode;
            multi.Patches=multi.Ranges=multi.Full=0;
            var folder=work();
            var result=await jump.DownloadAsync(folder,progress,default,multiClient);
            check(multi.Patches==1&&multi.PatchPath=="/app.from-1.9.3.patch"&&multi.Ranges==(mode==""?0:1)
                &&multi.Full==(mode=="corrupt"?1:0),"cross-version one direct patch and fallback "+mode);
            if(mode!="corrupt")
            {
                var stage=work();
                UpdateManifest.Stage(folder,root,stage,release.Version,Hash(crossIndex));
                check(File.ReadAllBytes(Path.Combine(stage,"ITool.exe")).SequenceEqual(target),"cross-version identical output "+mode);
            }
            else check(result==release.Digest,"cross-version full recovery");
        }
        foreach(string mode in new[]{"","broken patch","corrupt"})
        {
            server.Mode=mode;
            server.Patches=server.Full=server.Ranges=0;
            var folder=work();
            var result=await plan.DownloadAsync(folder,progress,default,client);
            check(server.Patches==1&&server.Ranges==(mode==""?0:1)&&server.Full==(mode=="corrupt"?1:0),
                "binary patch request order "+mode);
            if(mode=="corrupt")check(result==release.Digest,"binary patch full fallback");
            else
            {
                var stage=work();
                UpdateManifest.Stage(folder,root,stage,release.Version,Hash(index));
                check(File.ReadAllBytes(Path.Combine(stage,"ITool.exe")).SequenceEqual(target),
                    "binary patch exact reconstruction "+mode);
            }
            check(File.ReadAllBytes(path).SequenceEqual(original),"binary patch base unchanged "+mode);
        }
        server.Mode="";
        File.WriteAllBytes(path,[1,2,3]);
        check((await release.PrepareAsync(client,root)).Plan is {Patch:null},"binary patch mismatched base skips patch");
        server.Ranges=server.Full=0;
        await plan.DownloadAsync(work(),progress,default,client);
        check(server.Ranges==1&&server.Full==0,"binary patch replaced base rechecked");
        File.WriteAllBytes(path,original);
        bool cancelled=false;
        server.Ranges=server.Full=0;
        try {await plan.DownloadAsync(work(),progress,new CancellationToken(true),client);}
        catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&server.Ranges==0&&server.Full==0,"binary patch cancellation stops fallback");
        bool rejected=false;
        try {BinaryDelta.Apply(new MemoryStream(original),new MemoryStream(patch),new MemoryStream(),1,default);}
        catch(InvalidDataException){rejected=true;}
        check(rejected,"binary patch refuses output overflow");
    }
}
