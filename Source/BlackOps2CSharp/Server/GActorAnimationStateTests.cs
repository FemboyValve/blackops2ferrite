using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-animation-state")]
    static void ZombiesActorAnimationStateRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        // Independent CLIENT callback domain evidence; this does not reassign a
        // genuine actor's entity number or claim execution of the TLS setter.
        var rateFixture = new T6EntityAnimRates();
        foreach (var row in T6ActorAnimationRateOracle.Rows)
        {
            rateFixture.SetClient(row.Entity, BitConverter.Int32BitsToSingle(unchecked((int)row.InputBits)));
            uint actual = unchecked((uint)BitConverter.SingleToInt32Bits(rateFixture.Client(row.Entity)));
            rig.CheckEqual(actual, row.OutputBits, $"whole unchanged CLIENT00477de0 entity{row.Entity} input{row.InputBits:x8}");
        }
        foreach (var row in T6ActorAnimationStateOracle.Rows)
        {
            var tree = row.Children < 0 ? null : new T6XAnimTree(new T6XAnims("predicate", 1), new());
            if (tree != null) tree.Children = (ushort)row.Children;
            var lerp = new ActorAnimationLerp { Animating = row.Animated, State = row.Old };
            rig.CheckEqual(Actor_AnimationStateChanged(tree, lerp, row.New), row.Changed,
                $"whole unchanged original predicate {row.Old}/{row.New}/{row.Animated}/{row.Children}");
        }
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc(), sentient = game.Sentient_Alloc(entity);
        game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = sentient;
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        var anims = new T6XAnims("animation_state_owner_fixture", 3);
        anims.Create(1, new T6XAnimParts { Name = "one", Frequency = 1 });
        anims.Create(2, new T6XAnimParts { Name = "two", Frequency = 2, Loop = true });
        anims.Blend(0, "root", 1, 2, 0);
        const uint treeIndex = 0xfffe;
        var oldTrees = new Dictionary<uint, T6XAnims>(game.zombieScriptAnims_);
        var oldDefs = new Dictionary<int, ZombieAnimStateDef>(game.zombieAiAnimDefs);
        bool oldDemo = rig.ClientEngine.demoPlaybackInited;
        uint oldMode = (uint)rig.ClientEngine.sessionModeState;
        int entityNumber = game.mem.I32(entity + GE.s_number);
        float oldRate = T6EntityAnimRates.For(game.Database).Client(entityNumber);
        var treeOwner = new T6XAnimTree(anims, game.ActorAnimationPool);
        var owner = new ActiveActorOwner(treeOwner, new T6ProximityVisitor(new T6CollisionMap(new T6ClipMap())));
        game.activeActorOwners.Add(actor, owner);
        try
        {
            rig.ClientEngine.sessionModeState |= 0x10;
            rig.ClientEngine.demoPlaybackInited = false;
            game.zombieScriptAnims_[treeIndex] = anims;
            game.zombieAiAnimDefs[0] = new(treeIndex, 0)
            {
                States = [new(0, 0, 0, [new(1, 0)]), new(0, 0, 1, [new(2, 0)])]
            };
            int number = game.mem.I32(entity + GE.s_number);
            rig.Check((uint)number >= T6EntityAnimRates.Count,
                "genuine ordinary spawned actor is outside the original unsigned CLIENT table domain");
            game.mem.U16(entity + 0x90) = 1;
            game.BG_Actor_UpdateAnimationState(-1, entity);
            rig.CheckEqual(owner.Lerp.Animating, 0, "real no-DObj setter keeps retained lerp unchanged");
            var first = new T6ServerDObj { Entity = number };
            game.BindActorDObjAnimationTree(entity, first); game.serverDObjs_[number] = first;
            T6EntityAnimRates.For(game.Database).SetClient(number, 2f);
            game.BG_Actor_UpdateAnimationState(-1, entity);
            rig.CheckEqual(owner.Lerp.State, 1, "whole setter commits original signed state");
            rig.CheckEqual(owner.Lerp.Animating, 1, "whole setter commits bAnimating after tree operations");
            var info = treeOwner.GetInfo(2)!;
            rig.CheckEqual(info.Rate, 1f, "original CLIENT callback returns one for genuine ordinary actor");
            rig.CheckEqual(info.GoalTime, 0.2f, "original out-of-domain rate preserves blend time");
            var replacement = new T6ServerDObj { Entity = number };
            game.BindActorDObjAnimationTree(entity, replacement); game.serverDObjs_[number] = replacement;
            rig.Check(ReferenceEquals(replacement.ActorAnimationTree, treeOwner) &&
                ReferenceEquals(game.activeActorOwners[actor].Lerp, owner.Lerp), "DObj replacement retains tree and lerp identities");
            foreach (float rate in new[] { 0f, -2f, float.NaN, 0.5f })
            {
                game.mem.U16(entity + 0x90) = (ushort)(1 - owner.Lerp.State);
                T6EntityAnimRates.For(game.Database).SetClient(number, rate);
                game.BG_Actor_UpdateAnimationState(-1, entity);
                var changed = treeOwner.GetInfo(owner.Lerp.State == 0 ? 1u : 2u)!;
                rig.CheckEqual(changed.Rate, 1f,
                    "complete setter consumes one after ignored out-of-domain CLIENT write");
                rig.CheckEqual(changed.GoalTime, 0.2f,
                    "complete setter preserves original blend after ignored out-of-domain CLIENT write");
            }
            game.mem.U16(entity + 0x90) = 0;
            game.BG_Actor_UpdateAnimationState(-1, entity);
            info = treeOwner.GetInfo(1)!;
            rig.ClientEngine.demoPlaybackInited = true;
            game.mem.U16(entity + 0x90) = 1;
            float weight = info.GoalWeight, goalTime = info.GoalTime;
            int oldLerp = owner.Lerp.State;
            bool refused = false;
            try { game.BG_Actor_UpdateAnimationState(-1, entity); }
            catch (T6GameTrap trap) { refused = trap.Address == 0x004a0b30; }
            rig.Check(refused && owner.Lerp.State == oldLerp && info.GoalWeight == weight && info.GoalTime == goalTime,
                "unsupported initialized playback refuses before tree/lerp mutation");
            rig.ClientEngine.demoPlaybackInited = false;
            game.mem.U8(entity + 0x92) = 63;
            refused = false;
            try { game.BG_Actor_UpdateAnimationState(-1, entity); }
            catch (T6GameTrap trap) { refused = trap.Address == 0x00792dd9; }
            rig.Check(refused && owner.Lerp.State == oldLerp && info.GoalWeight == weight,
                "invalid authored substate refuses before original clear-tree mutation");
            game.mem.U8(entity + 0x92) = 0;
            replacement.ActorAnimationTree = new T6XAnimTree(anims, game.ActorAnimationPool);
            refused = false;
            try { game.BG_Actor_UpdateAnimationState(-1, entity); }
            catch (T6GameTrap trap) { refused = trap.Address == 0x00792d99; }
            rig.Check(refused && owner.Lerp.State == oldLerp && info.GoalWeight == weight,
                "foreign DObj tree refuses before mutating the retained constructor tree");
            replacement.ActorAnimationTree = treeOwner;
            game.Actor_ReleaseUnpublished(actor);
            rig.Check(owner.Lerp.Retired && !game.activeActorOwners.ContainsKey(actor),
                "constructor retirement removes and retires the retained lerp with its tree");
        }
        finally
        {
            if (game.activeActorOwners.ContainsKey(actor)) game.Actor_ReleaseUnpublished(actor);
            game.zombieScriptAnims_.Clear(); foreach (var row in oldTrees) game.zombieScriptAnims_.Add(row.Key, row.Value);
            game.zombieAiAnimDefs.Clear(); foreach (var row in oldDefs) game.zombieAiAnimDefs.Add(row.Key, row.Value);
            rig.ClientEngine.demoPlaybackInited = oldDemo;
            rig.ClientEngine.sessionModeState = (int)oldMode;
            T6EntityAnimRates.For(game.Database).SetClient(entityNumber, oldRate);
            game.G_InitActors();
        }
    }
}
