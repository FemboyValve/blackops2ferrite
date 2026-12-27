using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;
internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-cm-world")]
    static void CheckAuthoredFxCmWorld(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        // Same complete BSP scenes as fx_collision_client_oracle.py, unchanged005cae50.
        using var brushes = new T6FxCollisionWorld(FxCmFixture(false), [7]);
        T6FxCollision.Query Q(Vector3 a, Vector3 b) => new(a, b, new(-1,-2,-3), new(1,2,3), 0x2811);
        foreach (var c in new (Vector3 Start, Vector3 End, uint Bits, bool StartSolid, bool AllSolid)[]
        {
            (new(2,2,10),new(2,2,-10),0x3eb00000,false,false),
            (new(2,2,10),new(2,2,3),0x3f800000,false,false),
            (new(2,2,-5),new(2,2,-4),0,true,true),
            (new(2,2,-5),new(2,2,10),0x3f800000,true,false),
            (new(2,2,-5),new(2,2,-5),0,true,true)
        })
        {
            var hit = brushes.TraceResult(Q(c.Start,c.End));
            rig.Check(BitConverter.SingleToUInt32Bits(hit.Fraction)==c.Bits && hit.StartSolid==c.StartSolid && hit.AllSolid==c.AllSolid,
                "original005cae50 full BSP brush clip/start/escape/stationary fields");
        }
        var tie = brushes.TraceResult(Q(new(2,2,10),new(2,2,-10)));
        rig.Check(tie.SurfaceFlags==0x789 && tie.SourcePrimitive==1,"source leaf-brush list1,0 retains equal-distance winner");
        using var split = new T6FxCollisionWorld(FxCmFixture(false,true),[7]);
        var splitHit = split.TraceResult(Q(new(2,2,10),new(2,2,-10)));
        rig.Check(splitHit.SurfaceFlags==0x789 && splitHit.SourcePrimitive==1 && splitHit.Fraction==tie.Fraction,
            "original005cae50 BSP two-leaf split retains first child winner and full primitive segment");
        using var brushSplit = new T6FxCollisionWorld(FxCmFixture(false,false,true),[7]);
        var brushSplitHit = brushSplit.TraceResult(Q(new(2,2,10),new(2,2,-10)));
        rig.Check(brushSplitHit.SurfaceFlags==0x789 && brushSplitHit.SourcePrimitive==1 && brushSplitHit.Fraction==tie.Fraction,
            "original005cae50 leaf-brush split retains first child order and complete trace segment");
        using var terrain = new T6FxCollisionWorld(FxCmFixture(true),[7]);
        foreach (var c in new (Vector3 Start, Vector3 End, uint Bits, bool StartSolid, Vector3 Normal)[]
        {
            (new(2,2,10),new(2,2,-10),0x3eb00000,false,Vector3.UnitZ),
            (new(5,-.5f,10),new(5,-.5f,-10),0x3eb30032,false,new(0,-.4444444478f,.8958070874f)),
            (new(-.5f,-.5f,10),new(-.5f,-.5f,-10),0x3eb66666,false,new(-.4444444478f,-.4444444478f,.7777777910f)),
            (new(2,2,2.5f),new(2,2,-10),0,true,Vector3.UnitZ),
            (new(2,2,2.5f),new(2,2,2.5f),0,true,Vector3.Zero)
        })
        {
            var hit = terrain.TraceResult(Q(c.Start,c.End));
            rig.Check(BitConverter.SingleToUInt32Bits(hit.Fraction)==c.Bits && hit.StartSolid==c.StartSolid &&
                Vector3.Distance(hit.Normal,c.Normal)<1e-6f,"original005cae50 full BSP terrain face/edge/vertex/start/stationary");
            rig.Check(hit.SurfaceFlags==0x789 && hit.Contents==1,"first source root material survives shared partition visitation");
        }
        using var children = new T6FxCollisionWorld(FxCmFixture(true,false,false,true),[63]);
        var childHit = children.TraceResult(Q(new(2,2,10),new(2,2,-10)));
        rig.Check(childHit.SourceGroup==1 && childHit.SourcePrimitive==1 && childHit.SurfaceFlags==0x789 && childHit.Fraction==tie.Fraction,
            "original008839c0 child order partition1 then0 retains first equal-distance terrain winner");
        rig.Check(terrain.SharedMaterialPartitions==1,"shared partition distinct root-material association is retained");
        terrain.Dispose();
        bool retired=false; try { terrain.Trace(Q(Vector3.Zero,Vector3.One)); } catch (ObjectDisposedException) { retired=true; }
        rig.Check(retired,"retired CM query owner cannot use captured scene");
        var game = rig.Game; uint header = game.LevelClipMapHeader();
        int count=game.Database.Memory.I32(header+L.clipMap_t.triCount);
        uint address=game.Database.Memory.U32(header+L.clipMap_t.triEdgeIsWalkable);
        using var actual = new T6FxCollisionWorld(game.LevelCollision.ClipMapBlob,
            game.Database.Memory.Span(address,(count*3+7)/8));
        Console.WriteLine($"FX_CM_WORLD_AUDIT brushes={actual.BrushCount} triangles={actual.TriangleCount} sharedMaterialPartitions={actual.SharedMaterialPartitions}");
        rig.Check(actual.BrushCount>0 && actual.TriangleCount>0,"actual Raid complete authored CM capture, independently of flat provider filtering");
    }
    // Minimal serialized retail world hierarchy, with all arrays in the documented blob order.
    static byte[] FxCmFixture(bool terrain, bool split=false, bool brushSplit=false, bool aabbChildren=false)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        void V(float x,float y,float z) {w.Write(x);w.Write(y);w.Write(z);}
        w.Write(0x4d433654u);
        w.Write(1u); if(split)V(0,0,1);else V(1,0,0); w.Write(0f);w.Write((byte)(split?2:0));w.Write((byte)0);w.Write((ushort)0);
        w.Write(1u);w.Write(0u);w.Write((short)-1);w.Write((short)(split?-2:-1));
        w.Write(split?2u:1u);
        for(int i=0;i<(split?2:1);++i)
        {
            w.Write((ushort)0);w.Write((ushort)(terrain?(aabbChildren?1:2):0));w.Write(terrain?0:1);w.Write(terrain?1:0);
            V(-100,-100,-10);V(100,100,0);w.Write(i+1);w.Write((short)0);w.Write((ushort)0);
        }
        w.Write(brushSplit?4u:split?3u:2u);w.Write(new byte[20]);
        if(brushSplit)
        {w.Write((byte)2);w.Write((byte)0);w.Write((short)0);w.Write(1);w.Write(0f);w.Write(0f);w.Write((ushort)1);w.Write((ushort)2);}
        for(int i=0;i<(split||brushSplit?2:1);++i)
        {w.Write((byte)0);w.Write((byte)0);w.Write((short)(split||brushSplit?1:2));w.Write(1);w.Write((uint)i);w.Write(0u);w.Write(0u);}
        w.Write(2u);w.Write((ushort)1);w.Write((ushort)0);
        w.Write(2u);w.Write(0x456);w.Write(1);w.Write(0x789);w.Write(1);
        w.Write(2u);
        for(int b=0;b<2;++b)
        {
            V(-100,-100,-10);w.Write(1);V(100,100,0);w.Write(0u);w.Write(0u);
            for(int i=0;i<6;++i)w.Write(1);for(int i=0;i<6;++i)w.Write(b==0?0x123:0x789);
            w.Write(0u);w.Write(0u);w.Write(0);
        }
        w.Write(0u);w.Write(0u); // sides, brushVerts
        w.Write(aabbChildren?3u:2u);
        for(int i=0;i<(aabbChildren?3:2);++i)
        {V(5,5,0);w.Write((ushort)(i==0?1:0));w.Write((ushort)(aabbChildren&&i==0?2:0));V(5,5,.1f);w.Write(aabbChildren?(i==2?0:1):0);}
        w.Write(aabbChildren?2u:1u);
        for(int i=0;i<(aabbChildren?2:1);++i) {w.Write((byte)1);w.Write(new byte[3]);w.Write(i);w.Write(0);w.Write(0);}
        w.Write(3u);V(0,0,0);V(0,10,0);V(10,0,0);
        w.Write(aabbChildren?2u:1u);
        for(int i=0;i<(aabbChildren?2:1);++i) {w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)2);}
        w.Write(0u);w.Flush();return stream.ToArray();
    }
}
