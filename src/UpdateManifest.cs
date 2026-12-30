using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ITool;

internal sealed record UpdateFile(string Name,long Offset,long Packed,long Size,int Method,string Sha256)
{
    internal bool Matches(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists||file.Length!=Size||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        using var input=file.OpenRead();
        return Convert.ToHexString(SHA256.HashData(input)).Equals(Sha256,StringComparison.OrdinalIgnoreCase);
    }

    internal async Task Fetch(HttpClient client,ReleaseUpdate release,string work,Action<long> report,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,release.Download);
        request.Headers.UserAgent.ParseAdd($"ITool/{ReleaseUpdate.Current}");
        request.Headers.Range=new(Offset,Offset+Packed-1);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        var range=response.Content.Headers.ContentRange;
        if(response.StatusCode!=HttpStatusCode.PartialContent||range?.From!=Offset||
            range.To!=Offset+Packed-1||range.Length!=release.Size)
            throw new InvalidDataException("无法分段读取更新包。");

        // Limit both the payload and the decompressed output before staging.
        await using var input=await response.Content.ReadAsStreamAsync(token);
        await using var packed=new FileStream(Path.Combine(work,"range.tmp"),FileMode.Create,
            FileAccess.ReadWrite,FileShare.None,81920,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
        var buffer=new byte[81920];
        while(packed.Position<Packed)
        {
            int count=await input.ReadAsync(buffer,token);
            if(count==0||count>Packed-packed.Position)throw new InvalidDataException();
            await packed.WriteAsync(buffer.AsMemory(0,count),token);
            report(packed.Position);
        }
        packed.Position=0;
        using var inflater=Method==8?new DeflateStream(packed,CompressionMode.Decompress,true):null;
        Stream decoded=inflater is null?packed:inflater;
        string path=Path.Combine(work,"parts",Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true);
        int n;
        while((n=await decoded.ReadAsync(buffer,token))!=0)
        {
            if(n>Size-output.Position)throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0,n),token);
        }
        if(output.Length!=Size)throw new InvalidDataException();
        output.Position=0;
        PortableUpdate.Verify(output,Sha256);
    }
}

internal sealed record ExePatch(string BaseHash,long Size,string Sha256,string? From=null)
{
    // Derived locally; the index cannot supply arbitrary download paths.
    internal string Suffix { get; init; }=".patch";

    internal bool Applicable(string hash,long packed)=>
        Size is >0 and <=32*1024*1024&&Size<packed&&Sha256?.Length==64&&Sha256.All(Uri.IsHexDigit)&&
        hash.Equals(BaseHash,StringComparison.OrdinalIgnoreCase);

    internal async Task Restore(HttpClient client,string url,string path,string work,UpdateFile target,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.UserAgent.ParseAdd($"ITool/{ReleaseUpdate.Current}");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(Size,token);
        var bytes=await response.Content.ReadAsByteArrayAsync(token);
        if(bytes.Length!=Size)throw new InvalidDataException();
        using var patch=new MemoryStream(bytes);
        PortableUpdate.Verify(patch,Sha256);
        using var original=File.OpenRead(path);
        PortableUpdate.Verify(original,BaseHash);
        var temp=Path.Combine(work,"restored.tmp");
        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
        {
            BinaryDelta.Apply(original,patch,output,target.Size,token);
            output.Position=0;
            PortableUpdate.Verify(output,target.Sha256);
        }
        var folder=Directory.CreateDirectory(Path.Combine(work,"parts"));
        File.Move(temp,Path.Combine(folder.FullName,"ITool.exe"));
    }
}

internal sealed record UpdateManifest(int Schema,string Version,long ZipSize,string ZipHash,UpdateFile[] Files,
    ExePatch? Patch=null,ExePatch[]? Patches=null)
{
    internal ExePatch? SelectPatch(string path,long packed)
    {
        if((Patch==null&&Patches is not {Length:>0})||!File.Exists(path))return null;
        using var original=File.OpenRead(path);
        var hash=Convert.ToHexString(SHA256.HashData(original));
        if(Patch?.Applicable(hash,packed)==true)return Patch;
        foreach(var candidate in (Patches??[]).Take(Patch==null?10:9))
        {
            if(candidate?.Applicable(hash,packed)==true&&System.Version.TryParse(candidate.From,out var from)
                &&from.Build>=0&&from.Revision<0&&from.ToString()==candidate.From)
                return candidate with {Suffix=$".from-{from}.patch"};
        }
        return null;
    }

    internal const int MaxBytes=128*1024;
    internal static UpdateManifest Read(Stream data,string digest,Version expected)
    {
        if(data.Length>MaxBytes)throw new InvalidDataException();
        PortableUpdate.Verify(data,digest);
        var manifest=JsonSerializer.Deserialize<UpdateManifest>(data);
        if(manifest is not {Schema:1,Files.Length:>0 and <=256,ZipSize:>0 and <=400_000_000}||
            manifest.Version!=expected.ToString())throw new InvalidDataException();
        long end=0,total=0;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in manifest.Files)
        {
            if(file is not {Name.Length:>0,Sha256.Length:64,Method:0 or 8,Packed:>0,Size:>=0}||
                !file.Sha256.All(Uri.IsHexDigit)||!PortableUpdate.ValidPath(file.Name)||!names.Add(file.Name)||
                file.Offset<end||file.Packed>manifest.ZipSize-file.Offset||file.Size>600_000_000-total)
                throw new InvalidDataException();
            end=file.Offset+file.Packed;
            total+=file.Size;
        }
        if(!PortableUpdate.Required.All(names.Contains))throw new InvalidDataException();
        return manifest;
    }

    internal UpdateFile[] Changed(string root)=>Files.Where(f=>!f.Matches(Path.Combine(root,f.Name))).ToArray();

    // The independent installer rechecks the verified index and every local/replacement file.
    // Only explicitly named, verified replacements enter the rollback-capable installation.
    internal static void Stage(string work,string root,string folder,Version expected,string digest)
    {
        using var stream=File.OpenRead(Path.Combine(work,"index.json"));
        var manifest=Read(stream,digest,expected);
        foreach(var file in manifest.Files)
        {
            var part=Path.Combine(work,"parts",file.Name);
            if(!File.Exists(part))
            {
                if(!file.Matches(Path.Combine(root,file.Name)))throw new InvalidDataException();
                continue;
            }
            if(!file.Matches(part))throw new InvalidDataException();
            var dest=Path.Combine(folder,file.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Move(part,dest);
        }
        if(System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(folder,"ITool.exe")).ProductVersion?.Split('+')[0]!=expected.ToString())
            throw new InvalidDataException("更新程序版本不符。");
    }
}
