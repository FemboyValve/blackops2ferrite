using System.Buffers.Binary;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static XAssetDatabase.ClientAssetSnapshot SoundRegistryFixture(uint header,uint id,int state=7)
    {
        var bytes=new byte[0x4000];
        void W(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset,4),value);
        W(0,header+0x2800);W(4,1);W(8,header+0x2000);W(12,header+0x2200);W(4744,(uint)state);
        W(0x2000,header+0x2800);W(0x2004,id);W(0x2008,header+0x2100);W(0x200c,1);
        W(0x2100,header+0x2800);W(0x2104,id);W(0x2118,0x10000);
        W(0x2200,0xffff0000);System.Text.Encoding.Latin1.GetBytes("fixture\0").CopyTo(bytes,0x2800);
        return new(XAssetType.Sound,header,[new(header,bytes)]);
    }
    [HudSuite("authored-sound-bank-lifecycle")]
    static void CheckSoundBankLifecycle(T6HudRig rig)
    {
        var registry=new T6SndBankRegistry();long sequence=0;
        var first=SoundRegistryFixture(0x1000,42);var second=SoundRegistryFixture(0x10000,42);
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.Loaded,1,first));
        var old=registry.Identity(registry.Slots[0]!);
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.Loaded,2,second));
        rig.Check(registry.Alias(42)?.Bank.Header==second.Header,"source alias lookup uses reverse real registration order");
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.Removing,1,first));
        rig.Check(registry.BankCount==1&&registry.Slots[0]?.Header==second.Header&&registry.Slots[1]==null&&!registry.Current(old),
            "source bank retirement compacts slots and invalidates incarnation-qualified ownership");
        var before=registry.Identity(registry.Slots[0]!);
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.SwapBefore,2,second,first));
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.SwapAfter,2,SoundRegistryFixture(second.Header,77),SoundRegistryFixture(first.Header,88)));
        rig.Check(registry.BankCount==1&&registry.Slots[0]?.Header==second.Header&&registry.Alias(77)!=null&&!registry.Current(before),
            "actual header swap keeps registration slot and replaces content incarnation without reappend");
        bool reordered=false;
        try{registry.Consume(new(sequence+2,XAssetDatabase.ClientAssetTransition.Loaded,3,first));}catch(InvalidDataException){reordered=true;}
        rig.Check(reordered&&registry.BankCount==1,"missing source receipt rejects before registration mutation");
        registry.Consume(new(++sequence,XAssetDatabase.ClientAssetTransition.Shutdown,0,null));
        rig.Check(registry.BankCount==0&&registry.Alias(77)==null,"source shutdown retires the registry");

        var admitted=new T6SndBankRegistry();var source=SoundRegistryFixture(0x90000,42);
        admitted.Consume(new(1,XAssetDatabase.ClientAssetTransition.Loaded,1,source));
        var globalsBytes=new byte[68];
        var globalsSnapshot=new XAssetDatabase.ClientAssetSnapshot(XAssetType.SndDriverGlobals,0xa0000,[new(0xa0000,globalsBytes)]);
        admitted.Consume(new(2,XAssetDatabase.ClientAssetTransition.Loaded,1,globalsSnapshot));
        XAssetDatabase.ClientAssetSnapshot Patch(bool malformed)
        {
            byte[] root=new byte[12],words=new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(4),4);
            BinaryPrimitives.WriteUInt32LittleEndian(root.AsSpan(8),0xb1000);
            BinaryPrimitives.WriteUInt32LittleEndian(words.AsSpan(0),malformed?2u:1u);
            BinaryPrimitives.WriteUInt32LittleEndian(words.AsSpan(4),42);
            BinaryPrimitives.WriteUInt32LittleEndian(words.AsSpan(8),0xffff);
            return new(XAssetType.SoundPatch,0xb0000,[new(0xb0000,root),new(0xb1000,words)]);
        }
        long revision=admitted.Revision;var retained=admitted.Slots[0]!;
        byte[] beforeBytes=retained.Memory.Span(retained.Header+0x2100,96).ToArray();
        bool malformedRejected=false;
        try{admitted.Consume(new(3,XAssetDatabase.ClientAssetTransition.Loaded,1,Patch(true)));}
        catch(InvalidDataException){malformedRejected=true;}
        rig.Check(malformedRejected&&admitted.Revision==revision&&admitted.Slots[0]==retained&&
            retained.Memory.Span(retained.Header+0x2100,96).SequenceEqual(beforeBytes),
            "malformed source patch rejects without changing registration, sequence or working bytes");
        admitted.Consume(new(3,XAssetDatabase.ClientAssetTransition.Loaded,1,Patch(false)));
        rig.Check(retained.Memory.U16(retained.Header+0x2100+60)==65535,
            "same receipt sequence remains usable after transactional patch rejection");
        var retainedOwner=admitted.Identity(retained);
        admitted.Consume(new(4,XAssetDatabase.ClientAssetTransition.ContentBefore,1,source));
        admitted.Consume(new(5,XAssetDatabase.ClientAssetTransition.ContentAfter,1,SoundRegistryFixture(source.Header,99)));
        rig.Check(admitted.BankCount==1&&admitted.Slots[0]?.Header==source.Header&&admitted.Alias(99)!=null&&!admitted.Current(retainedOwner),
            "content postimage replaces the existing registration and invalidates its incarnation without reappend");

        foreach(var asset in rig.Game.Database.AssetsOfType(XAssetType.Sound).Take(3))
        {
            var captured=rig.Game.Database.CaptureClientAsset(asset.Type,asset.Header);
            var independent=captured.Materialize();
            string original=independent.CString(independent.U32(asset.Header));
            independent.Span(asset.Header,4).Clear();
            foreach(var segment in captured.Segments)
                if(System.Runtime.InteropServices.MemoryMarshal.TryGetArray(segment.Bytes,out var exposed)&&exposed.Array!=null)
                    exposed.Array.AsSpan().Fill(0xa5);
            var again=captured.Materialize();
            rig.Check(again.CString(again.U32(asset.Header))==original,
                "deep source bank receipt survives consumer-memory mutation and backing-array extraction");
        }
    }
    [HudSuite("authored-sound-bank-patch-kernels")]
    static void CheckSoundBankPatchKernels(T6HudRig rig)
    {
        string? fixture=null;
        for(string? path=AppContext.BaseDirectory;path!=null;path=Path.GetDirectoryName(path))
        {string file=Path.Combine(path,"Tests","LaneHOracle","Data","sound_patch_swap_client.json");if(File.Exists(file)){fixture=file;break;}}
        if(fixture==null)throw new FileNotFoundException("Original client sound patch transactions are unavailable.");
        using var document=JsonDocument.Parse(File.ReadAllText(fixture));var memory=new XMemory();memory.Map(0x1000,0x2000,"original patch comparison");
        foreach(var row in document.RootElement.GetProperty("Writes").EnumerateArray())
        {
            memory.Span(0x1000,0x2000).Fill(0xa5);
            T6SndBankRegistry.PatchValue(memory,0x1000,row.GetProperty("Table").GetInt32(),row.GetProperty("Field").GetInt32(),row.GetProperty("Value").GetUInt32());
            rig.Check(memory.Span(0x1000+row.GetProperty("Offset").GetUInt32(),4).SequenceEqual(Convert.FromHexString(row.GetProperty("After").GetString()!)),
                 $"source patch type {row.GetProperty("Type").GetInt32()} value {row.GetProperty("Value").GetUInt32():X8} stores equal complete original client bytes");
        }
    }
}
