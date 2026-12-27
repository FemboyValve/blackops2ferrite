using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

// Source bank state is produced by real asynchronous owned file operations.
// All registry/zone-like working storage is touched on this coordinator's owner thread.
internal sealed class T6SndBankLoadState(T6SndBankRegistry registry,T6SndBankResolver resolver,string install,object? ownershipGate=null):IDisposable
{
    readonly T6SndLoadRequests requests=new();
    readonly Dictionary<(T6SndBankRegistry.Handle,bool),T6SndBankFile> files=[];
    sealed class ExternalReadTracker
    {
        public readonly CancellationTokenSource Cancellation=new();
        public readonly ManualResetEventSlim Idle=new(true);
        public int ActiveCount;
    }
    readonly Dictionary<T6SndBankRegistry.Handle,ExternalReadTracker> externalReads=[];
    readonly object externalReadGate=new();
    readonly bool[] fileIds=new bool[64];readonly byte[] sharedHeader=new byte[2048];
    T6SndBankRegistry.Handle? sequential,pendingOwner;bool pendingStream;
    Task? io;Task<T6SndBankFile>? headerIo;CancellationTokenSource? cancellation;
    readonly int ownerThread=Environment.CurrentManagedThreadId;bool disposed;
    internal float LoadPercent{get;private set;}
    internal long CompletionVersion{get;private set;}
    internal IReadOnlyList<string> Errors=>Array.AsReadOnly(errors.ToArray());readonly List<string> errors=[];
    internal Action<T6SndBankRegistry.Handle>? Loaded;
    internal T6SndLoadRequests Requests=>requests;
    internal T6SndBankRegistry.Handle? SequentialOwner=>sequential;
    void Owner(){ObjectDisposedException.ThrowIf(disposed,this);if(ownershipGate!=null?!Monitor.IsEntered(ownershipGate):ownerThread!=Environment.CurrentManagedThreadId)throw new InvalidOperationException("Source bank pump requires its serialized database sound owner.");}
    internal static void ReadCallback(XMemory memory,uint bank,int status)
    {if(status is 6 or 7)memory.Span(bank+4752,1)[0]=0;else if(status is 1 or 2 or 3 or 5)memory.Span(bank+4753,1)[0]=1;}
    int AllocateFile(){int id=Array.IndexOf(fileIds,false);if(id<0)throw new InvalidDataException("Source file ownership exceeds 64 handles.");fileIds[id]=true;return id;}
    void StartHeader(T6SndBankRegistry.Asset asset,bool streamed)
    {
        uint runtime=asset.Header+(streamed?32u:2370u);var request=T6SndBank.Request(asset.Memory,runtime,streamed);
        asset.Memory.Span(runtime+2080,256).Clear();asset.Memory.W32(runtime+8,uint.MaxValue);
        if(request==null)return;
        byte[] name=System.Text.Encoding.Latin1.GetBytes(Path.Combine(install,"sound",request.Filename));
        if(name.Length>=256)throw new InvalidDataException("Source sound filename exceeds its fixed runtime storage.");name.CopyTo(asset.Memory.Span(runtime+2080,256));
        int fileId=AllocateFile();asset.Memory.W32(runtime+8,(uint)fileId);asset.Memory.Span(asset.Header+4752,2).Clear();asset.Memory.Span(asset.Header+4752,1)[0]=1;
        pendingOwner=registry.Identity(asset);pendingStream=streamed;cancellation=new();
        headerIo=Task.Run(()=>new T6SndBankFile(install,request,fileId,cancellation.Token,registry.Identity(asset)),cancellation.Token);io=headerIo;
    }
    void StartToc(T6SndBankRegistry.Asset asset,bool streamed)
    {
        var key=(registry.Identity(asset),streamed);if(!files.TryGetValue(key,out var file))return;
        asset.Memory.Span(asset.Header+4752,2).Clear();asset.Memory.Span(asset.Header+4752,1)[0]=1;
        pendingOwner=key.Item1;pendingStream=streamed;cancellation=new();io=Task.Run(()=>file.ReadToc(cancellation.Token),cancellation.Token);
    }
    void PollIo()
    {
        if(io==null||!io.IsCompleted)return;var handle=pendingOwner!.Value;var asset=registry.Get(handle);
        try
        {
            io.GetAwaiter().GetResult();
            if(headerIo!=null)
            {
                var file=headerIo.GetAwaiter().GetResult();
                if(asset==null){fileIds[file.FileId]=false;file.Dispose();}
                else{files[(handle,pendingStream)]=file;file.Header.CopyTo(sharedHeader,0);}
            }
            if(asset!=null)
            {
                if(headerIo==null&&files.TryGetValue((handle,pendingStream),out var indexed)&&indexed.Toc!.Entries.Count!=0)
                    asset.Memory.Span(asset.Header+(pendingStream?2369u:4707u),1)[0]=1;
                ReadCallback(asset.Memory,asset.Header,7);
            }
        }
        catch(Exception error){if(asset!=null){ReadCallback(asset.Memory,asset.Header,5);errors.Add(error.Message);}}
        finally{io=null;headerIo=null;pendingOwner=null;cancellation!.Dispose();cancellation=null;}
    }
    void CancelAndWaitExternalReads(T6SndBankRegistry.Handle owner)
    {
        ExternalReadTracker? tracker;
        lock(externalReadGate){if(!externalReads.Remove(owner,out tracker))return;}
        try{tracker.Cancellation.Cancel();}catch{}
        tracker.Idle.Wait();
        tracker.Cancellation.Dispose();
        tracker.Idle.Dispose();
    }
    void CloseFiles(T6SndBankRegistry.Handle owner)
    {CancelAndWaitExternalReads(owner);foreach(var key in files.Keys.Where(k=>k.Item1==owner).ToArray()){var file=files[key];file.Dispose();fileIds[file.FileId]=false;files.Remove(key);}resolver.Retire(owner);}
    void Error(T6SndBankRegistry.Asset asset,Exception? error=null)
    {
        var handle=registry.Identity(asset);asset.Memory.W32(asset.Header+4744,8);
        if(sequential==handle)sequential=null;
        var dependents=requests.Queue.Where(r=>r.State!=0&&r.FileOwner==handle&&r.Owner!=handle).Select(r=>r.Owner).Distinct().ToArray();
        requests.Retire(handle);CloseFiles(handle);
        foreach(uint runtime in new[]{asset.Header+32,asset.Header+2370})
        {uint id=asset.Memory.U32(runtime+8);if(id<64)fileIds[id]=false;asset.Memory.W32(runtime+8,uint.MaxValue);}
        if(error!=null)errors.Add(error.Message);Loaded?.Invoke(handle);
        foreach(var dependent in dependents){var linked=registry.Get(dependent);if(linked!=null)Error(linked,new InvalidDataException("External source file owner failed before resident completion."));}
    }
    internal void Advance(T6SndBankRegistry.Asset asset)
    {
        Owner();var memory=asset.Memory;uint bank=asset.Header;int state=asset.SourceState;
        if(state is 7 or 8)return;if(memory.U8(bank+4753)!=0){Error(asset);return;}
        bool pending=memory.U8(bank+4752)!=0;var handle=registry.Identity(asset);
        try
        {
            switch(state)
            {
                case 0:
                    if(sequential!=null)return;sequential=handle;
                    memory.W32(bank+40,uint.MaxValue);memory.W32(bank+2378,uint.MaxValue);
                    memory.Span(bank+2368,2).Clear();memory.Span(bank+4706,2).Clear();memory.W32(bank+4744,1);StartHeader(asset,true);break;
                case 1:case 3:
                    if(pending)return;bool streamed=state==1;uint runtime=bank+(streamed?32u:2370u);
                    sharedHeader.CopyTo(memory.Span(runtime+12,2048));
                    if(files.TryGetValue((handle,streamed),out var file))file.ValidateHeader();
                    StartToc(asset,streamed);memory.W32(bank+4744,(uint)(state+1));break;
                case 2:case 4:
                    if(pending)return;streamed=state==2;
                    if(files.TryGetValue((handle,streamed),out file))
                    {
                        if(file.Toc==null)throw new InvalidDataException("Source bank TOC completion has not published validated indices.");
                        resolver.PublishFileCompletion(handle,streamed,file.Toc);memory.Span(bank+(streamed?2368u:4706u),1)[0]=1;
                        ++CompletionVersion;
                    }
                    if(state==4){sequential=null;memory.W32(bank+4744,5);}
                    else if(memory.U8(bank+4754)!=0){StartHeader(asset,false);memory.W32(bank+4744,3);}
                    else{memory.W32(bank+4744,7);sequential=null;++CompletionVersion;Loaded?.Invoke(handle);}break;
                case 5:Enqueue(asset);memory.W32(bank+4744,6);break;
                case 6:if(memory.U32(bank+4716)==memory.U32(bank+4720)){memory.W32(bank+4744,7);++CompletionVersion;Loaded?.Invoke(handle);}break;
                default:throw new InvalidDataException("Source bank state is outside its actual state table.");
            }
        }
        catch(Exception error){Error(asset,error);}
    }
    void Enqueue(T6SndBankRegistry.Asset asset)
    {
        var m=asset.Memory;uint bank=asset.Header,storage=m.U32(bank+4724),data=m.U32(bank+4732),capacity=m.U32(bank+4720),bytes=m.U32(bank+4728);
        var selected=new List<(T6SndBankFile File,T6SndBank.Entry Entry,uint Offset)>();var seen=new HashSet<uint>();uint offset=0;
        var metadata=T6SndBank.Capture(m,bank,new HashSet<uint>());
        foreach(var alias in metadata.Aliases.SelectMany(l=>l.Variants))
        {
            if(alias.AssetId==0||alias.AssetType is 2 or 3||!seen.Add(alias.AssetId))continue;
            if(ResidentExists(alias.AssetId))continue;var found=resolver.Toc(alias.AssetId,false);if(found==null)continue;
            if(!files.TryGetValue((found.Value.Owner,false),out var file))throw new InvalidDataException("Source resident request has no owned file handle.");
            var entry=found.Value.Entry;
            if((uint)selected.Count>=capacity||offset>bytes||entry.Size>bytes-offset)throw new InvalidDataException("Source resident request exceeds authored entry/data capacity.");
            _=m.Span(checked(storage+(uint)selected.Count*20),20);_=m.Span(checked(data+offset),checked((int)entry.Size));
            selected.Add((file,entry,offset));offset=checked(offset+entry.Size);
        }
        if(selected.Count>2048-requests.QueueCount)throw new InvalidDataException("Source resident queue lacks admitted capacity.");
        m.W32(bank+4716,0);
        foreach(var item in selected)
        {
            var e=item.Entry;uint destination=data+item.Offset;
            requests.Enqueue((uint)item.File.FileId,e.Id,e.Offset,e.Size,destination,item.Offset,registry.Identity(asset),ct=>item.File.ReadSample(e,ct),item.File.Owner);
        }
        var sorted=selected.OrderBy(e=>e.Entry.Id).ToArray();
        for(int i=0;i<sorted.Length;++i)
        {
            var item=sorted[i];var entry=item.Entry;uint row=storage+(uint)i*20;
            m.W32(row,entry.Id);m.W32(row+4,entry.Size);m.W32(row+8,item.Offset);m.W32(row+12,entry.Frames);
            new byte[]{entry.RateIndex,entry.Channels,entry.Looping,entry.Format}.CopyTo(m.Span(row+16,4));
        }
        m.W32(bank+4720,(uint)selected.Count);m.W32(bank+4728,offset);requests.Sort();
    }
    bool ResidentExists(uint id)
    {
        foreach(var asset in registry.Slots)
        {
            if(asset==null)continue;var m=asset.Memory;uint entries=m.U32(asset.Header+4724),count=m.U32(asset.Header+4720);
            for(uint i=0;i<count;++i){uint row=checked(entries+i*20);if(m.U32(row)==id&&m.U32(row+8)!=uint.MaxValue)return true;}
        }
        return false;
    }
    internal bool Pump(bool loadGate=false)
    {
        Owner();if(registry.BankCount==0)return true;if(loadGate){LoadPercent=0;return false;}PollIo();
        requests.Pump(registry.Current,(row,bytes)=>
        {
            var asset=registry.Get(row.Owner)!;var m=asset.Memory;uint bank=asset.Header;
            bytes.CopyTo(m.Span(row.Destination,bytes.Length));uint count=m.U32(bank+4720),entries=m.U32(bank+4724);
            for(uint i=0;i<count;++i){uint entry=checked(entries+i*20);if(m.U32(entry)==row.AssetId)m.W32(entry+8,row.MemoryOffset);}
            m.W32(bank+4716,unchecked(m.U32(bank+4716)+1));
        },(row,error)=>{var asset=registry.Get(row.Owner);if(asset!=null)Error(asset,error);});
        foreach(var asset in registry.Slots){if(asset==null)continue;int old=asset.SourceState;if(old!=5)Advance(asset);if(old!=asset.SourceState)return false;}
        uint loaded=1,total=1;
        foreach(var asset in registry.Slots){if(asset==null)continue;if(asset.SourceState==5)Advance(asset);loaded=unchecked(loaded+asset.Memory.U32(asset.Header+4716));total=unchecked(total+asset.Memory.U32(asset.Header+4720));}
        LoadPercent=(float)((double)loaded/total);bool ready=true;
        foreach(var asset in registry.Slots){if(asset==null)continue;int old=asset.SourceState;Advance(asset);if(old!=asset.SourceState)return false;if(asset.SourceState is not(7 or 8))ready=false;}return ready;
    }
    internal T6SndBank.Sample? ReadExternalSample(uint id, bool streamed)
    {
        Owner();
        var found = resolver.Toc(id, streamed);
        if (found is null) return null;
        if (!files.TryGetValue((found.Value.Owner, streamed), out var file)) return null;
        byte[] bytes = file.ReadSample(found.Value.Entry, CancellationToken.None);
        var codec = T6SndBank.ValidatePayload(found.Value.Entry, bytes);
        return new(found.Value.Entry, codec, $"{file.Request.Filename}:{id:x8}", bytes);
    }

    internal Task<T6SndBank.Sample?>? TryStartExternalSampleRead(uint id, bool streamed, CancellationToken cancellation = default)
    {
        Owner();
        var found = resolver.Toc(id, streamed);
        if (found is null) return null;
        var owner = found.Value.Owner;
        if (!files.TryGetValue((owner, streamed), out var file)) return null;
        var entry = found.Value.Entry;
        ExternalReadTracker tracker;
        CancellationTokenSource linkedCts;
        lock (externalReadGate)
        {
            if (!externalReads.TryGetValue(owner, out tracker!))
            {
                tracker = new ExternalReadTracker();
                externalReads[owner] = tracker;
            }
            if (tracker.Cancellation.IsCancellationRequested)
                return null;
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(tracker.Cancellation.Token, cancellation);
            if (++tracker.ActiveCount == 1)
                tracker.Idle.Reset();
        }
        try
        {
            return Task.Run<T6SndBank.Sample?>(() =>
            {
                try
                {
                    byte[] bytes = file.ReadSample(entry, linkedCts.Token);
                    var codec = T6SndBank.ValidatePayload(entry, bytes);
                    return new T6SndBank.Sample(entry, codec, $"{file.Request.Filename}:{id:x8}", bytes);
                }
                catch
                {
                    return null;
                }
                finally
                {
                    linkedCts.Dispose();
                    lock (externalReadGate)
                    {
                        if (--tracker.ActiveCount == 0)
                            tracker.Idle.Set();
                    }
                }
            });
        }
        catch
        {
            linkedCts.Dispose();
            lock (externalReadGate)
            {
                if (--tracker.ActiveCount == 0)
                    tracker.Idle.Set();
            }
            throw;
        }
    }

    internal void Retire(T6SndBankRegistry.Handle handle)
    {
        Owner();
        if(pendingOwner==handle)
        {
            cancellation!.Cancel();try{io!.GetAwaiter().GetResult();if(headerIo!=null){var file=headerIo.GetAwaiter().GetResult();fileIds[file.FileId]=false;file.Dispose();}}catch(Exception){}
            io=null;headerIo=null;pendingOwner=null;cancellation.Dispose();cancellation=null;
        }
        var dependents=requests.Queue.Where(r=>r.State!=0&&r.FileOwner==handle&&r.Owner!=handle).Select(r=>r.Owner).Distinct().ToArray();
        requests.Retire(handle);CloseFiles(handle);if(sequential==handle)sequential=null;
        foreach(var dependent in dependents){var asset=registry.Get(dependent);if(asset!=null)Error(asset,new InvalidDataException("Resident file owner retired before its dependent request completed."));}
    }
    public void Dispose()
    {
        if(disposed)return;Owner();
        if(pendingOwner.HasValue)Retire(pendingOwner.Value);
        foreach(var handle in files.Keys.Select(k=>k.Item1).Distinct().ToArray())Retire(handle);
        T6SndBankRegistry.Handle[] remainingOwners;
        lock(externalReadGate)remainingOwners=externalReads.Keys.ToArray();
        foreach(var owner in remainingOwners)CancelAndWaitExternalReads(owner);
        requests.Dispose();disposed=true;
    }
}
