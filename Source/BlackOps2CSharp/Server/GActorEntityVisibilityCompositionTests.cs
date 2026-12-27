using System.Buffers.Binary;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-entity-visibility-composition")]
    static void ZombiesActorEntityVisibilityCompositionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        int session = rig.ClientEngine.sessionModeState, mode = rig.ClientEngine.gameModeState;
        uint client = T6GameMemory.Client(0);
        byte[] clientBefore = game.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
        var memory = game.Database.Memory;
        uint mapInfo = game.LevelClipMapHeader() + (uint)L.clipMap_t.info;
        int brushCount = memory.U16(mapInfo + (uint)L.ClipInfo.numBrushes);
        rig.Check(brushCount > 0, "composed visibility fixture requires actual clip-map brush storage");
        if (brushCount == 0) return;
        uint brush = memory.U32(mapInfo + (uint)L.ClipInfo.brushes);
        byte[] brushBefore = memory.Span(brush, L.cbrush_t.Size).ToArray();
        float fogBefore = game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd);
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), other = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), candidate = game.Sentient_Alloc(other);
        uint actor = game.Actor_Alloc(), second = game.Actor_Alloc();
        uint info = game.Actor_SentientInfo(actor, candidate), otherInfo = game.Actor_SentientInfo(second, self);
        void Reset(float maximum, float otherFov, bool reciprocal)
        {
            game.mem.Clear(actor, ActorSize);
            game.mem.Clear(second, ActorSize);
            game.mem.U32(actor) = game.mem.U32(second) = 0x7c1;
            game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = self;
            game.mem.U32(second + 4) = other; game.mem.U32(second + 8) = candidate;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.mem.U32(other + GL.gentity_t.actor) = reciprocal ? second : 0;
            game.mem.U32(other + GE.client) = reciprocal ? 0 : client;
            game.mem.I32(self + 4) = game.mem.I32(candidate + 4) = 1;
            game.mem.F32(self + 0x24) = game.mem.F32(candidate + 0x24) = 100f;
            game.mem.U32(candidate + 0x6c) = 123;
            game.WriteVec(entity + GE.r_currentOrigin, [0f, 0f, 0f]);
            game.WriteVec(other + GE.r_currentOrigin, [10f, 0f, 0f]);
            game.level_time = 3000;
            foreach (uint owner in new[] { actor, second })
            {
                // Real same-frame eye caches: no replacement eye function or builtin.
                game.mem.I32(owner + 0x240) = 3000;
                game.WriteVec(owner + 0x244, [owner == actor ? 0f : 10f, 0f, 0f]);
                game.WriteVec(owner + 0x250, [1f, 0f, 0f]);
                game.mem.F32(owner + 0x400) = maximum;
            }
            game.mem.F32(second + 0x3fc) = otherFov;
            game.mem.Clear(client, T6GameMemory.GCLIENT_SIZE);
            game.mem.I32(client + GL.playerState_s.deltaTime) = 1;
            game.WriteVec(client + GL.playerState_s.origin, [10f, 0f, -8f]);
            game.mem.F32(client + GL.playerState_s.viewHeightCurrent) = 8f;
        }
        byte[] Record(uint[] words)
        {
            byte[] result = new byte[ActorSentientInfoSize];
            for (int i = 0; i < words.Length; ++i)
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4, 4), words[i]);
            return result;
        }
        uint[] visible = [1,3000,3000,0,3000,0,0,0x41200000,0,0,123,0,0];
        uint[] invisible = [0,3000,0,0,0,0,0,0,0,0,0,0,0];
        uint[] reciprocalVisible = [1,3000,3000,0,3000,0,0,0,0,0,0,0,0];
        uint[] unchanged = new uint[13];
        try
        {
            rig.SetModes(0x10, 0);
            game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = 100000f;
            memory.Span(brush, L.cbrush_t.Size).Clear();
            for (uint axis = 0; axis < 3; ++axis)
            {
                BinaryPrimitives.WriteSingleLittleEndian(memory.Span(brush + axis * 4, 4), axis == 0 ? 4f : -1f);
                BinaryPrimitives.WriteSingleLittleEndian(memory.Span(brush + 16 + axis * 4, 4), axis == 0 ? 6f : 1f);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(memory.Span(brush + (uint)L.cbrush_t.contents, 4), 1);
            // Five unchanged CPU compositions in entity-visibility/composed-oracle.json.
            // A nonempty real brush list bounds static traversal; contents select
            // clear/blocked geometry. Ordinary entity sight remains real.
            foreach (var fixture in new[]
            {
                (Blocked:false, Reciprocal:false, Maximum:100f, OtherFov:0f, Result:true, Traces:1, Forward:visible, Reverse:unchanged),
                (Blocked:true, Reciprocal:false, Maximum:100f, OtherFov:0f, Result:false, Traces:1, Forward:invisible, Reverse:unchanged),
                (Blocked:false, Reciprocal:true, Maximum:100f, OtherFov:0f, Result:true, Traces:1, Forward:visible, Reverse:reciprocalVisible),
                (Blocked:false, Reciprocal:true, Maximum:100f, OtherFov:1f, Result:true, Traces:1, Forward:visible, Reverse:invisible),
                (Blocked:false, Reciprocal:false, Maximum:99f, OtherFov:0f, Result:false, Traces:0, Forward:invisible, Reverse:unchanged)
            })
            {
                Reset(fixture.Maximum, fixture.OtherFov, fixture.Reciprocal);
                BinaryPrimitives.WriteUInt32LittleEndian(memory.Span(brush + (uint)L.cbrush_t.contents, 4), fixture.Blocked ? 1u : 0u);
                T6ColPrim[] primitives = [new(1,0)];
                rig.CheckEqual(game.Actor_CanSeeEntityEx(actor, other, 0f, fixture.Maximum, activePrimitives: primitives),
                    fixture.Result, "actual EntityEx result matches unchanged composed CPU capture");
                rig.Check(game.mem.Bytes(info, ActorSentientInfoSize).SequenceEqual(Record(fixture.Forward)),
                    "actual EntityEx complete forward 52-byte cache matches composed CPU capture");
                rig.Check(game.mem.Bytes(otherInfo, ActorSentientInfoSize).SequenceEqual(Record(fixture.Reverse)),
                    "actual EntityEx complete reciprocal 52-byte cache matches composed CPU capture");
                rig.CheckEqual(game.mem.I32(actor + 0x430), fixture.Traces, "actual EntityEx trace count matches CPU capture");
                rig.CheckEqual(game.mem.I32(second + 0x430), 0, "reciprocal policy never runs a second sight trace");
            }
            BinaryPrimitives.WriteUInt32LittleEndian(memory.Span(brush + (uint)L.cbrush_t.contents, 4), 0u);
            foreach (var boundary in new[]
            {
                (Fov:1f, Maximum:100f, NormalFov:1f, NormalMaximum:100f, Result:true, Publish:true),
                (Fov:0f, Maximum:100f, NormalFov:1f, NormalMaximum:100f, Result:true, Publish:false),
                (Fov:1.1f, Maximum:100f, NormalFov:1.1f, NormalMaximum:100f, Result:false, Publish:true),
                (Fov:1.1f, Maximum:100f, NormalFov:1f, NormalMaximum:100f, Result:false, Publish:false),
                (Fov:0f, Maximum:99f, NormalFov:0f, NormalMaximum:99f, Result:false, Publish:true),
                (Fov:0f, Maximum:99f, NormalFov:0f, NormalMaximum:100f, Result:false, Publish:false),
                (Fov:float.NaN, Maximum:100f, NormalFov:0f, NormalMaximum:100f, Result:true, Publish:false),
                (Fov:0f, Maximum:float.NaN, NormalFov:0f, NormalMaximum:100f, Result:true, Publish:false)
            })
            {
                Reset(boundary.NormalMaximum, 0f, false);
                game.mem.F32(actor + 0x3fc) = boundary.NormalFov;
                rig.CheckEqual(game.Actor_CanSeeEntityEx(actor, other, boundary.Fov, boundary.Maximum, activePrimitives: new T6ColPrim[] { new(1,0) }),
                    boundary.Result, "actual EntityEx inclusive/unordered visibility boundary");
                rig.Check(game.mem.Bytes(info, ActorSentientInfoSize).SequenceEqual(Record(boundary.Publish ? boundary.Result ? visible : invisible : unchanged)),
                    "actual EntityEx complete cache honors inclusive and unordered publication bounds");
            }
            Reset(100f, 0f, true);
            game.mem.I32(actor + 0x240) = game.mem.I32(second + 0x240) = 0;
            byte[] actorBefore = game.mem.Bytes(actor, ActorSize).ToArray(), secondBefore = game.mem.Bytes(second, ActorSize).ToArray();
            bool refused = false;
            try { game.Actor_CanSeeEntityEx(actor, other, 0f, 100f, activePrimitives: new T6ColPrim[] { new(1, brushCount) }); }
            catch (T6GameTrap) { refused = true; }
            rig.Check(refused && game.mem.Bytes(actor, ActorSize).SequenceEqual(actorBefore) && game.mem.Bytes(second, ActorSize).SequenceEqual(secondBefore),
                "invalid actual sight primitive rejects before either stale eye cache, trace counter or visibility record changes");
        }
        finally
        {
            brushBefore.CopyTo(memory.Span(brush, brushBefore.Length));
            clientBefore.CopyTo(game.mem.Bytes(client, clientBefore.Length));
            game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = fogBefore;
            game.mem.U32(entity + GL.gentity_t.actor) = game.mem.U32(other + GL.gentity_t.actor) = 0;
            game.mem.U32(other + GE.client) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.mem.U32(second + 4) = game.mem.U32(second + 8) = 0;
            game.Actor_ReleaseUnbound(second); game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(candidate); game.Sentient_Free(self);
            game.G_FreeEntity(other); game.G_FreeEntity(entity);
            rig.SetModes(session, mode);
        }
    }
}
