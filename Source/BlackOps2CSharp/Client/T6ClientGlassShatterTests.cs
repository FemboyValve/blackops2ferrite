using System.Numerics;
using T6.Content;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6ClientGlassShatterTests
{
    [HudSuite("glass-shatter")]
    static void GlassShatter(T6HudRig rig)
    {
        TestPolygonFracturing(rig);
        TestBallisticsFadeAndReset(rig);
        TestGameStateGateAndLiveGlass(rig);
    }

    static void TestPolygonFracturing(T6HudRig rig)
    {
        // Rectangular 64x48 pane fractured with maxShards = 12
        ReadOnlySpan<Vector2> rect =
        [
            new(0f, 0f),
            new(64f, 0f),
            new(64f, 48f),
            new(0f, 48f),
        ];

        var rectShards = T6ClientGlassShards.FractureOutline(rect, minShardSize: 4f, maxShardSize: 16f, maxShards: 12);
        rig.Check(rectShards.Count > 2, "rectangular pane fractures into multiple shards");
        rig.Check(rectShards.Count <= 12, "rectangular pane shard count respects maxShards");

        float totalArea = 0f;
        for (int i = 0; i < rectShards.Count; ++i)
        {
            float area = rectShards[i].Area;
            rig.Check(float.IsFinite(area) && area > 1e-3f, "rectangular shard triangle is non-degenerate");
            totalArea += area;
        }
        rig.Check(MathF.Abs(totalArea - 64f * 48f) < 1e-2f, "fractured rectangular shard areas sum to original pane area");

        // Concave L-shaped polygon
        ReadOnlySpan<Vector2> lShape =
        [
            new(0f, 0f),
            new(60f, 0f),
            new(60f, 20f),
            new(20f, 20f),
            new(20f, 60f),
            new(0f, 60f),
        ];
        var lShards = T6ClientGlassShards.FractureOutline(lShape, minShardSize: 4f, maxShardSize: 18f, maxShards: 16);
        rig.Check(lShards.Count >= 4 && lShards.Count <= 16, "concave outline fractures within maxShards bound");
        float lArea = 0f;
        for (int i = 0; i < lShards.Count; ++i)
        {
            float area = lShards[i].Area;
            rig.Check(float.IsFinite(area) && area > 1e-3f, "concave shard triangle is non-degenerate");
            lArea += area;
        }
        float expectedLArea = 60f * 20f + 20f * 40f;
        rig.Check(MathF.Abs(lArea - expectedLArea) < 1e-2f, "fractured concave shard areas sum to original polygon area");

        // Global per-pane cap clamp
        var capped = T6ClientGlassShards.FractureOutline(rect, minShardSize: 1f, maxShardSize: 2f, maxShards: 500);
        rig.Check(capped.Count <= T6ClientGlassShards.MaxShardsPerPane, "fracture count clamps to MaxShardsPerPane");
    }

    static void TestBallisticsFadeAndReset(T6HudRig rig)
    {
        var shards = new T6ClientGlassShards();
        ReadOnlySpan<Vector2> rect =
        [
            new(-16f, -16f),
            new(16f, -16f),
            new(16f, 16f),
            new(-16f, 16f),
        ];

        shards.SpawnFromOutline(
            glassIndex: 7,
            materialHeader: 0x1000u,
            outline: rect,
            axis0: Vector3.UnitX,
            axis1: Vector3.UnitZ,
            axis2: Vector3.UnitY,
            outlineOrigin: new Vector3(0f, 0f, 100f),
            uvScale: 0.0625f,
            thickness: 1f,
            minShardSize: 4f,
            maxShardSize: 12f,
            maxShards: 8,
            shardLifeProbability: 1f,
            hitPos: new Vector3(0f, 0f, 100f),
            hitDir: Vector3.UnitY);

        rig.Check(shards.Count > 0 && shards.Count <= 8, "SpawnFromOutline populates active shards");

        float initialZ = shards.ActiveShards[0].Position.Z;
        float initialVelZ = shards.ActiveShards[0].Velocity.Z;
        Quaternion initialRot = shards.ActiveShards[0].Rotation;

        // Advance 0.5s in 1/60s steps: gravity (-800 in/s^2) dominates upward pop and pulls shards down, rotation advances.
        for (int f = 0; f < 30; ++f)
            shards.Update(1f / 60f);

        rig.Check(shards.Count > 0, "shards remain active at 0.5s");
        var mid = shards.ActiveShards[0];
        rig.Check(mid.Velocity.Z < initialVelZ - 350f, "gravity accelerates shard velocity downward");
        rig.Check(mid.Position.Z < initialZ, "gravity moves shard downward below initial height");
        rig.Check(MathF.Abs(Quaternion.Dot(mid.Rotation, initialRot)) < 0.999f, "angular velocity rotates shard over time");

        // Early in lifetime (0.5s < 2.5s - 0.6s): alpha is full 255.
        uint earlyColor = T6ClientGlassShards.ComputeShardColor(mid.Age, mid.Lifetime);
        rig.CheckEqual((byte)(earlyColor >> 24), (byte)255, "shard alpha is opaque prior to fade window");

        // Advance to 2.2s (halfway through the 0.6s fade window): alpha is strictly between 0 and 255.
        for (int f = 0; f < 102; ++f)
            shards.Update(1f / 60f);

        rig.Check(shards.Count > 0, "shards remain active during fade window");
        var fading = shards.ActiveShards[0];
        byte fadeAlpha = (byte)(T6ClientGlassShards.ComputeShardColor(fading.Age, fading.Lifetime) >> 24);
        rig.Check(fadeAlpha > 0 && fadeAlpha < 255, "shard alpha fades during final 0.6s");

        // EmitVerts produces double-sided triangles with faded alpha in vertex color.
        var verts = new List<T6ClientGlassRenderer.GeneratedVertex>();
        var indices = new List<uint>();
        int emitted = shards.EmitVerts(ReadOnlySpan<Vector4>.Empty, _ => (verts, indices));
        rig.CheckEqual(emitted, shards.Count * 6, "EmitVerts emits 6 vertices (front + back) per active shard");
        rig.CheckEqual(indices.Count, shards.Count * 6, "EmitVerts emits 6 indices (2 triangles) per active shard");
        rig.CheckEqual((byte)(verts[0].Color >> 24), fadeAlpha, "emitted shard vertex carries faded alpha");

        // Advance past 2.5s lifetime: all shards retire.
        for (int f = 0; f < 30; ++f)
            shards.Update(1f / 60f);

        rig.CheckEqual(shards.Count, 0, "shards retire after lifetime expiry");

        // Spawn two panes and verify per-glass removal and full reset.
        shards.SpawnFromOutline(1, 0x1000u, rect, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY,
            Vector3.Zero, 0.0625f, 1f, 4f, 12f, 6, 1f, Vector3.Zero, Vector3.UnitY);
        shards.SpawnFromOutline(2, 0x1000u, rect, Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY,
            Vector3.Zero, 0.0625f, 1f, 4f, 12f, 6, 1f, Vector3.Zero, Vector3.UnitY);
        int bothCount = shards.Count;
        rig.Check(bothCount > 0, "both panes spawned shards");

        shards.RemoveForGlass(1);
        rig.Check(shards.Count > 0 && shards.Count < bothCount, "RemoveForGlass removes only the target glass index");

        shards.Clear();
        rig.CheckEqual(shards.Count, 0, "Clear/OnGlassReset removes all active shards");
    }

    static void TestGameStateGateAndLiveGlass(T6HudRig rig)
    {
        var shards = new T6ClientGlassShards();

        // Always verify OnGlassStateChanged gating with a synthetic Glass + GlassDef in XMemory.
        var synthetic = new XMemory();
        synthetic.Map(0x1000u, 0x1000u, "glass shatter fixture");
        const uint defAddr = 0x1000u;
        const uint glassAddr = 0x1100u;
        const uint outlineAddr = 0x1200u;
        const uint shardMatAddr = 0x1300u;

        void WriteF32(uint addr, float value) => synthetic.W32(addr, BitConverter.SingleToUInt32Bits(value));
        void WriteVec3(uint addr, Vector3 v) { WriteF32(addr, v.X); WriteF32(addr + 4u, v.Y); WriteF32(addr + 8u, v.Z); }

        WriteF32(defAddr + L.GlassDef.minShardSize, 4f);
        WriteF32(defAddr + L.GlassDef.maxShardSize, 14f);
        WriteF32(defAddr + L.GlassDef.shardLifeProbablility, 1f);
        synthetic.W32(defAddr + L.GlassDef.maxShards, 10u);
        synthetic.W32(defAddr + L.GlassDef.shardMaterial, shardMatAddr);

        synthetic.W32(glassAddr + L.Glass.glassDef, defAddr);
        synthetic.Span(glassAddr + L.Glass.numOutlineVerts, 1)[0] = 4;
        synthetic.W32(glassAddr + L.Glass.outline, outlineAddr);
        WriteVec3(glassAddr + L.Glass.outlineAxis, Vector3.UnitX);
        WriteVec3(glassAddr + L.Glass.outlineAxis + 12u, Vector3.UnitZ);
        WriteVec3(glassAddr + L.Glass.outlineAxis + 24u, Vector3.UnitY);
        WriteVec3(glassAddr + L.Glass.outlineOrigin, new Vector3(10f, 20f, 50f));
        WriteF32(glassAddr + L.Glass.uvScale, 0.0625f);
        WriteF32(glassAddr + L.Glass.thickness, 1f);

        WriteF32(outlineAddr + 0u, 0f); WriteF32(outlineAddr + 4u, 0f);
        WriteF32(outlineAddr + 8u, 40f); WriteF32(outlineAddr + 12u, 0f);
        WriteF32(outlineAddr + 16u, 40f); WriteF32(outlineAddr + 20u, 30f);
        WriteF32(outlineAddr + 24u, 0f); WriteF32(outlineAddr + 28u, 30f);

        Vector3 hitPos = new(30f, 20f, 65f);

        // gameState: true (initial snapshot / mid-match join) spawns 0 flying shards.
        shards.OnGlassStateChanged(synthetic, index: 0, glass: glassAddr, newState: 2u, hitPos: hitPos, hitDir: Vector3.UnitY, gameState: true);
        rig.CheckEqual(shards.Count, 0, "OnGlassStateChanged(gameState: true) spawns 0 flying shards");

        // gameState: false (live shatter) spawns flying shards bounded by maxShards.
        shards.OnGlassStateChanged(synthetic, index: 0, glass: glassAddr, newState: 2u, hitPos: hitPos, hitDir: Vector3.UnitY, gameState: false);
        rig.Check(shards.Count > 0 && shards.Count <= 10, "OnGlassStateChanged(gameState: false) spawns flying shards");
        rig.CheckEqual(shards.ActiveShards[0].MaterialHeader, shardMatAddr, "spawned shards resolve GlassDef.shardMaterial");

        // Non-shatter state clears shards for that glass index.
        shards.OnGlassStateChanged(synthetic, index: 0, glass: glassAddr, newState: 0u, hitPos: Vector3.Zero, hitDir: Vector3.Zero, gameState: false);
        rig.CheckEqual(shards.Count, 0, "OnGlassStateChanged(newState != 2) removes shards for that glass");

        // If the loaded map contains real Glass assets, exercise one end-to-end as well.
        XMemory memory = rig.Game.Database.Memory;
        uint sampleGlass = 0;
        foreach (var asset in rig.Game.Database.AssetsOfType(XAssetType.Glasses))
        {
            int count = memory.I32(asset.Header + L.Glasses.numGlasses);
            uint glasses = memory.U32(asset.Header + L.Glasses.glasses);
            for (int i = 0; i < count; ++i)
            {
                uint candidate = glasses + (uint)(i * L.Glass.Size);
                if (memory.U8(candidate + L.Glass.numOutlineVerts) >= 3
                    && memory.U32(candidate + L.Glass.outline) != 0
                    && T6ClientGlassShards.ResolveShardMaterialHeader(memory, candidate) != 0)
                {
                    sampleGlass = candidate;
                    break;
                }
            }
            if (sampleGlass != 0) break;
        }

        if (sampleGlass != 0)
        {
            Vector3 origin = new(
                memory.F32(sampleGlass + L.Glass.origin),
                memory.F32(sampleGlass + L.Glass.origin + 4u),
                memory.F32(sampleGlass + L.Glass.origin + 8u));

            shards.OnGlassStateChanged(memory, index: 0, glass: sampleGlass, newState: 2u, hitPos: origin, hitDir: Vector3.UnitX, gameState: true);
            rig.CheckEqual(shards.Count, 0, "live asset OnGlassStateChanged(gameState: true) spawns 0 flying shards");

            shards.OnGlassStateChanged(memory, index: 0, glass: sampleGlass, newState: 2u, hitPos: origin, hitDir: Vector3.UnitX, gameState: false);
            rig.Check(shards.Count > 0, "live asset OnGlassStateChanged(gameState: false) spawns flying shards");

            shards.Clear();
        }

        // Verify T6ClientScriptWorld.GlassReset event fires on GlassesClient_Reset.
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => { }, () => new(0, 0, false, false), () => 0);
        int resetCalls = 0;
        world.GlassReset += () => ++resetCalls;
        world.GlassesClient_Reset();
        rig.CheckEqual(resetCalls, 1, "GlassesClient_Reset invokes GlassReset event");
    }
}
