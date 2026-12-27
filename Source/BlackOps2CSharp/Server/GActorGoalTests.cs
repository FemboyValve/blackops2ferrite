using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-goals")]
    static void ZombiesActorGoalRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), target = game.G_Spawn();
        uint self = game.Sentient_Alloc(entity), other = game.Sentient_Alloc(target), actor = game.Actor_Alloc();
        uint node = PathNodeAt(game.PathNodes, 0);
        byte[] nodeOrigin = game.Database.Memory.Span(node + 0x18, 12).ToArray();
        int moving = game.DvarInt("enable_moving_paths");
        game.Dvars.Dvar_SetIntFromSource(game.Dvar("enable_moving_paths"), 1, DvarSetSource.Internal);
        try
        {
            foreach (var c in T6ActorGoalOracle.Cases)
            {
                game.mem.Clear(actor, ActorSize);
                game.mem.U32(actor + 8) = self;
                game.mem.U8(self + 0x88) = c.Charge;
                game.EntHandle_SetEnt(self + 0x3c, target);
                game.WriteVec(target + GE.r_currentOrigin, [30, 40, 50]);
                game.WriteVec(game.Actor_SentientInfo(actor, other) + 0x1c, [13, 14, 15]);
                game.WriteVec(actor + 0xb34, [1, 2, 3]);
                game.WriteVec(actor + 0xb40, [6, 7, 8]);
                game.mem.F32(actor + 0xb50) = 999;
                game.WriteVec(actor + 0xb60, [10, 20, 30]);
                if (c.Mode == "script-nan") game.mem.U32(actor + 0xb60) = 0xffc12345;
                if (c.Mode == "script-same") game.WriteVec(actor + 0xb60, [1, 2, 3]);
                game.WriteVec(actor + 0xb6c, [40, 50, 60]);
                game.mem.U32(actor + 0xb78) = c.Radius;
                game.mem.U32(actor + 0xb7c) = c.Height;
                game.mem.U32(actor + 0x9d0) = c.Radius;
                game.mem.I32(actor + 0x2b0) = 77;
                // Direct raw handles here are CPU fixture inputs only.
                game.mem.U16(actor + 0xb88) = c.Mode == "entity" ? (ushort)(game.mem.I32(target + GE.s_number) + 1) : (ushort)0;
                game.mem.U32(actor + 0xb80) = c.Mode == "moving" ? node : 0;
                game.mem.U8(actor + 0x9d8) = c.Mode is "enemy" or "clear-enemy" ? (byte)1 : (byte)0;
                for (uint k = 0; k < 3; ++k) game.Database.Memory.W32(node + 0x18 + k * 4, BitConverter.SingleToUInt32Bits(-10f * (k + 1)));
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                for (int i = 0; i < c.Changes.Length; i += 2)
                    if (c.Mode != "moving" || c.Changes[i] is < 0xb54 or >= 0xb58)
                        expected[c.Changes[i]] = (byte)c.Changes[i + 1];
                if (c.Mode == "moving") BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(0xb54, 4), node);
                if (c.Mode == "clear-enemy") game.Actor_ClearEnemyGoal(actor);
                else game.Actor_UpdateGoalPos(actor);
                rig.Check(expected.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)),
                    $"whole {c.Mode} goal record matches unhooked original instructions including clamp/NaN/retained fields");
            }
            // Actual SetEnemy and retirement composition, beyond isolated goals.
            game.mem.Clear(actor, ActorSize);
            game.mem.U32(actor) = 1;
            game.mem.U32(actor + 4) = entity;
            game.mem.U32(actor + 8) = self;
            game.mem.U32(entity + GL.gentity_t.actor) = actor;
            game.mem.U8(actor + 0x9d8) = 1;
            game.WriteVec(actor + 0xb60, [10, 20, 30]);
            game.mem.F32(actor + 0xb78) = 8;
            game.Sentient_SetEnemy(self, 0, false, true);
            rig.Check(game.mem.U8(actor + 0x9d8) == 0 && game.ReadVec(actor + 0xb34).SequenceEqual(new float[] {10,20,30}),
                "real target release clears enemy goal and publishes script goal before sight/network retirement");
            game.EntHandle_SetEnt(self + 0x3c, target);
            game.mem.I32(other + 0x30) = 1;
            game.mem.U8(actor + 0x9d8) = 1;
            game.WriteVec(actor + 0xb60, [-1, -2, -3]);
            game.Sentient_Dissociate(self);
            rig.Check(game.mem.U8(actor + 0x9d8) == 0 && game.mem.I32(other + 0x30) == 0 &&
                game.ReadVec(actor + 0xb34).SequenceEqual(new float[] {-1,-2,-3}),
                "real sentient dissociation releases enemy goal and target attacker count coherently");
        }
        finally
        {
            nodeOrigin.CopyTo(game.Database.Memory.Span(node + 0x18, 12));
            game.Dvars.Dvar_SetIntFromSource(game.Dvar("enable_moving_paths"), moving, DvarSetSource.Internal);
            game.mem.U32(entity + GL.gentity_t.actor) = 0;
            game.mem.U16(actor + 0xb88) = 0;
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.Sentient_Free(self); game.Sentient_Free(other);
            game.G_FreeEntity(entity); game.G_FreeEntity(target);
            game.G_InitActors();
        }
    }
}
