using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static JsonDocument SoundStateFixture(string filename)
    {
        for(string? directory=AppContext.BaseDirectory;directory!=null;directory=Path.GetDirectoryName(directory))
        {string path=Path.Combine(directory,"Tests","LaneHOracle","Data",filename);if(File.Exists(path))return JsonDocument.Parse(File.ReadAllText(path));}
        throw new FileNotFoundException("Original source bank-state fixture is missing.",filename);
    }
    static XAssetDatabase.ClientAssetSnapshot StateBank(uint header,int state=0,bool pending=false,uint count=0)
    {
        byte[] bytes=new byte[0x1300];BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4744),state);
        bytes[4752]=(byte)(pending?1:0);BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4720),count);
        return new(XAssetType.Sound,header,[new(header,bytes)]);
    }
    [HudSuite("authored-sound-bank-state")]
    static void CheckSourceSoundBankState(T6HudRig rig)
    {
        using var original=SoundStateFixture("sound_bank_state_client.json");
        foreach(var row in original.RootElement.GetProperty("Cases").EnumerateArray())
        {
            var registry=new T6SndBankRegistry();uint header=0x40000000,other=header+0x1300;
            int state=row.GetProperty("InitialState").GetInt32();
            registry.Consume(new(1,XAssetDatabase.ClientAssetTransition.Loaded,1,StateBank(header,state,row.GetProperty("Pending").GetBoolean(),row.GetProperty("EntryCount").GetUInt32())));
            registry.Consume(new(2,XAssetDatabase.ClientAssetTransition.Loaded,1,StateBank(other)));
            using var producer=new T6SndBankLoadState(registry,new(registry),rig.Game.Database.InstallRoot);
            var asset=registry.Slots[0]!;var handle=registry.Identity(asset);
            T6SndBankRegistry.Handle? sequential=row.GetProperty("OtherSequentialOwner").GetBoolean()?registry.Identity(registry.Slots[1]!):state==0?null:handle;
            typeof(T6SndBankLoadState).GetField("sequential",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(producer,sequential);
            producer.Advance(asset);
            string owner=producer.SequentialOwner==null?"none":producer.SequentialOwner==handle?"bank":"other";
            rig.Check(asset.Memory.Span(header,0x1300).SequenceEqual(Convert.FromHexString(row.GetProperty("BankBytes").GetString()!))&&
                owner==row.GetProperty("SequentialOwner").GetString()&&producer.Requests.QueueCount==row.GetProperty("QueueCount").GetInt32(),
                $"complete original source bank transition {row.GetProperty("Name").GetString()}");
        }
        var memory=new XMemory();memory.Map(0x1000,0x1300,"source bank callback fixture");
        foreach(var row in original.RootElement.GetProperty("ReadCallbacks").EnumerateArray())
        {
            memory.Span(0x1000,0x1300).Clear();memory.Span(0x1000+4752,1)[0]=1;
            T6SndBankLoadState.ReadCallback(memory,0x1000,row.GetProperty("Status").GetInt32());
            rig.Check(memory.U8(0x1000+4752)==row.GetProperty("Pending").GetByte()&&memory.U8(0x1000+4753)==row.GetProperty("IoError").GetByte(),"actual source header callback mapping");
        }
        foreach(var row in original.RootElement.GetProperty("ShouldInit").EnumerateArray())
            rig.Check(T6SndDatabaseSession.ShouldInit(row.GetProperty("Dedicated").GetInt32(),row.GetProperty("NoSound").GetBoolean())==row.GetProperty("Result").GetBoolean(),"actual source dedicated/no-sound startup gate");
        var global=new T6SndBankRegistry();global.Consume(new(1,XAssetDatabase.ClientAssetTransition.Loaded,1,StateBank(0x40000000)));
        global.Consume(new(2,XAssetDatabase.ClientAssetTransition.Loaded,1,StateBank(0x40001300)));
        using var globalProducer=new T6SndBankLoadState(global,new(global),rig.Game.Database.InstallRoot);
        foreach(var row in original.RootElement.GetProperty("GlobalUpdates").EnumerateArray())
        {
            bool ready=globalProducer.Pump();var states=row.GetProperty("States").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
            string owner=globalProducer.SequentialOwner==null?"none":globalProducer.SequentialOwner==global.Identity(global.Slots[0]!)?"bank":"other";
            rig.Check(ready==row.GetProperty("Result").GetBoolean()&&global.Slots[0]!.SourceState==states[0]&&global.Slots[1]!.SourceState==states[1]&&
                owner==row.GetProperty("SequentialOwner").GetString()&&BitConverter.SingleToUInt32Bits(globalProducer.LoadPercent)==row.GetProperty("LoadPercentBits").GetUInt32(),"complete original global bank update ordering");
        }
    }
    static T6SndLoadRequests.Row RequestRow(string image)
    {
        byte[] bytes=Convert.FromHexString(image);uint W(int index)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index*4));
        return new(){FileId=W(0),FileOffset=W(1),Size=W(2),Destination=W(3),MemoryOffset=W(4),State=W(5),AssetId=W(6),Bank=W(7),StreamRequestId=W(8),LoadId=W(9)};
    }
    [HudSuite("authored-sound-bank-requests")]
    static void CheckSourceSoundRequests(T6HudRig rig)
    {
        using var original=SoundStateFixture("sound_bank_requests_client.json");
        foreach(var row in original.RootElement.GetProperty("Construct").EnumerateArray())
        {
            using var pool=new T6SndLoadRequests();int count=row.GetProperty("InitialCount").GetInt32();
            for(int i=0;i<count;++i)pool.Enqueue(0,0,0,0,0,0,default,_=>[]);
            typeof(T6SndLoadRequests).GetField("identity",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(pool,row.GetProperty("InitialIdentity").GetUInt32());
            uint[] args=row.GetProperty("Arguments").EnumerateArray().Select(v=>v.GetUInt32()).ToArray();
            var owner=new T6SndBankRegistry.Handle(0,0,args[6]);var added=pool.Enqueue(args[0],args[1],args[2],args[3],args[4],args[5],owner,_=>[]);
            rig.Check(added.Image().SequenceEqual(Convert.FromHexString(row.GetProperty("Row").GetString()!))&&pool.QueueCount==row.GetProperty("Count").GetInt32()&&pool.Identity==row.GetProperty("Identity").GetUInt32(),"complete original source request construction");
        }
        foreach(var row in original.RootElement.GetProperty("Select").EnumerateArray())
        {
            using var pool=new T6SndLoadRequests();foreach(var state in row.GetProperty("States").EnumerateArray())pool.Enqueue(0,0,0,0,0,0,default,_=>[]).State=state.GetUInt32();
            var found=pool.Next();int selected=found==null?-1:pool.Queue.ToList().IndexOf(found);
            rig.Check(selected==row.GetProperty("Selected").GetInt32(),"original first-ready request selection");
        }
        foreach(var row in original.RootElement.GetProperty("Compare").EnumerateArray())
            rig.Check(T6SndLoadRequests.Compare(RequestRow(row.GetProperty("A").GetString()!),RequestRow(row.GetProperty("B").GetString()!))==row.GetProperty("Result").GetInt32(),"original source request ordering");
        using var callbacks=SoundStateFixture("sound_bank_transition_client.json");
        foreach(var row in callbacks.RootElement.GetProperty("Callbacks").EnumerateArray())rig.Check(T6SndLoadRequests.CallbackState(2,row.GetProperty("Status").GetInt32())==row.GetProperty("RequestState").GetUInt32(),"actual original resident completion callback mapping");
    }
    static byte[] ResidentFile()
    {
        byte[] bytes=new byte[4096];void W(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset),value);
        void Q(int offset,ulong value)=>BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset),value);
        W(0,0x23585532);W(4,14);W(8,20);W(12,16);W(16,64);W(20,1);Q(32,4096);Q(40,3072);Q(48,3100);
        for(int i=0;i<16;++i)bytes[56+i]=(byte)(i+1);
        W(3072,9);W(3076,4);W(3080,2048);W(3084,2);bytes[3088]=6;bytes[3089]=1;
        bytes[2048]=1;bytes[2050]=2;MD5.HashData(bytes.AsSpan(2048,4)).CopyTo(bytes.AsSpan(3100,16));return bytes;
    }
    [HudSuite("authored-sound-bank-async")]
    static void CheckSourceSoundAsync(T6HudRig rig)
    {
        string temporary=Path.Combine(Path.GetTempPath(),"t6-bank-async-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(temporary,"sound"));
        try
        {
            File.WriteAllBytes(Path.Combine(temporary,"sound","fixture.all.sabl"),ResidentFile());
            var snapshot=SoundRegistryFixture(0x50000000,42,0);var memory=snapshot.Materialize();uint header=snapshot.Header;
            memory.W32(header+0x2100+16,9);memory.W32(header+0x2100+24,0);
            memory.W32(header+2370,header+0x2900);memory.W32(header+2374,header+0x2910);
            System.Text.Encoding.Latin1.GetBytes("fixture\0").CopyTo(memory.Span(header+0x2900,8));System.Text.Encoding.Latin1.GetBytes("all\0").CopyTo(memory.Span(header+0x2910,4));
            for(uint i=0;i<16;++i)memory.Span(header+2370+2064+i,1)[0]=(byte)(i+1);
            memory.W32(header+4720,1);memory.W32(header+4724,header+0x3000);memory.W32(header+4728,4);memory.W32(header+4732,header+0x3100);
            memory.W32(header+0x3000+8,uint.MaxValue);memory.Span(header+4754,1)[0]=1;
            var owned=new XAssetDatabase.ClientAssetSnapshot(XAssetType.Sound,header,[new(header,memory.Span(header,0x4000).ToArray())]);
            var registry=new T6SndBankRegistry();registry.Consume(new(1,XAssetDatabase.ClientAssetTransition.Loaded,1,owned));var resolver=new T6SndBankResolver(registry);
            using var producer=new T6SndBankLoadState(registry,resolver,temporary);var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!producer.Pump()&&watch.ElapsedMilliseconds<10000)Thread.Sleep(1);
            var bank=registry.Slots[0]!;
            rig.Check(bank.SourceState==7&&bank.Memory.U32(header+4716)==1&&bank.Memory.U8(header+4706)==1&&
                bank.Memory.Span(header+0x3100,4).SequenceEqual(new byte[]{1,0,2,0})&&producer.Errors.Count==0,
                "actual asynchronous header/TOC/payload checksum completion produces resident readiness");
            var fileOwner=registry.Identity(bank);
            using(var pool=new T6SndLoadRequests())
            {
                var request=new T6SndBank.ExternalRequest("fixture.all.sabl",false,Enumerable.Range(1,16).Select(i=>(byte)i).ToArray());
                using var file=new T6SndBankFile(temporary,request,0,CancellationToken.None,fileOwner);file.ValidateHeader();file.ReadToc(CancellationToken.None);var entry=file.Toc!.Entries[0];
                for(int i=0;i<17;++i)pool.Enqueue(0,9,entry.Offset,entry.Size,0,(uint)i,fileOwner,ct=>file.ReadSample(entry,ct));
                int completed=0;pool.Pump(_=>true,(_,bytes)=>{if(bytes.AsSpan().SequenceEqual(new byte[]{1,0,2,0}))++completed;},(_,error)=>throw error);
                rig.Check(pool.Active.Count(r=>r!=null)==16&&pool.Queue.Count(r=>r.State==3)==1,"source producer admits exactly sixteen real active payload requests");
                watch.Restart();while(completed!=17&&watch.ElapsedMilliseconds<10000){pool.Pump(_=>true,(_,bytes)=>{if(bytes.AsSpan().SequenceEqual(new byte[]{1,0,2,0}))++completed;},(_,error)=>throw error);Thread.Sleep(1);}
                rig.Check(completed==17,"all seventeen real file completions reuse bounded source request slots");
            }
            using(var pool=new T6SndLoadRequests())
            {
                int published=0;pool.Enqueue(0,9,0,4,0,0,fileOwner,ct=>{ct.WaitHandle.WaitOne();ct.ThrowIfCancellationRequested();return [];});
                pool.Pump(_=>true,(_,_)=>++published,(_,_)=>{});pool.Retire(fileOwner);pool.Pump(_=>false,(_,_)=>++published,(_,_)=>{});
                rig.Check(published==0&&pool.Active.All(r=>r==null),"retirement cancels and joins a pending request before late publication");
            }
        }
        finally{Directory.Delete(temporary,true);}
    }
    [HudSuite("authored-sound-bank-lock-order")]
    static void CheckSourceSoundBankLockOrder(T6HudRig rig)
    {
        using var database=new XAssetDatabase(rig.Game.Database.InstallRoot,"english");uint header=0x60000000;
        var snapshot=SoundRegistryFixture(header,42);database.Memory.Map(header,0x4000,"source lock-order fixture");
        snapshot.Materialize().Span(header,0x4000).CopyTo(database.Memory.Span(header,0x4000));
        var session=T6SndDatabaseSession.Acquire(database,0,false)!;database.ClientAssetLoaded(XAssetType.Sound,header);session.Pump();
        var worker=Task.Run(()=>{for(int i=0;i<100;++i)session.Pump();});
        database.ClientAssetRemoving(XAssetType.Sound,header,1);
        rig.Check(worker.Wait(TimeSpan.FromSeconds(5)),"concurrent source pump and database retirement keep journal-before-session lock ordering");
        session.Pump();rig.Check(session.Registry.BankCount==0&&database.ClientAssetRetainedBytes==0,"retirement is consumed and acknowledged by the persistent database owner");
        rig.Check(ReferenceEquals(session,T6SndDatabaseSession.Acquire(database,0,false)),"map restart acquisition retains the same database sound owner and cursor");
        database.Dispose();session.Pump();
        rig.Check(session.Registry.Retired&&session.Registry.BankCount==0&&database.ClientAssetRetainedBytes==0,
            "database shutdown retires source ownership before unmap and acknowledges its committed final receipt");
    }
}
