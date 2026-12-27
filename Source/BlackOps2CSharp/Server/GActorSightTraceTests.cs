using System.Buffers.Binary;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-sight-trace")]
    static void ZombiesActorSightTraceRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        foreach (var fixture in T6ZombiesActorSightOracle.Splits)
        {
            float[] start = fixture.Start.Select(BitConverter.UInt32BitsToSingle).ToArray();
            float[] end = fixture.End.Select(BitConverter.UInt32BitsToSingle).ToArray();
            Span<float> split = stackalloc float[3];
            Actor_SightFoliageSplit(start, end, BitConverter.UInt32BitsToSingle(fixture.Distance), split);
            for (int k = 0; k < 3; ++k)
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(split[k]), fixture.Split[k],
                    "foliage split matches unchanged actor00909b70 instructions including unclamped/zero/NaN");
        }
        var memory = game.Database.Memory;
        uint map = game.LevelClipMapHeader(), info = map + (uint)L.clipMap_t.info;
        int count = memory.U16(info + (uint)L.ClipInfo.numBrushes);
        rig.Check(count >= 2, "sight primitive regression requires real current clip-map brush storage");
        if (count < 2) return;
        uint brushes = memory.U32(info + (uint)L.ClipInfo.brushes);
        byte[] saved = memory.Span(brushes, L.cbrush_t.Size * 2).ToArray();
        try
        {
            for (int k = 0; k < 2; ++k)
            {
                uint brush = brushes + (uint)(k * L.cbrush_t.Size);
                memory.Span(brush, L.cbrush_t.Size).Clear();
                for (uint axis = 0; axis < 3; ++axis)
                {
                    BinaryPrimitives.WriteSingleLittleEndian(memory.Span(brush + axis * 4, 4), -1f);
                    BinaryPrimitives.WriteSingleLittleEndian(memory.Span(brush + 16 + axis * 4, 4), 1f);
                }
                BinaryPrimitives.WriteUInt32LittleEndian(memory.Span(brush + (uint)L.cbrush_t.contents, 4), 1u);
            }
            var context = new SightContext(1u, StaticModels: false, Locational: false,
                Primitives: new T6ColPrim[] { new(1, 1), new(1, 0) });
            rig.CheckEqual(game.CM_SightTracePoint(0, [-2f, 0f, 0f], [2f, 0f, 0f], context), 2,
                "native primitive ordering publishes first intersected brush identity, not nearest/sorted brush");
            rig.CheckEqual(game.CM_SightTracePoint(1, [-2f, 0f, 0f], [2f, 0f, 0f], context), 1,
                "native cached brush precedes authoritative primitive list");
            rig.CheckEqual(game.CM_SightTracePoint(1, [-2f, 0f, 0f], [2f, 0f, 0f], context with { Mask = 2 }), 1,
                "native cached brush fast path retains its contents-mask bypass");
            rig.CheckEqual(game.CM_SightTracePoint(0, [-2f, 0f, 0f], [2f, 0f, 0f], context with { Mask = 2 }), 0,
                "nonzero primitive list excludes unrelated BSP and retains content filtering");
            int hit = 77;
            bool rejected = false;
            try
            {
                game.SV_SightTracePoint(ref hit, [-2f, 0f, 0f], [2f, 0f, 0f],
                    context with { Primitives = new T6ColPrim[] { new(1, count) } });
            }
            catch (T6GameTrap) { rejected = true; }
            rig.Check(rejected && hit == 77, "foreign primitive rejected before caller hit publication");

            game.G_InitActors();
            uint actor = game.Actor_Alloc(), entity = game.G_Spawn();
            game.mem.U32(actor + 4) = entity;
            var foliage = game.Dvar("ai_foliageSeeThroughDist") ??
                game.Dvars.Dvar_RegisterFloat("ai_foliageSeeThroughDist"u8, 0f, 0f, 8192f, 0, "");
            float oldDistance = game.DvarFloat("ai_foliageSeeThroughDist");
            try
            {
                for (int k = 0; k < 2; ++k)
                    BinaryPrimitives.WriteUInt32LittleEndian(memory.Span(brushes + (uint)(k * L.cbrush_t.Size) + (uint)L.cbrush_t.contents, 4), 2u);
                game.mem.I32(actor + 0x430) = int.MaxValue;
                game.mem.I32(actor + 0x404) = 0;
                game.Dvars.Dvar_SetFloatFromSource(foliage, 4f, DvarSetSource.Internal);
                rig.Check(!game.Actor_SightTrace(actor, [-2f, 0f, 0f], [2f, 0f, 0f], 0x3ff, context.Primitives),
                    "actual actor wrapper retains foliage at exact distance boundary");
                rig.CheckEqual(game.mem.I32(actor + 0x430), int.MinValue, "actual sight counter wraps once per owner call");
                game.Dvars.Dvar_SetFloatFromSource(foliage, 5f, DvarSetSource.Internal);
                rig.Check(game.Actor_SightTrace(actor, [-2f, 0f, 0f], [2f, 0f, 0f], 0x3ff, context.Primitives),
                    "actual actor wrapper excludes foliage for strictly closer segment");
                game.mem.I32(actor + 0x404) = 1;
                rig.Check(game.Actor_SightTrace(actor, [-2f, 0f, 0f], [2f, 0f, 0f], 0x3ff, context.Primitives),
                    "actual actor split remains unclamped and near segment excludes foliage");
                game.Dvars.Dvar_SetFloatFromSource(foliage, 0f, DvarSetSource.Internal);
                rig.Check(!game.Actor_SightTrace(actor, [-2f, 0f, 0f], [2f, 0f, 0f], 0x3ff, context.Primitives),
                    "actual actor first split trace hit blocks rather than being overwritten by the second segment");
            }
            finally
            {
                game.Dvars.Dvar_SetFloatFromSource(foliage, oldDistance, DvarSetSource.Internal);
                game.mem.U32(actor + 4) = 0;
                game.Actor_ReleaseUnbound(actor);
                game.G_FreeEntity(entity);
            }
        }
        finally { saved.CopyTo(memory.Span(brushes, saved.Length)); }
    }
}
