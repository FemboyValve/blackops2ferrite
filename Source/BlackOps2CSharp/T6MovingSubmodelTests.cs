using System.Numerics;
using System.Buffers.Binary;
using System.Text.Json;
using T6.Content.Loader;

namespace T6.Game;
internal sealed partial class T6ServerGame
{
    [HudSuite("moving-submodel-cm")]
    static void CheckMovingSubmodel(T6HudRig rig)
    {
        static float F(byte[] data,int offset)=>BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset)));
        static uint U(byte[] data,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        static Vector3 V(JsonElement a)=>new(a[0].GetSingle(),a[1].GetSingle(),a[2].GetSingle());
        string? path=Environment.GetEnvironmentVariable("T6_MOVING_SUBMODEL_ORACLE");
        for(string? d=AppContext.BaseDirectory;path==null && d!=null;d=Path.GetDirectoryName(d))
        {string candidate=Path.Combine(d,"Tests","LaneHOracle","Data","moving_submodel_client.json");if(File.Exists(candidate))path=candidate;}
        using var document=JsonDocument.Parse(File.ReadAllText(path ?? throw new FileNotFoundException("Original moving-submodel transactions missing")));
        using var world=new T6FxCollisionWorld(FxCmFixture(false),[7]);
        using var terrain=new T6FxCollisionWorld(FxCmFixture(true),[7]);
        var leaf=new T6ClipMap.Leaf(0,0,1,0,new(-100,-100,-10),new(100,100,0),1,0);
        int cases=0;
        foreach(var c in document.RootElement.EnumerateArray())
        {
            ++cases;string name=c.GetProperty("name").GetString()!;
            byte[] before=Convert.FromHexString(c.GetProperty("before").GetString()!),after=Convert.FromHexString(c.GetProperty("after").GetString()!);
            var prior=new T6CmTrace.Result(F(before,16),new(F(before,0),F(before,4),F(before,8)),U(before,20),U(before,24),
                before[43]!=0,before[42]!=0,before[44]!=0,uint.MaxValue,uint.MaxValue);
            bool isTerrain=name.StartsWith("terrain-");
            var activeLeaf=isTerrain?leaf with { BrushContents=0,TerrainContents=1,CollAabbCount=2 }:leaf;
            var actual=(isTerrain?terrain:world).TraceSubmodel(activeLeaf,V(c.GetProperty("start")),V(c.GetProperty("end")),V(c.GetProperty("mins")),
                V(c.GetProperty("maxs")),V(c.GetProperty("origin")),V(c.GetProperty("angles")),1,prior);
            rig.Check(BitConverter.SingleToUInt32Bits(actual.Fraction)==U(after,16),name+" original exact fraction");
            Vector3 expected=new(F(after,0),F(after,4),F(after,8));
            rig.Check(Vector3.Distance(actual.Normal,expected)<1e-7f,name+" original normal (native trigonometry float rounding)");
            rig.Check(actual.SurfaceFlags==U(after,20)&&actual.Contents==U(after,24),name+" original surface/content merge");
            rig.Check(actual.AllSolid==(after[42]!=0)&&actual.StartSolid==(after[43]!=0)&&actual.Walkable==(after[44]!=0),name+" original solidity and pre-transform walkability");
        }
        rig.Check(cases>=20,"full unchanged original transformed brush and terrain transactions");
        using var isolation=rig.Isolate();var game=rig.Game;
        var source=game.MovingCollisionWorld();
        rig.Check(game.movingCollisionLeaves.Length>1&&source.BrushCount>0,"actual loaded map immutable CModel leaf/brush capture");
        game.RetireMovingCollisionWorld();
        bool retired=false;try{source.TraceSubmodel(leaf,Vector3.Zero,Vector3.One,Vector3.Zero,Vector3.Zero,Vector3.Zero,Vector3.Zero,1,default);}catch(ObjectDisposedException){retired=true;}
        rig.Check(retired&&game.movingCollisionLeaves.Length==0,"retired map owner releases submodel leaves and rejects stale query");
        rig.Check(!ReferenceEquals(source,game.MovingCollisionWorld()),"retired map capture is rebuilt under current map ownership");
        game.RetireMovingCollisionWorld();
    }
}
