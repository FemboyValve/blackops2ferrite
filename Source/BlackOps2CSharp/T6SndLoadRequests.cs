using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

// The source queue contains 2048 rows and sixteen asynchronous active slots.
// Worker threads own file bytes only; source memory publication stays on Pump.
internal sealed class T6SndLoadRequests:IDisposable
{
    internal sealed class Row
    {
        internal uint FileId,FileOffset,Size,Destination,MemoryOffset,State,AssetId,Bank,StreamRequestId=uint.MaxValue,LoadId;
        internal T6SndBankRegistry.Handle Owner,FileOwner;
        internal Func<CancellationToken,byte[]>? Read;
        internal readonly CancellationTokenSource Cancellation=new();
        internal Task<byte[]>? Work;
        internal byte[] Image()
        {
            byte[] bytes=new byte[40];uint[] words=[FileId,FileOffset,Size,Destination,MemoryOffset,State,AssetId,Bank,StreamRequestId,LoadId];
            for(int i=0;i<words.Length;++i)BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i*4),words[i]);return bytes;
        }
        internal Row ActiveCopy()=>new(){FileId=FileId,FileOffset=FileOffset,Size=Size,Destination=Destination,MemoryOffset=MemoryOffset,
            State=2,AssetId=AssetId,Bank=Bank,StreamRequestId=StreamRequestId,LoadId=LoadId,Owner=Owner,FileOwner=FileOwner,Read=Read};
    }
    readonly List<Row> queue=[];readonly Row?[] active=new Row?[16];uint identity;bool disposed;
    internal int QueueCount=>queue.Count;
    internal IReadOnlyList<Row> Queue=>queue.AsReadOnly();
    internal IReadOnlyList<Row?> Active=>Array.AsReadOnly(active);
    internal uint Identity=>identity;
    internal Row Enqueue(uint file,uint id,uint offset,uint size,uint destination,uint memoryOffset,T6SndBankRegistry.Handle owner,
        Func<CancellationToken,byte[]> read,T6SndBankRegistry.Handle fileOwner=default)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(queue.Count>=2048)throw new InvalidDataException("Source resident queue exceeds 2048 rows.");
        var row=new Row(){FileId=file,AssetId=id,FileOffset=offset,Size=size,Destination=destination,MemoryOffset=memoryOffset,
            Owner=owner,FileOwner=fileOwner==default?owner:fileOwner,Bank=owner.Header,State=3,LoadId=identity,Read=read};identity=unchecked(identity+1);queue.Add(row);return row;
    }
    internal static int Compare(Row a,Row b)
    {
        int value=((int)b.State).CompareTo((int)a.State);if(value!=0)return value;
        value=unchecked((int)a.FileId).CompareTo(unchecked((int)b.FileId));
        return value!=0?value:unchecked((int)a.FileOffset).CompareTo(unchecked((int)b.FileOffset));
    }
    internal void Sort()=>queue.Sort(Compare);
    internal Row? Next()=>queue.FirstOrDefault(r=>r.State==3);
    internal static uint CallbackState(uint prior,int status)=>status is 1 or 2 or 3 or 5 or 6 or 7?1u:prior;
    internal void Pump(Func<T6SndBankRegistry.Handle,bool> current,Action<Row,byte[]> publish,Action<Row,Exception> fail)
    {
        ObjectDisposedException.ThrowIf(disposed,this);bool busy=false;
        for(int i=0;i<active.Length;++i)
        {
            var row=active[i];
            if(row!=null)
            {
                if(!row.Work!.IsCompleted){busy=true;continue;}
                try
                {
                    byte[] bytes=row.Work.GetAwaiter().GetResult();row.State=CallbackState(row.State,7);
                    if(current(row.Owner))publish(row,bytes);
                }
                catch(Exception error){if(current(row.Owner))fail(row,error);}
                var queued=queue.FirstOrDefault(q=>q.LoadId==row.LoadId);if(queued!=null)queued.State=0;
                row.Cancellation.Dispose();active[i]=null;busy=true;
            }
            var next=Next();
            if(next!=null)
            {
                next.State=2;row=next.ActiveCopy();
                row.Work=Task.Run(()=>row.Read!(row.Cancellation.Token),row.Cancellation.Token);active[i]=row;busy=true;
            }
        }
        if(!busy){foreach(var row in queue)row.Cancellation.Dispose();queue.Clear();identity=0;}
    }
    internal void Retire(T6SndBankRegistry.Handle owner)
    {
        for(int i=0;i<active.Length;++i)
        {
            var row=active[i];if(row==null||row.Owner!=owner&&row.FileOwner!=owner)continue;
            row.Cancellation.Cancel();try{row.Work!.GetAwaiter().GetResult();}catch(Exception){}
            row.Cancellation.Dispose();active[i]=null;
        }
        foreach(var row in queue.Where(r=>r.Owner==owner||r.FileOwner==owner)){row.State=0;row.Read=null;}
    }
    public void Dispose()
    {
        if(disposed)return;
        foreach(var owner in active.Where(r=>r!=null).Select(r=>r!.Owner).Distinct().ToArray())Retire(owner);
        foreach(var row in queue)row.Cancellation.Dispose();queue.Clear();disposed=true;
    }
}
