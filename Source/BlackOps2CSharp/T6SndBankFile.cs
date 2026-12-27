using System.Buffers.Binary;
using System.Security.Cryptography;
using T6.Content.Loader;

namespace T6.Game;

internal sealed class T6SndBankFile:IDisposable
{
    readonly FileStream stream;readonly Dictionary<uint,byte[]> checksums=[];
    internal readonly T6SndBank.ExternalRequest Request;
    internal readonly byte[] Header=new byte[2048];
    internal readonly int FileId;
    internal readonly T6SndBankRegistry.Handle Owner;
    internal T6SndBank.FileBank? Toc;
    internal T6SndBankFile(string install,T6SndBank.ExternalRequest request,int fileId,CancellationToken cancellation,T6SndBankRegistry.Handle owner=default)
    {
        Request=request;FileId=fileId;Owner=owner;stream=File.OpenRead(Path.Combine(install,"sound",request.Filename));
        try{cancellation.ThrowIfCancellationRequested();stream.ReadExactly(Header);cancellation.ThrowIfCancellationRequested();}
        catch{stream.Dispose();throw;}
    }
    internal void ValidateHeader()
    {
        if(!T6SndBank.HeaderValid(Header,(ulong)stream.Length,Request.LinkChecksum.Span))
            throw new InvalidDataException("Actual sound-bank header does not match its registered linker checksum.");
    }
    internal void ReadToc(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Toc=T6SndBank.CaptureFile(stream,Request.Filename,Request.LinkChecksum.Span,new HashSet<uint>());
        int count=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(Header.AsSpan(20)));
        long table=checked((long)BinaryPrimitives.ReadUInt64LittleEndian(Header.AsSpan(40)));
        long sums=checked((long)BinaryPrimitives.ReadUInt64LittleEndian(Header.AsSpan(48)));
        byte[] entry=new byte[20];
        for(int i=0;i<count;++i)
        {
            cancellation.ThrowIfCancellationRequested();stream.Position=table+i*20L;stream.ReadExactly(entry);
            uint id=BinaryPrimitives.ReadUInt32LittleEndian(entry);byte[] checksum=new byte[16];
            stream.Position=sums+i*16L;stream.ReadExactly(checksum);checksums.Add(id,checksum);
        }
        cancellation.ThrowIfCancellationRequested();
    }
    internal byte[] ReadSample(T6SndBank.Entry entry,CancellationToken cancellation)
    {
        if(Toc==null||!checksums.TryGetValue(entry.Id,out var checksum))throw new InvalidDataException("Sound request has no validated source TOC owner.");
        byte[] bytes=new byte[checked((int)entry.Size)];int at=0;
        while(at<bytes.Length)
        {
            cancellation.ThrowIfCancellationRequested();int read=RandomAccess.Read(stream.SafeFileHandle,bytes.AsSpan(at,Math.Min(65536,bytes.Length-at)),entry.Offset+at);
            if(read==0)throw new EndOfStreamException("Actual resident sound read ended before its authored payload.");at+=read;
        }
        if(!MD5.HashData(bytes).AsSpan().SequenceEqual(checksum))throw new InvalidDataException("Resident sound completion failed its actual TOC checksum.");
        _=T6SndBank.ValidatePayload(entry,bytes);return bytes;
    }
    public void Dispose()=>stream.Dispose();
}
