using System.Buffers.Binary;

namespace T6.Content.Loader;

// Source client assets only; no game assembly dependency or engine audio policy.
public sealed partial class XAssetDatabase
{
    public enum ClientAssetTransition { Loaded, Removing, SwapBefore, SwapAfter, Shutdown, ContentBefore, ContentAfter }
    public sealed class ClientAssetSegment
    {
        readonly byte[] bytes;
        public uint Address { get; }
        public ReadOnlyMemory<byte> Bytes=>bytes.ToArray();
        internal int Length=>bytes.Length;
        internal ReadOnlySpan<byte> OwnedBytes=>bytes;
        internal ClientAssetSegment(uint address,byte[] owned){Address=address;bytes=owned;}
    }
    public sealed class ClientAssetSnapshot
    {
        public XAssetType Type { get; }
        public uint Header { get; }
        public IReadOnlyList<ClientAssetSegment> Segments { get; }
        internal ClientAssetSnapshot(XAssetType type,uint header,ClientAssetSegment[] segments)
        {Type=type;Header=header;Segments=Array.AsReadOnly(segments);}
        // Every consumer gets independent writable working storage. The journal
        // remains immutable even when source patch policy changes that copy.
        internal XMemory Materialize()
        {
            var result=new XMemory();
            foreach(var segment in Segments)
            {result.Map(segment.Address,checked((uint)segment.Length),"owned client asset receipt");segment.OwnedBytes.CopyTo(result.Span(segment.Address,segment.Length));}
            return result;
        }
    }
    public sealed record ClientAssetReceipt(long Sequence,ClientAssetTransition Transition,byte Zone,
        ClientAssetSnapshot? Asset,ClientAssetSnapshot? Other=null);
    readonly object clientAssetGate_=new();
    readonly List<ClientAssetReceipt> clientAssetReceipts_=[];
    long clientAssetSequence_,clientAssetBytes_;
    const long ClientAssetBudget=256L*1024*1024;
    const int ClientAssetReceiptLimit=65536;
    long clientAssetAcknowledged_;
    ClientAssetConsumer? clientAssetConsumer_;
    Action? clientAssetPublicationCheckpoint_;
    bool clientAssetCheckpointActive_;
    bool clientAssetsShutdown_,clientAssetTransaction_;
    bool clientSoundRegistrationEnabled_=true,clientSoundRegistrationConfigured_,clientSoundRegistrationObserved_,clientSoundHistoryUnowned_;
    public bool ClientSoundAssetRegistrationEnabled {get{lock(clientAssetGate_)return clientSoundRegistrationEnabled_;}}
    // Retail SND_ShouldInit gates registration, not database asset loading.
    // Establish this database-lifetime policy before any sound transition.
    // Disabling cannot discard already published or consumer-owned history.
    public void ConfigureClientSoundAssetRegistration(bool enabled)
    {
        lock(clientAssetGate_)
        {
            if(enabled==clientSoundRegistrationEnabled_)
            {clientSoundRegistrationConfigured_=true;return;}
            if(clientSoundRegistrationConfigured_||clientSoundRegistrationObserved_||
                clientAssetConsumer_!=null||clientAssetSequence_!=0||clientAssetsShutdown_||clientAssetTransaction_)
                throw new InvalidOperationException("Client sound registration policy is fixed for this database lifetime.");
            clientSoundRegistrationEnabled_=enabled;clientSoundRegistrationConfigured_=true;
        }
    }
    bool ShouldRecordClientSoundAsset()
    {
        lock(clientAssetGate_)
        {
            clientSoundRegistrationObserved_=true;
            if(!clientSoundRegistrationEnabled_)return false;
            // No sound owner claimed this database (offline content tools, an editor provider without a running
            // client): nothing will ever consume or acknowledge a receipt. Recording anyway would deep-copy every
            // bank of every load and unload into a journal that only grows until its budget fails the next zone.
            // Retail registers banks only when a sound system exists (SND_ShouldInit). The skipped history is
            // remembered so a consumer that arrives later is rejected instead of starting from a partial history.
            if(clientAssetConsumer_==null){clientSoundHistoryUnowned_=true;return false;}
            if(clientAssetTransaction_||clientAssetCheckpointActive_)
                throw new InvalidOperationException("Client asset consumption cannot publish nested database transitions.");
            // Only already committed receipts are visible here. This is not a
            // retirement fence and cannot admit a future removal or mutation.
            clientAssetCheckpointActive_=true;
            try{clientAssetPublicationCheckpoint_?.Invoke();}
            finally{clientAssetCheckpointActive_=false;}
            return true;
        }
    }
    // One registry owns this database's source registration history. Its cursor
    // survives map restarts; acknowledging a consumed prefix releases journal
    // storage, not the consumer's independently materialized asset ownership.
    public sealed class ClientAssetConsumer
    {
        readonly XAssetDatabase database;
        internal ClientAssetConsumer(XAssetDatabase owner){database=owner;}
        public IReadOnlyList<ClientAssetReceipt> Pending=>database.ClientAssetReceipts;
        public void Acknowledge(long sequence)=>database.AcknowledgeClientAssets(this,sequence);
        public void RegisterPublicationCheckpoint(Action consumeCommitted)
        {
            ArgumentNullException.ThrowIfNull(consumeCommitted);
            lock(database.clientAssetGate_)
            {
                if(!ReferenceEquals(this,database.clientAssetConsumer_)||database.clientAssetPublicationCheckpoint_!=null)
                    throw new InvalidOperationException("Publication checkpoints belong to the database's single receipt consumer.");
                database.clientAssetPublicationCheckpoint_=consumeCommitted;
            }
        }
        public void Synchronize(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            lock(database.clientAssetGate_)
            {
                if(!ReferenceEquals(this,database.clientAssetConsumer_))
                    throw new InvalidOperationException("Client asset synchronization requires this database's current consumer.");
                // Database transactions acquire this gate before calling a
                // retirement owner. Consumers use that same lock order.
                action();
            }
        }
    }
    public ClientAssetConsumer ClaimClientAssetConsumer()
    {
        lock(clientAssetGate_)
        {
            if(!clientSoundRegistrationEnabled_)
                throw new InvalidOperationException("Disabled source sound registration has no receipt consumer.");
            if(clientAssetConsumer_!=null||clientAssetAcknowledged_!=0)
                throw new InvalidOperationException("Client asset history already belongs to its database-lifetime consumer.");
            if(clientSoundHistoryUnowned_)
                throw new InvalidOperationException("Sound assets were loaded before a client sound owner claimed this database; claim it before the first zone load.");
            return clientAssetConsumer_=new(this);
        }
    }
    public long ClientAssetRetainedBytes {get{lock(clientAssetGate_)return clientAssetBytes_;}}
    static long ClientReceiptBytes(ClientAssetReceipt receipt)=>
        (receipt.Asset?.Segments.Sum(s=>(long)s.Length)??0)+(receipt.Other?.Segments.Sum(s=>(long)s.Length)??0);
    void AcknowledgeClientAssets(ClientAssetConsumer consumer,long sequence)
    {
        lock(clientAssetGate_)
        {
            if(!ReferenceEquals(consumer,clientAssetConsumer_)||sequence<clientAssetAcknowledged_||sequence>clientAssetSequence_)
                throw new InvalidOperationException("Client asset acknowledgement does not belong to the retained history.");
            int count=0;
            while(count<clientAssetReceipts_.Count&&clientAssetReceipts_[count].Sequence<=sequence)
            {clientAssetBytes_-=ClientReceiptBytes(clientAssetReceipts_[count]);++count;}
            clientAssetReceipts_.RemoveRange(0,count);
            clientAssetAcknowledged_=sequence;
        }
    }
    // A failure fences removal/header reuse/unmap. No owner means no playback
    // references exist yet; immutable receipt storage remains database-owned.
    public Func<ClientAssetReceipt,bool>? ClientAssetRetirementFence { get; set; }
    public IReadOnlyList<ClientAssetReceipt> ClientAssetReceipts
    {get{lock(clientAssetGate_)return Array.AsReadOnly(clientAssetReceipts_.ToArray());}}
    static bool IsClientAsset(XAssetType type)=>type is XAssetType.Sound or XAssetType.SoundPatch or XAssetType.SndDriverGlobals;
    internal ClientAssetSnapshot CaptureClientAsset(XAssetType type,uint header,byte[]? preparedRoot=null)
    {
        if(!IsClientAsset(type)||header==0)throw new ArgumentException("Source client receipt requires a concrete sound asset.");
        int rootSize=RootSize(type);
        if(preparedRoot!=null&&preparedRoot.Length!=rootSize)throw new ArgumentException("Prepared client root size is invalid.");
        uint Read(uint address)=>preparedRoot!=null&&address>=header&&(ulong)address+4<=(ulong)header+(uint)rootSize
            ?BinaryPrimitives.ReadUInt32LittleEndian(preparedRoot.AsSpan(checked((int)(address-header)),4)):Memory.U32(address);
        int Signed(uint address)=>unchecked((int)Read(address));
        var parts=new List<ClientAssetSegment>();long bytes=0;
        void Copy(uint address,int length)
        {
            if(length==0)return;
            if(address==0||length<0||length>ClientAssetBudget)throw new InvalidDataException("Client asset capture range exceeds its owned budget.");
            ulong start=address,end=checked(start+(uint)length);
            for(int i=parts.Count-1;i>=0;--i)
            {
                var old=parts[i];ulong oldEnd=(ulong)old.Address+(uint)old.Length;
                if(start>=oldEnd||old.Address>=end)continue;
                start=Math.Min(start,old.Address);end=Math.Max(end,oldEnd);bytes-=old.Length;parts.RemoveAt(i);
                i=parts.Count; // Expanded union may now overlap an earlier skipped range.
            }
            int size=checked((int)(end-start));
            if(size>ClientAssetBudget-bytes)throw new InvalidDataException("Client asset snapshot exceeds capture budget.");
            var owned=Memory.Span(checked((uint)start),size).ToArray();
            if(preparedRoot!=null)
            {
                ulong overlapStart=Math.Max(start,header),overlapEnd=Math.Min(end,(ulong)header+(uint)rootSize);
                if(overlapStart<overlapEnd)preparedRoot.AsSpan(checked((int)(overlapStart-header)),checked((int)(overlapEnd-overlapStart)))
                    .CopyTo(owned.AsSpan(checked((int)(overlapStart-start))));
            }
            bytes+=size;parts.Add(new((uint)start,owned));
        }
        void String(uint pointer)
        {
            if(pointer==0)return;
            int length=0;bool terminated=false;
            while(length<65536)
            {
                uint at=checked(pointer+(uint)length);
                byte value=preparedRoot!=null&&at>=header&&(ulong)at<(ulong)header+(uint)rootSize
                    ?preparedRoot[checked((int)(at-header))]:Memory.Span(at,1)[0];
                ++length;if(value==0){terminated=true;break;}
            }
            if(!terminated)throw new InvalidDataException("Client sound string exceeds capture budget.");
            Copy(pointer,length);
        }
        void Strings(uint row,params int[] offsets)
        {foreach(int offset in offsets)String(Read(checked(row+(uint)offset)));}
        (int Count,uint Pointer) Table(uint root,int countOffset,int pointerOffset,int stride,int maximum=65536)
        {
            int count=Signed(checked(root+(uint)countOffset));uint pointer=Read(checked(root+(uint)pointerOffset));
            if(count<0||count>maximum||count!=0&&pointer==0)throw new InvalidDataException("Client sound table is invalid or exceeds capture budget.");
            Copy(pointer,checked(count*stride));return(count,pointer);
        }
        Copy(header,rootSize);Strings(header,0);
        if(type==XAssetType.SoundPatch)
        {Table(header,4,8,4,262144);}
        else if(type==XAssetType.SndDriverGlobals)
        {
            foreach(var (count,pointer,stride) in new (int,int,int)[]{(4,8,80),(12,16,100),(20,24,60),(28,32,36),(36,40,36),(44,48,240),(52,56,60),(60,64,100)})
                Table(header,count,pointer,stride,4096);
        }
        else
        {
            var lists=Table(header,4,8,20);Copy(Read(header+12),checked(lists.Count*4));
            for(int i=0;i<lists.Count;++i)
            {
                uint list=checked(lists.Pointer+(uint)(i*20));Strings(list,0);
                var variants=Table(list,12,8,96,262144);
                for(int j=0;j<variants.Count;++j)Strings(checked(variants.Pointer+(uint)(j*96)),0,8,12,20);
            }
            Table(header,16,20,100,4096);
            var ducks=Table(header,24,28,76,4096);
            for(int i=0;i<ducks.Count;++i)
            {uint duck=checked(ducks.Pointer+(uint)(i*76));foreach(int offset in new[]{64,68}){uint pointer=Read(duck+(uint)offset);if(pointer!=0)Copy(pointer,128);}}
            foreach(uint runtime in new[]{header+32,header+2370})Strings(runtime,0,4);
            uint loaded=header+4708;Strings(loaded,0,4);Table(loaded,12,16,20);
            int size=Signed(loaded+20);uint data=Read(loaded+24);
            // Retail has no per-bank cap: the loaded buffer is zone data (t6zm zmb_survival_transit.all is 188029414 bytes).
            // Its only owned-byte bound is the receipt journal's, which the commit admits against ClientAssetBudget.
            if(size<0||size>ClientAssetBudget)throw new InvalidDataException($"Client resident sound buffer for '{Memory.CString(Read(header))}' has size {size} (data 0x{data:X8}); the receipt journal budget is {ClientAssetBudget} bytes.");
            if(data!=0)Copy(data,size);
            else if(size!=0)throw new InvalidDataException("Client resident sound buffer has no source storage.");
            Table(header,4736,4740,8);
        }
        return new(type,header,parts.OrderBy(p=>p.Address).ToArray());
    }
    void CommitClientAssetTransaction(ClientAssetReceipt[] prepared,Action? mutation=null,bool retirement=false)
    {
        lock(clientAssetGate_)
        {
            if(clientAssetTransaction_)throw new InvalidOperationException("Client asset retirement cannot publish nested database transitions.");
            long added=0;foreach(var receipt in prepared)added=checked(added+ClientReceiptBytes(receipt));
            if(added>ClientAssetBudget-clientAssetBytes_)throw new InvalidDataException("Client sound receipt journal exceeds its owned byte budget.");
            if(prepared.Length>ClientAssetReceiptLimit-clientAssetReceipts_.Count)throw new InvalidDataException("Client sound receipt journal exceeds its transition budget.");
            long last=checked(clientAssetSequence_+prepared.Length);
            clientAssetReceipts_.EnsureCapacity(checked(clientAssetReceipts_.Count+prepared.Length));
            for(int i=0;i<prepared.Length;++i)prepared[i]=prepared[i] with {Sequence=clientAssetSequence_+i+1};
            clientAssetTransaction_=true;
            try
            {
                if(retirement&&ClientAssetRetirementFence?.Invoke(prepared[0])==false)
                    throw new InvalidOperationException("Client sound retirement is pending; database headers and zone storage remain owned.");
                // Every deep image, receipt object and list capacity is already
                // owned. No post-copy capture or budget admission can fail here.
                mutation?.Invoke();
                clientAssetReceipts_.AddRange(prepared);clientAssetBytes_+=added;clientAssetSequence_=last;
            }
            finally{clientAssetTransaction_=false;}
        }
    }
    // Root integration: call exactly after the source Load_*Ptr DB_AddXAsset
    // returned-header write. This captures true loader order before any unmap.
    internal void ClientAssetLoaded(XAssetType type,uint header)
    {if(IsClientAsset(type)&&ShouldRecordClientSoundAsset())CommitClientAssetTransaction([new(0,ClientAssetTransition.Loaded,CurrentZoneIndex,CaptureClientAsset(type,header))]);}
    internal void ClientAssetRemoving(XAssetType type,uint header,byte zone)
    {
        if(!IsClientAsset(type)||!ShouldRecordClientSoundAsset())return;
        CommitClientAssetTransaction([new(0,ClientAssetTransition.Removing,zone,CaptureClientAsset(type,header))],retirement:true);
    }
    internal bool SwapClientAssetHeaders(XAssetType type,uint first,uint second)
    {
        if(!IsClientAsset(type)||!ShouldRecordClientSoundAsset())return false;
        int size=RootSize(type);
        var firstRoot=Memory.Span(first,size).ToArray();var secondRoot=Memory.Span(second,size).ToArray();
        var before=new ClientAssetReceipt(0,ClientAssetTransition.SwapBefore,CurrentZoneIndex,CaptureClientAsset(type,first),CaptureClientAsset(type,second));
        var after=new ClientAssetReceipt(0,ClientAssetTransition.SwapAfter,CurrentZoneIndex,
            CaptureClientAsset(type,first,secondRoot),CaptureClientAsset(type,second,firstRoot));
        // Spans cannot be captured; ranges were validated above, and the loader
        // holds the database hash lock for this complete header transaction.
        CommitClientAssetTransaction([before,after],()=>
        {secondRoot.CopyTo(Memory.Span(first,size));firstRoot.CopyTo(Memory.Span(second,size));},true);
        return true;
    }
    internal bool CopyClientAssetHeader(XAssetType type,uint destination,uint source,byte zone,byte? removingZone=null,uint? preservedName=null)
    {
        if(!IsClientAsset(type)||!ShouldRecordClientSoundAsset())return false;
        int size=RootSize(type);var root=Memory.Span(source,size).ToArray();
        if(preservedName.HasValue)BinaryPrimitives.WriteUInt32LittleEndian(root,preservedName.Value);
        var old=CaptureClientAsset(type,destination);var next=CaptureClientAsset(type,destination,root);
        var receipts=new List<ClientAssetReceipt>(3);
        if(removingZone.HasValue)receipts.Add(new(0,ClientAssetTransition.Removing,removingZone.Value,old));
        receipts.Add(new(0,ClientAssetTransition.ContentBefore,zone,old));
        receipts.Add(new(0,ClientAssetTransition.ContentAfter,zone,next));
        _=Memory.Span(destination,size);
        CommitClientAssetTransaction(receipts.ToArray(),()=>root.CopyTo(Memory.Span(destination,size)),true);
        return true;
    }
    internal void ClientAssetsShutdown()
    {
        if(clientAssetsShutdown_)return;
        if(!ShouldRecordClientSoundAsset()){clientAssetsShutdown_=true;return;}
        CommitClientAssetTransaction([new(0,ClientAssetTransition.Shutdown,CurrentZoneIndex,null)],retirement:true);
        clientAssetsShutdown_=true;
    }
}
