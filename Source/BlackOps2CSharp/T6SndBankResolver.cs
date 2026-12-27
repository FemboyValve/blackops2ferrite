using T6.Content.Loader;

namespace T6.Game;

// Bank registration order belongs to the original client. Installed-file
// discovery is deliberately absent from this resolver.
internal sealed class T6SndBankResolver(T6SndBankRegistry registry)
{
    internal sealed record Result(T6SndBankRegistry.Handle Owner,bool Streamed,
        T6SndBank.Entry Entry,T6SndBank.Sample Sample);
    readonly Dictionary<(T6SndBankRegistry.Handle,bool),T6SndBank.FileBank> external=[];
    internal void PublishFileCompletion(T6SndBankRegistry.Handle owner,bool streamed,T6SndBank.FileBank file)
    {
        if(!registry.Current(owner))throw new InvalidOperationException("Sound file completion belongs to a retired bank incarnation.");
        var asset=registry.Slots.First(a=>a!=null&&registry.Identity(a)==owner)!;
        var request=T6SndBank.Request(asset.Memory,checked(asset.Header+(streamed?32u:2370u)),streamed);
        if(request==null||!file.LinkAuthenticated||file.Filename!=request.Filename||
            !file.LinkChecksum.Span.SequenceEqual(request.LinkChecksum.Span))
            throw new InvalidDataException("Sound file completion does not authenticate the registered linker owner.");
        external[(owner,streamed)]=file;
    }
    internal (T6SndBankRegistry.Handle Owner,T6SndBank.Entry Entry)? Toc(uint id,bool streamed)
    {
        Prune();
        foreach(var asset in registry.Slots)
        {
            if(asset==null)continue;var owner=registry.Identity(asset);
            if(!external.TryGetValue((owner,streamed),out var file))continue;
            int low=0,high=file.Entries.Count-1;
            while(low<=high)
            {
                int mid=low+(high-low)/2;var entry=file.Entries[mid];
                if(entry.Id<id)low=mid+1;else if(entry.Id>id)high=mid-1;else return(owner,entry);
            }
        }
        return null;
    }
    // ===== t6mp 0067dd60 SND_AssetBankFindEntry(id, &entry, &fid, streamed) =====
    // The 32 bank slots in order; a slot whose lane (stream +0x20 / load +0x942) has indicesLoaded (+0x920: bank +0x940 / +0x1262)
    // is searched (00528330) in that lane's validated TOC; the first hit wins.
    internal T6SndBank.Entry? FindEntry(uint id,bool streamed)
    {
        Prune();
        foreach(var asset in registry.Slots)
        {
            if(asset==null||asset.Memory.U8(asset.Header+(streamed?0x940u:0x1262u))==0)continue;
            if(!external.TryGetValue((registry.Identity(asset),streamed),out var file))continue;
            int low=0,high=file.Entries.Count-1;
            while(high>=low)
            {
                int mid=(low+high)/2;uint at=file.Entries[mid].Id;
                if(at<id)low=mid+1;else if(at>id)high=mid-1;else return file.Entries[mid];
            }
        }
        return null;
    }

    // ===== t6mp 00651980 SND_AssetBankFindLoaded(id, &entry, &data) =====
    // The 32 bank slots in order; a bank with loadedAssets.entryCount (+0x1270) != 0 is searched (00528330: signed bounds, unsigned
    // id compare) in loadedAssets.entries (+0x1274); a hit whose offset is not 0xffffffff wins, else the next bank.
    internal T6SndBank.Entry? FindLoaded(uint id)
    {
        foreach(var asset in registry.Slots)
        {
            if(asset==null)continue;
            var m=asset.Memory;uint count=m.U32(asset.Header+0x1270);
            if(count==0)continue;
            uint entries=m.U32(asset.Header+0x1274);
            int low=0,high=unchecked((int)count)-1;
            while(high>=low)
            {
                int mid=(low+high)/2;uint row=checked(entries+(uint)mid*20);uint at=m.U32(row);
                if(at<id)low=mid+1;
                else if(at>id)high=mid-1;
                else
                {
                    var raw=m.Span(row,20);
                    if(m.U32(row+8)!=uint.MaxValue)
                        return new T6SndBank.Entry(at,m.U32(row+4),m.U32(row+8),m.U32(row+12),raw[16],raw[17],raw[18],raw[19]);
                    break;
                }
            }
        }
        return null;
    }
    internal void Retire(T6SndBankRegistry.Handle owner)
    {external.Remove((owner,false));external.Remove((owner,true));}
    internal void Prune()
    {foreach(var key in external.Keys.Where(k=>!registry.Current(k.Item1)).ToArray())external.Remove(key);}
    internal void Clear()=>external.Clear();
    // Complete actual header/TOC/checksum reads publish the external indices.
    // They do not promote the source bank's separate resident READY state.
    internal Result? External(uint id,bool streamed)
    {
        Prune();
        foreach(var asset in registry.Slots)
        {
            if(asset==null)continue;
            var owner=registry.Identity(asset);
            if(!external.TryGetValue((owner,streamed),out var file))continue;
            int low=0,high=file.Entries.Count-1;
            while(low<=high)
            {
                int mid=low+(high-low)/2;var entry=file.Entries[mid];
                if(entry.Id<id)low=mid+1;
                else if(entry.Id>id)high=mid-1;
                else
                {
                    // First TOC hit wins even if this bounded capture did not
                    // retain the selected payload. Never search a later bank.
                    return file.Samples.TryGetValue(id,out var sample)?new(owner,streamed,entry,sample):null;
                }
            }
        }
        return null;
    }
    internal Result? Resident(uint id)
    {
        foreach(var asset in registry.Slots)
        {
            if(asset==null)continue;
            var m=asset.Memory;uint root=asset.Header,entries=m.U32(root+4724),data=m.U32(root+4732);
            int count=m.I32(root+4720);uint size=m.U32(root+4728);
            for(int i=0;i<count;++i)
            {
                uint p=checked(entries+(uint)(i*20));
                if(m.U32(p)!=id||m.U32(p+8)==uint.MaxValue)continue;
                var raw=m.Span(p,20);var entry=new T6SndBank.Entry(id,m.U32(p+4),m.U32(p+8),m.U32(p+12),raw[16],raw[17],raw[18],raw[19]);
                if(data==0||entry.Offset>size||entry.Size>size-entry.Offset)throw new InvalidDataException("Source resident entry exceeds owned bytes.");
                var captured=T6SndBank.Capture(m,root,new HashSet<uint>{id});
                if(!captured.InlineSamples.TryGetValue(id,out var sample))throw new InvalidDataException("Source resident hit has no owned payload.");
                return new(registry.Identity(asset),false,entry,sample);
            }
        }
        return null;
    }
}
