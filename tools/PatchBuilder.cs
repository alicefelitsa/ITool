using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ITool;

public static class PatchBuilder
{
    // Content-defined boundaries let matching resume after an insertion or deletion.
    static IEnumerable<(int Start,int Length)> Blocks(byte[] data)
    {
        uint rolling=0;
        int start=0;
        for(int i=0;i<data.Length;i++)
        {
            rolling=unchecked((rolling<<1)+(data[i]+1u)*2654435761u);
            int length=i-start+1;
            if(length<65536&&(length<1024||(rolling&8191)!=0))continue;
            yield return (start,length);
            start=i+1;
        }
        if(start<data.Length)yield return (start,data.Length-start);
    }

    public static byte[] Create(byte[] original,byte[] target)
    {
        var blocks=new Dictionary<string,int>();
        static string Key(byte[] data,int start,int length)=>
            Convert.ToHexString(SHA256.HashData(data.AsSpan(start,length)));
        foreach(var (start,length) in Blocks(original))
            blocks.TryAdd(Key(original,start,length),start);
        using var patch=new MemoryStream();
        using(var compressed=new DeflateStream(patch,CompressionLevel.Optimal,true))
        using(var writer=new BinaryWriter(compressed))
        {
            writer.Write(BinaryDelta.Magic);
            foreach(var (start,length) in Blocks(target))
            {
                bool copy=blocks.TryGetValue(Key(target,start,length),out int offset);
                writer.Write(copy?offset:-1);
                writer.Write(length);
                if(!copy)writer.Write(target,start,length);
            }
        }
        patch.Position=0;
        using var restored=new MemoryStream(target.Length);
        BinaryDelta.Apply(new MemoryStream(original),patch,restored,target.Length,default);
        if(!restored.GetBuffer().AsSpan(0,(int)restored.Length).SequenceEqual(target))
            throw new InvalidDataException("Patch verification failed.");
        return patch.ToArray();
    }
}
