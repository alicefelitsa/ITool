using System;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace ITool;

internal static class BinaryDelta
{
    // DEFLATE stream: magic, then little-endian (source offset, length) pairs.
    // Offset -1 introduces literal bytes. Never write to the running executable.
    internal const int Magic=0x31445449; // ITD1
    internal static void Apply(Stream original,Stream patch,Stream output,long size,CancellationToken token)
    {
        using var data=new DeflateStream(patch,CompressionMode.Decompress,true);
        using var reader=new BinaryReader(data);
        if(reader.ReadInt32()!=Magic)throw new InvalidDataException();
        var buffer=new byte[65536];
        int commands=0;
        while(size>0)
        {
            token.ThrowIfCancellationRequested();
            int offset=reader.ReadInt32(),length=reader.ReadInt32();
            if(++commands>1_000_000||length<=0||length>size||offset< -1||
               (offset>=0&&offset>original.Length-length))throw new InvalidDataException();
            Stream source=data;
            if(offset>=0)
            {
                original.Position=offset;
                source=original;
            }
            size-=length;
            while(length>0)
            {
                token.ThrowIfCancellationRequested();
                int n=Math.Min(buffer.Length,length);
                source.ReadExactly(buffer,0,n);
                output.Write(buffer,0,n);
                length-=n;
            }
        }
        if(data.ReadByte()!=-1)throw new InvalidDataException();
    }
}
