using System.Numerics;
using T6.Content;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-think-context")]
    static void ZombiesActorThinkContextRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        game.mem.I32(actor + 0x1bcc) = game.mem.I32(entity + GE.s_number);
        game.mem.I32(actor + 0xc) = 2;
        game.mem.I32(actor + 0x10) = 1;
        game.WriteVec(entity + GE.r_currentOrigin, [12f, 23f, 34f]);
        // Actual actor no-create-info input; production must construct its cache.
        var map = new T6CollisionMap(new T6ClipMap());
        var visitor = new T6ProximityVisitor(map);
        var tree = new T6XAnimTree(new T6XAnims("think_context_fixture", 1), new T6XAnimInfoPool());
        game.actorCollisionMap = map;
        game.activeActorOwners.Add(actor, new(tree, visitor));
        uint Rejected(Action action)
        {
            try { action(); return 0; }
            catch (T6GameTrap trap) { return trap.Address; }
        }
        try
        {
            game.mem.I32(actor + 0x1bf8) = 0x2838013;
            byte[] glassMask = game.mem.Bytes(actor, ActorSize).ToArray();
            // Server glass is ported (c414e5b68), so the glass-contents mask is admitted. Retail t6zm: the actor input
            // (005866a0) is server thread, flags 3, mask 02838013; gjk_query 00468830 visits the gents (0046daf0), then
            // 0046891d -> gjk_query_glass 006d30a0, whose contents&0x10 server branch lists GlassSv_AreaGlasses 0063b380
            // and adds each through 00404b10. Flag 4 (dents 004c2550) is clear, so nothing unported is reached.
            rig.CheckEqual(Rejected(() => game.Actor_PreflightThinkContext(actor)), 0u,
                "actual Town glass mask is admitted: server glass domain (006d30a0 -> 0063b380) is ported");
            rig.Check(glassMask.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                game.actorThinkContexts.Count == 0 && game.actorActiveThinkInputs.Count == 0,
                "glass-mask preflight leaves full actor and context ownership untouched");
            game.mem.I32(actor + 0x1bf8) = 0;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            _ = game.Actor_PreflightThinkContext(actor);
            rig.Check(before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                game.actorThinkContexts.Count == 0 && game.actorActiveThinkInputs.Count == 0,
                "cache preflight leaves complete actor image and context ownership untouched");
            var input = game.Actor_BeginThinkContext(actor);
            var context = input.Context;
            rig.Check(game.actorThinkContexts.Count == 1 && context.Cylinder.Type == 7 &&
                context.Mins == new Vector3(-15f, -15f, 0f) && context.Maxs == new Vector3(15f, 15f, 70f),
                "authenticated ZM no-create-info cache miss constructs retained type7 and original bounds");
            rig.Check(context.CgToWorld.X == Vector3.UnitX && context.CgToWorld.Y == Vector3.UnitY &&
                context.CgToWorld.Z == Vector3.UnitZ && context.CgToWorld.W == Vector3.Zero &&
                context.Cache.MaxEntries == 0x100 && context.LastOrigin == new Vector3(12f, 23f, 34f),
                "actual static basis initialization, identity cache capacity and constructor origin are retained");
            rig.Check(context.QueryOutput.QueryVisitorCount == 0 && context.QueryOutput.ListGeomInfo.Count == 0 &&
                context.QueryOutput.CachedQueryInfo.Contents == 0 && context.QueryOutput.AccumQueryInfo.Contents == 0,
                "actual4999a0/683a30/619030 retained subobject starts without query owners");
            rig.Check(input.PhysicsId == actor + 0x1b90 && input.EntityNumber == game.mem.I32(entity + GE.s_number),
                "36-byte native input's physics identity and entity number use real bound actor fields");
            rig.Check(ReferenceEquals(input.Context.Proximity, visitor) && context.InputProximityMask == 0x2838013,
                "actor input retains persistent visitor and actual actor mask");
            rig.Check(context.QueryOutput.AccumStartOrigin == new Vector3(12f, 23f, 34f),
                "prolog consumes copied current entity origin");
            rig.CheckEqual(game.mem.U32(actor + 0x1ca4), 0u,
                "scoped managed input stores no foreign native stack pointer");
            rig.CheckEqual(Rejected(() => game.Actor_BeginThinkContext(actor)), 0x0056c0d0u,
                "same actor cannot enter its active GJK scope twice");
            rig.CheckEqual(Rejected(() => game.Actor_PreflightFree(actor)), 0x004b0ba0u,
                "retirement rejects active scope before sentient/entity mutation");
            var used = context.Cache.Get(2, 3)!;
            used.Flags |= 1;
            _ = context.Cache.Get(4, 5);
            game.WriteVec(actor + 0x1b90, [45f, 56f, 67f]);
            game.Actor_EndThinkContext(actor);
            rig.Check(context.LastOrigin == new Vector3(45f, 56f, 67f) && context.Cache.Count == 1 && (used.Flags & 1) == 0,
                "epilog records final physics origin and retires unused warm-start entries");
            rig.Check(!game.actorActiveThinkInputs.ContainsKey(actor), "epilog clears temporary input lifetime");
            uint close = game.G_Spawn();
            game.WriteVec(close + GE.r_currentOrigin, [112f, 23f, 34f]);
            game.EntHandle_SetEnt(actor + 0x9b0, close);
            // State 5 (unpopulated in AIZombieFuncTable) has no species2 Think: the dispatch (008fa3ea) refuses it.
            game.mem.I32(actor + 0x10) = 5;
            rig.CheckEqual(Rejected(() => game.Actor_CallThink(actor)), 0x008fa3eau,
                "species2 dispatch refuses an unpopulated state whose Think is empty");
            // State 4 (AIS_BADPLACE_FLEE) is ported: with aiBadPlace == 0 it queues AIS_DEFAULT and returns repeat (1).
            game.mem.I32(actor + 0x10) = 4;
            game.mem.I32(actor + 0x9b4) = 0;
            rig.CheckEqual(game.Actor_CallThink(actor), ActorThinkRepeat,
                "species2 badplace flee Think returns repeat and transitions to exposed when aiBadPlace is clear");
            game.mem.U32(actor + 0xb4) = 0;
            game.mem.I32(actor + 0x10) = 1;
            // Verify SV_UpdateMoverRecord records an actor standing on a carrying mover instead of trapping.
            uint moverEnt = game.G_Spawn();
            game.mem.U32(moverEnt + 8) |= 0x80000000u;
            game.mem.I16(entity + 0xda) = (short)game.mem.I32(moverEnt + GE.s_number);
            game.SvMoversReset();
            game.SV_UpdateMoverRecord(entity);
            rig.Check((game.mem.U32(entity + 8) & 0x80000000u) != 0 && game.SvMoversCount == 1,
                "SV_UpdateMoverRecord flags carried actor and records it in sv_movers");
            game.mem.I16(entity + 0xda) = 0x3ff;
            game.SV_UpdateMoverRecord(entity);
            rig.Check((game.mem.U32(entity + 8) & 0x80000000u) == 0,
                "SV_UpdateMoverRecord clears mover bit when no longer standing on a carrying mover");
            game.G_FreeEntity(moverEnt);
            // Verify Actor_UpdateLookAt runs when enabled instead of trapping.
            game.mem.I32(actor + 0x240) = -1;                                                   // force eyeInfo refresh
            game.mem.U8(actor + 0x29f) = 1;                                                     // bLookAtSetup
            game.mem.U8(actor + 0x29e) = 1;                                                     // bDoLookAt
            game.mem.F32(actor + 0x28c) = 120f;                                                 // fLookAtTurnAccel
            game.mem.F32(actor + 0x290) = 90f;                                                  // fLookAtAnimYawLimit
            game.mem.F32(actor + 0x294) = 90f;                                                  // fLookAtYawLimit
            game.WriteVec(actor + 0x278, [12f, 123f, 34f]);
            game.Actor_UpdateLookAt(actor);
            rig.Check(game.mem.F32(actor + 0x284) != 0f,
                "Actor_UpdateLookAt advances fLookAtTurnAngle toward lookAtPos without trapping");
            game.mem.U8(actor + 0x29f) = 0;
            // Verify Actor_OrientPitchToGround runs when orientPitch is enabled instead of trapping.
            game.mem.U8(actor + 0x229) = 1;                                                     // ProneInfo.orientPitch
            game.Actor_OrientPitchToGround(entity, true);
            game.mem.U8(actor + 0x229) = 0;
            rig.CheckEqual(game.mem.U32(actor + 0x9b0), 0u,
                "actual CallThink executes original far-close retirement before the state's Think");
            game.G_FreeEntity(close);
            rig.Check(!game.actorActiveThinkInputs.ContainsKey(actor) && ReferenceEquals(game.actorThinkContexts[actor], context),
                "strict dispatch exception releases scope while retaining persistent cache");
            var again = game.Actor_BeginThinkContext(actor);
            rig.Check(ReferenceEquals(again.Context, context), "next frame reuses the same actor cache and visitor");
            game.Actor_EndThinkContext(actor);
            var otherVisitor = new T6ProximityVisitor(map);
            game.activeActorOwners[actor] = new(tree, otherVisitor);
            rig.CheckEqual(Rejected(() => game.Actor_BeginThinkContext(actor)), 0x005866a0u,
                "changed persistent visitor rejects reuse before opening a scope");
            game.activeActorOwners[actor] = new(tree, visitor);
            game.Actor_RetireFinishContext(actor);
            rig.Check(!game.actorThinkContexts.ContainsKey(actor), "actor context retirement releases persistent cache owner");
            var player = new T6GjkContext(map, Vector3.Zero);
            rig.CheckEqual(player.InputProximityMask, 0x3818813,
                "existing player constructor retains unchanged player proximity mask");
        }
        finally
        {
            if (game.actorActiveThinkInputs.ContainsKey(actor)) game.Actor_EndThinkContext(actor);
            game.Actor_RetireThinkContext(actor);
            game.activeActorOwners.Remove(actor);
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.G_FreeEntity(entity);
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
