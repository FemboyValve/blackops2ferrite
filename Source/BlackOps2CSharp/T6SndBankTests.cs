using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-bank-capture")]
    static void CheckAuthoredSoundBankCapture(T6HudRig rig)
    {
        static void W32(byte[] b,int p,uint v)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(p,4),v);
        static void W64(byte[] b,int p,ulong v)=>BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(p,8),v);
        byte[] link=Enumerable.Range(0,16).Select(v=>(byte)v).ToArray();
        byte[] Fixture()
        {
            byte[] b=new byte[8192]; W32(b,0,0x23585532);W32(b,4,14);W32(b,8,20);W32(b,12,16);W32(b,16,64);
            W32(b,20,2);W32(b,24,1);W64(b,32,(ulong)b.Length);W64(b,40,4096);W64(b,48,6144);
            link.CopyTo(b,56);Encoding.Latin1.GetBytes("fixture.all.sabl\0").CopyTo(b,72);
            new byte[]{100,0,156,255,200,0,56,255}.CopyTo(b,2048);
            new byte[]{1,0,2,0}.CopyTo(b,2056);
            // Actual disk TOCs can be unsorted; checksums track this original order.
            W32(b,4096,9);W32(b,4100,8);W32(b,4104,2048);W32(b,4108,2);b[4112]=6;b[4113]=2;
            W32(b,4116,3);W32(b,4120,4);W32(b,4124,2056);W32(b,4128,2);b[4132]=6;b[4133]=1;
            MD5.HashData(b.AsSpan(2048,8)).CopyTo(b,6144);MD5.HashData(b.AsSpan(2056,4)).CopyTo(b,6160);
            return b;
        }
        byte[] fixture=Fixture();
        using(var input=new MemoryStream(fixture))
        {
            input.Position=17;
            var snapshot=T6SndBank.CaptureFile(input,"fixture.all.sabl",link,new HashSet<uint>{3,9});
            rig.Check(input.Position==17 && snapshot.LinkAuthenticated && snapshot.Entries[0].Id==3 &&
                snapshot.Samples[9].Codec==T6SndBank.Codec.Pcm16 && snapshot.Samples[9].Entry.Channels==2,
                "owned bank snapshot preserves caller position, link checksum and source-sorted TOC");
            rig.Check(snapshot.Samples[3].Bytes.Span.SequenceEqual(new byte[]{1,0,2,0}),
                "unsorted original disk checksum association survives source TOC sorting");
            Array.Clear(fixture);
            rig.Check(snapshot.Samples[3].Bytes.Span.SequenceEqual(new byte[]{1,0,2,0}) &&
                snapshot.Dependencies[0]=="fixture.all.sabl",
                "captured payload/dependencies survive backing-provider mutation");
        }
        foreach(var c in new (int Offset,uint Value,bool Result)[]
        {
            (0,0,false),(0,0xdeadbeef,false),(4,13,false),(8,19,false),(32,8191,false),
            (40,0,false),(40,8193,false),(48,8193,false),(40,8192,true)
        })
        {
            byte[] header=Fixture();W32(header,c.Offset,c.Value);
            rig.Check(T6SndBank.HeaderValid(header,8192,link)==c.Result,
                "original0061bae0 native scalar header admission fixture");
        }
        byte[] wrongLink=link.ToArray();wrongLink[0]=255;
        rig.Check(!T6SndBank.HeaderValid(Fixture(),8192,wrongLink) && T6SndBank.HeaderValid(Fixture(),8192,[]),
            "original0061bae0 exact optional16-byte link checksum policy");
        void Reject(Action<byte[]> mutate,string reason,T6SndBank.Limits? limits=null)
        {
            byte[] bad=Fixture();mutate(bad);bool rejected=false;
            try{using var stream=new MemoryStream(bad);T6SndBank.CaptureFile(stream,"fixture.all.sabl",link,new HashSet<uint>{3,9},limits);}
            catch(InvalidDataException){rejected=true;}
            rig.Check(rejected,reason);
        }
        Reject(b=>W64(b,40,8192),"whole TOC range rejects native header's accepted EOF offset");
        Reject(b=>W64(b,40,ulong.MaxValue),"negative native offset cannot bypass captured unsigned range ownership");
        Reject(b=>W32(b,20,uint.MaxValue),"TOC count is bounded before multiplication/allocation");
        Reject(b=>W64(b,48,8192),"full checksum table range is captured, not just its starting offset");
        Reject(b=>W32(b,4104,8190),"payload offset plus size cannot exceed file snapshot");
        Reject(b=>W32(b,4116,9),"duplicate asset IDs cannot create ambiguous source sample ownership");
        Reject(b=>b[2048]^=1,"encoded sample MD5 rejects corrupted payload");
        Reject(b=>W32(b,4108,3),"PCM16 authored frames must match channel-interleaved payload");
        Reject(b=>b[4113]=0,"zero channel count cannot enter native PCM division");
        Reject(_=>{},"selected retained sample bytes honor explicit budget",new(PayloadBytes:4));
        byte[] flac=new byte[44];"fLaC"u8.CopyTo(flac);flac[4]=128;flac[7]=34;flac[42]=255;flac[43]=248;
        ulong info=(48000UL<<44)|(15UL<<36)|1;
        BinaryPrimitives.WriteUInt64BigEndian(flac.AsSpan(18,8),info);
        var flacEntry=new T6SndBank.Entry(1,44,0,1,6,1,0,8);
        rig.Check(T6SndBank.ValidatePayload(flacEntry,flac)==T6SndBank.Codec.Flac16,
            "FLAC metadata capture admits native16-bit rate/channel/frame agreement without claiming decode");
        BinaryPrimitives.WriteUInt64BigEndian(flac.AsSpan(18,8),(48000UL<<44)|(23UL<<36)|1);
        rig.Check(T6SndBank.ValidatePayload(flacEntry,flac)==T6SndBank.Codec.Unsupported,
            "original low16 FLAC cast cannot be replaced by wider generic normalized decode");

        // Captured alias pointers/initial sequence/numeric parameters and resident
        // PCM survive actual XMemory provider unmap.
        var memory=new XMemory();memory.Map(0x1000,0x8000,"sound fixture");
        uint bank=0x1000,list=0x3000,alias=0x3100,entry=0x3200,data=0x3300;
        void Text(uint p,string value)=>Encoding.Latin1.GetBytes(value+'\0').CopyTo(memory.Span(p,value.Length+1));
        Text(0x4000,"bank");Text(0x4100,"fx_alias");Text(0x4200,"bank_zone");Text(0x4300,"all");
        memory.W32(bank,0x4000);memory.W32(bank+4,1);memory.W32(bank+8,list);
        memory.W32(list,0x4100);memory.W32(list+4,123);memory.W32(list+8,alias);memory.W32(list+12,1);memory.W32(list+16,7);
        memory.W32(alias,0x4100);memory.W32(alias+4,123);memory.W32(alias+16,9);memory.W32(alias+24,0x10000);
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(alias+60,2),30000);
        uint loaded=bank+L.SndBank.loadedAssets;
        memory.W32(loaded+12,1);memory.W32(loaded+16,entry);memory.W32(loaded+20,8);memory.W32(loaded+24,data);
        Fixture().AsSpan(4096,20).CopyTo(memory.Span(entry,20));memory.W32(entry+8,0);
        new byte[]{100,0,156,255,200,0,56,255}.CopyTo(memory.Span(data,8));
        uint runtime=bank+L.SndBank.loadAssetBank;memory.W32(runtime,0x4200);memory.W32(runtime+4,0x4300);
        link.CopyTo(memory.Span(runtime+L.SndRuntimeAssetBank.linkTimeChecksum,16));
        var owned=T6SndBank.Capture(memory,bank,new HashSet<uint>{9});
        memory.W32(entry+8,uint.MaxValue);
        var unavailable=T6SndBank.Capture(memory,bank,new HashSet<uint>{9});
        rig.Check(unavailable.InlineSamples.Count==0 && unavailable.InlineEntries[0].Offset==uint.MaxValue,
            "source unavailable resident entry remains absent rather than reading or inventing a sample");
        bool devRejected=false;
        try{T6SndBank.Request(memory,runtime,false,true);}catch(NotSupportedException){devRejected=true;}
        rig.Check(devRejected,"developer bank path requires actual filesystem owner instead of guessed retail fallback");
        memory.Unmap(0x1000);
        rig.Check(owned.Aliases[0].Name=="fx_alias" && owned.Aliases[0].InitialSequence==7 && owned.Aliases[0].SourceAddress==list &&
            owned.Aliases[0].Variants[0].AssetType==2 && owned.InlineSamples[9].Bytes.Length==8 &&
            owned.Loaded!.Filename=="bank_zone.all.sabl" && owned.Streamed is null,
            "actual bank capture survives zone retirement and preserves explicit linker/external filename ownership");

        foreach(var asset in rig.Game.Database.AssetsOfType(XAssetType.Sound))
        {
            var actual=T6SndBank.Capture(rig.Game.Database.Memory,asset.Header,new HashSet<uint>());
            rig.Check(actual.Name.Length!=0 && actual.Aliases.All(a=>a.Variants.All(v=>v.Parameters.Length==44)),
                "actual loaded sound bank owns complete alias metadata");
            if(actual.Name=="mpl_raid.all")
                foreach(var request in new[]{actual.Loaded,actual.Streamed})
                {
                    if(request is null) throw new InvalidDataException("Actual Raid sound bank linker owner is absent.");
                    var linked=T6SndBank.CaptureExternal(rig.Game.Database,request,new HashSet<uint>());
                    rig.Check(linked.LinkAuthenticated && linked.LinkChecksum.Span.SequenceEqual(request.LinkChecksum.Span),
                        "actual zone-owned Raid bank link checksum authenticates installed bank independently of its own header");
                }
            Console.WriteLine($"SOUND_BANK_CAPTURE {actual.Name} aliases={actual.Aliases.Count} inline={actual.InlineEntries.Count} loaded={actual.Loaded?.Filename??"linker-disabled"} streamed={actual.Streamed?.Filename??"linker-disabled"}");
        }
        foreach(string filename in new[]{"mpl_raid.all.sabl","mpl_raid.all.sabs"})
        {
            using var stream=File.OpenRead(Path.Combine(rig.Game.Database.InstallRoot,"sound",filename));
            byte[] h=new byte[2048];stream.ReadExactly(h);uint count=BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(20,4));
            ulong tocOffset=BinaryPrimitives.ReadUInt64LittleEndian(h.AsSpan(40,8));stream.Position=(long)tocOffset;
            var ids=new HashSet<uint>();byte[] toc=new byte[checked((int)count*20)];stream.ReadExactly(toc);
            for(int i=0;i<count;++i)ids.Add(BinaryPrimitives.ReadUInt32LittleEndian(toc.AsSpan(i*20,4)));
            // No link owner is invented for this standalone installed-file census.
            var actual=T6SndBank.CaptureFile(stream,filename,[],ids);
            rig.Check(!actual.LinkAuthenticated && actual.Samples.Count==count && actual.Samples.Values.All(s=>
                s.Codec==(filename.EndsWith("sabl")?T6SndBank.Codec.Pcm16:T6SndBank.Codec.Flac16)),
                "actual installed Raid sample payload checksums and native codec metadata capture");
            var request=new T6SndBank.ExternalRequest(filename,filename.EndsWith("sabs"),actual.LinkChecksum);
            var linked=T6SndBank.CaptureExternal(rig.Game.Database,request,ids);
            rig.Check(linked.LinkAuthenticated && linked.Samples.Count==actual.Samples.Count,
                "external source-request path opens exact bank and authenticates supplied owned checksum");
        }
    }
}
