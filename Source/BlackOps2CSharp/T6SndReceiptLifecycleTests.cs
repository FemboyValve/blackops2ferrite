using System.Reflection;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-receipt-lifecycle")]
    static void CheckSoundReceiptLifecycle(T6HudRig rig)
    {
        CheckSoundReceiptPublicationCheckpoints(rig);
        using var database=new XAssetDatabase(Path.GetTempPath(),"english");
        var memory=database.Memory;
        memory.Map(0x1000,0x6000,"owned receipt transaction fixture");
        System.Text.Encoding.Latin1.GetBytes("first\0second\0").CopyTo(memory.Span(0x3000,13));
        void Root(uint header,uint name,uint words,uint value)
        {memory.Span(header,12).Clear();memory.W32(header,name);memory.W32(header+4,1);memory.W32(header+8,words);memory.W32(words,value);}
        Root(0x1000,0x3000,0x4000,0x12345678);Root(0x2000,0x3006,0x5000,0x87654321);
        var consumer=database.ClaimClientAssetConsumer();
        database.ClientAssetLoaded(XAssetType.SoundPatch,0x1000);
        var retained=consumer.Pending[0].Asset!;
        long publishedBytes=database.ClientAssetRetainedBytes;
        bool disablingRejected=false;
        try{database.ConfigureClientSoundAssetRegistration(false);}catch(InvalidOperationException){disablingRejected=true;}
        rig.Check(disablingRejected&&database.ClientSoundAssetRegistrationEnabled&&
            database.ClientAssetRetainedBytes==publishedBytes&&consumer.Pending.Count==1,
            "sound registration cannot discard an already published database history or its owned bytes");
        consumer.Acknowledge(1);
        rig.Check(database.ClientAssetRetainedBytes==0&&consumer.Pending.Count==0&&retained.Materialize().U32(0x4000)==0x12345678,
            "acknowledged journal storage retires while consumer-owned deep snapshots remain valid");
        int fences=0;
        database.ClientAssetRetirementFence=receipt=>{++fences;return false;};
        byte[] first=memory.Span(0x1000,12).ToArray(),second=memory.Span(0x2000,12).ToArray();
        bool pending=false;
        try{database.SwapClientAssetHeaders(XAssetType.SoundPatch,0x1000,0x2000);}catch(InvalidOperationException){pending=true;}
        rig.Check(pending&&fences==1&&consumer.Pending.Count==0&&memory.Span(0x1000,12).SequenceEqual(first)&&memory.Span(0x2000,12).SequenceEqual(second),
            "pending retirement preserves both headers and publishes neither half of a swap");
        database.ClientAssetRetirementFence=receipt=>{++fences;return true;};
        database.SwapClientAssetHeaders(XAssetType.SoundPatch,0x1000,0x2000);
        var swap=consumer.Pending;
        rig.Check(swap.Count==2&&swap[0].Sequence==2&&swap[1].Sequence==3&&
            swap[0].Transition==XAssetDatabase.ClientAssetTransition.SwapBefore&&swap[1].Transition==XAssetDatabase.ClientAssetTransition.SwapAfter&&
            memory.Span(0x1000,12).SequenceEqual(second)&&memory.Span(0x2000,12).SequenceEqual(first),
            "successful source swap publishes contiguous before/after receipts for the actual memcpy transaction");
        memory.W32(0x5000,0);
        var post=swap[1].Asset!.Materialize();
        rig.Check(post.U32(0x1000)==0x3006&&post.U32(0x1008)==0x5000&&post.U32(0x5000)==0x87654321&&post.CString(0x3006)=="second",
            "prepared postimage rebases the stable root and retains original pointed metadata before provider mutation");
        consumer.Acknowledge(3);
        database.CopyClientAssetHeader(XAssetType.SoundPatch,0x1000,0x2000,4,2,0x3006);
        var copy=consumer.Pending;
        rig.Check(copy.Count==3&&copy[0].Transition==XAssetDatabase.ClientAssetTransition.Removing&&copy[0].Zone==2&&
            copy[1].Transition==XAssetDatabase.ClientAssetTransition.ContentBefore&&copy[2].Transition==XAssetDatabase.ClientAssetTransition.ContentAfter&&
            memory.U32(0x1000)==0x3006&&copy[2].Asset!.Materialize().U32(0x1000)==0x3006&&memory.U32(0x1008)==0x4000,
            "unload replacement admits removal and both immutable content images together, preserving default name and source slot cardinality");
        consumer.Acknowledge(copy[^1].Sequence);
        byte[] original=memory.Span(0x1000,12).ToArray();
        memory.W32(0x2008,0xfffffff0);int beforeFences=fences;
        bool malformed=false;
        try{database.CopyClientAssetHeader(XAssetType.SoundPatch,0x1000,0x2000,4);}catch(ZoneMemoryException){malformed=true;}
        rig.Check(malformed&&fences==beforeFences&&consumer.Pending.Count==0&&memory.Span(0x1000,12).SequenceEqual(original),
            "invalid pointed postimage rejects before retirement, publication, or stable-header mutation");
        memory.W32(0x2008,0x4000);
        // Exhaustion injection is confined to this fixture. It exercises the
        // complete production admission/copy path without allocating 256 MiB.
        var budget=typeof(XAssetDatabase).GetField("clientAssetBytes_",BindingFlags.Instance|BindingFlags.NonPublic)!;
        budget.SetValue(database,256L*1024*1024);
        bool exhausted=false;
        try{database.CopyClientAssetHeader(XAssetType.SoundPatch,0x1000,0x2000,4);}catch(InvalidDataException){exhausted=true;}
        rig.Check(exhausted&&fences==beforeFences&&consumer.Pending.Count==0&&memory.Span(0x1000,12).SequenceEqual(original),
            "complete receipt budget failure rejects before retirement or header mutation");
        budget.SetValue(database,0L);
        for(int i=0;i<2000;++i)
        {database.SwapClientAssetHeaders(XAssetType.SoundPatch,0x1000,0x2000);consumer.Acknowledge(consumer.Pending[^1].Sequence);}
        rig.Check(database.ClientAssetRetainedBytes==0&&consumer.Pending.Count==0,
            "repeated source header transitions release acknowledged immutable journal storage across restart lifetimes");
        bool secondOwner=false,badAck=false;
        try{database.ClaimClientAssetConsumer();}catch(InvalidOperationException){secondOwner=true;}
        try{consumer.Acknowledge(long.MaxValue);}catch(InvalidOperationException){badAck=true;}
        rig.Check(secondOwner&&badAck,"retired history cannot be replayed to a fabricated fresh owner or acknowledged past publication");
        database.ClientAssetRetirementFence=_=>false;
        bool shutdownPending=false;
        try{database.Dispose();}catch(InvalidOperationException){shutdownPending=true;}
        rig.Check(shutdownPending&&consumer.Pending.Count==0&&database.Memory.MappedBytes==0x6000,
            "pending shutdown retains database memory and transition history for an owned retirement retry");
        database.ClientAssetRetirementFence=_=>true;
        database.Dispose();var shutdown=consumer.Pending;
        rig.Check(shutdown.Count==1&&shutdown[0].Transition==XAssetDatabase.ClientAssetTransition.Shutdown&&database.Memory.MappedBytes==0,
            "database shutdown fences and publishes owner retirement before provider memory release");
        consumer.Acknowledge(shutdown[0].Sequence);database.Dispose();
        rig.Check(consumer.Pending.Count==0&&database.ClientAssetRetainedBytes==0,"shutdown and acknowledgement are idempotent");
    }
    static void CheckSoundReceiptPublicationCheckpoints(T6HudRig rig)
    {
        using(var burst=new XAssetDatabase(Path.GetTempPath(),"english"))
        {
            burst.Memory.Map(0x1000,0x1000,"synchronous source globals publication burst");
            var session=T6SndDatabaseSession.Acquire(burst,0,false)!;
            long peak=0;
            for(int i=0;i<5000;++i)
            {
                burst.ClientAssetLoaded(XAssetType.SndDriverGlobals,0x1000);
                peak=Math.Max(peak,burst.ClientAssetRetainedBytes);
            }
            rig.Check(session.Registry.LastSequence==4999&&burst.ClientAssetReceipts.Count==1&&peak<0x1000,
                "synchronous sound load bursts consume committed contiguous prefixes before the next publication without a frame pump");
            session.Pump();
            rig.Check(session.Registry.LastSequence==5000&&session.HasDriverGlobals&&
                burst.ClientAssetRetainedBytes==0&&burst.ClientAssetReceipts.Count==0,
                "final committed sound receipt is acknowledged by the real database-lifetime session");
        }
        using var rejected=new XAssetDatabase(Path.GetTempPath(),"english");
        rejected.Memory.Map(0x1000,0x1000,"nested publication rejection fixture");
        var consumer=rejected.ClaimClientAssetConsumer();
        bool injectNested=true;
        consumer.RegisterPublicationCheckpoint(()=>{if(injectNested)rejected.ClientAssetLoaded(XAssetType.SoundPatch,0x1000);});
        bool nestedRejected=false;
        try{rejected.ClientAssetLoaded(XAssetType.SoundPatch,0x1000);}catch(InvalidOperationException){nestedRejected=true;}
        finally{injectNested=false;}
        rig.Check(nestedRejected&&rejected.ClientAssetReceipts.Count==0&&rejected.ClientAssetRetainedBytes==0,
            "committed-prefix consumption cannot recursively capture or publish a new source transition");
    }
}
