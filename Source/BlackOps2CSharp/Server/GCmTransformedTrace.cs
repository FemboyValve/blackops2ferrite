using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    T6FxCollisionWorld? movingCollisionWorld;
    uint movingCollisionHeader;
    object? movingCollisionZone;
    T6ClipMap.Leaf[] movingCollisionLeaves = [];

    void RetireMovingCollisionWorld()
    {
        movingCollisionWorld?.Dispose(); movingCollisionWorld = null;
        movingCollisionHeader = 0; movingCollisionZone = null; movingCollisionLeaves = [];
    }

    T6FxCollisionWorld MovingCollisionWorld()
    {
        uint header = LevelClipMapHeader(); var zone = Database.LevelZone;
        if (movingCollisionWorld is not null && movingCollisionHeader == header &&
            ReferenceEquals(zone, movingCollisionZone)) return movingCollisionWorld;
        RetireMovingCollisionWorld();
        XMemory m = Database.Memory;
        int count = m.I32(header + L.clipMap_t.numSubModels);
        uint models = m.U32(header + L.clipMap_t.cmodels);
        if (count <= 0 || models == 0) throw Trap(0x00556490, "CM_Trace has no captured collision models");
        var leaves = new T6ClipMap.Leaf[count];
        for (int i = 0; i < count; ++i)
        {
            uint leaf = models + checked((uint)(i*L.cmodel_t.Size)) + L.cmodel_t.leaf;
            Vector3 V(uint offset) => new(m.F32(leaf+offset),m.F32(leaf+offset+4),m.F32(leaf+offset+8));
            leaves[i] = new(m.U16(leaf+L.cLeaf_s.firstCollAabbIndex),m.U16(leaf+L.cLeaf_s.collAabbCount),
                m.I32(leaf+L.cLeaf_s.brushContents),m.I32(leaf+L.cLeaf_s.terrainContents),
                V(L.cLeaf_s.mins),V(L.cLeaf_s.maxs),m.I32(leaf+L.cLeaf_s.leafBrushNode),m.I16(leaf+L.cLeaf_s.cluster));
        }
        int tris = m.I32(header+L.clipMap_t.triCount);
        uint edgeAddress = m.U32(header+L.clipMap_t.triEdgeIsWalkable);
        if (tris < 0 || tris != 0 && edgeAddress == 0)
            throw Trap(0x00556490, "CM_Trace authored triangle edge ownership is invalid");
        var world = new T6FxCollisionWorld(LevelCollision.ClipMapBlob,
            tris == 0 ? [] : m.Span(edgeAddress,checked((tris*3+7)/8)));
        if (world.TriangleCount != tris) { world.Dispose(); throw Trap(0x00556490,"CM_Trace captured map geometry mismatch"); }
        try { foreach(var leaf in leaves)world.ValidateSubmodelLeaf(leaf); }
        catch { world.Dispose(); throw; }
        movingCollisionWorld = world; movingCollisionLeaves = leaves;
        movingCollisionHeader = header; movingCollisionZone = zone;
        return world;
    }

    internal void CM_TransformedSubmodelTrace(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
        uint model, uint mask, Vector3 origin, Vector3 angles, ref T6Trace trace)
    {
        var world = MovingCollisionWorld();
        if (model == 0 || model >= movingCollisionLeaves.Length)
            throw Trap(0x00556490,$"CM_Trace submodel handle {model} is outside the captured map");
        var prior = new T6CmTrace.Result(trace.Fraction,trace.Normal,trace.Sflags,trace.Cflags ?? 0,
            trace.StartSolid,trace.AllSolid,trace.Walkable,uint.MaxValue,uint.MaxValue);
        var hit = world.TraceSubmodel(movingCollisionLeaves[model],start,end,mins,maxs,origin,angles,mask,prior);
        trace = trace with { Fraction=hit.Fraction,Normal=hit.Normal,Sflags=hit.SurfaceFlags,
            Cflags=hit.Contents,StartSolid=hit.StartSolid,AllSolid=hit.AllSolid,Walkable=hit.Walkable };
    }
}
