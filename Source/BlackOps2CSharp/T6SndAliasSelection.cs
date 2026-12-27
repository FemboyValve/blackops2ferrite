namespace T6.Game;

// Original client 00453300, context lookup 005a8950 and LCG 00470cc0.
// This owner selects captured bank rows. Voice admission and playback are separate.
internal sealed class T6SndAliasSelection
{
    internal sealed class ContextSnapshot
    {
        readonly uint[] types, global, entity;
        readonly bool clientMode;
        internal ContextSnapshot(bool clientMode, ReadOnlySpan<uint> types,
            ReadOnlySpan<uint> global, ReadOnlySpan<uint> entity)
        {
            if(types.Length>16 || global.Length!=16 || entity.Length is not 0 and not 16)
                throw new ArgumentException("Sound context capture requires the actual bounded driver/global/entity lanes.");
            this.clientMode=clientMode; this.types=types.ToArray();
            this.global=global.ToArray(); this.entity=entity.ToArray();
        }
        internal bool Matches(T6SndBank.Alias alias,uint handle)
        {
            if(alias.ContextType==0) return true;
            int index=clientMode ? Array.IndexOf(types,alias.ContextType) : 0;
            bool hasEntity=(handle&0xfff)<0x700;
            if(hasEntity && (entity.Length!=16 || index<0))
                throw new InvalidDataException("Sound entity context requires an authenticated driver index and retained entity lanes.");
            // Native looks up the entity lane before its contextValue==0 test.
            uint entityValue=hasEntity ? entity[index] : 0;
            return hasEntity && alias.ContextValue==entityValue || alias.ContextValue==0 ||
                alias.ContextValue==(index<0 ? 0 : global[index]);
        }
    }

    // Shared by all list owners in one sound game state. The actual CRT delegate
    // must use the existing shared CRT stream; no private substitute is installed.
    internal sealed class RandomState(uint seed,Func<int> crtRandom)
    {
        internal uint Seed=seed;
        internal readonly Func<int> CrtRandom=crtRandom ?? throw new ArgumentNullException(nameof(crtRandom));
    }
    readonly T6SndBank.AliasList list;
    internal int Sequence { get; private set; }
    internal T6SndAliasSelection(T6SndBank.AliasList list)
    {
        this.list=list ?? throw new ArgumentNullException(nameof(list));
        Sequence=list.InitialSequence;
    }
    static int Lcg(ref uint seed)
    {
        seed=unchecked(seed*0x41c64e6d+0x3039);
        int signed=unchecked((int)seed);
        return unchecked((signed+((signed>>31)&0xffff))>>16)&0x7fff;
    }
    internal T6SndBank.Alias? Select(uint objectId,uint handle,ContextSnapshot contexts,RandomState random)
    {
        ArgumentNullException.ThrowIfNull(contexts); ArgumentNullException.ThrowIfNull(random);
        Span<int> candidates=stackalloc int[64]; int count=0;
        for(int i=0;i<Math.Min(list.Variants.Count,64);++i)
            if(contexts.Matches(list.Variants[i],handle)) candidates[count++]=i;
        if(count==0) return null;
        if(count==1) return list.Variants[candidates[0]];
        int selected;
        if((list.Variants[candidates[0]].Flags0&0x80000000)!=0)
        {
            if(list.SourceAddress==0) throw new InvalidDataException("Deterministic sound selection requires captured source list identity.");
            uint seed=unchecked(list.SourceAddress+objectId); selected=Lcg(ref seed)%count;
        }
        else if(random.Seed!=0) selected=Lcg(ref random.Seed)%count;
        else
        {
            selected=-1; int attempts=0;
            while(selected==-1 || attempts<100 && count>2 && selected==Sequence)
            {
                int value=random.CrtRandom();
                if((uint)value>0x7fff) throw new InvalidDataException("Sound selector requires the actual 15-bit CRT rand result.");
                selected=value%count; ++attempts;
            }
        }
        Sequence=selected; // Filtered candidate index, not source row index.
        return list.Variants[candidates[selected]];
    }
}
