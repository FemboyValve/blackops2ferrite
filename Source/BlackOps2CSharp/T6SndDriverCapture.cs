using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// Zone data only. Runtime effects, groups, listeners and voice state are retained
// by the client sound owner; no zone address is carried into playback.
internal static class T6SndDriverCapture
{
    internal sealed record Curve(string Name,uint Id,IReadOnlyList<Vector2> Points);
    internal sealed record Pan(string Name,uint Id,float Front,float Back,float Center,float Lfe,float Left,float Right);
    internal sealed record Group(string Name,string ParentName,uint Id,uint ParentIndex,int Category,ushort Sp,ushort Mp);
    internal sealed record Context(uint Type,IReadOnlyList<uint> Values);
    internal sealed record Row(string Name,uint Id,ReadOnlyMemory<byte> Numeric);
    internal sealed record Driver(string Name,IReadOnlyList<Group> Groups,IReadOnlyList<Curve> Curves,
        IReadOnlyList<Pan> Pans,IReadOnlyList<Row> DuckGroups,IReadOnlyList<Context> Contexts,
        IReadOnlyList<Row> Masters,IReadOnlyList<Row> VoiceDucks,IReadOnlyList<Row> Futzes);
    internal sealed record Limits(int Rows=4096,long Bytes=4*1024*1024);

    internal static Driver Capture(XMemory memory,uint header,Limits? limits=null)
    {
        limits??=new();
        if(limits.Rows<0||limits.Bytes<0)throw new ArgumentOutOfRangeException(nameof(limits));
        long used=0;int rows=0;
        string Inline(uint p,int bytes)
        {
            var data=memory.Span(p,bytes);int end=data.IndexOf((byte)0);
            if(end<0)throw new InvalidDataException("Source audio fixed name is not terminated.");
            return System.Text.Encoding.Latin1.GetString(data[..end]);
        }
        uint[] Addresses(int countOffset,int tableOffset,int stride)
        {
            int count=memory.I32(checked(header+(uint)countOffset));uint pointer=memory.U32(checked(header+(uint)tableOffset));
            if(count<0||count>limits.Rows-rows||count!=0&&pointer==0)
                throw new InvalidDataException("Source audio driver has an invalid or excessive row table.");
            long bytes=checked((long)count*stride);
            if(bytes>limits.Bytes-used)throw new InvalidDataException("Source audio driver exceeds captured byte budget.");
            rows+=count;used+=bytes;
            if(count!=0)memory.Span(pointer,checked((int)bytes));
            return Enumerable.Range(0,count).Select(i=>checked(pointer+(uint)(i*stride))).ToArray();
        }
        IReadOnlyList<Row> Raw(int count,int pointer,int stride)=>Array.AsReadOnly(Addresses(count,pointer,stride)
            .Select(p=>new Row(Inline(p,32),memory.U32(p+32),memory.Span(p+36,stride-36).ToArray())).ToArray());
        var groups=Array.AsReadOnly(Addresses(L.SndDriverGlobals.groupCount,L.SndDriverGlobals.groups,L.SndVolumeGroup.Size)
            .Select(p=>new Group(Inline(p,32),Inline(p+32,32),memory.U32(p+64),memory.U32(p+68),memory.I32(p+72),memory.U16(p+76),memory.U16(p+78))).ToArray());
        var curves=Array.AsReadOnly(Addresses(L.SndDriverGlobals.curveCount,L.SndDriverGlobals.curves,L.SndCurve.Size)
            .Select(p=>new Curve(Inline(p,32),memory.U32(p+32),Array.AsReadOnly(Enumerable.Range(0,8)
                .Select(i=>new Vector2(memory.F32(p+36+(uint)i*8),memory.F32(p+40+(uint)i*8))).ToArray()))).ToArray());
        var pans=Array.AsReadOnly(Addresses(L.SndDriverGlobals.panCount,L.SndDriverGlobals.pans,L.SndPan.Size)
            .Select(p=>new Pan(Inline(p,32),memory.U32(p+32),memory.F32(p+36),memory.F32(p+40),memory.F32(p+44),memory.F32(p+48),memory.F32(p+52),memory.F32(p+56))).ToArray());
        uint name=memory.U32(header);
        return new(name==0?"":memory.CString(name),groups,curves,pans,
            Raw(L.SndDriverGlobals.duckGroupCount,L.SndDriverGlobals.duckGroups,36),
            Array.AsReadOnly(Addresses(L.SndDriverGlobals.contextCount,L.SndDriverGlobals.contexts,36)
                .Select(p=>new Context(memory.U32(p),Array.AsReadOnly(Enumerable.Range(0,8).Select(i=>memory.U32(p+4+(uint)i*4)).ToArray()))).ToArray()),
            Raw(L.SndDriverGlobals.masterCount,L.SndDriverGlobals.masters,240),
            Raw(L.SndDriverGlobals.voiceDuckCount,L.SndDriverGlobals.voiceDucks,60),
            Raw(L.SndDriverGlobals.futzCount,L.SndDriverGlobals.futzes,100));
    }

    // SetVoiceStartInfo group ancestry, actual MP attenuation ushort and source
    // 100-parent bound. An invalid parent cannot turn into a unit-volume group.
    internal static float GroupScalar(Driver driver,uint first)
    {
        float value=1,scale=BitConverter.UInt32BitsToSingle(0x37800080);
        for(int i=0;first!=uint.MaxValue&&i<100;++i)
        {
            if(first>=driver.Groups.Count)throw new InvalidDataException("Source audio group parent exceeds captured table.");
            var group=driver.Groups[(int)first];value=(group.Mp*scale)*value;first=group.ParentIndex;
        }
        return value;
    }
}
