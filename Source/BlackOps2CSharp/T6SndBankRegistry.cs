using T6.Content.Loader;
using System.Buffers.Binary;

namespace T6.Game;

// Consumes real loader receipts. No enumeration of final database assets and no
// promotion to READY based on installed file availability.
internal sealed class T6SndBankRegistry
{
    internal sealed class Asset(XAssetDatabase.ClientAssetSnapshot snapshot,long incarnation)
    {
        internal readonly uint Header=snapshot.Header;
        internal readonly long Incarnation=incarnation;
        internal readonly XAssetType Type=snapshot.Type;
        internal XMemory Memory=snapshot.Materialize();
        internal int SourceState=>Type==XAssetType.Sound?Memory.I32(Header+4744):0;
    }
    internal readonly record struct Handle(long Owner,long Incarnation,uint Header);
    static long nextOwner;readonly long owner=Interlocked.Increment(ref nextOwner);
    readonly Asset?[] banks=new Asset?[32],patches=new Asset?[8];
    Asset? globals;int bankCount,patchCount;long sequence,incarnation,revision;
    bool retired;
    internal int BankCount=>bankCount;
    internal Asset? Globals=>globals;
    internal bool Retired=>retired;
    internal Asset? Get(Handle handle)=>Current(handle)?banks.First(a=>a!=null&&Identity(a)==handle):null;
    internal long Revision=>revision;
    internal long LastSequence=>sequence;
    internal IReadOnlyList<Asset?> Slots=>Array.AsReadOnly(banks.ToArray());
    internal Handle Identity(Asset asset)=>new(owner,asset.Incarnation,asset.Header);
    internal bool Current(Handle handle)=>!retired&&handle.Owner==owner&&banks.Any(a=>a!=null&&a.Header==handle.Header&&a.Incarnation==handle.Incarnation);
    static int Find(Asset?[] slots,uint header)=>Array.FindIndex(slots,a=>a?.Header==header);
    static void Compact(Asset?[] slots,int at)
    {for(int i=at;i<slots.Length-1;++i)slots[i]=slots[i+1];slots[^1]=null;}
    sealed record Store(XMemory Memory,uint Address,byte[] Bytes);
    List<Store>? stores;
    internal void Consume(XAssetDatabase.ClientAssetReceipt receipt)
    {
        if(stores!=null)throw new InvalidOperationException("Source registry consume is not reentrant.");
        var oldBanks=banks.ToArray();var oldPatches=patches.ToArray();var oldGlobals=globals;
        int oldBankCount=bankCount,oldPatchCount=patchCount;
        long oldSequence=sequence,oldIncarnation=incarnation,oldRevision=revision;bool oldRetired=retired;
        stores=[];
        try
        {
            ConsumeCore(receipt);
            // All source patch ranges and arithmetic are admitted before any
            // working-memory store. Subsequent patches read this pending overlay.
            foreach(var store in stores)store.Bytes.CopyTo(store.Memory.Span(store.Address,store.Bytes.Length));
        }
        catch
        {
            oldBanks.CopyTo(banks,0);oldPatches.CopyTo(patches,0);globals=oldGlobals;
            bankCount=oldBankCount;patchCount=oldPatchCount;sequence=oldSequence;
            incarnation=oldIncarnation;revision=oldRevision;retired=oldRetired;
            throw;
        }
        finally{stores=null;}
    }
    void ConsumeCore(XAssetDatabase.ClientAssetReceipt receipt)
    {
        if(retired)throw new InvalidOperationException("Source bank registry is retired.");
        if(receipt.Sequence!=sequence+1)throw new InvalidDataException("Source sound receipts are missing or reordered.");
        var s=receipt.Asset;
        switch(receipt.Transition)
        {
            case XAssetDatabase.ClientAssetTransition.Loaded:
                if(s==null)throw new InvalidDataException("Source load receipt lacks owned metadata.");
                if(s.Type is not (XAssetType.Sound or XAssetType.SoundPatch or XAssetType.SndDriverGlobals))
                    throw new InvalidDataException("Source registry accepts only sound-bank metadata receipts.");
                var asset=new Asset(s,checked(++incarnation));
                if(s.Type==XAssetType.SoundPatch)ValidatePatch(asset);
                if(s.Type==XAssetType.Sound)
                {if(bankCount==32)throw new InvalidDataException("Source bank registration exceeds 32 slots.");banks[bankCount]=asset;ApplyPatches();++bankCount;}
                else if(s.Type==XAssetType.SoundPatch)
                {if(patchCount==8)throw new InvalidDataException("Source sound patches exceed eight slots.");patches[patchCount++]=asset;if(globals!=null)ApplyPatch(asset);}
                else if(s.Type==XAssetType.SndDriverGlobals){globals=asset;ApplyPatches();}
                break;
            case XAssetDatabase.ClientAssetTransition.Removing:
                if(s==null)throw new InvalidDataException("Source remove receipt lacks identity.");
                if(s.Type==XAssetType.Sound){int at=Find(banks,s.Header);if(at>=0){Compact(banks,at);--bankCount;}}
                else if(s.Type==XAssetType.SoundPatch){int at=Find(patches,s.Header);if(at>=0){Compact(patches,at);--patchCount;}}
                else if(s.Type==XAssetType.SndDriverGlobals)globals=null;
                break;
            case XAssetDatabase.ClientAssetTransition.SwapBefore:
            case XAssetDatabase.ClientAssetTransition.ContentBefore:break;
            case XAssetDatabase.ClientAssetTransition.ContentAfter:
                if(s==null)throw new InvalidDataException("Source content replacement lacks its owned postimage.");
                Replace(s);if(receipt.Other!=null)Replace(receipt.Other);break;
            case XAssetDatabase.ClientAssetTransition.SwapAfter:
                if(s==null||receipt.Other==null)throw new InvalidDataException("Source swap needs both deep snapshots.");
                Replace(s);Replace(receipt.Other);break;
            case XAssetDatabase.ClientAssetTransition.Shutdown:
                Array.Clear(banks);Array.Clear(patches);globals=null;bankCount=patchCount=0;retired=true;break;
            default:throw new InvalidDataException("Unknown source client asset transition.");
        }
        sequence=receipt.Sequence;++revision;
    }
    void Replace(XAssetDatabase.ClientAssetSnapshot s)
    {
        var slots=s.Type==XAssetType.Sound?banks:s.Type==XAssetType.SoundPatch?patches:null;
        if(slots!=null){for(int at=0;at<slots.Length;++at)if(slots[at]?.Header==s.Header)slots[at]=new(s,checked(++incarnation));}
        else if(globals?.Header==s.Header)globals=new(s,checked(++incarnation));
        // Original dynamic-clone handlers are null: no source unload/reappend
        // or patch replay is introduced merely because the headers swapped.
    }
    internal (Asset Bank,uint List)? Alias(uint id)
    {
        for(int b=bankCount-1;b>=0;--b)
        {
            var a=banks[b];if(a==null)continue;uint root=a.Header;int count=a.Memory.I32(root+4);uint lists=a.Memory.U32(root+8);
            if(count==0)continue;
            uint indices=a.Memory.U32(root+12),bucket=id/(uint)count;
            bucket=id-bucket*(uint)count;
            int traversed=0;
            while(bucket!=0xffff)
            {
                if(bucket>=(uint)count||++traversed>count)throw new InvalidDataException("Source alias hash chain exceeds owned index storage.");
                var index=a.Memory.Span(checked(indices+bucket*4),4);
                uint slot=BinaryPrimitives.ReadUInt16LittleEndian(index);
                if(slot>=(uint)count)throw new InvalidDataException("Source alias index exceeds owned list storage.");
                uint list=checked(lists+slot*20);
                if(a.Memory.U32(list+4)==id)
                {
                    uint head=a.Memory.U32(list+8);
                    if(a.SourceState==7||(a.Memory.U32(head+24)&0x18000)==0x10000)return(a,list);
                    break;
                }
                bucket=BinaryPrimitives.ReadUInt16LittleEndian(index[2..]);
            }
        }
        return null;
    }
    // ===== SND_GetDuckById (server 007c6490, snd_bank.cpp 968) =====
    // Banks newest first (g_sb.banks[bankCount - 1] down), every registered bank whatever its load state; the first
    // SndDuck row (stride 0x4c) whose id matches. Returns the bank and the row address.
    internal (Asset Bank,uint Duck)? Duck(uint id)
    {
        for(int b=bankCount-1;b>=0;--b)
        {
            var a=banks[b];if(a==null)continue;
            uint count=a.Memory.U32(a.Header+L.SndBank.duckCount),rows=a.Memory.U32(a.Header+L.SndBank.ducks);
            if(count==0||rows==0)continue;
            for(uint i=0;i<count;++i)
            {
                uint row=checked(rows+i*(uint)L.SndDuck.Size);
                if(a.Memory.U32(row+L.SndDuck.id)==id)return(a,row);
            }
        }
        return null;
    }
    // ===== SND_GetRadverb (server 007c63e0, snd_bank.cpp 1081) =====
    // Banks newest first, every registered bank; the first SndRadverb row (stride 100) whose id matches. The default-row
    // fallback is the caller's (T6SndDatabaseSession.ResolveRadverb).
    internal (Asset Bank,uint Radverb)? Radverb(uint id)
    {
        for(int b=bankCount-1;b>=0;--b)
        {
            var a=banks[b];if(a==null)continue;
            uint count=a.Memory.U32(a.Header+L.SndBank.radverbCount),rows=a.Memory.U32(a.Header+L.SndBank.radverbs);
            if(count==0||rows==0)continue;
            for(uint i=0;i<count;++i)
            {
                uint row=checked(rows+i*(uint)L.SndRadverb.Size);
                if(a.Memory.U32(row+L.SndRadverb.id)==id)return(a,row);
            }
        }
        return null;
    }
    internal bool BankIncarnationLive(long incarnation)
    {
        for(int b=0;b<banks.Length;++b)if(banks[b]?.Incarnation==incarnation)return true;
        return false;
    }
    readonly record struct Field(int Offset,int Type,float Min,float Max);
    // Actual client metadata at00d71398/counts00d713f8, exported by original
    // sound_patch_swap oracle. No prototype field schema is substituted.
    static readonly Field[][] Fields=
    [
        [new(60,5,0.0f,100.0f),new(62,5,0.0f,100.0f),new(64,7,-2400.0f,1200.0f),new(66,7,-2400.0f,1200.0f),new(68,16,0.0f,131070.0f),new(70,16,0.0f,131070.0f),new(72,16,0.0f,131070.0f),new(88,15,0.0f,1.0f),new(74,16,0.0f,131070.0f),new(76,16,0.0f,131070.0f),new(78,5,0.0f,100.0f),new(58,5,0.0f,100.0f),new(56,5,0.0f,100.0f),new(54,14,0.0f,65535.0f),new(86,15,0.0f,1.0f),new(87,15,0.0f,1.0f),new(89,15,0.0f,1.0f),new(52,14,0.0f,65535.0f),new(32,8,0.0f,0.0f),new(90,11,0.0f,128.0f),new(91,11,0.0f,128.0f),new(93,11,0.0f,128.0f),new(94,11,0.0f,128.0f),new(28,9,6.0f,14.0f),new(28,9,6.0f,2.0f),new(28,9,6.0f,20.0f),new(28,9,6.0f,8.0f),new(92,12,0.0f,0.0f),new(95,12,0.0f,0.0f),new(36,8,0.0f,0.0f),new(40,8,0.0f,0.0f),new(80,13,0.0f,32767.0f),new(82,13,0.0f,32767.0f),new(44,8,0.0f,0.0f),new(84,13,-100.0f,100.0f),new(48,8,0.0f,0.0f),new(24,9,2.0f,25.0f),new(24,9,2.0f,27.0f),new(24,10,3.0f,29.0f),new(24,9,3.0f,22.0f),new(24,9,2.0f,15.0f),new(24,9,5.0f,17.0f),new(24,9,1.0f,2.0f),new(24,9,1.0f,3.0f),new(24,9,1.0f,4.0f),new(24,9,1.0f,0.0f),new(24,9,1.0f,1.0f),new(24,9,1.0f,6.0f),new(24,9,1.0f,8.0f),new(24,9,1.0f,5.0f),new(24,9,1.0f,7.0f),new(24,9,4.0f,11.0f),new(24,9,1.0f,9.0f),new(24,9,1.0f,10.0f),new(28,9,1.0f,0.0f),new(28,9,1.0f,27.0f)],
        [new(0,0,0.0f,0.0f),new(64,8,0.0f,0.0f),new(76,5,0.0f,100.0f),new(78,5,0.0f,100.0f),new(72,3,0.0f,0.0f),new(32,0,0.0f,0.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,1,0.0f,1.0f),new(40,6,0.0f,100.0f),new(44,1,0.0f,1.0f),new(48,6,0.0f,100.0f),new(52,1,0.0f,1.0f),new(56,6,0.0f,100.0f),new(60,1,0.0f,1.0f),new(64,6,0.0f,100.0f),new(68,1,0.0f,1.0f),new(72,6,0.0f,100.0f),new(76,1,0.0f,1.0f),new(80,6,0.0f,100.0f),new(84,1,0.0f,1.0f),new(88,6,0.0f,100.0f),new(92,1,0.0f,1.0f),new(96,6,0.0f,100.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,6,0.0f,100.0f),new(40,6,0.0f,100.0f),new(44,6,0.0f,100.0f),new(48,6,0.0f,100.0f),new(52,6,0.0f,100.0f),new(56,6,0.0f,100.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,1,0.0f,30.0f),new(56,8,0.0f,0.0f),new(40,1,0.0f,30.0f),new(60,8,0.0f,0.0f),new(48,1,0.0f,65535.0f),new(44,1,0.0f,65535.0f),new(52,1,0.0f,65535.0f),new(72,3,0.0f,1.0f)],
        [new(0,8,0.0f,0.0f),new(4,8,0.0f,0.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,1,0.0f,1.0f),new(40,1,0.0f,1.0f),new(44,1,0.0f,1.0f),new(48,1,0.0f,4.0f),new(52,1,0.0f,4.0f),new(60,1,0.0f,1.0f),new(64,1,0.0f,1.0f),new(68,1,0.0f,1.0f),new(72,1,0.0f,1.0f),new(76,1,0.0f,1.0f),new(80,1,0.0f,1.0f),new(84,1,0.10000000149011612f,16.0f),new(88,1,0.10000000149011612f,16.0f),new(92,1,0.0f,1.0f),new(56,1,0.0f,4.0f),new(96,1,0.0f,1.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,2,0.0f,1.0f),new(40,1,-60.0f,12.0f),new(44,1,20.0f,10000.0f),new(48,1,0.10000000149011612f,16.0f),new(52,2,0.0f,1.0f),new(56,1,-60.0f,12.0f),new(60,1,20.0f,10000.0f),new(64,1,0.10000000149011612f,16.0f),new(68,2,0.0f,1.0f),new(72,1,-60.0f,12.0f),new(76,1,20.0f,10000.0f),new(80,1,0.10000000149011612f,16.0f),new(84,2,0.0f,1.0f),new(88,1,-60.0f,12.0f),new(92,1,20.0f,10000.0f),new(96,1,0.10000000149011612f,16.0f),new(100,1,0.0f,16.0f),new(104,2,0.0f,1.0f),new(108,1,0.0f,16.0f),new(112,1,0.0f,16.0f),new(116,1,0.009999999776482582f,1.0f),new(120,1,0.10000000149011612f,100.0f),new(124,1,0.0f,4.0f),new(128,1,0.0f,4.0f),new(132,2,0.0f,1.0f),new(136,1,0.0f,16.0f),new(140,1,0.0f,16.0f),new(144,1,0.009999999776482582f,1.0f),new(148,1,0.10000000149011612f,100.0f),new(152,1,0.0f,4.0f),new(156,1,0.0f,4.0f),new(160,1,0.0f,12.0f),new(164,1,0.0f,12.0f),new(168,1,0.0f,12.0f),new(172,1,0.0f,12.0f),new(176,1,0.0f,12.0f),new(180,1,0.0f,12.0f),new(184,1,0.0f,12.0f),new(188,1,0.0f,12.0f),new(192,1,0.0f,12.0f),new(196,2,0.0f,1.0f),new(200,2,0.0f,1.0f),new(204,2,0.0f,1.0f),new(208,2,0.0f,1.0f),new(212,2,0.0f,1.0f),new(216,2,0.0f,1.0f),new(220,2,0.0f,1.0f),new(224,2,0.0f,1.0f),new(228,2,0.0f,1.0f),new(232,2,0.0f,1.0f),new(236,2,0.0f,1.0f)],
        [new(0,0,0.0f,0.0f),new(32,8,0.0f,0.0f),new(36,1,-60.0f,12.0f),new(40,1,20.0f,15000.0f),new(44,1,0.5f,30.0f),new(56,1,0.0f,100.0f),new(48,1,0.0f,100.0f),new(52,1,0.0f,100.0f)],
        [new(64,1,0.0f,100.0f)],
        [new(68,1,0.0f,100.0f)]
    ];
    static uint Row(XMemory m,uint header,int countOffset,int pointerOffset,int stride,int idOffset,uint id)
    {
        int count=m.I32(header+(uint)countOffset);uint rows=m.U32(header+(uint)pointerOffset);
        for(int i=0;i<count;++i){uint row=checked(rows+(uint)(i*stride));if(m.U32(row+(uint)idOffset)==id)return row;}
        return 0;
    }
    (Asset Asset,uint Row)? Lookup(int table,uint id)
    {
        if(table==0){var list=Alias(id);return list.HasValue?(list.Value.Bank,list.Value.List):null;}
        if(table is 5 or 7 or 10 or 11)
        {
            for(int b=bankCount-1;b>=0;--b)
            {var a=banks[b];if(a==null)continue;uint row=table==7?Row(a.Memory,a.Header,16,20,100,32,id):Row(a.Memory,a.Header,24,28,76,32,id);if(row!=0)return(a,row);}
            return null;
        }
        if(table is 4 or 9)return null; // actual00968300 null getters
        if(globals==null)return null;
        var (co,po,stride,io)=table switch{1=>(4,8,80,64),2=>(12,16,100,32),3=>(20,24,60,32),6=>(36,40,36,0),8=>(44,48,240,32),_=>(0,0,0,0)};
        if(stride==0)return null;uint found=Row(globals.Memory,globals.Header,co,po,stride,io,id);
        return found==0?null:(globals,found);
    }
    void ApplyPatches(){for(int i=0;i<patchCount;++i)if(patches[i]!=null)ApplyPatch(patches[i]!);}
    static void ValidatePatch(Asset patch)
    {
        int count=patch.Memory.I32(patch.Header+4);uint words=patch.Memory.U32(patch.Header+8);
        if(count<0||count>262144||count!=0&&words==0)throw new InvalidDataException("Source patch table exceeds its owned schema.");
        int at=0;
        uint Next(){if(at>=count)throw new InvalidDataException("Source patch record is truncated.");return patch.Memory.U32(checked(words+(uint)(at++*4)));}
        while(at<count)
        {
            uint packed=Next();int table=(int)(packed>>16),pairs=(int)(packed&0xffff);_=Next();
            for(int i=0;i<pairs;++i)
            {
                uint field=Next()>>16;
                if(table>=12||field>=Fields[table].Length)continue;
                _=Next(); // Actual accepted field advances over its second word.
            }
        }
    }
    void ApplyPatch(Asset patch)
    {
        int count=patch.Memory.I32(patch.Header+4);uint words=patch.Memory.U32(patch.Header+8);int at=0;
        uint Next(){if(at>=count)throw new InvalidDataException("Source sound patch group is truncated.");return patch.Memory.U32(checked(words+(uint)(at++*4)));}
        while(at<count)
        {
            uint packed=Next();int table=(int)(packed>>16),pairs=(int)(packed&0xffff);uint id=Next();
            for(int i=0;i<pairs;++i)
            {
                uint entry=Next(),field=entry>>16,value=entry&0xffff;
                if(table>=12||field>=Fields[table].Length)continue;
                // 0069fbe6 advances across the second word even for ordinary
                // fields. Only a found duck row interprets it as group ID.
                uint group=at<count?patch.Memory.U32(checked(words+(uint)(at*4))):0;
                ++at; // Ordinary path advances, without dereferencing this word.
                var target=Lookup(table,id);
                if(table is 10 or 11)
                {
                    if(target.HasValue&&globals!=null)
                    {
                        if(at>count)throw new InvalidDataException("Source duck patch group ID lies outside owned records.");
                        uint row=Row(globals.Memory,globals.Header,28,32,36,32,group);
                        if(row!=0)
                        {int index=checked((int)((row-globals.Memory.U32(globals.Header+32))/36));if(index>=32)throw new InvalidDataException("Source duck group exceeds its 32-float authored buffer.");var f=Fields[table][field];
                         uint buffer=target.Value.Asset.Memory.U32(target.Value.Row+(table==10?64u:68u));
                         double v=((double)value*BitConverter.UInt32BitsToSingle(0x3423d7ae))*(f.Max-(double)f.Min)+f.Min;
                         StoreWord(target.Value.Asset.Memory,buffer+(uint)(index*4),BitConverter.SingleToUInt32Bits((float)v),stores);}
                    }
                }
                else if(target.HasValue&&table==0)
                {int n=target.Value.Asset.Memory.I32(target.Value.Row+12);uint rows=target.Value.Asset.Memory.U32(target.Value.Row+8);for(int j=0;j<n;++j)Write(target.Value.Asset.Memory,rows+(uint)(j*96),Fields[table][field],value,stores);}
                else if(target.HasValue)Write(target.Value.Asset.Memory,target.Value.Row,Fields[table][field],value,stores);
            }
        }
    }
    internal static void PatchValue(XMemory memory,uint row,int table,int field,uint value)
    {
        if((uint)table>=Fields.Length||(uint)field>=Fields[table].Length)throw new InvalidDataException("Source patch exceeds authenticated field metadata.");
        Write(memory,row,Fields[table][field],value);
    }
    static uint ReadWord(XMemory memory,uint address,List<Store>? pending)
    {
        byte[] bytes=memory.Span(address,4).ToArray();
        if(pending!=null)foreach(var store in pending)
        {
            if(store.Memory!=memory)continue;
            for(int i=0;i<store.Bytes.Length;++i)
            {ulong target=(ulong)store.Address+(uint)i;if(target>=address&&target<(ulong)address+4)bytes[(int)(target-address)]=store.Bytes[i];}
        }
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }
    static void StoreWord(XMemory memory,uint address,uint value,List<Store>? pending,int width=4)
    {
        _=memory.Span(address,width);byte[] bytes=new byte[4];BinaryPrimitives.WriteUInt32LittleEndian(bytes,value);
        if(pending==null)bytes.AsSpan(0,width).CopyTo(memory.Span(address,width));
        else
        {
            if(pending.Count>=262144)throw new InvalidDataException("Source patch transaction exceeds its admitted store budget.");
            pending.Add(new(memory,address,bytes.AsSpan(0,width).ToArray()));
        }
    }
    static void Write(XMemory memory,uint row,Field f,uint value,List<Store>? pending=null)
    {
        uint p=checked(row+(uint)f.Offset);
        switch(f.Type)
        {
            case 1:StoreWord(memory,p,BitConverter.SingleToUInt32Bits((float)(((double)value*BitConverter.UInt32BitsToSingle(0x37800080))*(f.Max-(double)f.Min)+f.Min)),pending);break;
            case 2:case 3:case 4:StoreWord(memory,p,value,pending);break;
            case 5:case 7:case 13:case 14:case 16:StoreWord(memory,p,value,pending,2);break;
            case 8:StoreWord(memory,p,value&0xffff,pending);break;
            case 9:case 10:
                int shift=(int)f.Max&31;uint mask=unchecked(((1u<<((int)f.Min&31))-1)<<shift);StoreWord(memory,p,(value<<shift&mask)|(ReadWord(memory,p,pending)&~mask),pending);break;
            case 11:case 12:case 15:StoreWord(memory,p,value,pending,1);break;
            case 0:case 6:break; // original no-store paths
            default:throw new InvalidDataException("Unknown original source patch type.");
        }
    }
}
