using T6.Content.Loader;

namespace T6.Game;

// Owned real file reads. Publication is qualified by a bank incarnation and
// happens only after CaptureExternal validates actual bytes and checksums.
// This is not the original asynchronous bank-state producer or an audio voice.
internal sealed class T6SndResidentLoad(T6SndBankRegistry registry,T6SndBankResolver resolver):IDisposable
{
    internal sealed record Completion(long Request,T6SndBankRegistry.Handle Owner,bool Streamed,
        string Filename,long RetainedBytes,int RetainedSamples);
    readonly List<Completion> completions=[];
    long request;bool disposed;
    internal IReadOnlyList<Completion> Completions=>Array.AsReadOnly(completions.ToArray());
    internal Completion ReadAndPublish(XAssetDatabase database,T6SndBankRegistry.Handle owner,bool streamed,IReadOnlySet<uint> selected)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(!registry.Current(owner))throw new InvalidOperationException("Sound load request belongs to a retired bank incarnation.");
        var asset=registry.Slots.First(a=>a!=null&&registry.Identity(a)==owner)!;
        var source=T6SndBank.Request(asset.Memory,checked(asset.Header+(streamed?32u:2370u)),streamed)
            ??throw new InvalidOperationException("The source linker declined this bank lane.");
        long identity=checked(++request);
        var file=T6SndBank.CaptureExternal(database,source,selected);
        // Recheck after I/O: an unloaded/swapped bank cannot receive completion.
        if(!registry.Current(owner))throw new InvalidOperationException("Sound bank retired while its real file request was reading.");
        resolver.PublishFileCompletion(owner,streamed,file);
        var result=new Completion(identity,owner,streamed,file.Filename,file.Samples.Values.Sum(s=>(long)s.Bytes.Length),file.Samples.Count);
        completions.Add(result);return result;
    }
    internal bool Fence(XAssetDatabase.ClientAssetReceipt receipt)
    {
        // Reads are synchronous and close their file handle before publication.
        // Retained payloads have independent storage and cannot borrow a zone.
        // No playback owner is installed by this isolated cohort.
        if(receipt.Transition==XAssetDatabase.ClientAssetTransition.Shutdown){Dispose();return true;}
        if(receipt.Asset!=null)
            foreach(var asset in registry.Slots.Where(a=>a?.Header==receipt.Asset.Header).ToArray())resolver.Retire(registry.Identity(asset!));
        if(receipt.Other!=null)
            foreach(var asset in registry.Slots.Where(a=>a?.Header==receipt.Other.Header).ToArray())resolver.Retire(registry.Identity(asset!));
        return true;
    }
    public void Dispose(){if(disposed)return;disposed=true;completions.Clear();resolver.Clear();}
}
