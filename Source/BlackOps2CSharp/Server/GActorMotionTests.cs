using System.IO.Compression;
using System.Text;
using System.Globalization;
using T6.Content.LuiCod;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-motion")]
    static void ZombiesActorMotionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), entity = T6GameMemory.SpectatorScratchAddress + 0x2000;
        int oldTime = game.level_time;
        try
        {
            int Compare(string encoded, bool pathEnd)
            {
                using var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(encoded)), CompressionMode.Decompress);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                int count = 0;
                while (reader.ReadLine() is string line)
                {
                    string[] fields = line.Split('|');
                    game.level_time = int.Parse(fields[0]);
                    byte[] input = Convert.FromHexString(fields[1]), expected = Convert.FromHexString(fields[2]);
                    input.CopyTo(game.mem.Bytes(actor, ActorSize));
                    if (pathEnd)
                    {
                        // Relocate only the real pointer. No path, animation,
                        // physics or dvar result is supplied to a production owner.
                        game.mem.U32(actor + 4) = entity;
                        BitConverter.GetBytes(entity).CopyTo(expected, 4);
                        Convert.FromHexString(fields[3]).CopyTo(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE));
                        game.Actor_PathEndActions(actor);
                    }
                    else game.Actor_AddStationaryMoveHistory(actor);
                    int mismatch = Enumerable.Range(0, expected.Length).FirstOrDefault(i =>
                        game.mem.U8(actor + (uint)i) != expected[i], -1);
                    rig.Check(mismatch < 0,
                        $"whole original motion {(pathEnd ? "path-end" : "stationary")} case{count}, first mismatch0x{mismatch:x}");
                    ++count;
                }
                return count;
            }
            rig.CheckEqual(Compare(OriginalMotionStationaryCases, false), 110,
                "whole original stationary owner covers all history slots and signed50ms time boundaries");
            rig.CheckEqual(Compare(OriginalMotionPathendCases, true), 44,
                "whole original path end covers retained timer expiration, deceleration and actual ungrounded skip");

            using (var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(OriginalMotionAnglesCases)), CompressionMode.Decompress))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                int count = 0;
                while (reader.ReadLine() is string line)
                {
                    string[] fields = line.Split('|');
                    Convert.FromHexString(fields[1]).CopyTo(game.mem.Bytes(actor, ActorSize));
                    byte[] expected = Convert.FromHexString(fields[2]);
                    game.mem.U32(actor + 4) = entity;
                    BitConverter.GetBytes(entity).CopyTo(expected, 4);
                    if (fields[0] == "look") game.Actor_UpdateLookAngles(actor);
                    else
                    {
                        Convert.FromHexString(fields[3]).CopyTo(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE));
                        if (fields[0] == "pointrelative")
                        {
                            game.level_time = 1000;
                            game.Actor_UpdateAnglesAndDelta(actor);
                        }
                        else game.Actor_ChangeAngles(actor, float.Parse(fields[5], CultureInfo.InvariantCulture),
                                float.Parse(fields[6], CultureInfo.InvariantCulture));
                        rig.Check(Convert.FromHexString(fields[4]).AsSpan().SequenceEqual(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE)),
                            $"whole original ZM {fields[0]} entity output case{count}");
                    }
                    int mismatch = Enumerable.Range(0, expected.Length).FirstOrDefault(i =>
                        game.mem.U8(actor + (uint)i) != expected[i], -1);
                    rig.Check(mismatch < 0,
                        $"whole original {fields[0]} actor finite angles case{count}, first mismatch0x{mismatch:x}");
                    ++count;
                }
                rig.CheckEqual(count, 180, "whole original look, pitch/yaw change and admitted POINT_RELATIVE dispatcher comparisons");
            }

            game.mem.Clear(actor, ActorSize);
            game.mem.U32(actor + 4) = entity;
            game.mem.I32(actor + 0x528) = 1;
            game.mem.I32(actor + 0x1b4) = 1;
            game.mem.F32(actor + 0x1bbc) = 123f;
            game.mem.I32(entity + GE.s_number) = 100;
            rig.RegisterServerDvars();
            game.Actor_UpdateAnglesAndDelta(actor);
            rig.Check(game.mem.F32(actor + 0x1bbc) == 0f && game.mem.I32(actor + 0x1bd0) == 1,
                "registered nonangular DONT_CHANGE normal motion consumes genuine registry and clears wish delta");
            var angularOwner = game.Dvar("ai_angularYawEnabled")!;
            bool oldAngular = angularOwner.Current.Enabled;
            game.Dvars.Dvar_SetBoolFromSource(angularOwner, true, DvarSetSource.Internal);
            float yawBefore = game.mem.F32(entity + GE.r_currentAngles + 4);
            try { game.Actor_UpdateAnglesAndDelta(actor); }
            finally { game.Dvars.Dvar_SetBoolFromSource(angularOwner, oldAngular, DvarSetSource.Internal); }
            float accelRate = game.DvarFloat("ai_angularYawAccelRate"), decelFactor = game.DvarFloat("ai_angularYawDecelFactor");
            // StepYaw (006084d0) from rest towards the DONT_CHANGE target 0 (a positive delta here): the whole 50 ms frame
            // accelerates at ai_angularYawAccelRate, so the velocity is accel * dt and the yaw advances by half that * dt.
            rig.Check(game.mem.F32(actor + 0x194) == accelRate * 0.05f &&
                game.mem.F32(entity + GE.r_currentAngles + 4) == T6GrenadeMath.AngleNormalize360(yawBefore + accelRate * 0.05f * 0.05f * 0.5f),
                $"registered angular policy runs StepYaw's accelerating phase (yaw {game.mem.F32(entity + GE.r_currentAngles + 4)} vel {game.mem.F32(actor + 0x194)} from {yawBefore} accel {accelRate} decel {decelFactor})");
            float yaw = 10f, velocity = 0f;
            game.Actor_StepYaw(0.05f, ref yaw, ref velocity, 90f, 0f);
            rig.Check(yaw > 10f && yaw < 90f && velocity > 0f, "StepYaw turns towards the target and gains positive velocity");

            // Use the real retained path bytes and loaded negotiation-node
            // owner: an expired timer previously retired both before DObj refusal.
            var savedObj = game.serverDObjs_[100];
            uint nodes = game.PathNodes;
            byte[] savedNode = game.Database.Memory.Span(nodes, L.pathnode_t.Size).ToArray();
            bool savedAngular = angularOwner.Current.Enabled;
            game.Dvars.Dvar_SetBoolFromSource(angularOwner, false, DvarSetSource.Internal);
            try
            {
                game.serverDObjs_[100] = null;
                foreach (int mode in new[] { 2, 3, 4, 5, 6, 7, 10 })
                foreach (short length in new short[] { 0, 2 })
                {
                    game.mem.Clear(actor, ActorSize);
                    game.mem.U32(actor + 4) = entity;
                    game.mem.I32(actor + 0x528) = mode;
                    game.mem.I32(actor + 0x1b4) = 1;
                    game.mem.I32(actor + 0x930) = 999;
                    game.level_time = 1000;
                    uint path = actor + 0x540;
                    game.mem.I16(path + 0x380) = length;
                    game.mem.I16(path + 0x382) = 32;
                    game.mem.I16(path + 0x386) = length == 0 ? (short)0 : (short)1;
                    game.mem.I32(path + 28 + 24) = 0; // actual loaded node0
                    game.mem.F32(path + 0x3c4) = 512f;
                    game.mem.F32(path + 0x3e0) = 11f;
                    byte[] actorBefore = game.mem.Bytes(actor, ActorSize).ToArray();
                    byte[] entityBefore = game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE).ToArray();
                    byte[] nodeBefore = game.Database.Memory.Span(nodes, L.pathnode_t.Size).ToArray();
                    bool missingObj = false;
                    try { game.Actor_UpdateAnglesAndDelta(actor); }
                    catch (T6GameTrap trap) when (trap.Address == 0x004de755) { missingObj = true; }
                    rig.Check(missingObj && actorBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                        entityBefore.AsSpan().SequenceEqual(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE)) &&
                        nodeBefore.AsSpan().SequenceEqual(game.Database.Memory.Span(nodes, L.pathnode_t.Size)),
                        $"mode{mode} missing actual DObj rejects expired timer/path{length} before complete actor/entity/node mutation");
                }

                game.serverDObjs_[100] = new T6ServerDObj { Entity = 100 };
                Span<float> rotation = stackalloc float[] { 17f, -19f };
                Span<float> translation = stackalloc float[] { 23f, 29f, 31f };
                game.Actor_GetAnimDeltas(actor, rotation, translation);
                rig.Check(rotation[0] == 17f && rotation[1] == -19f &&
                    translation[0] == 0f && translation[1] == 0f && translation[2] == 0f,
                    "genuine server DObj no-tree arm clears only translation and retains rotation");

                var pool = new T6XAnimInfoPool(new ServerAnimationStrings(game));
                var anims = new T6XAnims("motion_missing_delta_owner", 2);
                anims.Blend(0, "root", 1, 1, 0);
                anims.Create(1, new T6XAnimParts { Name = "missing_delta_owner", Frequency = 1, Delta = true });
                var tree = new T6XAnimTree(anims, pool);
                var obj = new T6XAnimDObj { Tree = tree, EntNum = 101 };
                tree.XAnimSetGoalWeight(obj, 1, 1, 0, 1, 0);
                game.serverDObjs_[100]!.ActorAnimationTree = tree;
                byte[] deltaActorBefore = game.mem.Bytes(actor, ActorSize).ToArray();
                byte[] deltaEntityBefore = game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE).ToArray();
                byte[] deltaNodeBefore = game.Database.Memory.Span(nodes, L.pathnode_t.Size).ToArray();
                bool missingDelta = false;
                try { game.Actor_UpdateAnglesAndDelta(actor); }
                catch (T6XAnimError error) when (error.Message.Contains("without delta parts", StringComparison.Ordinal))
                { missingDelta = true; }
                rig.Check(missingDelta && deltaActorBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                    deltaEntityBefore.AsSpan().SequenceEqual(game.mem.Bytes(entity, T6GameMemory.GENTITY_SIZE)) &&
                    deltaNodeBefore.AsSpan().SequenceEqual(game.Database.Memory.Span(nodes, L.pathnode_t.Size)),
                    "real delta-tree missing authored track rejects before expired timer/path/entity/node mutation");
            }
            finally
            {
                game.serverDObjs_[100] = savedObj;
                savedNode.CopyTo(game.Database.Memory.Span(nodes, savedNode.Length));
                game.Dvars.Dvar_SetBoolFromSource(angularOwner, savedAngular, DvarSetSource.Internal);
            }
        }
        finally
        {
            game.level_time = oldTime;
            game.mem.Clear(actor, ActorSize);
            game.mem.Clear(entity, T6GameMemory.GENTITY_SIZE);
            game.G_InitActors();
        }
    }

    [HudSuite("zombies-actor-motion")]
    static void ZombiesActorMotionRegistration(T6HudRig rig)
    {
        int originalMode = rig.ClientEngine.sessionModeState;
        try
        {
            foreach (int mode in new[] { 0, 0x10, 0x1f })
            {
                rig.ClientEngine.sessionModeState = mode;
                var registry = new Dvars();
                rig.RegisterBgDvarsOnCurrentHost(registry);
                var traversal = registry.Dvar_FindVar("tu13_zm_check_traversal_max_z"u8)!;
                float expected = (mode & 0x10) != 0 ? 24f : 0f;
                rig.Check(traversal.Type == DvarType.Float && traversal.Current.Value == expected &&
                    traversal.Reset.Value == expected && traversal.Latched.Value == expected &&
                    traversal.Domain.ValueMin == 0f && traversal.Domain.ValueMax == 1000f && traversal.Flags == 0x20000,
                    $"actual host session mode0x{mode:x} supplies source-owned traversal default/domain/flags");
                rig.ClientEngine.sessionModeState ^= 0x10;
                rig.RegisterBgDvarsOnCurrentHost(registry);
                rig.Check(ReferenceEquals(traversal, registry.Dvar_FindVar("tu13_zm_check_traversal_max_z"u8)) &&
                    traversal.Reset.Value == expected && traversal.Current.Value == expected,
                    "same-registry re-registration preserves genuine retail owner/reset lifetime");
            }
            rig.RegisterServerDvars();
            rig.Check(!rig.Game.Actor_AngularYawEnabled() && !rig.Game.Actor_UseFacingTranslation() &&
                rig.Game.Actor_AngularYawAcceleration() == 1200f && rig.Game.Actor_AngularYawDeceleration() == 1f,
                "motion consumes four existing source-registered policy owners without raw-global substitution");
            rig.Check(rig.Game.Actor_TraversalMaximumZ() == Dvars.Dvar_GetFloat(
                rig.Game.Dvar("tu13_zm_check_traversal_max_z")), "traversal consumer uses its actual Float getter owner");
        }
        finally { rig.ClientEngine.sessionModeState = originalMode; }
    }
}
