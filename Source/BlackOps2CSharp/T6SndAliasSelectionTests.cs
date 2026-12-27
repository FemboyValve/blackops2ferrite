namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-alias-selection")]
    static void CheckAuthoredSoundAliasSelection(T6HudRig rig)
    {
        static T6SndBank.Alias Row(int i,uint type=0,uint value=0,uint flags=0)=>
            new($"alias{i}",(uint)i,"","",(uint)i,"",flags,0,0,type,value,0,0,ReadOnlyMemory<byte>.Empty);
        static T6SndBank.AliasList List(int count,int sequence=-1,uint flags=0)=>
            new("fixture",1,sequence,Array.AsReadOnly(Enumerable.Range(0,count).Select(i=>Row(i,flags:flags)).ToArray()))
            { SourceAddress=0x40000360 };
        static T6SndAliasSelection.ContextSnapshot Context(uint secondEntity=0,uint secondGlobal=0)
        {
            uint[] e=new uint[16],g=new uint[16];e[0]=99;e[1]=secondEntity;g[0]=99;g[1]=secondGlobal;
            return new(true,new uint[]{0x1111,0x2222},g,e);
        }
        var context=Context();
        uint crt=1;
        int Rand(){crt=unchecked(crt*0x343fd+0x269ec3);return (int)(crt>>16&0x7fff);}
        var random=new T6SndAliasSelection.RandomState(1,Rand);
        var empty=new T6SndAliasSelection(List(0));
        rig.Check(empty.Select(1022,1022,context,random)==null && empty.Sequence==-1 && random.Seed==1 && crt==1,
            "original empty alias list preserves both random streams and sequence");
        var single=new T6SndAliasSelection(List(1,17));
        rig.Check(single.Select(1022,1022,context,random)?.Id==0 && single.Sequence==17 && random.Seed==1 && crt==1,
            "original singleton bypasses random choice and sequence write");
        foreach(var fixture in new (uint Seed,uint Next,int Index)[]{
            (1,1103527590,2),(17,1579902326,3),(uint.MaxValue,3191464396,2),(0x80000000,2147495993,1)})
        {
            random.Seed=fixture.Seed;crt=1;var select=new T6SndAliasSelection(List(4));
            rig.Check(select.Select(1022,1022,context,random)?.Id==(uint)fixture.Index &&
                select.Sequence==fixture.Index && random.Seed==fixture.Next && crt==1,
                "unchanged00453300/00470cc0 literal signed LCG fixture");
        }
        foreach(var fixture in new (int Count,int Index,uint Crt)[]{
            (2,1,2745024),(3,1,415139642),(64,41,2745024),(65,41,2745024)})
        {
            random.Seed=0;crt=1;var select=new T6SndAliasSelection(List(fixture.Count,2));
            rig.Check(select.Select(1022,1022,context,random)?.Id==(uint)fixture.Index &&
                select.Sequence==fixture.Index && random.Seed==0 && crt==fixture.Crt,
                "unchanged client actual CRT repeat policy and first64 variant cap");
        }
        random.Seed=17;crt=1;var deterministic=new T6SndAliasSelection(List(4,flags:0x80000000));
        rig.Check(deterministic.Select(7,1022,context,random)?.Id==1 && deterministic.Sequence==1 && random.Seed==17 && crt==1,
            "native captured list address plus object identity uses local deterministic seed");
        T6SndBank.AliasList Filter(uint type,uint valueBase)=>new("filtered",1,17,
            Array.AsReadOnly(Enumerable.Range(0,3).Select(i=>Row(i,type,valueBase+(uint)i)).ToArray())) {SourceAddress=0x40000360};
        var noMatch=new T6SndAliasSelection(Filter(0x1111,7));
        rig.Check(noMatch.Select(1022,1022,context,random)==null && noMatch.Sequence==17,
            "native no eligible context leaves sequence unchanged");
        var entity=new T6SndAliasSelection(Filter(0x2222,1));
        rig.Check(entity.Select(1022,1022,Context(2),random)?.Id==1 && entity.Sequence==17,
            "context type selects actual driver slot1 instead of recovered slot0 shortcut");
        var global=new T6SndAliasSelection(Filter(0x2222,1));
        rig.Check(global.Select(1022,0xfff,Context(secondGlobal:3),random)?.Id==2 && global.Sequence==17,
            "native non-entity handle matches actual global context slot1");
        var unknown=new T6SndAliasSelection(Filter(0x9999,1));
        rig.Check(unknown.Select(1022,0xfff,context,random)==null,
            "native unknown driver type returns zero global context");
        bool rejected=false;
        try{unknown.Select(1022,1022,context,random);}catch(InvalidDataException){rejected=true;}
        rig.Check(rejected && unknown.Sequence==17,"malformed unknown entity context is explicitly rejected before native out-of-range read");
        uint[] types={0x1111,0x2222},g=new uint[16],e=new uint[16];e[1]=2;
        var owned=new T6SndAliasSelection.ContextSnapshot(true,types,g,e);Array.Clear(types);Array.Clear(g);Array.Clear(e);
        rig.Check(new T6SndAliasSelection(Filter(0x2222,1)).Select(1022,1022,owned,random)?.Id==1,
            "retained context lanes survive original driver/provider mutation");
        var filteredList=new T6SndBank.AliasList("indices",1,-1,Array.AsReadOnly(new[]{
            Row(0,0x1111,7),Row(1),Row(2,0x1111,7),Row(3),Row(4)})){SourceAddress=0x40000360};
        random.Seed=1;var filtered=new T6SndAliasSelection(filteredList);
        rig.Check(filtered.Select(1022,1022,context,random)?.Id==4 && filtered.Sequence==2,
            "source sequence stores filtered candidate index rather than original row index");
        int calls=0;var repeated=new T6SndAliasSelection(List(3,2));
        rig.Check(repeated.Select(1022,1022,context,new(0,()=>{++calls;return 2;}))?.Id==2 && calls==100,
            "source repeat avoidance is bounded to100 actual CRT calls");
        rig.Check(filteredList.InitialSequence==-1,"runtime selection does not mutate captured initial alias sequence");
    }
}
