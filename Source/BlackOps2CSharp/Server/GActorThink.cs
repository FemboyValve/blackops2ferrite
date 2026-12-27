using System.Numerics;

namespace T6.Game;

// The active actor's frame: entityHandlers[2].think (t6zm 00410d50), Actor_CallThink (008fa370) and the
// species state Think dispatch (AIFuncTable d663e4[species][state], slot +0x10).
internal sealed partial class T6ServerGame
{
    // t6zm 02dfea2c: g_enableZombies. G_InitActors (005802f0) sets it; the disablezombies / enablezombies builtins
    // (00857770 / 00857780) clear / set it.
    int g_enableZombies;

    const int ActorThinkDone = 0, ActorThinkRepeat = 1, ActorThinkMoveToBodyQueue = 2;

    // ===== t6zm 00410d50: Actor_Think (entityHandlers[2].think) =====
    void Actor_Think(uint ent)
    {
        if (!DvarBool("g_ai") || g_enableZombies == 0)
        {
            mem.I32(ent + GE.nextthink) = level_time + 50;
            return;
        }
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (Com_GetServerDObj(mem.I32(ent + GE.s_number)) == null)                             // 00410d94 0053fab0
        {
            G_FreeEntity(ent);                                                                  // 00410da1 005b8b20
            return;
        }
        using var think = T6Profile.Scope(T6ProfileScopes.ActorThink);   // profiler: calls per server frame = thinking actors
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkPathnodes)) Actor_UpdatePathNodes(actor);   // 00410db0 00492610
        if (mem.I32(actor + 0x1bc8) != 0)
            Actor_UpdatePileUp(actor);                                                          // 00410dc3 00663000
        int result;
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkCall))
            do result = Actor_CallThink(actor);                                                 // 00410dc8 008fa370
            while (result == ActorThinkRepeat);
        // 00410dd6..00410e2d: sentient.oldOrigin; an unordered component counts as a change (UCOMISS / JP).
        uint sentient = mem.U32(actor + 8);
        bool unchanged = true;
        for (uint k = 0; k < 12; k += 4)
            if (!(mem.F32(ent + GE.r_currentOrigin + k) == mem.F32(sentient + 0x18 + k)))
                unchanged = false;
        for (uint k = 0; k < 12; k += 4)
            mem.U32(sentient + 0x18 + k) = mem.U32(ent + GE.r_currentOrigin + k);
        bool originChanged = !unchanged;
        // 00410e30..00410e92: the trajectories become stationary (TR_STATIONARY, or 14 for the 12..14 interpolated
        // kinds) at the current origin / angles.
        byte posType = mem.U8(ent + 0xc);
        mem.U8(ent + 0xc) = (byte)(posType is >= 12 and <= 14 ? 14 : 1);
        for (uint k = 0; k < 12; k += 4)
            mem.U32(ent + 0x18 + k) = mem.U32(ent + GE.r_currentOrigin + k);
        byte aposType = mem.U8(ent + 0x30);
        mem.U8(ent + 0x30) = (byte)(aposType is >= 12 and <= 14 ? 14 : 1);
        for (uint k = 0; k < 12; k += 4)
            mem.U32(ent + 0x3c + k) = mem.U32(ent + GE.r_currentAngles + k);
        if (originChanged)
        {
            using var link = T6Profile.Scope(T6ProfileScopes.ActorThinkLink);
            SV_LinkEntity(ent);                                                                 // 00410e9a 005b8300
            AIPhys_ActorSounds(actor + 0x1b90);                                                 // 00410ea6 005cfb80
        }
        if (Sentient_NearestNodeDirty(sentient, originChanged))                                 // 00410eb3 004780d0
            mem.U8(sentient + 0x70) = 0;                                                        // 00410ebf 0069dd80
        Sentient_BanNearNodes(sentient);                                                        // 00410ec7 00447fe0
        if (!Actor_MotionIsProne(actor))                                                        // 00410eda 0050d060
            mem.U8(actor + 0x1bf4) = 0;                                                         // Physics.prone
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkLookat)) Actor_UpdateLookAt(actor);   // 00410eed 00699490
        if (mem.U8(actor + 0x1db) != 0 && !Actor_IsInStateStack(actor, 9) && !Actor_IsInStateStack(actor, 11))
        {
            // 00410f1c: painDeath.delayedDeath; the last attacker kills it (health + 1, MOD 0, weapon 0xff, hitloc 2).
            mem.U8(actor + 0x1db) = 0;
            ushort last = mem.U16(mem.U32(ent + GL.gentity_t.sentient) + 0x34);
            uint attacker = last == 0 ? 0 : T6GameMemory.Ent(last - 1);
            G_Damage(ent, attacker, attacker, null, ReadVec(ent + GE.r_currentOrigin), mem.I32(ent + GE.health) + 1,
                0, 0, 0xff, 2, 0, 0, 0, 0);                                                     // 00410f63 0050ef50
        }
        uint entActor = mem.U32(ent + GL.gentity_t.actor);
        if (mem.I32(entActor + 0x1bc8) != 0 && (mem.U8(entActor) & 4) == 0)
            G_DoTouchTriggers(ent);                                                             // 00410f80 0056c7b0
        if (result != ActorThinkMoveToBodyQueue)
            using (T6Profile.Scope(T6ProfileScopes.ActorThinkNotify)) Actor_CheckNotify(actor);   // 00410f93 008fb4d0
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkActorinfo)) Actor_UpdateActorInfo(ent);   // 00410f99 008f8d80
        if ((DvarInt("g_debugLocDamage") == 1 || DvarInt("g_debugLocDamageEntity") == mem.I32(ent + GE.s_number)) &&
            Com_GetServerDObj(mem.I32(ent + GE.s_number)) != null)
            throw Trap(0x00410fee, "Actor_Think: g_debugLocDamage hit-location drawing (G_DObjCalcPose + debug lines) is a dev renderer");
        if (result == ActorThinkMoveToBodyQueue && !Actor_BecomeCorpse(ent))                   // 0041100d 005c3510
        {
            G_FreeEntity(ent);
            return;
        }
        mem.I32(ent + GE.nextthink) = level_time + 50;
        SV_UpdateMoverRecord(ent);                                                              // 0041102c 006273b0
    }

    // ===== t6zm 00663000: Actor_UpdatePileUp =====
    // Follows the pile-up chain to the actor that piles on itself; the chain is kept while that leader is still waiting
    // for its team move (its wait extended by one think when its entity has not thought yet this frame).
    void Actor_UpdatePileUp(uint actor)
    {
        void Clear()
        {
            mem.U32(actor + 0x97c) = 0;
            mem.U32(actor + 0x980) = 0;
        }
        if (mem.I32(actor + 0x528) != 1)
        {
            Clear();
            return;
        }
        if (mem.U32(actor + 0x97c) == actor)
            return;
        uint leader = actor;
        do
        {
            leader = mem.U32(leader + 0x97c);
            if (leader == 0)
            {
                Clear();
                return;
            }
        } while (mem.U32(leader + 0x97c) != leader);
        int wait = mem.I32(leader + 0x96c);
        if (level_time >= mem.I32(mem.U32(leader + 4) + GE.nextthink))
            wait += 50;
        if (level_time >= wait || mem.U32(actor + 4) == mem.U32(leader + 0x980))
        {
            Clear();
            return;
        }
        mem.U32(actor + 0x97c) = leader;
        mem.U32(actor + 0x980) = mem.U32(leader + 0x980);
    }

    // ===== t6zm 004780d0: Sentient_NearestNodeDirty(sentient @ECX, originChanged @DL) =====
    bool Sentient_NearestNodeDirty(uint sentient, bool originChanged)
    {
        if (originChanged)
            mem.U8(sentient + 0x17) = 1;
        int phase = (mem.I32(mem.U32(sentient)) * 50 + level_time) % 1000;                      // entity number staggered
        if (phase != 0)
            return false;
        if (mem.U8(sentient + 0x17) != 0)
        {
            mem.U8(sentient + 0x17) = 0;
            return true;
        }
        uint node = mem.U32(sentient + 0x6c);
        return node == 0 || Database.Memory.U16(node + 0x68) == 0;                            // the node is zone memory
    }

    // ===== t6zm 004f79c0: Actor_IsInStateStack(actor @ECX, state @EDX) =====
    // Any simulated state level 0..simulatedStateLevel.
    bool Actor_IsInStateStack(uint actor, int state)
    {
        uint depth = mem.U32(actor + 0xd0);
        for (uint i = 0; i <= depth; ++i)
            if (mem.I32(actor + 0xb8 + i * 4) == state)
                return true;
        return false;
    }

    // ===== t6zm 008fa370: Actor_CallThink (actor @ESI) =====
    int Actor_CallThink(uint actor)
    {
        if (mem.U32(actor + 0xb4) != 0)
            Actor_ThinkStateTransitions(actor);                                                 // 008fa37e 0067cfb0
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkCloseent)) Actor_UpdateCloseEnt(actor);   // 008fa387 008fa180
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkContext)) Actor_BeginThinkContext(actor);   // 008fa38c..008fa3c8 gjkcc_prolog
        try
        {
            int species = mem.I32(actor + 0xc), state = mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4);
            using (T6Profile.Scope(T6ProfileScopes.ActorThinkState))
                return Actor_StateThink(actor, species, state);                                 // 008fa3ea AIFuncTable[species][state].think
        }
        finally
        {
            using (T6Profile.Scope(T6ProfileScopes.ActorThinkContext)) Actor_EndThinkContext(actor);   // 008fa3f4 004b0ba0
        }
    }

    // ===== t6zm 0049e7f0: Actor_Touch(self, other): AIFuncTable[species][state].pfnTouch (row +14) =====
    // Species 0/1/2/3: exposed 00540af0 (a touching sentient becomes known: 0x005a0b40), every other populated state
    // 00571250 (the physics hit entity's sentient clears the path, 0054b450).
    void Actor_Touch(uint self, uint other)
    {
        uint actor = mem.U32(self + GL.gentity_t.actor);
        int species = mem.I32(actor + 0xc), state = mem.I32(actor + 0x10 + mem.U32(actor + 0x40) * 4);
        if (species is < 0 or > 3)
            throw Trap(0x0049e813, $"Actor_Touch: species {species} touch callbacks are not ported");
        switch (state)
        {
            case 1:                                                                             // 00540af0 Actor_Exposed_Touch
            {
                uint sentient = mem.U32(other + GL.gentity_t.sentient);
                if (sentient == 0) return;
                Actor_CheckNewEnemyReaction(actor, sentient);                                   // 005a0b46 00438d10
                Actor_RecordKnownSentientPosition(actor, sentient);                             // 005a0b4f..005a0b6b
                return;
            }
            case 4: case 6: case 7: case 11:                                                    // 00571250 Actor_Generic_Touch
            case 9 when species == 2:
            case 10 when species == 2:
            {
                int hit = mem.I32(actor + 0x1c84);
                if (mem.I32(other + GE.s_number) == hit && mem.U32(T6GameMemory.Ent(hit) + GL.gentity_t.sentient) != 0)
                    Actor_ClearPath(actor);                                                     // 00571270 0054b450
                return;
            }
        }
        throw Trap(0x0049e813, $"Actor_Touch: AIFuncTable[{species}][{state}].pfnTouch is empty");
    }

    // AIFuncTable d663e4[species] -> [state].pfnThink (species 0 dog, 1 bigdog, 2 zombie, 3 zombiedog).
    int Actor_StateThink(uint actor, int species, int state)
    {
        if (species == 2 && state == 1)
            return Actor_Zombie_Exposed_Think(actor);                                           // 006c22e0
        if ((species == 0 || species == 3) && state == 1)
            return Actor_Dog_Exposed_Think(actor);                                              // server 00797530
        if (species == 1 && state == 1)
            return Actor_BigDog_Exposed_Think(actor);                                           // server 00794920
        using var other = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOther);   // every non-exposed state think
        if (species is >= 0 and <= 3)
            switch (state)
            {
                case 4:
                    return Actor_BadPlace_Flee_Think(actor);                                    // server 00794100
                case 6:
                {
                    using var death = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOtherDeath);
                    return Actor_Zombie_Death_Think(actor);                                     // 00514330
                }
                case 7:
                {
                    using var pain = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOtherPain);
                    return Actor_Zombie_Pain_Think(actor);                                      // 004cb750
                }
                case 11:
                {
                    using var negotiation = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOtherNegotiation);
                    return Actor_Zombie_Negotiation_Think(actor);                               // 0040c100
                }
                case 9 when species == 2:                                                       // 0066ef90 Actor_Zombie_Scripted_Think
                {
                    using var scripted = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOtherScripted);
                    using (T6Profile.Scope("actor.think.state.other.scripted.animstate"))
                        BG_Actor_UpdateAnimationState(-1, mem.U32(actor + 4));                  // 0066efbe 00507260
                    return Actor_ScriptedAnim_Think(actor);                                     // 0066efc9 00621740
                }
                case 10 when species == 2:                                                      // 00519f40 Actor_Zombie_Custom_Think
                {
                    using var custom = T6Profile.Scope(T6ProfileScopes.ActorThinkStateOtherCustom);
                    BG_Actor_UpdateAnimationState(-1, mem.U32(actor + 4));                      // 00519f6e 00507260
                    return Actor_CustomAnim_Think(actor);                                       // 00519f79 00587ca0
                }
            }
        throw Trap(0x008fa3ea, $"Actor_CallThink: species {species} state {state} Think is not ported");
    }

    // ===== t6zm 006c22e0: Actor_Zombie_Exposed_Think (species 2, AIS_EXPOSED) =====
    // pszDebugInfo (actor+26b0) points at the substate's name in the image; the port keeps no image pointers.
    int Actor_Zombie_Exposed_Think(uint actor)
    {
        if (mem.I32(actor + 0x198) != 0)
            Actor_OrientPitchToGround(mem.U32(actor + 4), true);                                // 006c22fc 00458560
        int flashBanged = mem.I32(actor + 0xb08);
        if (mem.U16(actor + 0xac4) != 0 && flashBanged == 0)
        {
            Actor_SetState(actor, 3);                                                           // AIS_GRENADE_RESPONSE
            return ActorThinkRepeat;
        }
        if (mem.I32(actor + 0x9b4) != 0 && flashBanged == 0)
        {
            Actor_SetState(actor, 4);                                                           // AIS_BADPLACE_FLEE
            return ActorThinkRepeat;
        }
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePrethink)) Actor_PreThink(actor);   // 006c2349 006b6d10
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateDecide)) Actor_ZombieExposedDecide(actor);   // 006c2350 008fe370
        switch (mem.I32(actor + 0x28 + mem.U32(actor + 0x40) * 4))
        {
            case 100:                                                                           // exposed_combat
                using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateFindpath)) Actor_FindPathToGoal(actor);   // 006c238d 006d31c0
                if (Actor_HasPath(actor) && mem.U8(actor + 0x523) != 0)
                {
                    using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateMove)) Actor_Exposed_MoveToGoal(actor);   // 006c23ad..006c23b9
                    break;
                }
                using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateCombat)) Actor_Exposed_Combat(actor);   // 006c23ce 008fe0e0
                break;
            case 101:                                                                           // exposed (noncombat)
                using (T6Profile.Scope(T6ProfileScopes.ActorThinkStateNoncombat)) Actor_Exposed_NonCombat_Think(actor);   // 006c2371 008fe550
                break;
            case 102:                                                                           // exposed_reacquire_move
                Actor_Exposed_Reacquire_Move(actor, -1);                                        // 006c23ea 008fe180
                break;
            case 103:                                                                           // exposed_reacquire_done
                Actor_ReacquireDoneBehavior(actor);                                             // 006c2404 008fe1b0
                break;
            case 104:                                                                           // exposed_flashbanged
                Actor_ZombieExposedFlashBanged(actor);                                          // 006c2420 006a8d60
                break;
            case 105:                                                                           // exposed_reaction
                Actor_ZombieExposedReaction(actor);                                             // 006c243c 00451620
                break;
        }
        using (T6Profile.Scope(T6ProfileScopes.ActorThinkStatePostthink)) Actor_PostThink(actor);   // 004b5850
        return ActorThinkDone;
    }

    /// <summary>Flow diagnostics: the live actors (allocated actor_t slots bound to an entity) and their states.</summary>
    // DIAGNOSTIC (the flow's nearestactor probe, read only): the nearest in-use actor whose entity is alive (health > 0),
    // as "X Y Z" of its origin raised 48 units, or "none". Nearest in 2D, or with <paramref name="spatial"/> in 3D (an actor
    // on a roof right above the player is then not nearer than one walking up to it).
    internal string NearestLiveActorAimPoint(uint player, bool spatial = false)
    {
        uint pool = LevelU32(GL.level_locals_t.actors);
        float px = mem.F32(player + GE.r_currentOrigin), py = mem.F32(player + GE.r_currentOrigin + 4);
        float pz = mem.F32(player + GE.r_currentOrigin + 8);
        float best = float.MaxValue; string result = "none";
        for (uint i = 0; pool != 0 && i < GameObjectCount; ++i)
        {
            uint actor = pool + i * ActorSize;
            if ((mem.U8(actor) & 1) == 0) continue;
            uint ent = mem.U32(actor + 4);
            if (ent == 0 || mem.I32(ent + GE.health) <= 0) continue;
            float x = mem.F32(ent + GE.r_currentOrigin), y = mem.F32(ent + GE.r_currentOrigin + 4), z = mem.F32(ent + GE.r_currentOrigin + 8);
            float d = (x - px) * (x - px) + (y - py) * (y - py) + (spatial ? (z - pz) * (z - pz) : 0f);
            if (d >= best) continue;
            best = d;
            result = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x} {y} {z + 48f}");
        }
        return result;
    }

    /// <summary>DIAGNOSTIC (flow probe nearestplayer): the aim point of the nearest other live client entity ("none").</summary>
    internal string NearestLivePlayerAimPoint(uint player)
    {
        float px = mem.F32(player + GE.r_currentOrigin), py = mem.F32(player + GE.r_currentOrigin + 4);
        float best = float.MaxValue; string result = "none";
        for (int slot = 0; slot < level_maxclients; ++slot)
        {
            uint ent = T6GameMemory.Ent(slot);
            if (ent == player || mem.U8(ent + GE.r_inuse) == 0 || mem.U32(ent + GE.client) == 0 || mem.I16(ent + GE.s_eType) != 1 ||
                mem.I32(ent + GE.health) <= 0) continue;
            float x = mem.F32(ent + GE.r_currentOrigin), y = mem.F32(ent + GE.r_currentOrigin + 4), z = mem.F32(ent + GE.r_currentOrigin + 8);
            float d = (x - px) * (x - px) + (y - py) * (y - py);
            if (d >= best) continue;
            best = d;
            result = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x} {y} {z + 48f}");
        }
        return result;
    }

    /// <summary>DIAGNOSTIC (flow probe svcorpses): each player corpse entity (eType 2): its pos trType, legs / torso animation,
    /// whether its DObj is animated (Playback per model) and the summed bone rotation (degrees) of the pose the presentation
    /// payload streams (0: the bind pose).</summary>
    internal string DiagnosticPlayerCorpses()
    {
        var lines = new List<string>();
        foreach (var corpse in playerCorpses)
        {
            if (corpse.Entity < 0) continue;
            uint ent = T6GameMemory.Ent(corpse.Entity);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.I16(ent + GE.s_eType) != 2) continue;
            var dobj = Com_GetServerDObj(corpse.Entity);
            string pose = "nodobj";
            if (dobj != null)
            {
                bool animated = dobj.Playback.Length == dobj.Models.Length;
                var poses = animated ? PlayerDObjPoses(dobj) : DObjBindPoses(dobj);
                double sum = poses.SelectMany(model => model).Sum(sample =>
                    2.0 * Math.Acos(Math.Min(1.0, Math.Abs((double)sample.Rotation.W))) * 180.0 / Math.PI);
                pose = System.FormattableString.Invariant($"animated {animated} pose {sum:F0}deg");
            }
            lines.Add($"{corpse.Entity} tr {mem.U8(ent + GE.s_pos)} legs {PoseSampler.AnimationName(corpse.Legs)} torso {PoseSampler.AnimationName(corpse.Torso)} {pose}");
        }
        return lines.Count == 0 ? "none" : string.Join(" | ", lines);
    }

    internal string ZombieActorCensus()
    {
        uint actors = LevelU32(GL.level_locals_t.actors);
        if (actors == 0) return "";
        int live = 0, alive = 0, pathing = 0;
        for (uint i = 0; i < GameObjectCount; ++i)
        {
            uint actor = actors + i * ActorSize;
            if ((mem.U8(actor) & 1) == 0 || mem.U32(actor + 4) == 0) continue;
            ++live;
            if (mem.I32(actor + 0x1bc8) != 0) ++alive;
            if (mem.I16(actor + 0x8c0) > 0) ++pathing;
        }
        return $" actors live {live} alive {alive} pathing {pathing}";
    }

    // ===== server 00794100: Actor_BadPlace_Flee_Think (AIS_BADPLACE_FLEE, state 4) =====
    int Actor_BadPlace_Flee_Think(uint actor)
    {
        if (mem.I32(actor + 0x9b4) == 0)
        {
            Actor_SetState(actor, 1);                                                           // AIS_DEFAULT (1)
            return ActorThinkRepeat;
        }
        Actor_PreThink(actor);
        if (mem.I16(actor + 0x8c0) > 0)                                                         // Path.wPathLen > 0
        {
            Actor_SetOrientMode(actor, 4);                                                      // AI_ORIENT_TO_ENEMY_OR_MOTION
            mem.I32(actor + 0x96c) = 0;                                                         // iTeamMoveWaitTime
            Actor_MoveAlongPathWithTeam(actor, -1, false, false);
            if ((mem.U16(actor + 0x9b0) != 0 || mem.U32(actor + 0x97c) != 0) && mem.I16(actor + 0x8c0) != 0)
                Actor_ClearPath(actor);
            Actor_PostThink(actor);
            return ActorThinkDone;
        }
        if (Actor_IsInAnyBadPlace(actor))
        {
            if (Actor_NearClaimNode(actor))
            {
                uint sentient = mem.U32(actor + 8);
                Path_MarkNodeInvalid(mem.U32(sentient + 0x64), mem.I32(sentient + 4), 5000);
            }
            if (Actor_BadPlace_AttemptEscape(actor))
            {
                Actor_AnimStopOrCombat(actor);
                Actor_PostThink(actor);
                return ActorThinkDone;
            }
        }
        mem.I32(actor + 0x9b4) = 0;
        Actor_SetState(actor, 1);
        return ActorThinkRepeat;
    }

    // ===== server 00793c10: Actor_BadPlace_GetMaximumFleeRadius =====
    float Actor_BadPlace_GetMaximumFleeRadius()
    {
        if (!badPlacesMapped_) return -1f;
        float maxRadius = -1f;
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i);
            byte type = mem.U8(slot + BP_type);
            if (type == 0) continue;
            float r = type switch
            {
                1 or 3 or 4 => mem.F32(slot + BP_parms + 0xc),
                2 => mem.F32(slot + BP_parms + 4),
                _ => -1f,
            };
            if (r > maxRadius) maxRadius = r;
        }
        return maxRadius;
    }

    // ===== server 00793d20: Actor_BadPlace_IsNodeInAnyBadPlace =====
    bool Actor_BadPlace_IsNodeInAnyBadPlace(uint node)
    {
        if (!badPlacesMapped_) return false;
        Vector3 pos = PathNodeOrigin(node);
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i);
            switch (mem.U8(slot + BP_type))
            {
                case 1:
                case 3:
                case 4:
                    if (BadPlace_ContainsArc(slot, pos)) return true;
                    break;
                case 2:
                    float[] p = [pos.X, pos.Y, pos.Z];
                    if (SV_EntityContact(p, p, mem.U32(slot + BP_parms))) return true;
                    break;
            }
        }
        return false;
    }

    // ===== server 00793ab0: Actor_IsInAnyBadPlace =====
    bool Actor_IsInAnyBadPlace(uint actor)
    {
        if (GameRand() > mem.F32(actor + 0x53c) * 32767f) return false;
        if (!badPlacesMapped_) return false;
        uint ent = mem.U32(actor + 4);
        for (int i = 0; i < BadPlaceCount; ++i)
        {
            uint slot = BadPlace(i);
            switch (mem.U8(slot + BP_type))
            {
                case 1:
                case 3:
                case 4:
                    if (BadPlace_ContainsArc(slot, ReadVector(ent + GE.r_currentOrigin))) return true;
                    break;
                case 2:
                    if (SV_EntityContact(
                        [mem.F32(ent + GE.r_mins), mem.F32(ent + GE.r_mins + 4), mem.F32(ent + GE.r_mins + 8)],
                        [mem.F32(ent + GE.r_maxs), mem.F32(ent + GE.r_maxs + 4), mem.F32(ent + GE.r_maxs + 8)],
                        mem.U32(slot + BP_parms)))
                        return true;
                    break;
            }
        }
        return false;
    }

    // ===== server 00793f30: Actor_BadPlace_FindSafeNodeAlongPath =====
    uint Actor_BadPlace_FindSafeNodeAlongPath(uint actor)
    {
        if (mem.I16(actor + 0x8c0) <= 0) return 0;
        int start = mem.I16(actor + 0x8c8) + 1;                                                 // lookaheadNextNode + 1
        if (start >= 32) start = 31;
        uint sentient = mem.U32(actor + 8);
        for (int i = start; i >= 0; --i)
        {
            int nodeNum = mem.I32(actor + 0x558 + (uint)(i * 0x1c));
            if (nodeNum <= 0) continue;
            uint node = PathNodeAt(PathNodes, nodeNum);
            if (!Actor_BadPlace_IsNodeInAnyBadPlace(node) && Path_CanClaimNode(node, sentient))
                return node;
        }
        return 0;
    }

    // ===== server 00793dd0: Actor_BadPlace_FindSafeNodeOutsideBadPlace =====
    int Actor_BadPlace_FindSafeNodeOutsideBadPlace(uint actor, List<(uint Node, float Metric)> results, float radius)
    {
        results.Clear();
        Vector3 origin = ActorOrigin(actor);
        var buf = new PathSortEntry[256];
        int count = Path_NodesInCylinder([origin.X, origin.Y, origin.Z], default, false, radius, 80f, buf, 256, 0xfffffffeu, 0);
        uint sentient = mem.U32(actor + 8);
        var zone = Database.Memory;
        for (int i = 0; i < count; ++i)
        {
            uint node = buf[i].Node;
            if (Actor_BadPlace_IsNodeInAnyBadPlace(node) || !Path_CanClaimNode(node, sentient))
                continue;
            bool dup = false;
            for (int j = 0; j < results.Count; ++j)
                if (results[j].Node == node) { dup = true; break; }
            if (dup) continue;
            Vector3 no = PathNodeOrigin(node);
            float dx = no.X - origin.X, dy = no.Y - origin.Y, dz = no.Z - origin.Z;
            float metric = dy * dy + dx * dx + dz * dz;
            if (((1u << (zone.I32(node) & 0x1f)) & 0x83dfcu) != 0)
                metric *= 0.9f;
            results.Add((node, metric));
        }
        if (results.Count > 1)
            results.Sort((a, b) => a.Metric.CompareTo(b.Metric));
        return results.Count;
    }

    // ===== server 00793fb0: Actor_BadPlace_AttemptEscape =====
    bool Actor_BadPlace_AttemptEscape(uint actor)
    {
        float maxRadius = Actor_BadPlace_GetMaximumFleeRadius();
        if (maxRadius < 0f) return false;
        uint safeNode = Actor_BadPlace_FindSafeNodeAlongPath(actor);
        if (safeNode != 0 && Actor_FindPathToNode(actor, safeNode))
        {
            mem.U16(actor + 0x341) = 0;                                                         // keepClaimedNode / keepClaimedNodeIfValid
            mem.U32(actor + 0x2b0) = mem.U32(actor + 0x2ac) = 0;                                // arrivalInfo
            Sentient_ClaimNode(mem.U32(actor + 8), safeNode);
            return true;
        }
        var candidates = new List<(uint Node, float Metric)>(64);
        int count = Actor_BadPlace_FindSafeNodeOutsideBadPlace(actor, candidates, maxRadius + 100f);
        for (int i = 0; i < count; ++i)
        {
            uint node = candidates[i].Node;
            if (!Actor_FindPathToNode(actor, node)) continue;
            mem.U16(actor + 0x341) = 0;
            mem.U32(actor + 0x2b0) = mem.U32(actor + 0x2ac) = 0;
            Sentient_ClaimNode(mem.U32(actor + 8), node);
            return true;
        }
        return false;
    }

    // ===== server 0078fae0: Actor_FindPathToNode =====
    bool Actor_FindPathToNode(uint actor, uint goalNode)
    {
        uint path = actor + 0x540;
        Vector3 nodePos = PathNodeOrigin(goalNode);
        if (mem.I16(path + 0x380) < 1)
        {
            Vector3 origin = ActorOrigin(actor);
            float dz = origin.Z - nodePos.Z;
            if (dz * dz <= 6400f)
            {
                float dx = nodePos.X - origin.X, dy = nodePos.Y - origin.Y;
                if (dy * dy + dx * dx <= 4f) return true;
            }
        }
        else
        {
            if (!Path_NeedsReplacement(path))
            {
                float dz = mem.F32(actor + 0x8d8) - nodePos.Z;
                if (dz * dz <= 6400f)
                {
                    float dx = nodePos.X - mem.F32(actor + 0x8d0), dy = nodePos.Y - mem.F32(actor + 0x8d4);
                    if (dy * dy + dx * dx <= 4f) return true;
                }
            }
            Actor_ClearPath(actor);
        }
        uint sentient = mem.U32(actor + 8);
        mem.U8(sentient + 0x70) = 0;                                                            // bNearestNodeValid
        uint nodeFrom = Sentient_NearestNode(sentient);
        if (nodeFrom == 0) return false;
        if ((Database.Memory.U32(goalNode + 4) & 1u) != 0)                                      // DONTLINK
        {
            goalNode = Path_NearestNodeNotCrossPlanes([nodePos.X, nodePos.Y, nodePos.Z], new PathSortEntry[64],
                0xfffffffeu, 192f, null, out _, 64, true, 0x3ff, 0f, 0f, 0);
            if (goalNode == 0) return false;
            nodePos = PathNodeOrigin(goalNode);
        }
        var input = new PathFindInput
        {
            Path = path,
            StartPosition = mem.U32(actor + 4) + GE.r_currentOrigin,
            GoalPosition = ActorStackVector([nodePos.X, nodePos.Y, nodePos.Z]),
            Team = mem.I32(sentient + 4),
            SearchEntity = 0x3ff,
            AllowNegotiationLinks = mem.I32(actor + 0xc) != 1 ? 1 : 0,
            UseChokePoints = mem.U8(actor + 0x93a) != 0 ? 1 : 0,
            IgnoreBadPlaces = mem.F32(actor + 0x53c) == 0f ? 1 : 0,
            NodeFrom = nodeFrom,
            NodeTo = goalNode,
        };
        Path_FindPath(ref input);
        return mem.I16(path + 0x380) > 0;
    }

    // ===== server 00791300: Actor_NearClaimNode =====
    bool Actor_NearClaimNode(uint actor)
    {
        uint claimed = mem.U32(mem.U32(actor + 8) + 0x64);
        if (claimed == 0) return false;
        Vector3 origin = ActorOrigin(actor), nodePos = PathNodeOrigin(claimed);
        float dz = origin.Z - nodePos.Z;
        if (dz * dz > 6400f) return false;
        float dx = nodePos.X - origin.X, dy = nodePos.Y - origin.Y;
        return dy * dy + dx * dx <= 1024f;
    }

    // ===== server 00788d20: Actor_NodeClaimRevoked =====
    void Actor_NodeClaimRevoked(uint actor, int invalidTime)
    {
        uint sentient = mem.U32(actor + 8);
        uint node = mem.U32(sentient + 0x64);
        if (node == 0) return;
        if (mem.I16(actor + 0x8c0) > 0)
        {
            Vector3 nodePos = PathNodeOrigin(node);
            float dz = mem.F32(actor + 0x8d8) - nodePos.Z;
            if (dz * dz <= 6400f)
            {
                float dx = nodePos.X - mem.F32(actor + 0x8d0), dy = nodePos.Y - mem.F32(actor + 0x8d4);
                if (dy * dy + dx * dx <= 4f)
                    Actor_ClearPath(actor);
            }
        }
        if (invalidTime > 0)
        {
            mem.U8(actor + 0x340) = 1;                                                          // nodeSelect.requestDifferentCover
            Path_MarkNodeInvalid(node, mem.I32(sentient + 4), invalidTime);
        }
    }

    // ===== server 00797130: Actor_Dog_PredictPosition =====
    Vector3 Actor_Dog_PredictPosition(uint ent)
    {
        Vector3 origin = EntOrigin(ent);
        if (mem.U32(ent + GE.client) == 0)
            return origin;
        uint client = mem.U32(ent + GE.client);
        return new(
            origin.X + mem.F32(client + GL.playerState_s.velocity) * 0.2f,
            origin.Y + mem.F32(client + GL.playerState_s.velocity + 4) * 0.2f,
            origin.Z + mem.F32(client + GL.playerState_s.velocity + 8) * 0.2f);
    }

    // ===== server 00796d60: Actor_Dog_GetEnemyPos =====
    float Actor_Dog_GetEnemyPos(uint actor, uint enemySentient, out Vector3 enemyPos)
    {
        uint enemyEnt = mem.U32(enemySentient);
        enemyPos = EntOrigin(enemyEnt);
        float dist = mem.F32(actor + 0x9d4) + 15f;                                              // meleeAttackDist + 15
        uint client = mem.U32(enemyEnt + GE.client);
        if (client != 0)
        {
            float vx = mem.F32(client + GL.playerState_s.velocity);
            float vy = mem.F32(client + GL.playerState_s.velocity + 4);
            float vz = mem.F32(client + GL.playerState_s.velocity + 8);
            if (vx * vx + vy * vy > 1f)
            {
                enemyPos = new(enemyPos.X + vx * 0.25f, enemyPos.Y + vy * 0.25f, enemyPos.Z + vz * 0.25f);
                dist += 15f;
            }
            if (mem.U16(enemySentient + 0x38) != 0)                                             // syncedMeleeEnt
                enemyPos.Z += 64f;
        }
        return dist;
    }

    // ===== server 007971e0: Actor_Dog_ShouldAttack =====
    bool Actor_Dog_ShouldAttack(uint actor, uint enemySentient)
    {
        if (enemySentient == 0) return false;
        float maxDistSq = 10404f;                                                               // __real_46229000 (102^2)
        if ((env_.SessionModeState() & 0x10) == 0)
        {
            float meleeDist = mem.F32(actor + 0x9d4);
            if (meleeDist > 0f) maxDistSq = meleeDist * meleeDist;
        }
        uint enemyEnt = mem.U32(enemySentient);
        Vector3 predicted = Actor_Dog_PredictPosition(enemyEnt);
        uint ent = mem.U32(actor + 4);
        Vector3 origin = EntOrigin(ent);
        Vector3 d = predicted - origin;
        if (d.X * d.X + d.Y * d.Y + d.Z * d.Z > maxDistSq) return false;
        Vector3 fromEnemy = origin - predicted;
        float len = fromEnemy.Length();
        float invLen = len <= 0f ? 1f : 1f / len;
        float dot = mem.F32(actor + 0x170) * fromEnemy.X * invLen
            + mem.F32(actor + 0x174) * fromEnemy.Y * invLen
            + mem.F32(actor + 0x178) * fromEnemy.Z * invLen;
        if (dot > 0.707f) return false;                                                         // __real_3f34fdf4
        Vector3 start = new(origin.X, origin.Y, origin.Z + 64f);
        float midZ = (mem.F32(enemyEnt + GE.r_maxs + 8) - mem.F32(enemyEnt + GE.r_mins + 8)) * 0.5f + predicted.Z;
        uint mask = ((env_.SessionModeState() & 0x10) != 0 ? 0x20000u : 0u) | 0x2800011u;
        int hit = -1;
        SV_SightTracePoint(ref hit, [start.X, start.Y, start.Z], [predicted.X, predicted.Y, midZ],
            new SightContext(mask, PassEntityNum0: mem.I32(ent + GE.s_number), PassEntityNum1: mem.I32(enemyEnt + GE.s_number),
                StaticModels: false, Locational: false));
        return hit == 0;
    }

    static readonly (float X, float Y)[] DogMeleeAttackOffsets = [(1f, 0f), (0f, 1f), (-1f, 0f), (0f, -1f)];

    // ===== server 00796560: Actor_SetMeleeAttackSpot =====
    bool Actor_SetMeleeAttackSpot(uint actor, Vector3 enemyPos, out Vector3 attackPos)
    {
        attackPos = default;
        uint target = Actor_GetTargetSentient(actor);
        if (target == 0) return false;
        uint ent = mem.U32(actor + 4);
        int selfNum = mem.I32(ent + GE.s_number);
        Vector3 selfPos = EntOrigin(ent);
        float dx = selfPos.X - enemyPos.X, dy = selfPos.Y - enemyPos.Y;
        float len = MathF.Sqrt(dy * dy + dx * dx);
        float invLen = len <= 0f ? 1f : 1f / len;
        float dirX = dx * invLen, dirY = dy * invLen;
        ReadOnlySpan<float> scores = [dirX, dirY, -dirX, -dirY];
        Span<int> order = [0, 1, 2, 3];
        for (int i = 1; i < 4; ++i)
        {
            int cur = order[i];
            float s = scores[cur];
            int j = i - 1;
            while (j >= 0 && scores[order[j]] <= s) { order[j + 1] = order[j]; --j; }
            order[j + 1] = cur;
        }
        for (int i = 0; i < 4; ++i)
            if (mem.I32(target + 0x4c + (uint)(i * 4)) == selfNum) { mem.I32(target + 0x4c + (uint)(i * 4)) = 0; break; }
        float meleeDist = mem.F32(actor + 0x9d4);
        int targetEntNum = mem.I32(mem.U32(target) + GE.s_number);
        uint solidMask = (env_.SessionModeState() & 0x10) != 0 ? 0x2820011u : 0x2800011u;
        Vector3 mins = new(-15f, -15f, 18f), maxs = new(15f, 15f, 48f);
        for (int i = 0; i < 4; ++i)
        {
            int slot = order[i];
            Vector3 candidate = new(
                DogMeleeAttackOffsets[slot].X * meleeDist + enemyPos.X,
                DogMeleeAttackOffsets[slot].Y * meleeDist + enemyPos.Y,
                enemyPos.Z);
            int occupant = mem.I32(target + 0x4c + (uint)(slot * 4));
            if (occupant >= 1 && occupant < T6GameMemory.MAX_GENTITIES)
            {
                Vector3 occPos = EntOrigin(T6GameMemory.Ent(occupant));
                float occDistSq = (occPos.X - candidate.X) * (occPos.X - candidate.X) + (occPos.Y - candidate.Y) * (occPos.Y - candidate.Y);
                float selfDistSq = (selfPos.X - candidate.X) * (selfPos.X - candidate.X) + (selfPos.Y - candidate.Y) * (selfPos.Y - candidate.Y);
                if (selfDistSq >= occDistSq) continue;
            }
            T6Trace trace = GTraceWorld.HandlerTrace(candidate, mins, maxs, candidate, targetEntNum, 0x20000u);
            if (!trace.StartSolid && !trace.AllSolid)
                trace = GTraceWorld.HandlerTrace(candidate, mins, maxs, enemyPos, targetEntNum, solidMask);
            if (trace.Fraction == 1f && !trace.StartSolid && !trace.AllSolid)
            {
                Vector3 down = new(candidate.X, candidate.Y, candidate.Z - 90f);
                trace = GTraceWorld.HandlerTrace(candidate, mins, maxs, down, targetEntNum, solidMask);
                if (trace.Fraction < 1f && !trace.StartSolid && !trace.AllSolid)
                {
                    candidate.Z = candidate.Z - trace.Fraction * 90f + 1f;
                    mem.I32(target + 0x4c + (uint)(slot * 4)) = selfNum;
                    attackPos = candidate;
                    return true;
                }
            }
        }
        return false;
    }

    // ===== server 00797440: Actor_Dog_IsEnemyInAttackRange =====
    bool Actor_Dog_IsEnemyInAttackRange(uint actor, uint enemySentient)
    {
        Actor_Dog_GetEnemyPos(actor, enemySentient, out Vector3 enemyPos);
        mem.U8(actor + 0x9d8) = 1;                                                              // combat.useEnemyGoal
        mem.U8(actor + 0x9d9) = 1;                                                              // combat.useMeleeAttackSpot
        if (!Actor_Dog_ShouldAttack(actor, enemySentient))
            return false;
        Vector3 goalPos = Actor_SetMeleeAttackSpot(actor, enemyPos, out Vector3 attackPos)
            ? attackPos
            : ActorOrigin(actor);
        mem.F32(actor + 0xb34) = goalPos.X;
        mem.F32(actor + 0xb38) = goalPos.Y;
        mem.F32(actor + 0xb3c) = goalPos.Z;
        mem.I32(actor + 0xb5c) = 2;                                                             // AI_GOAL_SRC_ENEMY
        mem.U32(actor + 0xb54) = 0;                                                             // codeGoal.node
        mem.U32(actor + 0xb58) = 0;                                                             // codeGoal.volume
        float fightDist = mem.F32(actor + 0x9d0);
        mem.F32(actor + 0xb4c) = fightDist < 4f ? 4f : fightDist;                               // codeGoal.radius
        return true;
    }

    // ===== server 007963a0: Actor_Dog_Attack =====
    void Actor_Dog_Attack(uint actor)
    {
        if (mem.U16(mem.U32(actor + 8) + 0x3c) == 0) return;
        int species = mem.I32(actor + 0xc);
        uint combatScript = Actor_SpeciesAnimScript(species, AnimScriptCombat);
        if (mem.U32(actor + 0x508) == combatScript)
        {
            ushort thread = mem.U16(actor + 0x504);
            if (thread == 0 || (inst.gScrVarGlob.objectVariableValue[thread].w & T6.Content.Gsc.VarType.VAR_MASK) == T6.Content.Gsc.VarType.VAR_DEAD_THREAD)
                Actor_KillAnimScript(actor);
        }
        Actor_SetAnimScript(actor, combatScript, 0, 1);                                         // AI_ANIM_MOVE_CODE
    }

    // ===== server 00796d10 / 00796cc0: Actor_Dog_IsJumpScriptRunning / IsTurnScriptRunning =====
    bool Actor_Dog_IsScriptRunning(uint actor, uint slot)
    {
        int species = mem.I32(actor + 0xc);
        if (!actorSpeciesAnimScripts.TryGetValue((species, slot), out uint desc) || mem.U32(actor + 0x508) != desc)
            return false;
        ushort thread = mem.U16(actor + 0x504);
        if (thread == 0 || (inst.gScrVarGlob.objectVariableValue[thread].w & T6.Content.Gsc.VarType.VAR_MASK) == T6.Content.Gsc.VarType.VAR_DEAD_THREAD)
            return false;
        return mem.U8(actor + 0x523) == 0;                                                      // !safeToChangeScript
    }

    // ===== server 00796e30: Actor_Dog_ObstacleInPath =====
    bool Actor_Dog_ObstacleInPath(uint actor)
    {
        Vector3 origin = ActorOrigin(actor);
        float px = mem.F32(actor + 0x170) * 32f + origin.X;
        float py = mem.F32(actor + 0x174) * 32f + origin.Y;
        float pz = mem.F32(actor + 0x178) * 32f + origin.Z + 20f;
        float[] pt = [px, py, pz];
        foreach (int idx in SV_AreaEntities(pt, pt, 0x200000))
        {
            uint ent = T6GameMemory.Ent(idx);
            if (mem.U8(ent + GE.r_inuse) == 0) continue;
            uint contents = mem.U32(ent + GE.r_contents);
            if ((contents & 1u) != 0 && (mem.U32(ent + 4) & 0x20u) == 0 && (contents & 0x100u) == 0)
                return true;
        }
        return false;
    }

    // ===== server 00796f40: Actor_Dog_GetDeltaTurnYaw =====
    float Actor_Dog_GetDeltaTurnYaw(uint actor)
    {
        if (mem.I16(actor + 0x8c0) <= 0) return 0f;
        uint ent = mem.U32(actor + 4);
        if (mem.I32(actor + 0x914) == level_time)
        {
            Vector3 origin = EntOrigin(ent);
            Path_UpdateLookahead(actor + 0x540, origin, 0, 0, 1, 1);
            Path_UpdateLookahead(actor + 0x540, origin, 0, 0, 1, 1);
        }
        float lx = mem.F32(actor + 0x8e8), ly = mem.F32(actor + 0x8ec);
        float yaw = 0f;
        if (ly != 0f || lx != 0f)
        {
            float a = (float)T6Sse2Atan2.Atan2(ly, lx) * 180f * BitConverter.Int32BitsToSingle(0x3ea2f983);
            yaw = (a >= 0f ? 0f : 360f) + a;
        }
        float turns = (yaw - mem.F32(ent + GE.r_currentAngles + 4)) * (1f / 360f);
        return (turns - MathF.Floor(turns + 0.5f)) * 360f;
    }

    // ===== server 00797050: Actor_Dog_ShouldTurn =====
    bool Actor_Dog_ShouldTurn(uint actor)
    {
        if (actorSpeciesAnimScripts.TryGetValue((mem.I32(actor + 0xc), AnimScriptTurn), out uint turnDesc) &&
            mem.U32(actor + 0x508) == turnDesc)
            return false;
        if (mem.F32(actor + 0x900) < DvarFloat("dog_turn_min_goal_dist")) return false;
        return MathF.Abs(Actor_Dog_GetDeltaTurnYaw(actor)) >= DvarFloat("dog_turn90_angle");
    }

    // ===== server 00796410: Actor_FindPathToGoalNearestNode =====
    void Actor_FindPathToGoalNearestNode(uint actor)
    {
        Vector3 goal = new(mem.F32(actor + 0xb34), mem.F32(actor + 0xb38), mem.F32(actor + 0xb3c));
        if (mem.I32(actor + 0xb5c) == 2) goal.Z += 64f;                                         // AI_GOAL_SRC_ENEMY
        uint targetSentient = Actor_GetTargetSentient(actor);
        uint nodeTo = targetSentient != 0
            ? Sentient_NearestNode(targetSentient)
            : Path_NearestNodeNotCrossPlanes([goal.X, goal.Y, goal.Z], new PathSortEntry[64],
                0xfffffffeu, mem.F32(actor + 0xb4c), null, out _, 64, true, 0x3ff, 0f, 0f, 0);
        if (nodeTo == 0)
        {
            Actor_FindPathToGoalDirect(actor);
            return;
        }
        uint sentient = mem.U32(actor + 8);
        uint nodeFrom = Sentient_NearestNode(sentient);
        if (nodeFrom == 0) return;
        Vector3 nodePos = PathNodeOrigin(nodeTo);
        var input = new PathFindInput
        {
            Path = actor + 0x540,
            StartPosition = mem.U32(actor + 4) + GE.r_currentOrigin,
            GoalPosition = ActorStackVector([nodePos.X, nodePos.Y, nodePos.Z]),
            Team = mem.I32(sentient + 4),
            SearchEntity = 0x3ff,
            AllowNegotiationLinks = 1,
            UseChokePoints = mem.U8(actor + 0x93a) != 0 ? 1 : 0,
            NodeFrom = nodeFrom,
            NodeTo = nodeTo,
        };
        Path_FindPath(ref input);
    }

    // ===== server 00797530: Actor_Dog_Exposed_Think (species 0 dog, species 3 zombiedog / hellhound) =====
    int Actor_Dog_Exposed_Think(uint actor)
    {
        int species = mem.I32(actor + 0xc);
        uint sentient = mem.U32(actor + 8);
        uint ent = mem.U32(actor + 4);
        if (species == 3 && mem.I32(actor + 0x48) != level_time)                                // preThinkTime
        {
            int enemyTeams = EnemyTeamFlags(mem.I32(sentient + 4));
            if (enemyTeams != 0)
                for (uint s = Sentient_FirstSentient(enemyTeams); s != 0; s = Sentient_NextSentient(s, enemyTeams))
                    Actor_GetPerfectInfo(actor, s);
        }
        Actor_PreThink(actor);
        uint targetSentient = Actor_GetTargetSentient(actor);
        bool inCombatAnim = Actor_Dog_IsScriptRunning(actor, AnimScriptCombat);
        bool inAttackRange = false;
        if (!inCombatAnim)
        {
            Actor_OrientPitchToGround(ent, true);
            if (targetSentient != 0)
                inAttackRange = Actor_Dog_IsEnemyInAttackRange(actor, targetSentient);
        }
        if (targetSentient != 0)
            _ = Actor_PointAtGoalV(EntOrigin(mem.U32(targetSentient)), actor + ActorCodeGoal);
        float stillDistSq = (env_.SessionModeState() & 0x10) != 0 ? 225f : 4096f;
        if (mem.I16(actor + 0x8c0) > 0)
        {
            Vector3 desiredGoal = targetSentient != 0
                ? Actor_Dog_PredictPosition(mem.U32(targetSentient))
                : new(mem.F32(actor + 0xb60), mem.F32(actor + 0xb64), mem.F32(actor + 0xb68));
            float dx = desiredGoal.X - mem.F32(actor + 0x8d0);
            float dy = desiredGoal.Y - mem.F32(actor + 0x8d4);
            float dz = desiredGoal.Z - mem.F32(actor + 0x8d8);
            if (dx * dx + dy * dy + dz * dz > stillDistSq)
                Actor_ClearPath(actor);
        }
        if (mem.I16(actor + 0x8c0) < 1 &&
            (targetSentient != 0 || mem.F32(actor + 0xb60) != 0f || mem.F32(actor + 0xb64) != 0f || mem.F32(actor + 0xb68) != 0f))
        {
            Vector3 goalPos = targetSentient != 0
                ? Actor_Dog_PredictPosition(mem.U32(targetSentient))
                : new(mem.F32(actor + 0xb60), mem.F32(actor + 0xb64), mem.F32(actor + 0xb68));
            Vector3 origin = EntOrigin(ent);
            Vector3 d = origin - goalPos;
            mem.I32(actor + 0x910) = 0x380;                                                     // Path.flags
            if (d.X * d.X + d.Y * d.Y + d.Z * d.Z > 4096f)
            {
                var input = new PathFindInput
                {
                    Path = actor + 0x540,
                    StartPosition = ent + GE.r_currentOrigin,
                    GoalPosition = ActorStackVector([goalPos.X, goalPos.Y, goalPos.Z]),
                    Team = mem.I32(sentient + 4),
                    SearchEntity = mem.I32(ent + GE.s_number),
                    AllowNegotiationLinks = 1,
                    UseChokePoints = 0,
                    NodeFrom = 0,
                    NodeTo = targetSentient == 0 ? mem.U32(actor + 0xb80) : 0,                  // scriptGoal.node
                };
                if (!Path_FindPath(ref input))
                    T6.Content.Gsc.GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["bad_path"], 0);
            }
        }
        bool noDodgeMove = true;
        if (mem.I16(actor + 0x8c0) < 1)
        {
            if (mem.U8(actor + 0x9d9) != 0)
            {
                Actor_UpdateGoalPos(actor);
                Actor_FindPathToGoalDirect(actor);
            }
            if (targetSentient != 0 && mem.I16(actor + 0x8c0) < 1)
            {
                Actor_FindPathToGoalNearestNode(actor);
                noDodgeMove = false;
            }
        }
        mem.U8(actor + 0x9b8) = noDodgeMove ? (byte)1 : (byte)0;                                // navigation.noDodgeMove
        bool syncedWithEnemy = targetSentient != 0 && mem.U16(targetSentient + 0x38) != 0 &&
            T6GameMemory.Ent(mem.U16(targetSentient + 0x38) - 1) == ent;
        if (mem.I32(actor + 0xb08) != 0 && !syncedWithEnemy)                                    // flashBanged
        {
            Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptFlashed), 0, 4);
            mem.I32(actor + 0x1b4) = 1;                                                         // AI_ORIENT_DONT_CHANGE
        }
        else if (inCombatAnim || inAttackRange)
        {
            Actor_Dog_Attack(actor);
        }
        else if (mem.I16(actor + 0x8c0) < 1)
        {
            mem.U8(actor + 0x9d9) = 0;
            Actor_AnimStop(actor, Actor_SpeciesAnimScript(species, AnimScriptStop));
        }
        else
        {
            bool handled = false;
            if (mem.U8(actor + 0x520) > 1 && (env_.SessionModeState() & 0x10) == 0)
            {
                if (Actor_Dog_ObstacleInPath(actor))
                {
                    Actor_SetOrientMode(actor, 2);                                              // AI_ORIENT_TO_MOTION
                    Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptJump), 3, 5);
                    handled = true;
                }
                else if (Actor_Dog_ShouldTurn(actor))
                {
                    Actor_SetOrientMode(actor, 2);
                    Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(species, AnimScriptTurn), 3, 1);
                    handled = true;
                }
            }
            if (!handled && !Actor_Dog_IsScriptRunning(actor, AnimScriptJump) && !Actor_Dog_IsScriptRunning(actor, AnimScriptTurn))
            {
                Actor_SetOrientMode(actor, 2);                                                  // AI_ORIENT_TO_MOTION
                Actor_MoveAlongPathWithTeam(actor, 3, false, false);                            // AI_MOVE_RUN = 3
            }
        }
        mem.F32(actor + 0x8f4) = 0f;                                                            // lookaheadPos.x
        mem.F32(actor + 0x8f8) = 0f;                                                            // lookaheadPos.y
        Actor_PostThink(actor);
        if (mem.F32(actor + 0x1ba4) > 0f)                                                       // Physics.vVelocity.z
            mem.F32(actor + 0x1ba4) = 0f;
        return ActorThinkDone;
    }

    // ===== server 00794920: Actor_BigDog_Exposed_Think (species 1 bigdog) =====
    int Actor_BigDog_Exposed_Think(uint actor)
    {
        Actor_PreThink(actor);
        uint level = mem.U32(actor + 0x40);
        if (mem.I32(actor + 0x28 + level * 4) == 102)                                           // STATE_EXPOSED_REACQUIRE_MOVE
        {
            if (mem.I16(actor + 0x8c0) < 1)
            {
                mem.I32(actor + 0x9bc) = level_time;
                mem.I32(actor + 0x28 + level * 4) = 100;                                        // STATE_EXPOSED_COMBAT
            }
            else
            {
                Actor_SetOrientMode(actor, 4);
                Actor_MoveAlongPathWithTeam(actor, 3, false, true);
            }
        }
        if (mem.I32(actor + 0x28 + mem.U32(actor + 0x40) * 4) != 100)
        {
            Actor_PostThink(actor);
            return ActorThinkDone;
        }
        if (!Actor_KnowAboutEnemy(actor))
            mem.U8(actor + 0x9d8) = 0;                                                          // combat.useEnemyGoal
        Actor_UpdateGoalPos(actor);
        uint ent = mem.U32(actor + 4);
        uint targetEnt = Actor_GetTargetEntity(actor);
        bool inFightDist = false;
        if (targetEnt != 0)
        {
            Vector3 enemyPos = EntOrigin(targetEnt);
            _ = Actor_PointAtGoalV(enemyPos, actor + ActorCodeGoal);
            Vector3 selfPos = EntOrigin(ent);
            float dx = enemyPos.X - selfPos.X, dy = enemyPos.Y - selfPos.Y;
            float fight = mem.F32(actor + 0x9d0);
            inFightDist = dx * dx + dy * dy < fight * fight;
        }
        Actor_OrientPitchToGround(ent, true);
        Actor_FindPathToGoal(actor);
        if (mem.I16(actor + 0x8c0) < 1 && mem.U32(mem.U32(actor + 8) + 0x64) != 0 &&
            targetEnt != 0 && mem.U8(actor + 0xa19) != 0)                                       // combat.isWounded
            Actor_NodeClaimRevoked(actor, 15000);
        if (inFightDist && Actor_CanSeeEnemy(actor))
        {
            if (mem.U16(mem.U32(actor + 8) + 0x3c) != 0)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptCombat), 0, 1);
            Actor_PostThink(actor);
            return ActorThinkDone;
        }
        if (targetEnt != 0 && Actor_CanSeeEnemy(actor) && mem.I32(actor + 0xad4) > 0)           // grenade.iGrenadeAmmo
        {
            if (mem.U16(mem.U32(actor + 8) + 0x3c) != 0)
                Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptCombat), 0, 1);
            Actor_PostThink(actor);
            return ActorThinkDone;
        }
        if (mem.I16(actor + 0x8c0) > 0)
        {
            Actor_SetOrientMode(actor, 2);                                                      // AI_ORIENT_TO_MOTION
            Actor_MoveAlongPathWithTeam(actor, 3, false, false);
        }
        else if (targetEnt == 0)
        {
            Actor_AnimStop(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptStop));
        }
        else if (mem.U16(mem.U32(actor + 8) + 0x3c) != 0)
        {
            Actor_SetAnimScript(actor, Actor_SpeciesAnimScript(mem.I32(actor + 0xc), AnimScriptCombat), 0, 1);
        }
        Actor_PostThink(actor);
        return ActorThinkDone;
    }
}
