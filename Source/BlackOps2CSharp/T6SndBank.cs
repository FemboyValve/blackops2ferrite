using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using T6.Content.Loader;

namespace T6.Game;

// Captured bank data only. Alias admission/selection and voice policy remain
// separate; no Source soundscript or guessed attenuation is introduced here.
internal static class T6SndBank
{
    internal sealed record Limits(int Aliases = 65536, int Variants = 262144, int Entries = 65536,
        long PayloadBytes = 128L*1024*1024, long FileBytes = 2L*1024*1024*1024);
    internal enum Codec { Pcm16, Flac16, Unsupported }
    internal readonly record struct Entry(uint Id, uint Size, uint Offset, uint Frames,
        byte RateIndex, byte Channels, byte Looping, byte Format)
    {
        internal uint Rate => FrameRate(RateIndex);
    }
    internal sealed record Alias(string Name, uint Id, string Subtitle, string Secondary, uint AssetId,
        string AssetFileName, uint Flags0, uint Flags1, uint Duck, uint ContextType, uint ContextValue,
        uint StopOnPlay, uint FutzPatch, ReadOnlyMemory<byte> Parameters)
    {
        // Preserve raw source bank lane bits; variant selection decides their use.
        internal uint AssetType => Flags0 >> 15 & 3;
    }
    internal sealed record AliasList(string Name, uint Id, int InitialSequence, IReadOnlyList<Alias> Variants)
    {
        // Numeric retail identity participates in deterministic selection. It is
        // retained as a value only; selection never dereferences the zone again.
        internal uint SourceAddress { get; init; }
    }
    internal sealed record ExternalRequest(string Filename, bool Streamed, ReadOnlyMemory<byte> LinkChecksum);
    internal sealed record Sample(Entry Entry, Codec Codec, string Identity, ReadOnlyMemory<byte> Bytes);
    internal sealed record Bank(string Name, IReadOnlyList<AliasList> Aliases,
        IReadOnlyList<Entry> InlineEntries, IReadOnlyDictionary<uint, Sample> InlineSamples,
        ExternalRequest? Streamed, ExternalRequest? Loaded);
    internal sealed record FileBank(string Filename, IReadOnlyList<Entry> Entries,
        IReadOnlyDictionary<uint, Sample> Samples, IReadOnlyList<string> Dependencies,
        ReadOnlyMemory<byte> LinkChecksum, bool LinkAuthenticated);

    internal static uint FrameRate(byte index) => index switch
    { 0=>8000,1=>12000,2=>16000,3=>24000,4=>32000,5=>44100,6=>48000,7=>96000,8=>192000,_=>0 };
    static Entry ReadEntry(ReadOnlySpan<byte> p) => new(U32(p,0),U32(p,4),U32(p,8),U32(p,12),p[16],p[17],p[18],p[19]);
    static uint U32(ReadOnlySpan<byte> p,int i) => BinaryPrimitives.ReadUInt32LittleEndian(p.Slice(i,4));
    static ulong U64(ReadOnlySpan<byte> p,int i) => BinaryPrimitives.ReadUInt64LittleEndian(p.Slice(i,8));
    static string String(XMemory memory,uint pointer) => pointer==0 ? "" : memory.CString(pointer);
    static IReadOnlyDictionary<uint,T> Owned<T>(Dictionary<uint,T> values) => new System.Collections.ObjectModel.ReadOnlyDictionary<uint,T>(values);
    static void Range(ulong offset,ulong size,ulong total)
    {
        if (offset>total || size>total-offset) throw new InvalidDataException("T6 sound bank range exceeds captured storage.");
    }
    static void CheckLimits(Limits limits)
    {
        if(limits.Aliases<0 || limits.Variants<0 || limits.Entries<0 || limits.PayloadBytes<0 || limits.FileBytes<2048)
            throw new ArgumentOutOfRangeException(nameof(limits));
    }

    internal static ExternalRequest? Request(XMemory memory,uint runtime,bool streamed,bool useDevDirectory=false)
    {
        uint zp=memory.U32(runtime),lp=memory.U32(runtime+4);
        if(zp==0 && lp==0) return null; // Source linker explicitly declined this bank.
        if(useDevDirectory) throw new NotSupportedException("T6 developer bank paths require the actual FS_GetFileOsPath owner.");
        string zone=String(memory,zp),language=String(memory,lp);
        static bool Leaf(string value) => value.Length>0 && value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
        if(!Leaf(zone) || !Leaf(language)) throw new InvalidDataException("T6 sound bank zone/language must be captured filename components.");
        string file=$"{zone}.{language}.{(streamed?"sabs":"sabl")}";
        return new(file,streamed,memory.Span(checked(runtime+L.SndRuntimeAssetBank.linkTimeChecksum),16).ToArray());
    }

    // The caller supplies selected asset IDs; unselected inline payloads are not
    // borrowed or retained through zone addresses. Missing resident entries stay
    // absent and require the real external-bank load path, never a guessed file.
    internal static Bank Capture(XMemory memory,uint header,IReadOnlySet<uint> selected,Limits? limits=null)
    {
        limits??=new(); CheckLimits(limits);
        uint count=memory.U32(header+L.SndBank.aliasCount),lists=memory.U32(header+L.SndBank.alias);
        if(count>limits.Aliases) throw new InvalidDataException("T6 sound alias capture exceeds its budget.");
        var aliases=new List<AliasList>((int)count); int totalVariants=0;
        for(uint i=0;i<count;++i)
        {
            uint p=checked(lists+i*L.SndAliasList.Size);
            int variants=memory.I32(p+L.SndAliasList.count); uint head=memory.U32(p+L.SndAliasList.head);
            if(variants<0 || variants>limits.Variants-totalVariants) throw new InvalidDataException("T6 sound variants exceed their capture budget.");
            totalVariants+=variants; var rows=new List<Alias>(variants);
            for(uint j=0;j<variants;++j)
            {
                uint a=checked(head+j*L.SndAlias.Size);
                // Name pointers are replaced by owned strings; tail+52 is only numeric data.
                rows.Add(new(String(memory,memory.U32(a)),memory.U32(a+4),String(memory,memory.U32(a+8)),
                    String(memory,memory.U32(a+12)),memory.U32(a+16),String(memory,memory.U32(a+20)),
                    memory.U32(a+24),memory.U32(a+28),memory.U32(a+32),memory.U32(a+36),memory.U32(a+40),
                    memory.U32(a+44),memory.U32(a+48),memory.Span(a+52,44).ToArray()));
            }
            aliases.Add(new(String(memory,memory.U32(p)),memory.U32(p+4),memory.I32(p+16),rows.AsReadOnly()) { SourceAddress=p });
        }
        uint loaded=checked(header+L.SndBank.loadedAssets),entries=memory.U32(loaded+L.SndLoadedAssets.entries);
        uint entryCount=memory.U32(loaded+L.SndLoadedAssets.entryCount),data=memory.U32(loaded+L.SndLoadedAssets.data);
        uint dataSize=memory.U32(loaded+L.SndLoadedAssets.dataSize);
        if(entryCount>limits.Entries) throw new InvalidDataException("T6 inline sound TOC exceeds its budget.");
        var toc=new List<Entry>((int)entryCount); var samples=new Dictionary<uint,Sample>(); long retained=0;
        for(uint i=0;i<entryCount;++i)
        {
            var entry=ReadEntry(memory.Span(checked(entries+i*L.SndAssetBankEntry.Size),L.SndAssetBankEntry.Size)); toc.Add(entry);
            if(entry.Offset==uint.MaxValue) continue;
            Range(entry.Offset,entry.Size,dataSize);
            if(!selected.Contains(entry.Id)) continue;
            if(entry.Size>limits.PayloadBytes-retained) throw new InvalidDataException("T6 inline sound payload exceeds its capture budget.");
            byte[] bytes=memory.Span(checked(data+entry.Offset),checked((int)entry.Size)).ToArray(); retained+=bytes.Length;
            AddSample(samples,entry,bytes,$"{String(memory,memory.U32(header))}:inline:{entry.Id:x8}");
        }
        toc.Sort((a,b)=>a.Id.CompareTo(b.Id));
        return new(String(memory,memory.U32(header)),aliases.AsReadOnly(),toc.AsReadOnly(),Owned(samples),
            Request(memory,checked(header+L.SndBank.streamAssetBank),true),
            Request(memory,checked(header+L.SndBank.loadAssetBank),false));
    }

    // Original client0061bae0 policy. Complete captured-range/dependency/checksum
    // validation below adds bounded importer requirements beyond this native check.
    internal static bool HeaderValid(ReadOnlySpan<byte> h,ulong size,ReadOnlySpan<byte> link)
    {
        if(h.Length<72 || U32(h,0)!=0x23585532 || U32(h,4)!=14 || U32(h,8)!=20) return false;
        if(size!=0)
        {
            if(U64(h,32)!=size) return false;
            if(U32(h,20)!=0 && (U64(h,40)==0 || unchecked((long)U64(h,40))>unchecked((long)size))) return false;
            if(unchecked((long)U64(h,48))>unchecked((long)size)) return false;
        }
        return link.IsEmpty || link.Length==16 && h.Slice(56,16).SequenceEqual(link);
    }

    // Source SND_BuildOsPath non-developer lane is installRoot/sound/filename.
    // Request carries the actual zone/language linker checksum, rather than
    // searching other banks when a requested file or sample is unavailable.
    internal static FileBank CaptureExternal(XAssetDatabase database,ExternalRequest request,
        IReadOnlySet<uint> selected,Limits? limits=null)
    {
        if(request.LinkChecksum.Length!=16 || request.Filename.Length==0 ||
            request.Filename.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-' and not '.') ||
            !request.Filename.EndsWith(request.Streamed?".sabs":".sabl",StringComparison.Ordinal))
            throw new InvalidDataException("T6 external bank request does not own a source filename/link checksum.");
        using var source=File.OpenRead(Path.Combine(database.InstallRoot,"sound",request.Filename));
        return CaptureFile(source,request.Filename,request.LinkChecksum.Span,selected,limits);
    }

    internal static FileBank CaptureFile(Stream source,string filename,ReadOnlySpan<byte> expectedLink,
        IReadOnlySet<uint> selected,Limits? limits=null)
    {
        limits??=new(); CheckLimits(limits);
        if(!source.CanRead || !source.CanSeek) throw new NotSupportedException("T6 bank capture requires an owned seekable file snapshot.");
        long old=source.Position;
        try
        {
            if(source.Length<2048 || source.Length>limits.FileBytes) throw new InvalidDataException("T6 bank file exceeds its captured byte budget.");
            byte[] Read(ulong offset,int count)
            { Range(offset,(ulong)count,(ulong)source.Length); source.Position=checked((long)offset); byte[] b=new byte[count]; source.ReadExactly(b); return b; }
            byte[] h=Read(0,2048);
            if(!HeaderValid(h,(ulong)source.Length,expectedLink)) throw new InvalidDataException("T6 bank header/link checksum does not match its source owner.");
            uint count=U32(h,20),dependencyCount=U32(h,24);
            if(count>limits.Entries || U32(h,12)!=16 || U32(h,16)!=64 || dependencyCount>8)
                throw new InvalidDataException("T6 bank table/checksum/dependency schema exceeds its contract.");
            if(count!=0 && (U64(h,40)<2048 || U64(h,48)<2048))
                throw new InvalidDataException("T6 bank TOC/checksum storage overlaps its header.");
            byte[] toc=Read(U64(h,40),checked((int)count*20)),checksums=Read(U64(h,48),checked((int)count*16));
            var dependencies=new List<string>((int)dependencyCount);
            for(int i=0;i<dependencyCount;++i)
            {
                var name=h.AsSpan(72+i*64,64); int end=name.IndexOf((byte)0);
                if(end<0) throw new InvalidDataException("T6 bank dependency is not terminated within its slot.");
                dependencies.Add(Encoding.Latin1.GetString(name[..end]));
            }
            var entries=new List<Entry>((int)count); var samples=new Dictionary<uint,Sample>(); long retained=0;
            var ids=new HashSet<uint>();
            for(int i=0;i<count;++i)
            {
                Entry entry=ReadEntry(toc.AsSpan(i*20,20));
                Range(entry.Offset,entry.Size,(ulong)source.Length);
                if(entry.Offset<2048 || entry.Size==0 || !ids.Add(entry.Id)) throw new InvalidDataException("T6 external TOC has an invalid or ambiguous asset entry.");
                entries.Add(entry);
                if(!selected.Contains(entry.Id)) continue;
                if(entry.Size>limits.PayloadBytes-retained) throw new InvalidDataException("T6 bank selected payload exceeds its capture budget.");
                byte[] bytes=Read(entry.Offset,checked((int)entry.Size)); retained+=bytes.Length;
                // Checksum association belongs to disk order, before source qsort.
                if(!MD5.HashData(bytes).AsSpan().SequenceEqual(checksums.AsSpan(i*16,16)))
                    throw new InvalidDataException("T6 bank sample checksum does not match its captured payload.");
                AddSample(samples,entry,bytes,$"{filename}:{entry.Id:x8}");
            }
            entries.Sort((a,b)=>a.Id.CompareTo(b.Id));
            return new(filename,entries.AsReadOnly(),Owned(samples),dependencies.AsReadOnly(),h.AsMemory(56,16).ToArray(),!expectedLink.IsEmpty);
        }
        finally { source.Position=old; }
    }

    static void AddSample(Dictionary<uint,Sample> samples,Entry entry,byte[] bytes,string identity)
    {
        Codec codec=ValidatePayload(entry,bytes);
        if(!samples.TryAdd(entry.Id,new(entry,codec,identity,bytes))) throw new InvalidDataException("T6 captured sample ID is ambiguous within its bank.");
    }
    internal static Codec ValidatePayload(Entry entry,ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length!=entry.Size || entry.Rate==0 || entry.Channels==0 || entry.Frames==0)
            throw new InvalidDataException("T6 sound sample metadata does not own complete frames.");
        if(entry.Format==0)
        {
            if((ulong)entry.Frames*entry.Channels*2!=(ulong)bytes.Length) throw new InvalidDataException("T6 raw PCM16 frame count does not match its payload.");
            return Codec.Pcm16;
        }
        if(entry.Format!=8) return Codec.Unsupported;
        if(bytes.Length<42 || !bytes[..4].SequenceEqual("fLaC"u8) || (bytes[4]&127)!=0 || bytes[5]!=0 || bytes[6]!=0 || bytes[7]!=34)
            throw new InvalidDataException("T6 FLAC sample lacks its complete first STREAMINFO.");
        ulong packed=BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(18,8));
        uint rate=(uint)(packed>>44),channels=(uint)(packed>>41&7)+1,bits=(uint)(packed>>36&31)+1;
        ulong frames=packed&0xfffffffffUL;
        if(rate!=entry.Rate || channels!=entry.Channels || frames!=entry.Frames)
            throw new InvalidDataException("T6 FLAC STREAMINFO disagrees with its authored bank entry.");
        // Native006ec198 takes the low16 of each decoded int32. Generic s16
        // normalization of wider FLAC is different, so it remains explicit.
        if(bits!=16) return Codec.Unsupported;
        int offset=4;
        while(true)
        {
            if(offset>bytes.Length-4) throw new InvalidDataException("T6 FLAC metadata chain is truncated.");
            int length=bytes[offset+1]<<16 | bytes[offset+2]<<8 | bytes[offset+3]; bool last=(bytes[offset]&128)!=0;
            if(length>bytes.Length-offset-4) throw new InvalidDataException("T6 FLAC metadata block exceeds payload.");
            offset+=4+length;
            if(last) break;
        }
        if(offset>=bytes.Length) throw new InvalidDataException("T6 FLAC sample has no encoded audio frames.");
        return Codec.Flac16; // Decode/CRC/frame-output validation belongs to real codec admission.
    }
}
