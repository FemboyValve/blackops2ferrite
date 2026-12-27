using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The client entity event dispatcher: retail's one path from an event ring to its effect.
//
//   CG_CheckPlayerstateEvents (t6mp via CG_TransitionPlayerState; recovered 0046cd00): the predicted player's
//     predictable ring (new entries, and entries of the last four whose event changed) and unpredictable ring, each
//     event dispatched on cg.predictedPlayerEntity.
//   CG_AddPacketEntities' g_processEvents loop (recovered 00437ad0, cg_ents_mp.cpp 225-270): on a frame that set a
//     new snapshot, every packet entity runs CG_CheckEntEvents (recovered 00440ec0: the entity's own ring since
//     previousEventSequence, at most the last four), and an event entity (eType >= 0x15) runs its one event
//     eType - 0x15 once. ET_FX / ET_LOOP_FX (8, 9) have no events.
//   ResetEntity_Internal (recovered 00498fa0) seeds previousEventSequence of a new incarnation by type.
//   CG_EntityEvent (t6mp 004ef450; recovered 0043cea0): the switch over the event.
//
// Every event number is listed in Docs/T6ClientEntityEvents.md with its state. A case whose owner the port lacks is
// reported through Blocked (once per event number, with the owner it needs) and has no effect: nothing is played in
// its place. T6_EVENT_STRICT=1 turns such a report into a trap.
//
// The walks ran in three places before (T6ClientWeaponEvents, T6UserCmdBuilder.ApplyStanceEvents,
// T6View.CheckPlayerstateEvents); the listen client's fire, stance and landing consumers are cases of this switch now.
// ============================================================================
internal sealed class T6ClientEntityEvents
{
    internal enum Source { Predicted, Unpredictable, Entity, EventEntity }

    /// <summary>One event at CG_EntityEvent: the centity it runs on and nextState.eventParm.</summary>
    internal readonly record struct Event(Source Lane, int Number, int Generation, int Type, int Sequence, int Code,
        int Parm, int Time, uint Weapon, byte[]? Image, T6PlayerState? State);

    sealed class Cent(int generation, int type, int sequence)
    {
        internal readonly int Generation = generation;
        internal readonly int Type = type;
        internal int Sequence = sequence;   // previousEventSequence
    }

    readonly T6ClientWeaponEvents weapons;
    readonly IT6WeaponDefs defs;
    readonly int localClient;
    readonly Dictionary<int, Cent> entities = [];
    readonly HashSet<int> blockedReported = [];
    readonly bool strict = Environment.GetEnvironmentVariable("T6_EVENT_STRICT") == "1";
    T6PlayerState? previousPrediction, snapshotState;
    int unpredictableSequence, snapshotFlags;
    bool haveSnapshot;

    internal T6ClientEntityEvents(T6ClientWeaponEvents weapons, IT6WeaponDefs defs, int localClient)
    {
        this.weapons = weapons; this.defs = defs; this.localClient = localClient;
    }

    // ---- owners the listen client binds (each may be absent in a rig) ----
    /// <summary>The cgame script world: scripts, audio, rumble, FX, poses.</summary>
    internal Func<T6ClientScriptWorld?>? World { get; set; }
    /// <summary>CL_SetStance (0060f9b0) for the force-stance events of the local player.</summary>
    internal Action<T6Stance>? ForceStance { get; set; }
    /// <summary>The client's weapon selection owner (cg.weaponSelect, cg.weaponForcedSelect; T6ClientWeaponSelect.cs).</summary>
    internal T6WeaponSelectState? WeaponSelect { get; set; }
    /// <summary>cg.predictedPlayerState itself (the prediction owner's live state, not a copy).</summary>
    internal Func<T6PlayerState?>? PredictedPlayerState { get; set; }
    /// <summary>CM_GetWaterHeight (00886d50) on the client's clip map: (origin, zUp, zDown).</summary>
    internal Func<Vector3, float, float, float>? WaterHeight { get; set; }
    /// <summary>GlassRenderer::AddMeleeAction (GlassCl_MeleeEvent 007f73f0): (eyePoint, forward, right, up, range).</summary>
    internal Action<Vector3, Vector3, Vector3, Vector3, float>? GlassMelee { get; set; }
    /// <summary>Keep the landing / recoil-reset / camera-tween events for the mounted view
    /// (T6View.EntityEventLanding): the view driver takes them at its frame, where cg.time is that frame's.</summary>
    internal bool QueueLandings { get; set; }
    /// <summary>Optional direct hook for EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON recoil reset (cg.recoilAngles / recoilSpeed).</summary>
    internal Action? ResetRecoil { get; set; }
    /// <summary>cg.weaponLaserOff (cg_event.cpp 591: EV_WEAPON_SWITCH_STARTED clears it).</summary>
    internal bool WeaponLaserOff { get; set; }
    readonly List<(int Event, int Parm)> landings = [];
    internal IReadOnlyList<(int Event, int Parm)> TakeLandings()
    {
        if (landings.Count == 0) return [];
        var taken = landings.ToArray();
        landings.Clear();
        return taken;
    }
    /// <summary>Com_Printf of a blocked event (once per event number).</summary>
    internal Action<string>? Report { get; set; }
    /// <summary>The client ragdolls (T6ClientRagdoll.cs) and R_CullPoint of the primary view (T6ClientAimAssist).</summary>
    internal T6ClientRagdolls? Ragdolls { get; set; }
    internal Func<Vector3, float, bool>? CullPoint { get; set; }

    // Ragdoll_ExplosionEvent for local client 0 (the primary): the predicted player is the reactivation viewer.
    void RagdollExplosion(bool cylinder, Vector3 origin, float innerRadius, float outerRadius, Vector3 direction, float scale)
    {
        if (Ragdolls is not { } ragdolls || CullPoint is not { } cull || PredictedPlayerState?.Invoke() is not { } ps) return;
        ragdolls.Explosion(cylinder, origin, innerRadius, outerRadius, direction, scale, ps.Origin, cull);
    }

    // The explosion event's union reads (entityState_s.lerp.u: loopFx.cullDist +0, primaryLight.intensity +4,
    // turret.gunAngles + 4 as the direction of 0x5a) and eventParm as an unsigned outer radius.
    static float LerpU(byte[] image, int offset) =>
        BitConverter.ToSingle(image, GL.entityState_s.lerp + GL.LerpEntityState.u + offset);
    /// <summary>Counts of the dispatched events by number (a diagnostic of what a match produces).</summary>
    internal int[] Seen { get; } = new int[T6EntityEventNames.Names.Length];
    /// <summary>The player footstep events CG_AddPlayerFootstepEvent queued this frame (cg.footstepEvents, 16).</summary>
    internal List<Footstep> Footsteps { get; } = new(16);

    /// <summary>footstepEvent_t of a player step: the centity (the predicted player entity or cg_entities[Number]).</summary>
    internal readonly record struct Footstep(bool Predicted, int Number, int EntityType, bool PlayerView, int MoveType,
        int Surface, bool Quiet, bool Louder, uint Notetrack = 0, uint Bone = 0);

    /// <summary>The dispatched events by number, most frequent first (T6_EVENT_STATS=1 prints it at session end).</summary>
    internal string Summary() => "T6 cgame events dispatched: " + string.Join(", ", Enumerable.Range(0, Seen.Length)
        .Where(code => Seen[code] != 0).OrderByDescending(code => Seen[code])
        .Select(code => $"{T6EntityEventNames.Name(code)} (0x{code:x}) x{Seen[code]}"));

    internal void Reset()
    {
        entities.Clear(); previousPrediction = null; snapshotState = null;
        haveSnapshot = false; unpredictableSequence = snapshotFlags = 0;
        Footsteps.Clear(); landings.Clear();
    }

    // ===== CG_CheckPlayerstateEvents (recovered 0046cd00), the predictable ring =====
    // A copy of the state is the old state: pmove mutates its state in place on the next command.
    internal void Prediction(T6PlayerState state)
    {
        var old = previousPrediction;
        previousPrediction = state.Clone();
        if (old is null || old.ClientNum != state.ClientNum) return;
        int before = old.PredictableEventSequence, after = state.PredictableEventSequence;
        if (after + 0x40 < before) before -= 0x100;
        for (int sequence = after - 4; sequence < after; ++sequence)
        {
            int slot = sequence & 3;
            if (sequence < before && (!(before - 4 < sequence) ||
                state.PredictableEvents[slot] == old.PredictableEvents[slot])) continue;
            EntityEvent(new(Source.Predicted, state.ClientNum, 0, 1, sequence,
                state.PredictableEvents[slot], state.PredictableEventParms[slot],
                state.CommandTime, state.WeaponData, PredictedImage(), state));
        }
    }

    // ===== The unpredictable ring of CG_CheckPlayerstateEvents, then CG_AddPacketEntities' g_processEvents loop =====
    internal void Snapshot(ServerSnapshot snapshot, T6PlayerState state)
    {
        if (snapshot.PlayerState.Length != GL.playerState_s.Size)
            throw new InvalidDataException("Invalid event playerState image size.");
        var images = snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes)
            ? T6MovementEntitySnapshot.Decode(bytes) : [];
        if (haveSnapshot && ((snapshotFlags ^ snapshot.SnapFlags) & 4) != 0) { Reset(); weapons.ResetFire(); }
        int previousClientNum = snapshotState?.ClientNum ?? state.ClientNum;
        snapshotState = state;
        int unpredictable = Read16(snapshot.PlayerState, GL.playerState_s.unpredictableEventSequence);
        if (haveSnapshot && previousClientNum == state.ClientNum)
        {
            int before = unpredictableSequence;
            if (unpredictable + 0x40 < before) before -= 0x100;
            for (int sequence = before; sequence < unpredictable; ++sequence)
            {
                int slot = sequence & 3;
                EntityEvent(new(Source.Unpredictable, state.ClientNum, 0, 1, sequence,
                    Read32(snapshot.PlayerState, GL.playerState_s.unpredictableEvents + slot * 4),
                    Read32(snapshot.PlayerState, GL.playerState_s.unpredictableEventParms + slot * 4),
                    snapshot.ServerTime, state.WeaponData, PredictedImage(), state));
            }
        }
        unpredictableSequence = unpredictable;
        snapshotFlags = snapshot.SnapFlags; haveSnapshot = true;
        var seen = new HashSet<int>();
        foreach (var image in images)
        {
            // The viewed player's events belong to the playerState rings.
            if (image.Slot == state.ClientNum) continue;
            int type = Read16(image.Image, GL.entityState_s.eType);
            seen.Add(image.Slot);
            int after = Read16(image.Image, GL.entityState_s.eventSequence);
            bool fresh = !entities.TryGetValue(image.Slot, out var entity) || entity.Generation != image.Generation || entity.Type != type;
            if (fresh)
            {
                entities[image.Slot] = entity = new(image.Generation, type, ResetSequence(image.Image, type, after, snapshot.ServerTime));
                weapons.AdmitEntity(image.Slot, image.Generation, type);
            }
            // ET_FX / ET_LOOP_FX go to CG_AddPacketFxEntity and are skipped by the event loop.
            if (type is 8 or 9) continue;
            if (type == 0xb)
            {
                // The turret gate (cg_ents_mp.cpp 240-252) reads the view-locked entity and the turret's user bits.
                if (after != entity!.Sequence) Blocked(0, "a turret entity's events: CG_AddPacketEntities' turret gate needs the turret cgame owner (L5)");
                entity.Sequence = after;
                continue;
            }
            uint weapon = unchecked((uint)Read32(image.Image, GL.entityState_s.weapon));
            if (type >= 0x15)
            {
                // An event entity: its one event, once (previousEventSequence 0 -> 1).
                if (entity!.Sequence != 0) continue;
                entity.Sequence = 1;
                EntityEvent(new(Source.EventEntity, image.Slot, image.Generation, type, 0, type - 0x15,
                    Read32(image.Image, GL.entityState_s.eventParm), snapshot.ServerTime, weapon, image.Image, null));
                continue;
            }
            // CG_CheckEntEvents (recovered 00440ec0).
            if (after == 0) { entity!.Sequence = 0; continue; }
            int previous = entity!.Sequence;
            if (after + 0x40 < previous) previous -= 0x100;
            if (after - previous > 4) previous = after - 4;
            entity.Sequence = after;
            for (int sequence = previous; sequence < after; ++sequence)
                EntityEvent(new(Source.Entity, image.Slot, image.Generation, type, sequence,
                    image.Image[GL.entityState_s.events + (sequence & 3)],
                    Read32(image.Image, GL.entityState_s.eventParms + (sequence & 3) * 4),
                    snapshot.ServerTime, weapon, image.Image, null));
        }
        foreach (int slot in entities.Keys.Where(slot => !seen.Contains(slot)).ToArray())
        { entities.Remove(slot); weapons.RetireEntity(slot); }
    }

    // ResetEntity_Internal's per-type previousEventSequence (recovered 00498fa0). A general entity and a missile start
    // at 0, so the events already in the ring replay, unless the entity is a 0x4000-flagged one launched more than
    // 200 ms ago; a corpse created from a player (eFlags 0x10) starts at 0; every other type starts at its sequence.
    int ResetSequence(byte[] image, int type, int sequence, int time)
    {
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        switch (type)
        {
            case 0: case 4:
                int launch = Read32(image, GL.entityState_s.lerp + GL.LerpEntityState.u);
                return (flags & 0x4000) == 0 || ClientTime(time) - launch < 0xc9 ? 0 : sequence;
            case 2: return (flags & 0x10) == 0 ? sequence : 0;
            default: return type >= 0x15 ? 0 : sequence;
        }
    }

    int ClientTime(int fallback) => World?.Invoke()?.Engine.cgArray?.time ?? fallback;
    byte[]? PredictedImage() => World?.Invoke()?.PredictedEntityImage;

    void Blocked(int code, string what)
    {
        string text = code == 0 ? $"T6 cgame events: {what}"
            : $"T6 cgame events: {T6EntityEventNames.Name(code)} ({code}) is not ported: {what}";
        if (strict) throw new GscTrapException(0x004ef450, text);
        if (blockedReported.Add(code == 0 ? -what.GetHashCode() : code)) Print(text);
    }

    // Com_Printf on the cgame channel (0x14).
    void Print(string text)
    {
        if (Report is { } report) report(text);
        else World?.Invoke()?.Game.clientInst.host?.Com_PrintMessage(0x14, text + "\n", 0);
    }

    // CG_FireWeapon (0056eb10), then for the viewed player (0056f04f) the spent clip-only weapon rule (007e48a0): the
    // weapon leaves cg.predictedPlayerState and CG_OutOfAmmoChange picks the next.
    void FireWeapon(in Event e, bool playerView)
    {
        weapons.FireEvent(e);
        if (playerView && WeaponSelect is { } select && PredictedPlayerState?.Invoke() is { } ps)
            select.ClipOnlyWeaponFired(ps, defs);
        ClientSideBulletFire(e, playerView);
    }

    // Retail CG_FireWeapon -> CG_FireBullet when sv_clientSideBullets is enabled: traces the shot on the client so
    // world and prop hits spawn impact particles, bullet-hole decals, and surface impact sounds locally.
    void ClientSideBulletFire(in Event e, bool playerView)
    {
        if (World?.Invoke() is not { } world) return;
        var dvars = world.Engine.Dvars;
        if (dvars == null) return;
        uint clientSideVar = dvars.FindVar("sv_clientSideBullets"u8);
        if (clientSideVar == 0 || !dvars.GetBool(clientSideVar)) return;
        uint weapon = playerView ? previousPrediction?.WeaponData ?? e.Weapon : e.Weapon;
        if ((weapon & 0xff) >= defs.LastParsedWeaponIndex + 1 || defs.VariantOrNull(weapon)?.WeapDef is not { } def) return;
        if (def.weapType != T6WeapType.WEAPTYPE_BULLET) return;

        Vector3 start;
        Span<float> angles = stackalloc float[3];
        if (playerView && (e.State ?? PredictedPlayerState?.Invoke() ?? previousPrediction) is { } ps)
        {
            start = new Vector3(ps.Origin.X, ps.Origin.Y, ps.Origin.Z + ps.ViewHeightCurrent);
            angles[0] = ps.ViewanglesPitch;
            angles[1] = ps.ViewanglesYaw;
            angles[2] = 0f;
        }
        else
        {
            var pose = world.CentPose(e.Number);
            start = e.Type == 1 ? pose.Origin + new Vector3(0f, 0f, 60f) : pose.Origin;
            angles[0] = pose.Angles.X;
            angles[1] = pose.Angles.Y;
            angles[2] = pose.Angles.Z;
        }
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        Vector3 forward = new(axis[0], axis[1], axis[2]);
        float range = DvarFloat(dvars, "bulletrange"u8);
        if (!(range > 0f)) range = 8192f;
        Vector3 end = start + forward * range;

        T6Trace trace = world.CG_TracePoint(start, end, e.Number, 0x280e833u, locational: true, staticModels: true, checkRopes: false);
        if (trace.Fraction >= 1.0f || (trace.Sflags & 4u) != 0) return;
        int target = trace.HitType == T6TraceHitType.Entity ? trace.HitId : 0x3fe;
        if (trace.HitType == T6TraceHitType.Entity && CentType(world, target) is 1 or 0x10) return;
        Vector3 hitPos = start + (end - start) * trace.Fraction;
        int surfType = (int)((trace.Sflags >> 20) & 0x3fu);
        byte dirByte = T6ServerGame.DirToByte(trace.Normal);
        var synthetic = e with { Weapon = weapon, Parm = dirByte, Image = null };
        BulletHitInternal(world, synthetic, world.Engine.cgArray, e.Number, target, hitPos, surfType, 0);
    }

    // ===== t6mp 004ef450: CG_EntityEvent (recovered 0043cea0) =====
    internal void EntityEvent(in Event e)
    {
        int code = e.Code;
        if (code == 0 || code == 0xee) return; // EV_NONE; EV_ENT_SPAWNED_SENTINEL
        if ((uint)code < (uint)Seen.Length) ++Seen[code];
        var world = World?.Invoke();
        var cg = world?.Engine.cgArray;
        // bVar13: the event is on the entity the client views (the next snapshot's client, otherFlags & 6).
        bool playerView = e.Lane is Source.Predicted or Source.Unpredictable
            ? e.State is { } own && (own.OtherFlags & 6) != 0
            : cg?.nextSnap is { } next && (next.ps.otherFlags & 6) != 0 && e.Number == next.ps.clientNum;
        // local_a8: nextState.clientNum, 0 when it is not below com_maxclients.
        int client = e.Lane is Source.Predicted or Source.Unpredictable ? e.State?.ClientNum ?? localClient
            : e.Image is { } image ? image[GL.entityState_s.clientNum] : 0;
        if (client >= T6GameMemory.MAX_CLIENTS) client = 0;
        int predictedClient = e.State?.ClientNum ?? previousPrediction?.ClientNum ?? localClient;
        // local_98 / pWVar8: the predicted weapon on the viewed entity, the entity's weapon otherwise.
        uint heldWeapon = playerView ? previousPrediction?.WeaponData ?? e.Weapon : e.Weapon;
        // local_a4: CG_ClientHasPerk(client, 0x32), the quiet-movement perk.
        bool quiet = cg != null && (uint)client < (uint)cg.clientinfo.Length && cg.ClientHasPerk(client, 0x32, LuiCod.VisWeaponHasPerk);

        // ---- the landing events: 0x89 + surface, 0xa9 + surface (pain) ----
        if ((uint)(code - 0x89) < 0x20 || (uint)(code - 0xa9) < 0x20)
        {
            bool pain = code >= 0xa9;
            DoLandEvent(world, e, playerView, code - (pain ? 0xa9 : 0x89), quiet, pain);
            if (client == predictedClient && QueueLandings) landings.Add((code, e.Parm));
            return;
        }
        switch (code)
        {
            case 0x01: // EV_FOLIAGE_SOUND -> CScr_PlayerFoliageEvent
                PlayerFoliageEvent(world, e, playerView, quiet);
                return;
            case 0x02: // EV_STOP_WEAPON_SOUND -> CG_StopWeaponSound
                world?.AudioContext.StopEntitySoundsHandler?.Invoke(e.Number);
                return;
            case 0x03: // EV_STOP_SOUND_ALIAS -> SND_StopSoundAliasOnEnt
                if (world != null && e.Image is { } stopAliasImg)
                    world.AudioContext.StopEntityAliasHandler?.Invoke(e.Number,
                        BinaryPrimitives.ReadUInt32LittleEndian(stopAliasImg.AsSpan(GL.entityState_s.loopSoundId)));
                return;
            case 0x04: // EV_SOUND_ALIAS: the alias loopSoundId on otherEntityNum, at the tag un3 names or the trBase
                SoundAlias(world, e, notifyOnComplete: false);
                return;
            case 0x05: // EV_SOUND_ALIAS_NOTIFY: CG_PlaySound with "sounddone" completion notify
                SoundAlias(world, e, notifyOnComplete: true);
                return;
            case 0x06: // EV_SOUND_BATTLECHATTER -> CG_PlayBattleChatter
                if (world != null && e.Image is { } bcImg)
                {
                    int bcAt = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    Vector3 bcOrigin = new(BitConverter.ToSingle(bcImg, bcAt), BitConverter.ToSingle(bcImg, bcAt + 4), BitConverter.ToSingle(bcImg, bcAt + 8));
                    uint first = BinaryPrimitives.ReadUInt32LittleEndian(bcImg.AsSpan(GL.entityState_s.loopSoundId));
                    uint second = BinaryPrimitives.ReadUInt32LittleEndian(bcImg.AsSpan(GL.entityState_s.un3));
                    if (world.AudioContext.PlayBattleChatterHandler is { } bcHandler)
                        bcHandler(e.Number, bcOrigin, first, second);
                    else if (first != 0)
                        world.AudioContext.PlayOneShot(new(0, e.Number, first, bcOrigin, 0, 1));
                }
                return;
            case 0x07: // EV_STOPSOUNDS -> SND_StopSoundsOnEnt, CG_SndKillAutoSimEnt (cg_event.cpp:371-375)
                world?.AudioContext.StopEntitySoundsHandler?.Invoke(e.Number);
                KillAutoSimEnt?.Invoke(e.Number);
                return;
            case 0x08: case 0x09: case 0x0a: // EV_STANCE_FORCE_*: the predicted client only (others print and return)
                if (client != predictedClient) return;
                ForceStance?.Invoke(code == 8 ? T6Stance.Stand : code == 9 ? T6Stance.Crouch : T6Stance.Prone);
                if (code == 0x0a && cg?.nextSnap != null && snapshotState is { } forced &&
                    defs.Def(forced.WeaponData) is { blocksProne: true, bIsCarriedKillstreakWeapon: true })
                {
                    if (WeaponSelect is { } proneSelect && PredictedPlayerState?.Invoke() is { } pronePs)
                    {
                        if ((proneSelect.WeaponLatestPrimary & 0xff) != 0)
                            proneSelect.SelectWeaponIndex(proneSelect.WeaponLatestPrimary, pronePs, defs);
                        else
                            proneSelect.CycleWeapon(true, pronePs, defs);
                    }
                    else
                        Blocked(code, "the weapon switch off a prone-blocking carried killstreak weapon (CG_SelectWeaponIndex / CycleWeapPrimary)");
                }
                return;
            case 0x0f: case 0x16: case 0x17: case 0x32: case 0x34: case 0x6a: case 0x6b: case 0x7a: case 0xdc:
            case 0xe3: case 0xe8:
                return; // retail's empty cases
            // ---- one weapon sound on the entity: the player variant on the viewed entity ----
            case 0x12: WeaponSound(world, e, heldWeapon, playerView, d => d.reloadSound, d => d.reloadSoundPlayer); return;
            case 0x13: WeaponSound(world, e, heldWeapon, playerView, d => d.reloadEmptySound, d => d.reloadEmptySoundPlayer); return;
            case 0x14: WeaponSound(world, e, heldWeapon, playerView, d => d.reloadStartSound, d => d.reloadStartSoundPlayer); return;
            case 0x15: WeaponSound(world, e, heldWeapon, playerView, d => d.reloadEndSound, d => d.reloadEndSoundPlayer); return;
            case 0x1b: WeaponSound(world, e, heldWeapon, playerView, d => d.putawaySound, d => d.putawaySoundPlayer); return;
            case 0x1c: WeaponSound(world, e, heldWeapon, playerView, d => d.altSwitchSound, d => d.altSwitchSoundPlayer); return;
            case 0x25: WeaponSound(world, e, heldWeapon, playerView, d => d.rechamberSound, d => d.rechamberSoundPlayer); return;
            case 0x29: WeaponSound(world, e, heldWeapon, playerView, d => d.deploySound, d => d.deploySoundPlayer); return;
            case 0x2a: WeaponSound(world, e, heldWeapon, playerView, d => d.finishDeploySound, d => d.finishDeploySoundPlayer); return;
            case 0x2b: WeaponSound(world, e, heldWeapon, playerView, d => d.breakdownSound, d => d.breakdownSoundPlayer); return;
            case 0x2c: WeaponSound(world, e, heldWeapon, playerView, d => d.finishBreakdownSound, d => d.finishBreakdownSoundPlayer); return;
            case 0x6c: WeaponSound(world, e, heldWeapon, playerView, d => d.detonateSound, d => d.detonateSoundPlayer); return;
            case 0x6d: // EV_NIGHTVISION_WEAR (cg_event.cpp 1359-1371)
                NightVisionSound(world, e, heldWeapon, playerView, wear: true);
                return;
            case 0x6e: // EV_NIGHTVISION_REMOVE (cg_event.cpp 1372-1388)
                NightVisionSound(world, e, heldWeapon, playerView, wear: false);
                return;
            case 0x6f: // EV_MISSILE_REMOTE_BOOST (cg_event.cpp 1389-1396 -> CG_IsClientControlledMissile)
                if (world != null && cg != null && IsClientControlledMissile(world))
                {
                    Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
                    world.CameraShake.StartShakeCamera(cg.time, view, 0.5f, 1000, view, 0f);
                }
                return;
            case 0x1e: // EV_PULLBACK_WEAPON (cg_event.cpp 593-612 -> pullbackSound + CG_PullBackWeapon)
                WeaponSound(world, e, heldWeapon, playerView, d => d.pullbackSound, d => d.pullbackSoundPlayer);
                if (e.Type == 1 && playerView && world != null)
                    PullBackWeapon(world, unchecked((uint)e.Parm));
                return;
            case 0x2d: // EV_CHARGESHOT_BULLET_QUEUE
                if (playerView && world != null && (e.State is null || (e.State.OtherFlags & 0x40) == 0))
                    EntitySound(world, e.Number, T6CgMediaSounds.ChargeShotBulletQueue(e.Parm), Origin(world, e));
                return;
            case 0x2e: // EV_CHARGESHOT_DISCHARGE
                if (playerView && world != null && (e.State is null || (e.State.OtherFlags & 0x40) == 0))
                    EntitySound(world, e.Number, T6CgMediaSounds.Hash(T6CgMediaSounds.ChargeShotDischarge), Origin(world, e));
                return;
            case 0x87: // EV_MANTLE -> cgMedia.mantleSound / mantleSoundPlayer (Zombies: mantlesoundplayer notify)
                if (world != null)
                {
                    if (playerView && (world.Game.SessionModeStateForPmove & 0x10) != 0)
                        Notify(world, predictedClient, "mantlesoundplayer", 0);
                    else
                        EntitySound(world, e.Number, T6CgMediaSounds.Hash(playerView ? T6CgMediaSounds.MantlePlayer : T6CgMediaSounds.Mantle), Origin(world, e));
                }
                return;
            case 0xd7: // EV_DTP_LAUNCH
                if (world != null && !(cg != null && (uint)client < (uint)cg.clientinfo.Length && cg.ClientHasPerk(client, 0x26, LuiCod.VisWeaponHasPerk)))
                    EntitySound(world, e.Number, T6CgMediaSounds.Hash(playerView ? T6CgMediaSounds.DtpLaunchPlayer : T6CgMediaSounds.DtpLaunch), Origin(world, e));
                return;
            case 0xd9: // EV_SLIDE_START
                if (world != null)
                {
                    Vector3 slidePos = Origin(world, e);
                    uint loopAlias = T6CgMediaSounds.DtpSlideLoopSound(e.Parm, playerView);
                    if (loopAlias != 0) world.AudioContext.PumpEntityLoopHandler?.Invoke(e.Number, loopAlias, slidePos, 0);
                    EntitySound(world, e.Number, T6CgMediaSounds.PlayerSlideStartSound(e.Parm, playerView), slidePos);
                }
                return;
            case 0xda: // EV_SLIDE_STOP
                if (world != null)
                {
                    world.AudioContext.StopEntityLoopHandler?.Invoke(e.Number, 0, 0);
                    EntitySound(world, e.Number, T6CgMediaSounds.PlayerSlideStopSound(e.Parm, playerView), Origin(world, e));
                }
                return;
            case 0xdd: // EV_STACKFIRE: the viewed entity only
                if (playerView) WeaponSound(world, e, heldWeapon, true, d => d.stackSound, d => d.stackSound);
                return;
            case 0xdb: // EV_SCOPE_ZOOM: adsZoomSound on the viewed entity, the hash of no name (0) otherwise
                if (playerView) WeaponSound(world, e, heldWeapon, true, d => d.adsZoomSound, d => d.adsZoomSound);
                return;
            case 0x0b: case 0x0c: // EV_ITEM_PICKUP / EV_AMMO_PICKUP -> CG_GrabWeapon (0043ce10) + CG_ItemPickup (source_part22.cpp 1545)
            {
                uint grabbed = unchecked((uint)e.Parm);
                if ((grabbed & 0xff) == 0 || (grabbed & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
                if (code == 0x0b) WeaponSound(world, e, grabbed, playerView, d => d.pickupSound, d => d.pickupSoundPlayer);
                else WeaponSound(world, e, grabbed, playerView, d => d.ammoPickupSound, d => d.ammoPickupSoundPlayer);
                if (playerView) ItemPickup(world, grabbed);
                return;
            }
            case 0x10: // EV_EMPTY_OFFHAND: the predicted client only (cg_event.cpp 466-500)
                if (client != predictedClient) { JustForClient(code, client); return; }
                if (!playerView) return;
                WeaponSelect?.Cgame?.MenuShowNotify(1);
                // CG_SwitchOffHandCmd (004c96e0): the first available offhand of the equipped one's slot.
                if (WeaponSelect is { } offhands && PredictedPlayerState?.Invoke() is { } offhandPs && (offhands.EquippedOffHand & 0xff) != 0)
                {
                    uint available = T6BgWeaponsPs.GetFirstAvailableOffhand(defs, offhandPs, defs.Def(offhands.EquippedOffHand).offhandSlot,
                        world != null && (world.Game.SessionModeStateForPmove & 0x10) != 0);
                    if ((available & 0xff) != 0) offhands.SetEquippedOffHand(available);
                }
                return;
            case 0x11: // EV_RESET_ADS: clients[lcn].usingAds = 0 on the viewed predicted client
                if (client != predictedClient) { JustForClient(code, client); return; }
                if (playerView) WeaponSelect?.Cgame?.ClearToggleAds();
                return;
            case 0x2f: // EV_PREP_OFFHAND -> CG_PrepOffHand (004c9730): the event weapon's pullback sound
                WeaponSound(world, e, unchecked((uint)e.Parm), playerView, d => d.pullbackSound, d => d.pullbackSoundPlayer);
                return;
            case 0x30: // EV_USE_OFFHAND -> CG_UseOffHand (004c97b0)
                UseOffHand(world, e, playerView);
                return;
            case 0x31: // EV_SWITCH_OFFHAND -> CG_SetEquippedOffHand (004c9950): the predicted client only (cg_event.cpp 756-764)
                if (client != predictedClient) { JustForClient(code, client); return; }
                if (!playerView) return;
                WeaponSelect?.SetEquippedOffHand(unchecked((uint)e.Parm));
                WeaponSelect?.Cgame?.MenuShowNotify(1);
                return;
            case 0x33: // EV_DEPLOY_RIOTSHIELD -> CG_DeployRiotshieldEvent (cg_weapons.cpp 1187-1230)
                if (playerView && world != null && cg != null && world.Engine.Dvars is { } deployDvars)
                {
                    Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
                    world.CameraShake.StartShakeCamera(cg.time, view,
                        DvarFloat(deployDvars, "shieldDeployShakeScale"u8),
                        DvarInt(deployDvars, "shieldDeployShakeDuration"u8), view, 100f);
                }
                return;
            case 0x0d: case 0x0e: // EV_NOAMMO / EV_NOAMMO_LEFT
            {
                // The empty-fire sound of the weapon (0x0e: of its dual wield weapon), not for a clip-only weapon or
                // one that cancels the automatic holster.
                var held = defs.Def(heldWeapon);
                if (!held.bClipOnly && !held.cancelAutoHolsterWhenEmpty)
                    WeaponSound(world, e, code == 0x0d ? heldWeapon : T6BgWeapons.GetDualWieldWeapon(defs, heldWeapon), playerView,
                        d => d.emptyFireSound, d => d.emptyFireSoundPlayer);
                // t6mp 004efafd..004efb34: on the viewed entity CG_OutOfAmmoChange, unless a hand of a dual wield
                // weapon still has ammo in its clip (0x0d asks BG_IsDualWield first, 0x0e does not).
                if (!playerView || WeaponSelect is not { } select || PredictedPlayerState?.Invoke() is not { } ps) return;
                bool handLoaded = T6WeaponSelectState.OutOfAmmoKeepsWeapon(ps, defs, heldWeapon);
                if (code == 0x0e && !handLoaded)
                    handLoaded = T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, ps.WeaponData) != 0 ||
                        T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, T6BgWeapons.GetDualWieldWeapon(defs, ps.WeaponData)) != 0;
                if (!handLoaded) select.OutOfAmmoChange(ps, defs);
                return;
            }
            case 0x18: case 0x19: // EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON (cg_event.cpp 542-570)
                // Zero cg.recoilAngles and cg.recoilSpeed, play raise/firstRaise sound, clear cg.weaponForcedSelect.
                if (QueueLandings) landings.Add((code, e.Parm));
                ResetRecoil?.Invoke();
                if (code == 0x18) WeaponSound(world, e, heldWeapon, playerView, d => d.raiseSound, d => d.raiseSoundPlayer);
                else WeaponSound(world, e, heldWeapon, playerView, d => d.firstRaiseSound, d => d.firstRaiseSoundPlayer);
                WeaponSelect?.ClearForcedSelect();
                return;
            case 0x1a: // EV_RAISE_PICKUP_WEAPON -> CG_CheckForAirburstReset (cg_weapons.cpp 1109-1155)
                CheckForAirburstReset(cg);
                return;
            case 0x1d: // EV_WEAPON_SWITCH_STARTED (cg_event.cpp 590-592): cg.weaponLaserOff = false
                WeaponLaserOff = false;
                return;
            case 0x26: // EV_EJECT_BRASS (cg_event.cpp 655-662 -> CG_EjectWeaponBrass, cg_weapons.cpp 1273-1321)
                EjectWeaponBrass(world, e, playerView);
                return;
            // ---- the fire events ----
            case 0x1f: case 0x20: case 0x21: // EV_FIRE_WEAPON_SCRIPTED / EV_FIRE_WEAPON / _LASTSHOT
                FaceNotify(world, e, "face_shoot_single");
                Notify(world, e.Number, "weapon_fired", 0);
                FireWeapon(e, playerView);
                return;
            case 0x22: case 0x23: // EV_FIRE_WEAPON_LEFT / _LASTSHOT_LEFT
                FaceNotify(world, e, "face_shoot_single");
                Notify(world, e.Number, "face_shoot_single", 0);
                FireWeapon(e, playerView);
                return;
            case 0x24: // EV_FIRE_RICOCHET
                FireWeapon(e, playerView);
                return;
            case 0x38: case 0x39: // EV_FIRE_WEAPON_MOUNTED_TURRET(A)
                weapons.FireEvent(e);
                Blocked(code, "the compass weapon pings of a mounted turret shot (CG_CompassAddWeaponPingInfo / CG_AddTurretWeaponPingInfo)");
                return;
            case 0x27: // EV_MELEE_SWIPE
                FaceNotify(world, e, "face_melee");
                Notify(world, e.Number, "face_melee", 0);
                // The melee weapon's swipe sound on the entity; in Zombies the viewed player's is a script notify.
                if (playerView && world != null && (world.Game.SessionModeStateForPmove & 0x10) != 0)
                    Notify(world, predictedClient, "meleeswipesoundplayer", 0);
                else WeaponSound(world, e, MeleeWeapon(world, e, playerView, heldWeapon), playerView, d => d.meleeSwipeSound, d => d.meleeSwipeSoundPlayer);
                if (playerView && world != null && MeleeDef(world, e, true, heldWeapon) is { meleeSwipeEffect: not 0 } swipeDef)
                {
                    // CG_MeleeSwipeEvent (004c4fa0): bolt meleeSwipeEffect to the view model's tag_knife_fx.
                    if (world.ScriptFx.Bound)
                        world.ScriptFx.PlayOnTag(swipeDef.meleeSwipeEffect, 0x700, "tag_knife_fx");
                    else
                        Blocked(code, "CG_MeleeSwipeEvent (the melee weapon's meleeSwipeEffect bolted to the view model's tag_knife_fx): the client FX scene is not mounted");
                }
                return;
            case 0x35: // EV_MELEE_HIT: on otherEntityNum, at its pose
                MeleeHit(world, e, playerView, heldWeapon);
                return;
            case 0x36: // EV_MELEE_MISS: on otherEntityNum, at the event entity's pose origin
                if (world != null && e.Image is { } miss)
                {
                    int missed = BinaryPrimitives.ReadInt16LittleEndian(miss.AsSpan(GL.entityState_s.otherEntityNum));
                    var missDef = MeleeDef(world, e, playerView, heldWeapon);
                    uint alias = (e.Parm & 4) != 0 ? T6CgMediaSounds.Hash(T6CgMediaSounds.MeleeDogHitOther)
                        : missDef?.meleeMissSound != null ? T6CgMediaSounds.Hash(missDef.meleeMissSound)
                        : T6CgMediaSounds.Hash((e.Parm & 1) != 0 ? T6CgMediaSounds.MeleeKnifeHitOther : T6CgMediaSounds.MeleeHitOther);
                    EntitySound(world, missed, alias, Origin(world, e));
                }
                return;
            case 0x37: // EV_MELEE_BLOOD: the predicted client only (cg_event.cpp 824-836 -> CG_MeleeBloodEvent, cg_weapons.cpp 3030)
                if (client != predictedClient) { JustForClient(code, client); return; }
                if (playerView) MeleeBloodEvent(world, e, heldWeapon);
                return;
            // ---- bullet hits: the script notifies, sounds and impact effects; marks and tracers stay reported ----
            case 0x3e: case 0x3f: // EV_BULLET_HIT / EV_BULLET_HIT_SHIELD -> CG_BulletHitEvent
                BulletHit(world, e, cg);
                return;
            case 0x40: // EV_BULLET_HIT_CLIENT_SHIELD -> CG_BulletHitClientShieldEvent (recovered 004c4900)
                if (world != null && cg?.nextSnap is { } shieldSnap && world.Engine.Dvars is { } shieldDvars)
                {
                    world.Rumble.PlayRumbleInternal("riotshield_impact"u8, false, T6ClientRumble.SourceEntity, shieldSnap.ps.clientNum, default);
                    Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
                    world.CameraShake.StartShakeCamera(cg.time, view, DvarFloat(shieldDvars, "shieldImpactBulletShakeScale"u8),
                        DvarInt(shieldDvars, "shieldImpactBulletShakeDuration"u8), view, 100f);
                    // 004c4ab0..004c4ae3: CG_ImpactEffectForWeapon(weapon, surfType, 0) and its sound at the decoded
                    // shield point (T6ClientShieldHitSound), on the world sound entity.
                    if ((e.Weapon & 0xff) < defs.LastParsedWeaponIndex + 1 && defs.VariantOrNull(e.Weapon)?.WeapDef is { } shieldDef &&
                        e.Image is { } shieldImage)
                    {
                        var widthVm = T6ClientShieldHitSound.Vec2(shieldDvars, "bg_shieldHitEncodeWidthVM"u8);
                        var heightVm = T6ClientShieldHitSound.Vec2(shieldDvars, "bg_shieldHitEncodeHeightVM"u8);
                        Vector3 local = T6ClientShieldHitSound.Decode(unchecked((uint)e.Parm), widthVm.X, widthVm.Y, heightVm.X, heightVm.Y, out _);
                        Vector3 shieldPoint = T6ClientShieldHitSound.ViewPosition(local, cg.refdefVieworg, cg.refdefViewaxis);
                        uint shieldAlias = T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, shieldDef, shieldImage[GL.entityState_s.surfType], 0, out _);
                        if (shieldAlias != 0) world.AudioContext.PlayOneShot(new(0, 0x3fe, shieldAlias, shieldPoint, 0, 1));
                    }
                }
                Blocked(code, "the delayed shield hit view effects (cg.delayedShieldHitEvents); the rumble, the camera shake and the impact " +
                    "sound are delivered");
                return;
            case 0x41: // EV_EXPLOSIVE_IMPACT_ON_SHIELD -> CG_ExplosiveImpactOnShieldEvent (cg_weapons.cpp 1328-1373)
                if (playerView && world != null && cg?.nextSnap is { } impactSnap && world.Engine.Dvars is { } impactDvars)
                {
                    Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
                    world.CameraShake.StartShakeCamera(cg.time, view, DvarFloat(impactDvars, "shieldImpactMissileShakeScale"u8),
                        DvarInt(impactDvars, "shieldImpactMissileShakeDuration"u8), view, 100f);
                    world.Rumble.PlayRumbleInternal("riotshield_impact"u8, false, T6ClientRumble.SourceEntity, impactSnap.ps.clientNum, default);
                }
                return;
            case 0x42: // EV_EXPLOSIVE_SPLASH_ON_SHIELD -> CG_ExplosiveSplashOnShieldEvent (cg_weapons.cpp 1380-1470)
                if (playerView && world != null && cg?.nextSnap is { } splashSnap && world.Engine.Dvars is { } splashDvars)
                {
                    int threshold = DvarInt(splashDvars, "shieldImpactExplosionThreshold"u8);
                    bool high = e.Parm > threshold;
                    float scale = DvarFloat(splashDvars, high ? "shieldImpactExplosionHighShakeScale"u8 : "shieldImpactExplosionLowShakeScale"u8);
                    int duration = DvarInt(splashDvars, high ? "shieldImpactExplosionHighShakeDuration"u8 : "shieldImpactExplosionLowShakeDuration"u8);
                    Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
                    world.CameraShake.StartShakeCamera(cg.time, view, scale, duration, view, 100f);
                    world.Rumble.PlayRumbleInternal("riotshield_impact"u8, false, T6ClientRumble.SourceEntity, splashSnap.ps.clientNum, default);
                }
                return;
            case 0x43: case 0x44: // EV_BULLET_HIT_CLIENT_SMALL / _LARGE -> CG_BulletHitClientEvent (recovered 004c4330)
                if (world != null && e.Image is { } clientHit)
                {
                    int surface = clientHit[GL.entityState_s.surfType];
                    if (surface == 7) surface = 0x1d;
                    int ground = BinaryPrimitives.ReadInt16LittleEndian(clientHit.AsSpan(GL.entityState_s.groundEntityNum));
                    uint alias = T6CgMediaSounds.SurfaceSound(code == 0x43 ? T6CgMediaSounds.BulletHitSmall : T6CgMediaSounds.BulletHitLarge, surface);
                    // The position is relative to the ground entity's pose.
                    if (alias != 0) world.AudioContext.PlayOneShot(new(0, 0x3fe, alias, Origin(world, e) + world.CentPose(ground).Origin, 0, 1));
                }
                Blocked(code, "DynEntCl_DynEntBulletImpactEvent (client dynents); its impact sound is played");
                return;
            case 0x28: // EV_FIRE_MELEE
                FaceNotify(world, e, "face_melee");
                Notify(world, e.Number, "face_melee", 0);
                GlassClMeleeEvent(world, e, playerView, heldWeapon);
                Blocked(code, GlassMelee != null
                    ? "DynEntCl_MeleeEvent (client dynents); GlassCl_MeleeEvent is delivered"
                    : "DynEntCl_MeleeEvent / GlassCl_MeleeEvent (client dynents, glass: L3)");
                return;
            // ---- script ----
            case 0x80: case 0x81: case 0x82: case 0x83: case 0x84: case 0x85: case 0x86: // EV_FOOTSTEP_* / LADDER_HAND_GRAB
                AddPlayerFootstepEvent(world, e, playerView, code - 0x80, e.Parm, quiet);
                return;
            case 0x88: // EV_JUMP -> CScr_PlayerJumpEvent
                PlayerJumpEvent(world, e, playerView, e.Parm, quiet, IsSoundEventLouder(cg, client));
                return;
            case 0xe2: // EV_FACE_EVENT: the "face" notify with the event's state name
                if (ValidCentity(world, e.Number))
                    NotifyString(world, e.Number, "face", e.Parm switch
                    {
                        0 => "face_casual", 1 => "face_alert", 2 => "face_cqb", 3 => "face_running", 4 => "face_shoot_single",
                        5 => "face_shoot_burst", 6 => "face_melee", 7 => "face_react", 8 => "face_talk",
                        9 => "face_talk_long", 10 => "face_pain", 11 => "face_death", _ => "none"
                    });
                return;
            case 0xe9: // EV_GIB -> CodeCallback_GibEvent
                GibEvent(world, e);
                return;
            case 0xeb: case 0xec: // EV_ENTER_VEHICLE / EV_EXIT_VEHICLE: notify with the vehicle entity
                if (world?.ScriptRuntime is { Started: true } vehicleRuntime)
                {
                    GscVm.Scr_AddObject(vehicleRuntime.Instance, GscVariable.Scr_GetEntityId(vehicleRuntime.Instance, e.Parm, 0, 0));
                    Notify(world, e.Number, code == 0xeb ? "enter_vehicle" : "exit_vehicle", 1);
                }
                return;
            case 0x47: // EV_GRENADE_BOUNCE (cg_event.cpp 954-974): bounceSound[surfType], then cgMedia.fx->table[0xb].nonflesh[surfType]
            {
                if (world != null && e.Image is { } bounced)
                {
                    int surf = bounced[GL.entityState_s.surfType];
                    WorldSound(world, e, T6CgMediaSounds.BounceSound(world.Game.Database.Memory, defs.Def(heldWeapon), surf));
                    if (world.ScriptFx.Bound)
                    {
                        uint fxDef = ImpactTableFx(world, 0xb, surf, 0);
                        if (fxDef != 0)
                            world.ScriptFx.Play(fxDef, OrientedFrame(Origin(world, e), unchecked((uint)e.Parm)), world.ClientTime);
                    }
                    else
                        Blocked(code, "the bounce effect (cgMedia.fx table 0xb by surface type, FX_PlayOrientedEffect); its sound is played");
                }
                else
                    Blocked(code, "the bounce effect (cgMedia.fx table 0xb by surface type, FX_PlayOrientedEffect); its sound is played");
                return;
            }
            // ---- explosions: what the player hears, feels and sees; marks, ragdoll and dynent impulses stay reported ----
            case 0x48: // EV_GRENADE_EXPLODE -> CG_ProjectileExplosionEvent(MOD_GRENADE_SPLASH)
                ProjectileExplosion(world, e, heldWeapon, 4);
                return;
            case 0x49: // EV_ROCKET_EXPLODE -> CG_ProjectileExplosionEvent(MOD_PROJECTILE_SPLASH)
                ProjectileExplosion(world, e, heldWeapon, 6);
                return;
            case 0x4a: // EV_ROCKET_EXPLODE_NOMARKS: cg.nomarks is set, so the splash becomes MOD_PROJECTILE
                ProjectileExplosion(world, e, heldWeapon, 5);
                return;
            case 0x4b: // EV_FLASHBANG_EXPLODE (cg_event.cpp 983-1000): projExplosionEffect, then projExplosionSound on the world entity
            {
                var flashDef = defs.Def(heldWeapon);
                if (world != null && flashDef.projExplosionEffect != 0)
                {
                    if (world.ScriptFx.Bound)
                        world.ScriptFx.Play(flashDef.projExplosionEffect, OrientedFrame(Origin(world, e), unchecked((uint)e.Parm)), world.ClientTime);
                    else
                        Blocked(code, "the weapon's projExplosionEffect (FX_PlayOrientedEffect); its sound is played");
                }
                if (world != null) WorldSound(world, e, T6CgMediaSounds.Hash(flashDef.projExplosionSound));
                return;
            }
            case 0x4c: case 0x4d: // EV_CUSTOM_EXPLODE(_NOMARKS)
                CustomExplosion(world, e, heldWeapon);
                return;
            case 0x4f: // EV_CHANGE_TO_DUD (cg_event.cpp 1062-1078): cgMedia.fx->table[0xf].nonflesh[0]
                if (world != null && world.ScriptFx.Bound)
                {
                    uint fxDef = ImpactTableFx(world, 0xf, 0, 0);
                    if (fxDef != 0)
                        world.ScriptFx.Play(fxDef, OrientedFrame(Origin(world, e), unchecked((uint)e.Parm)), world.ClientTime);
                }
                else
                    Blocked(code, "the oriented projectile effects (FX_PlayOrientedEffect of cgMedia.fx table 0xf / the weapon's projExplosionEffect); the case has no sound");
                return;
            case 0x50: case 0x51: // EV_DUD_EXPLODE / EV_DUD_IMPACT (cg_event.cpp 1079-1130)
                if (world != null && e.Image is { } dud)
                {
                    var dudDef = defs.Def(heldWeapon);
                    int surf = dud[GL.entityState_s.surfType];
                    Vector3 dudPos = Origin(world, e);
                    T6FxScheduling.Frame dudFrame = OrientedFrame(dudPos, unchecked((uint)e.Parm));
                    WorldSound(world, e, T6CgMediaSounds.SurfaceSound(T6CgMediaSounds.BulletHitLarge, surf));
                    if (world.ScriptFx.Bound)
                    {
                        uint impactFx = ImpactTableFx(world, 0xf, surf, 0);
                        if (impactFx != 0) world.ScriptFx.Play(impactFx, dudFrame, world.ClientTime);
                        if (code == 0x50 && dudDef.projExplosionEffect != 0)
                            world.ScriptFx.Play(dudDef.projExplosionEffect, dudFrame, world.ClientTime);
                    }
                    else
                        Blocked(code, "the dud effects (cgMedia.fx table 0xf by surface type, projExplosionEffect / projDudEffect); its sounds are played");
                    if (code == 0x50) WorldSound(world, e, T6CgMediaSounds.Hash(dudDef.projExplosionSound));
                    if (world.ScriptFx.Bound && dudDef.projDudEffect != 0)
                        world.ScriptFx.Play(dudDef.projDudEffect, dudFrame, world.ClientTime);
                    WorldSound(world, e, T6CgMediaSounds.Hash(dudDef.projDudSound));
                }
                else
                    Blocked(code, "the dud effects (cgMedia.fx table 0xf by surface type, projExplosionEffect / projDudEffect); its sounds are played");
                return;
            case 0x52: // EV_FIRE_EXPLODE (cg_event.cpp 1131-1169): projExplosionEffect, CG_ExplosionEvent(MOD_EXPLOSIVE), sound
                if (world != null)
                {
                    var fireDef = defs.Def(heldWeapon);
                    if (world.ScriptFx.Bound && fireDef.projExplosionEffect != 0)
                    {
                        bool usePoseAngles = e.Image is { } fireImg &&
                            (BinaryPrimitives.ReadUInt32LittleEndian(fireImg.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)) & 1) != 0;
                        T6FxScheduling.Frame fireFrame = usePoseAngles
                            ? AnglesFrame(Origin(world, e), world.CentPose(e.Number).Angles)
                            : OrientedFrame(Origin(world, e), unchecked((uint)e.Parm));
                        world.ScriptFx.Play(fireDef.projExplosionEffect, fireFrame, world.ClientTime);
                    }
                    // cg_event.cpp 1151: Ragdoll_ExplosionEvent(false, pos, radius, radius, vec3_origin, 1).
                    RagdollExplosion(false, Origin(world, e), fireDef.iExplosionRadius, fireDef.iExplosionRadius, Vector3.Zero, 1f);
                    ExplosionNotify(world, e, 0xf, defs.Variant(heldWeapon).szInternalName);
                    WorldSound(world, e, T6CgMediaSounds.Hash(fireDef.weapType == T6WeapType.WEAPTYPE_PROJECTILE ? fireDef.projExplosionSound : fireDef.detonateSound));
                }
                Blocked(code, FireExplodeRest);
                return;
            case 0x53: // EV_TIMED_FX (cg_event.cpp 1170-1185): weapDef.projExplosionEffect oriented by ByteToDir(eventParm)
            {
                var timedDef = defs.Def(heldWeapon);
                if (world != null && timedDef.projExplosionEffect != 0)
                {
                    if (world.ScriptFx.Bound)
                        world.ScriptFx.Play(timedDef.projExplosionEffect, OrientedFrame(Origin(world, e), unchecked((uint)e.Parm)), world.ClientTime);
                    else
                        Blocked(code, "the weapon's projExplosionEffect (FX_PlayOrientedEffect); the case has no sound");
                }
                return;
            }
            case 0x69: // EV_EARTHQUAKE: CG_StartShakeCamera(lerp.u.earthquake scale, duration, cent->pose.origin, radius)
            {
                if (world == null || cg == null || e.Image is not { } quake) return;
                int u = GL.entityState_s.lerp + GL.LerpEntityState.u;
                world.CameraShake.StartShakeCamera(cg.time, new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]),
                    BitConverter.ToSingle(quake, u), BinaryPrimitives.ReadInt32LittleEndian(quake.AsSpan(u + 8)),
                    Origin(world, e), BitConverter.ToSingle(quake, u + 4));
                return;
            }
            case 0x76: case 0x77: // EV_OBITUARY / EV_REVIVE_OBITUARY
                // CG_Obituary (recovered 0043ba60) is HUD state only: the compass obituary position, the recent victim /
                // killed-by records and the obituary line. The HUD's receiver (LuiCodCgameHudState.DispatchObituary,
                // GHudObituary.cs) runs it from the same event entity at snapshot admission; nothing is left for here.
                return;
            // ---- rumble (cg_rumble.cpp) ----
            case 0x70: case 0x72: // EV_PLAY_RUMBLE_ON_ENT / EV_PLAY_RUMBLELOOP_ON_ENT: the rumble of configstring 0x3f2 + parm
                if (world != null) world.Rumble.PlayRumbleInternal(RumbleName(world, e.Parm), code == 0x72, T6ClientRumble.SourceEntity, client, default);
                return;
            case 0x71: case 0x73: // EV_PLAY_RUMBLE_ON_POS / EV_PLAY_RUMBLELOOP_ON_POS: at the entity's pose origin
                if (world != null) world.Rumble.PlayRumbleInternal(RumbleName(world, e.Parm), code == 0x73, T6ClientRumble.SourcePosition, 0, Origin(world, e));
                return;
            case 0x74: // EV_STOP_RUMBLE
                world?.Rumble.StopRumble(client, RumbleName(world, e.Parm));
                return;
            case 0x75: // EV_STOP_ALL_RUMBLES
                world?.Rumble.StopAllRumbles();
                return;
            // ---- effects ----
            case 0x56: // EV_PLAY_FX -> CG_PlayFx (recovered 0043c970)
                PlayFx(world, e);
                return;
            case 0x57: // EV_PLAY_FX_ON_TAG -> CG_PlayFxOnTag (recovered 0043c9e0)
                PlayFxOnTag(world, e);
                return;
            // ---- the HUD hints (LuiCodCgame, GHudOwnerDrawHints.cs) ----
            case 0x78: // EV_DIRECTIONAL_HIT_INDICATOR -> CG_DirectionalHitIndicator (t6mp 007a3740): eventParms[0] / [1]
                if (cg != null && e.Image is { } hit)
                    cg.CG_DirectionalHitIndicator(
                        BinaryPrimitives.ReadUInt32LittleEndian(hit.AsSpan(GL.entityState_s.eventParms)),
                        BinaryPrimitives.ReadUInt32LittleEndian(hit.AsSpan(GL.entityState_s.eventParms + 4)));
                return;
            // CG_SetInvalidCmdHint (t6mp 007a3f30) on the viewed entity; on any other entity the case does nothing.
            case 0x7b: if (playerView) cg?.CG_SetInvalidCmdHint(2); return;   // 004efc17 no frag grenade
            case 0x7c: if (playerView) cg?.CG_SetInvalidCmdHint(3); return;   // 004efc45 no special grenade
            case 0x7d: if (playerView) cg?.CG_SetInvalidCmdHint(9); return;   // 004efc73 target too close
            case 0x7e: if (playerView) cg?.CG_SetInvalidCmdHint(11); return;  // 004efca1 not enough clearance
            case 0x7f: if (playerView) cg?.CG_SetInvalidCmdHint(10); return;  // 004efccf lock-on required
            case 0xd6: if (playerView) cg?.CG_SetInvalidCmdHint(13); return;  // cannot equip while prone
            case 0xd5: // cannot plant equipment: the hint on the viewed entity, then the weapon's empty-fire sound
                if (playerView) cg?.CG_SetInvalidCmdHint(14);
                WeaponSound(world, e, heldWeapon, playerView, d => d.emptyFireSound, d => d.emptyFireSoundPlayer);
                return;
            case 0xea: // the invalid stance hint (CG_SetInvalidStanceHint, t6mp 007a3f50): eventParm 1 / 2 / 3
                if (client != predictedClient) goto default; // retail: "Unknown event"
                if (!playerView) return;
                if (cg?.nextSnap?.ps.image is { } stancePs &&
                    (BinaryPrimitives.ReadUInt32LittleEndian(stancePs.AsSpan(GL.playerState_s.pm_flags)) & 4) != 0) return;
                cg?.CG_SetInvalidStanceHint(e.Parm);
                return;
            case 0xd2: // EV_START_CAMERA_TWEEN (cg_event.cpp 1515-1521 -> CG_StartCameraTween)
                if (QueueLandings) landings.Add((code, e.Parm));
                return;
            case 0xd8: // EV_DTP_LAND
                DtpLand(world, e, cg, client, playerView);
                return;
            case 0xde: // EV_BOLT_IMPACT (cg_event.cpp 1663-1692)
                BoltImpact(world, e, heldWeapon);
                return;
            case 0xdf: // EV_BOLT_IMPALE (cg_event.cpp 1693-1740)
                BoltImpale(world, e, heldWeapon);
                return;
            case 0xef: // EV_PROJECTILE_PASS_THROUGH (cg_event.cpp 1887-1925)
                ProjectilePassThrough(world, e, heldWeapon);
                return;
            case 0x58: // EV_PHYS_EXPLOSION_SPHERE (cg_event.cpp 1202-1227): the ragdoll half
            case 0x59: // EV_PHYS_EXPLOSION_CYLINDER (1228-1243)
            case 0x5a: // EV_PHYS_EXPLOSION_JOLT (1244-1262): a given direction, scale 1
                if (world != null && e.Image is { } physImage)
                {
                    float outer = unchecked((uint)e.Parm);
                    Vector3 direction = code == 0x5a ? new(LerpU(physImage, 4), LerpU(physImage, 8), LerpU(physImage, 12)) : Vector3.Zero;
                    RagdollExplosion(code != 0x58, Origin(world, e), LerpU(physImage, 0), outer, direction,
                        code == 0x5a ? 1f : LerpU(physImage, 4));
                }
                Blocked(code, "DynEntCl_ExplosionEvent (client dynents) and, for 0x58, CG_ExplosionEvent; the ragdoll impulses are applied");
                return;
            case 0x5c: // EV_PHYS_LAUNCH -> CG_PhysLaunch (cg_event.cpp 2167-2215) on local client 0
                if (e.Image is { } launchImage)
                {
                    int target = BinaryPrimitives.ReadInt16LittleEndian(launchImage.AsSpan(GL.entityState_s.otherEntityNum));
                    if (Ragdolls is { } launchRagdolls && launchRagdolls.Count != 0)
                    {
                        // Ragdoll_Launch(handle, es->lerp.pos.trBase, eventParm): the force is the event's position.
                        int at = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                        var force = new Vector3(BitConverter.ToSingle(launchImage, at), BitConverter.ToSingle(launchImage, at + 4),
                            BitConverter.ToSingle(launchImage, at + 8));
                        launchRagdolls.Launch(target, force, MapHitLocationToRagdollBoneName(e.Parm));
                        return;
                    }
                }
                Blocked(code, "CG_PhysLaunch of a non-ragdoll entity (the nitrous vehicle / physics object launch)");
                return;
            case 0x5d: // EV_CREATE_DYNENT (cg_event.cpp 1290-1320): DynEntCl_CreateEntityModel of gameModels[index.brushmodel], faded out, FX un1.scale bolted
                if (world != null && e.Image is { } dynEntImage)
                {
                    // Created unless (team != 0 and not a zombies session and loc_language is 11 or 13): the language gate of the censored builds.
                    int team = Read32(dynEntImage, GL.entityState_s.lerp + GL.LerpEntityState.u + 8);
                    int language = world.Engine.Dvars is { } languageDvars ? DvarInt(languageDvars, "loc_language"u8) : 0;
                    bool zombies = (world.Game.SessionModeStateForPmove & 0x10) != 0;
                    if (team == 0 || zombies || (language != 11 && language != 13))
                    {
                        int pos = GL.entityState_s.lerp + GL.LerpEntityState.pos, apos = GL.entityState_s.lerp + GL.LerpEntityState.apos;
                        Vector3 At(int offset) => new(BitConverter.ToSingle(dynEntImage, offset), BitConverter.ToSingle(dynEntImage, offset + 4),
                            BitConverter.ToSingle(dynEntImage, offset + 8));
                        world.CreateScriptDynEnt(Read16(dynEntImage, GL.entityState_s.index), At(pos + GL.trajectory_t.trBase),
                            At(apos + GL.trajectory_t.trBase), At(pos + GL.trajectory_t.trDelta), At(apos + GL.trajectory_t.trDelta),
                            dynEntImage[GL.entityState_s.un1]);
                    }
                }
                return;
            case 0xed: // EV_IMMEDIATE_RAGDOLL (cg_event.cpp 1869-1880): CG_CreateRagdollObject when the trajectory is a ragdoll
                // one. The presentations make that ragdoll lazily every frame from the same test
                // (T6RemotePlayerPresentation.RagdollDrives / T6ClientModelScene.RagdollDrives), this frame included.
                return;
            default:
                Blocked(code, BlockedOwner(code));
                return;
        }
    }

    // The owner each unported case needs (Docs/T6ClientEntityEvents.md carries the same table).
    internal static string BlockedOwner(int code) => code switch
    {
        0x02 => "CG_StopWeaponSound (the weapon loop sound owner)",
        0x03 or 0x07 => "SND_StopSoundAliasOnEnt / SND_StopSoundsOnEnt (the sound playback owner: stop by entity)",
        0x05 => "EV_SOUND_ALIAS_NOTIFY: CG_PlaySound with its completion notify (the sound playback owner)",
        0x06 => "CG_PlayBattleChatter",
        0x1a => "CG_CheckForAirburstReset",
        0x1d => "cg.weaponLaserOff (the laser owner)",
        0x1e => "CG_PullBackWeapon and the pullback sound",
        0x26 => "CG_EjectWeaponBrass / the player's brass bit",
        0x2d or 0x2e => "the charge-shot media sounds (cgMedia.chargeShotWeapon*)",
        0x33 => "CG_DeployRiotshieldEvent",
        0x3a or 0x3b or 0x3c or 0x3d or 0xc9 or (>= 0xca and <= 0xd1) => "CG_FireVehicleWeapon / the vehicle barrels (L5)",
        0x41 or 0x42 => "CG_ExplosiveImpactOnShieldEvent / CG_ExplosiveSplashOnShieldEvent (the riot shield view effects)",
        0x45 or 0x46 => "the destructible hit queue (T6ClientDestructibles keeps its own reader until the presentation is mounted)",
        0x4f or 0x53 => "the oriented projectile effects (FX_PlayOrientedEffect of cgMedia.fx table 0xf / the weapon's projExplosionEffect); the case has no sound",
        0x4e => "the sensor grenade's compass pings (CG_LocationalTrace, s_compassActors)",
        0x54 => "CG_MolotovFloat",
        0x55 => "CG_FakeFireWeapon",
        0x58 or 0x59 or 0x5a => "DynEntCl_ExplosionEvent (client dynents) and, for 0x58, CG_ExplosionEvent; the ragdoll impulses are applied",
        0x5b => "Ragdoll_JetThrustEvent / DynEntCl_JetThrustEvent (the jet thrust)",
        0x5c => "CG_PhysLaunch of a non-ragdoll entity (the nitrous vehicle / physics object launch)",
        0x5d => "DynEntCl_CreateEntityModel (script-spawned dynents)",
        0x5f => "the blood-impact bits of a centity (flags378 0x200 / 0x400 and their consumer)",
        0x68 => "centity pose wetness (the wet material consumer)",
        0x6f => "CG_IsClientControlledMissile and its CG_StartShakeCamera (the guided missile camera)",
        0x6d or 0x6e => "the night vision wear / remove sounds and media",
        0x87 => "the mantle media sound (cgMedia.mantleSound / mantleSoundPlayer)",
        0xd2 => "CG_StartCameraTween",
        0xd3 => "CG_DisableDestructiblePiece",
        0xd7 => "the dive-to-prone launch media sound",
        0xd9 or 0xda => "the slide loop sound entity (CG_Spawn + CG_PumpEntityLoopSound) and the slide media sounds",
        0xde or 0xdf => "CG_ImpactEffectForWeapon and the bolt impact / impale effects",
        0xe4 or 0xe5 or 0xe6 or 0xe7 => "the buoyancy bits of a physics body (client physics objects)",
        0xef => "the projectile pass-through effect (FX_PlayBoltedEffect on a hit-location bone)",
        0x5e or (>= 0x60 and <= 0x67) => "the rope events (their cases are not in the recovered switch; client ropes)",
        0x79 => "EV_ANIMATE_UI (not in the recovered switch; the legacy MenuDef display context)",
        0xd4 => "EV_FOOTPRINT (not in the recovered switch)",
        0xe0 or 0xe1 => "EV_PLAY_WEAPON_DEATH_EFFECTS / _DAMAGE_EFFECTS (not in the recovered switch)",
        _ => "its case is not in the recovered switch (retail: Com_Error \"Unknown event\")"
    };

    // ---- script ----

    static bool ValidCentity(T6ClientScriptWorld? world, int number) =>
        world != null && (number == world.ClientNum ? world.PredictedEntityImage != null : world.FindPacketEntity(number) != null);

    // CScr_NotifyNum(localClientNum, number, 0, name, paramcount): the parameters are on the client VM's stack.
    static void Notify(T6ClientScriptWorld? world, int number, string name, uint parameters)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime) return;
        var instance = runtime.Instance;
        GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const![name], parameters);
    }

    static void NotifyString(T6ClientScriptWorld? world, int number, string name, string value)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime) return;
        GscVm.Scr_AddConstString(runtime.Instance, runtime.Instance.scr_const![value]);
        Notify(world, number, name, 1);
    }

    // The fire and melee cases: a valid centity that is a player (or, outside Zombies, an actor) gets the "face"
    // notify with the state name.
    static void FaceNotify(T6ClientScriptWorld? world, in Event e, string state)
    {
        if (e.Type is not (1 or 0x10) || !ValidCentity(world, e.Number)) return;
        NotifyString(world, e.Number, "face", state);
    }

    // BG_GetSurfaceTypeName as the script callbacks take it: infoParms[type - 1].name for 1..31, "default" otherwise.
    static byte[] SurfaceName(int type) =>
        Encoding.Latin1.GetBytes(((uint)(type - 1) < 0x1f ? T6BulletTables.SurfaceTypeNames[type] : "default") + "\0");

    // ===== CG_IsSoundEventLouder (recovered 0043cc50) =====
    // The viewer has perk 38 (ps.perks[1] bit 6, or the view weapon's) and the entity's client is on another team.
    bool IsSoundEventLouder(LuiCodCgame? cg, int client)
    {
        if (cg?.nextSnap is not { } next || snapshotState is not { } ps) return false;
        if ((ps.Perks1 >> 6 & 1) == 0 && !LuiCod.VisWeaponHasPerk(T6BgWeaponsPs.GetViewmodelWeapon(defs, ps), 0x26)) return false;
        return (uint)client < (uint)cg.clientinfo.Length && (uint)next.ps.clientNum < (uint)cg.clientinfo.Length &&
            cg.clientinfo[client].team != cg.clientinfo[next.ps.clientNum].team;
    }

    // ===== CScr_PlayerFoliageEvent (recovered 0047e000 group; cg_scr_main_part02.cpp 308) =====
    void PlayerFoliageEvent(T6ClientScriptWorld? world, in Event e, bool playerView, bool quiet)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime) return;
        var instance = runtime.Instance;
        GscVm.Scr_AddInt(instance, quiet ? 1 : 0);
        GscVm.Scr_AddInt(instance, playerView ? 1 : 0);
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, e.Number, 0, 0));
        GscVm.Scr_AddInt(instance, 0);
        runtime.ExecuteCallback("CodeCallback_PlayerFoliage", 4);
    }

    // ===== CScr_PlayerJumpEvent (recovered 0047e060) =====
    void PlayerJumpEvent(T6ClientScriptWorld? world, in Event e, bool playerView, int surface, bool quiet, bool louder)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime) return;
        var instance = runtime.Instance;
        GscVm.Scr_AddInt(instance, louder ? 1 : 0);
        GscVm.Scr_AddInt(instance, quiet ? 1 : 0);
        GscVm.Scr_AddInt(instance, playerView ? 1 : 0);
        GscVm.Scr_AddString(instance, SurfaceName(surface));
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, e.Number, 0, 0));
        GscVm.Scr_AddInt(instance, 0);
        runtime.ExecuteCallback("CodeCallback_PlayerJump", 6);
    }

    // ===== CG_DoLandEvent (recovered 0043ccc0) -> CScr_PlayerLandEvent (recovered 0047e120) =====
    // ReportBadFootsteps (a blackbox print for surface 0 on the viewed client) has no local effect.
    void DoLandEvent(T6ClientScriptWorld? world, in Event e, bool playerView, int surface, bool quiet, bool damagePlayer)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime) return;
        var instance = runtime.Instance;
        int client = e.Image is { } image ? image[GL.entityState_s.clientNum] : e.State?.ClientNum ?? localClient;
        bool louder = IsSoundEventLouder(world.Engine.cgArray, client);
        GscVm.Scr_AddInt(instance, louder ? 1 : 0);
        GscVm.Scr_AddInt(instance, damagePlayer ? 1 : 0);
        GscVm.Scr_AddInt(instance, quiet ? 1 : 0);
        GscVm.Scr_AddInt(instance, playerView ? 1 : 0);
        GscVm.Scr_AddString(instance, SurfaceName(surface));
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, e.Number, 0, 0));
        GscVm.Scr_AddInt(instance, 0);
        runtime.ExecuteCallback("CodeCallback_PlayerLand", 7);
    }

    // ===== CG_GibEvent (recovered 0043cd00) =====
    // (localClientNum, type, locations): the set low 8 bits of the parm as an array, the type by parm >> 8.
    void GibEvent(T6ClientScriptWorld? world, in Event e)
    {
        if (world?.ScriptRuntime is not { Started: true } runtime || !runtime.HasCallback("CodeCallback_GibEvent")) return;
        var instance = runtime.Instance;
        GscVm.Scr_MakeArray(instance);
        for (int bit = 0; bit < 8; ++bit)
        {
            if ((e.Parm & 0xffff & 1 << bit) == 0) continue;
            GscVm.Scr_AddInt(instance, bit);
            GscVm.Scr_AddArray(instance);
        }
        GscVm.Scr_AddConstString(instance, instance.scr_const![(uint)e.Parm >> 8 == 1 ? "freeze" : (uint)e.Parm >> 8 == 2 ? "up" : "normal"]);
        GscVm.Scr_AddInt(instance, 0);
        runtime.ExecuteEntityCallback("CodeCallback_GibEvent", e.Number, 3);
    }

    // ===== CG_AddFootstepEvent (t6mp 00449d70): the footstep a notetrack of a non-player animation queues =====
    // (CG_ProcessFootstepNote's step; a player's own steps come from its events.) 16 a frame: past them the event is
    // dropped with a print. A player centity queues nothing.
    internal void AddFootstepEvent(int number, int entityType, uint notetrack, uint bone)
    {
        if (entityType == 1) return;
        if (Footsteps.Count > 0xf)
        {
            Print("Exceeded max footstep events per frame - dropping footstep event.");
            return;
        }
        Footsteps.Add(new(false, number, entityType, false, 0, 0, false, false, notetrack, bone));
    }

    // ===== CG_AddPlayerFootstepEvent (recovered 00449e60) =====
    // The event is queued (16 a frame) unless the view origin is under water (CM_GetWaterHeight over +-200 above
    // refdef.vieworg). Retail also stores the surface and the movement type on the client's clientinfo
    // (bgs.clientinfo[].surfaceType / movementType); surfaceType is kept in ClientSurfaceTypes (CG_SndWeaponFire reads
    // it), movementType is not kept: nothing ported reads it.
    // bgs.clientinfo[client].surfaceType (cg_main.cpp:74), the word CG_SndWeaponFire's shell casing reads.
    internal readonly int[] ClientSurfaceTypes = new int[64];
    /// <summary>CG_SndKillAutoSimEnt (004c2ab0) of EV_STOPSOUNDS: the weapon sound owner (T6ClientWeaponSounds.cs).</summary>
    internal Action<int>? KillAutoSimEnt { get; set; }
    void AddPlayerFootstepEvent(T6ClientScriptWorld? world, in Event e, bool playerView, int moveType, int surface, bool quiet)
    {
        if (world?.Engine.cgArray is not { } cg) return;
        int client = e.Image is { } image ? image[GL.entityState_s.clientNum] : e.State?.ClientNum ?? localClient;
        ClientSurfaceTypes[client & 63] = surface;
        if (Footsteps.Count > 0xf)
        {
            Print("Exceeded max footstep events per frame - dropping footstep event.");
            return;
        }
        if (WaterHeight is not { } waterHeight)
        {
            Blocked(e.Code, "CG_AddPlayerFootstepEvent's under-water test: this host binds no CM_GetWaterHeight");
            return;
        }
        Vector3 view = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
        if (!(waterHeight(view, 200f, -200f) <= view.Z)) return;
        Footsteps.Add(new(e.Lane is Source.Predicted or Source.Unpredictable, e.Number, e.Type, playerView, moveType,
            surface, quiet, IsSoundEventLouder(cg, client)));
    }

    // cg_level.player1stPerson / player3rdPerson / player1stPersonQuiet / player3rdPersonQuiet / player3rdPersonLoud:
    // CScr_GetPlayerFootstepTables' FootstepTableDef assets.
    internal static uint FootstepAlias(T6ClientScriptWorld world, string table, int surface, int moveType)
    {
        var database = world.Game.Database;
        uint header = database.FindXAssetHeader(XAssetType.FootstepTable, table);
        if (header == 0) throw new GscTrapException(0x00449f50, $"CG_ProcessFootstepEvents: the footstep table {table} is not loaded");
        return database.Memory.U32(header + (uint)(L.FootstepTableDef.sndAliasTable + (surface * 7 + moveType) * 4));
    }

    // ===== CG_ProcessFootstepEvents (recovered 00449f50) =====
    // The player case: the alias of the footstep table chosen by view / quiet / louder at [surface][moveType]
    // (the centity's footstepSurfaceOverride replaces the surface), on the UI sound entity
    // ((localClientNum & 3) << 17 | 0x80fff) at the centity's pose origin. The vehicle / actor cases (eType 6, 0x10,
    // 0x12) take their events from CG_AddFootstepEvent, the footstep notetracks of the animation owner; an event of
    // one of those types that reaches here is reported. The step-trigger sound that follows (centity.stepSound, at a
    // volume from the entity's speed) is reported too: its speed constants are not recovered.
    internal void ProcessFootstepEvents()
    {
        if (Footsteps.Count == 0) return;
        var world = World?.Invoke();
        var cg = world?.Engine.cgArray;
        try
        {
            if (world == null || cg == null) return;
            foreach (var step in Footsteps)
            {
                var words = (uint)step.Number < (uint)cg.clientEntities.Length
                    ? LuiCodEntityFootstepState.For(cg.clientEntities[step.Number]) : null;
                bool stepSound = false;
                Vector3 origin = default;
                float speedSqr = FootstepSpeedSqr(world, cg, step);
                switch (step.EntityType)
                {
                    case 1:
                        string table = !step.Quiet
                            ? step.PlayerView ? "default_1st_person" : step.Louder ? "default_3rd_person_loud" : "default_3rd_person"
                            : step.PlayerView ? "default_1st_person_quiet" : step.Louder ? "default_3rd_person" : "default_3rd_person_quiet";
                        int surface = words is { SurfaceOverride: not 0 } ? words.SurfaceOverride : (byte)step.Surface;
                        stepSound = !step.Quiet && step.MoveType is 0 or 1;
                        if (surface >= 0x20 || step.MoveType >= 7)
                            throw new GscTrapException(0x00449f50, $"CG_ProcessFootstepEvents: surface {surface} / move type {step.MoveType} is outside the footstep table");
                        origin = step.Predicted ? previousPrediction?.Origin ?? default
                            : world.CentPose(step.Number).Origin; // cent->pose.origin (00449f50)
                        uint alias = FootstepAlias(world, table, surface, step.MoveType);
                        // 0044a16c: SND_PlayInternal on the handle ((localClientNum & 3) << 17 | 0x80fff), local client 0.
                        if (alias != 0) world.AudioContext.PlayOneShot(new(0, FootstepSoundHandle, alias, origin, 0, 1));
                        break;
                    case 6: case 0x10: case 0x12:
                        ProcessAiFootstep(world, step, words?.SurfaceOverride ?? 0, speedSqr, out origin, out stepSound);
                        break;
                }
                // cg_main.cpp 526-541: centity.stepSound clamped over [10000, 81225] (100^2..285^2).
                if (stepSound && words is { StepSound: not 0 })
                {
                    float clamped = Math.Clamp(speedSqr, 10000.0f, 81225.0f);
                    float volume = ((clamped - 10000.0f) * 1.4039778e-5f + 1.0f) * 0.5f;
                    world.AudioContext.PlayOneShot(new(0, FootstepSoundHandle, unchecked((uint)words.StepSound), origin, 0, volume));
                }
            }
        }
        finally { Footsteps.Clear(); }
    }

    // ((localClientNum & 3) << 0x11 | 0x80fff) of CG_ProcessFootstepEvents' sounds, for the port's one local client 0.
    const int FootstepLocalClient = 0;
    const int FootstepSoundHandle = ((FootstepLocalClient & 3) << 17) | 0x80fff;

    float FootstepSpeedSqr(T6ClientScriptWorld world, LuiCodCgame cg, in Footstep step)
    {
        if (cg.snap == null || cg.nextSnap == null) return 0f;
        // CG_GetLocalClientFromEntity(cent->nextState.number) (00448470): an active local client whose next snapshot views
        // its own player (otherFlags & 6) with this number takes cgArray->predictedPlayerState.velocity. A predicted step's
        // cent is cg.predictedPlayerEntity, whose number is the predicted playerState's clientNum (the followed player for
        // a spectator), not the local client slot the step is queued under.
        int number = step.Predicted ? previousPrediction?.ClientNum ?? step.Number : step.Number;
        if (world.LocalClientUiActive && (cg.nextSnap.ps.otherFlags & 6) != 0 && number == cg.nextSnap.ps.clientNum)
        {
            Vector3 v = previousPrediction?.Velocity ?? default;
            return v.X * v.X + v.Y * v.Y + v.Z * v.Z;
        }
        int dt = cg.nextSnap.serverTime - cg.snap.serverTime;
        if (dt < 1) dt = 1;
        float invDt = 1.0f / (dt * 0.001f);
        // CG_ProcessFootstepEvents (00449f50) reads the centity slot without an admission check. A slot outside the
        // snapshot holds equal states (departed) or zeroes (never filled): no speed either way.
        if (!world.Motion.HasPacketCent(number)) return 0f;
        Vector3 prev = world.Motion.PreviousPosTrajectory(number).Base;
        Vector3 next = world.Motion.NextPosTrajectory(number).Base;
        float vx = (next.X - prev.X) * invDt, vy = (next.Y - prev.Y) * invDt;
        return vx * vx + vy * vy;
    }

    // ===== CG_ProcessFootstepEvents (00449f50): AI / vehicle footstep arm (eType 6, 0x10, 0x12) =====
    void ProcessAiFootstep(T6ClientScriptWorld world, in Footstep step, int surfaceOverride,
        float speedSqr, out Vector3 origin, out bool stepSound)
    {
        stepSound = false;
        var packet = world.FindPacketEntity(step.Number);
        int generation = packet?.Generation ?? 0;
        Vector3? boneOrigin = null;
        if (step.Bone != 0 && world.ScriptRuntime is { Started: true } boneRt && world.HasClientDObj(step.Number))
        {
            string boneName = Encoding.Latin1.GetString(boneRt.Instance.sl.SL_ConvertToString(step.Bone)).TrimEnd('\0');
            boneOrigin = world.DObjs.SampleTag(new(step.Number, generation, false, boneName, world.ClientTime))?.Origin;
        }
        origin = boneOrigin ?? world.CentPose(step.Number).Origin;
        int surface = surfaceOverride;
        if (surface == 0)
        {
            var start = new Vector3(origin.X, origin.Y, origin.Z + 15.0f);
            var end = new Vector3(origin.X, origin.Y, origin.Z - 15.0f);
            T6Trace trace = T6CmTrace.ToPmoveTrace(T6CmTrace.Clip(world.Game.LevelCollision.Geometry, start, end, Vector3.Zero, Vector3.Zero, 0x280e833));
            surface = (int)((trace.Sflags >> 20) & 0x3f);
        }
        if (WaterHeight is { } wh && origin.Z <= wh(origin, 200f, -200f))
            surface = 0x14;
        Vector3? rootOrigin = world.HasClientDObj(step.Number)
            ? world.DObjs.SampleTag(new(step.Number, generation, false, "j_mainroot", world.ClientTime))?.Origin
            : null;
        int moveType;
        if (rootOrigin is { } root && root.Z - origin.Z < 6.0f)
            moveType = 5;
        else if (rootOrigin is { } root2 && root2.Z - origin.Z < 22.0f)
            moveType = speedSqr >= 10000.0f ? 3 : 4;
        else if (speedSqr >= 28900.0f)
        {
            moveType = 0;
            stepSound = true;
        }
        else
            moveType = speedSqr >= 10000.0f ? 1 : 2;
        byte[]? image = packet?.Image;
        byte aiTypeIndex = image == null ? (byte)0
            : step.EntityType == 6 ? image[GL.entityState_s.lerp + GL.LerpEntityState.u + 30]
            : image[GL.entityState_s.lerp + GL.LerpEntityState.u + 0x16];
        var aiType = aiTypeIndex != 0 ? world.AIType(aiTypeIndex) : null;
        var database = world.Game.Database;
        // CScr_GetPlayerFootstepTables (0048be00): cg_level.dogSteps is only populated outside ZM when
        // DB_DoesXAssetExist("footsteptable", "fly_step_dog") is true; missing tables stay 0 (no sound).
        uint tableHeader;
        if (image != null && Read32(image, GL.entityState_s.lerp + GL.LerpEntityState.u) == 0)
            tableHeader = (world.Game.SessionModeStateForPmove & 0x10) == 0
                ? database.Find(XAssetType.FootstepTable, "fly_step_dog")?.Header ?? 0u
                : 0u;
        else if (aiType is { FootstepTable: not 0 })
            tableHeader = aiType.FootstepTable;
        else
        {
            byte animBoneIdx = image == null ? (byte)0
                : step.EntityType == 6 ? image[GL.entityState_s.lerp + GL.LerpEntityState.u + 31]
                : image[GL.entityState_s.lerp + GL.LerpEntityState.u + 0x17];
            tableHeader = database.Find(XAssetType.FootstepTable, animBoneIdx > 8 ? "default_1st_person" : "default_ai")?.Header ?? 0u;
        }
        world.FootstepDoSound = true;
        world.FootstepDoFootstepFX = true;
        // cg_main.cpp:466-468: only an AI type that scriptcallbackonfootstepevent marked runs the callback.
        if (aiType is { GeneratesFootstepCallback: true } && world.ScriptRuntime is { Started: true } footRt && footRt.HasCallback("playAIFootstep"))
        {
            var inst = footRt.Instance;
            GscVm.Scr_AddConstString(inst, step.Bone);
            GscVm.Scr_AddConstString(inst, step.Notetrack);
            GscVm.Scr_AddString(inst, SurfaceName(surface));
            GscVm.Scr_AddVector(inst, [origin.X, origin.Y, origin.Z]);
            GscVm.Scr_AddInt(inst, 0);
            footRt.ExecuteEntityCallback("playAIFootstep", step.Number, 5);
        }
        if (tableHeader != 0 && world.FootstepDoSound && (uint)surface < 0x20 && (uint)moveType < 7)
        {
            uint alias = database.Memory.U32(tableHeader + (uint)(L.FootstepTableDef.sndAliasTable + (surface * 7 + moveType) * 4));
            if (alias != 0) world.AudioContext.PlayOneShot(new(0, 0x80fff, alias, origin, 0, 1));
        }
        if (world.FootstepDoFootstepFX && world.ScriptFx.Bound && (uint)surface < 0x20)
        {
            uint fxTable = aiType is { FootstepFxTable: not 0 } ? aiType.FootstepFxTable : DefaultFootstepFxTable(world);
            if (fxTable != 0)
            {
                uint fxDef = database.Memory.U32(fxTable + (uint)(L.FootstepFXTableDef.footstepFX + surface * 4));
                if (fxDef != 0)
                {
                    Vector3 angles = T6Angles.VecToAngles(new(origin.X, origin.Y, origin.Z + 100.0f));
                    static float WrapAngle(float a) { float t = a * (1.0f / 360.0f); return (t - MathF.Floor(t + 0.5f)) * 360.0f; }
                    Span<float> wrapped = [WrapAngle(angles.X), WrapAngle(angles.Y), WrapAngle(angles.Z)];
                    Span<float> axis = stackalloc float[9], q = stackalloc float[4];
                    GscBuiltinsCommon.AnglesToAxis(wrapped, axis);
                    GscBuiltinsCommon.AxisToQuat(axis, q);
                    world.ScriptFx.Play(fxDef, new(origin, new(q[0], q[1], q[2], q[3])), world.ClientTime);
                }
            }
        }
    }

    // CScr_GetPlayerFootstepTables (0048be00): cg_level.defaultFootstepFX.
    static uint DefaultFootstepFxTable(T6ClientScriptWorld world)
    {
        var database = world.Game.Database;
        if ((world.Game.SessionModeStateForPmove & 0x10) == 0)
            return database.Find(XAssetType.FootstepFxTable, "mp_default_footstepfxtable")?.Header ?? 0u;
        string? mapName = database.LevelZone?.Name;
        return string.IsNullOrEmpty(mapName) ? 0u : database.Find(XAssetType.FootstepFxTable, $"{mapName}_footstepfxtable")?.Header ?? 0u;
    }

    // ===== GlassCl_MeleeEvent (007f73f0) =====
    void GlassClMeleeEvent(T6ClientScriptWorld? world, in Event e, bool playerView, uint heldWeapon)
    {
        if (GlassMelee == null || world == null || localClient != 0) return;
        uint weapon = playerView ? heldWeapon : e.Weapon;
        if (weapon == 0 || (weapon & 0xff) == 0 || (weapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        Vector3 eyePoint, angles;
        if (e.Lane is Source.Predicted or Source.Unpredictable || (e.State is not null && e.Number == localClient))
        {
            var ps = e.State ?? previousPrediction;
            eyePoint = ps is not null ? new(ps.Origin.X, ps.Origin.Y, ps.Origin.Z + ps.ViewHeightCurrent) : Origin(world, e);
            angles = ps is not null ? new(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll) : default;
        }
        else
        {
            var pose = world.CentPose(e.Number);
            eyePoint = world.HasClientDObj(e.Number)
                ? world.DObjs.SampleTag(new(e.Number, e.Generation, false, "tag_eye", world.ClientTime))?.Origin ?? pose.Origin
                : pose.Origin;
            angles = pose.Angles;
        }
        T6View.AngleVectors(angles, out Vector3 forward, out Vector3 right, out Vector3 up);
        var dvars = world.Engine.Dvars;
        bool bayonet = defs.Def(weapon).bHasBayonet;
        uint dvar = dvars?.FindVar(bayonet ? "player_bayonetRange"u8 : "player_meleeRange"u8) ?? 0;
        float range = dvar != 0 ? dvars!.GetFloat(dvar) : (bayonet ? 85.0f : 64.0f);
        GlassMelee(eyePoint, forward, right, up, range);
    }

    // ===== CG_IsPositionInZeroGravity (004a0c40) =====
    static bool IsPositionInZeroGravity(T6ClientScriptWorld world, Vector3 position)
    {
        var volumes = world.ZeroGravityVolumes;
        if (volumes.Count == 0) return false;
        static bool Contains(Vector3 mins, Vector3 maxs, Vector3 p) =>
            mins.X <= p.X && p.X <= maxs.X && mins.Y <= p.Y && p.Y <= maxs.Y && mins.Z <= p.Z && p.Z <= maxs.Z;
        for (int i = 0; i < volumes.Count; ++i)
            if (volumes[i].Airlock && Contains(volumes[i].Mins, volumes[i].Maxs, position))
                return true;
        for (int i = 0; i < volumes.Count; ++i)
            if (!volumes[i].Airlock && Contains(volumes[i].Mins, volumes[i].Maxs, position))
                return true;
        return false;
    }

    // ---- sound ----

    // ---- melee ----

    // local_ac of CG_EntityEvent: the melee weapon. On the viewed entity the entity's weapon when the predicted weapon
    // is itself used as the melee weapon, else cg.predictedPlayerState.meleeWeapon; on another entity its weapon, or
    // for a player whose weapon is not, lerp.u.player.meleeWeapon.
    uint MeleeWeapon(T6ClientScriptWorld? world, in Event e, bool playerView, uint heldWeapon)
    {
        if (playerView)
            return T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, heldWeapon) || world == null ? e.Weapon
                : BinaryPrimitives.ReadUInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.meleeWeapon));
        if (e.Type == 1 && e.Image is { } image && !T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, e.Weapon))
            return BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 24));
        return e.Weapon;
    }

    T6WeaponDef? MeleeDef(T6ClientScriptWorld? world, in Event e, bool playerView, uint heldWeapon)
    {
        uint weapon = MeleeWeapon(world, e, playerView, heldWeapon);
        return (weapon & 0xff) >= defs.LastParsedWeaponIndex + 1 ? null : defs.VariantOrNull(weapon)?.WeapDef;
    }

    // CG_PlaySound(localClientNum, entity, origin, ...): at the origin, or for a null one at the entity's pose origin.
    static void EntitySound(T6ClientScriptWorld world, int entity, uint alias, Vector3? origin = null)
    {
        if (alias != 0) world.AudioContext.PlayOneShot(new(0, entity, alias, origin ?? world.CentPose(entity).Origin, 0, 1));
    }

    // nextState.eType of cg_entities[number] (the predicted player entity for the local client outside the snapshot;
    // 0 for a centity the client never held).
    static int CentType(T6ClientScriptWorld world, int number)
    {
        byte[]? image = world.FindPacketEntity(number)?.Image ?? (number == world.ClientNum ? world.PredictedEntityImage : null);
        return image == null ? 0 : BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
    }

    // CG_EntityNumIsDeployedRiotshield (recovered 0087ee00): a valid script mover whose u.player.meleeWeaponCamo byte
    // has bit 1. Retail reads prevState's union; the snapshot's (nextState) is read here, one snapshot ahead.
    static bool DeployedRiotshield(T6ClientScriptWorld world, int number) =>
        world.FindPacketEntity(number)?.Image is { } image &&
        BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)) == 6 &&
        (image[GL.entityState_s.lerp + GL.LerpEntityState.u + 28] & 1) != 0;

    // ===== EV_MELEE_HIT (recovered 0043cea0 case 0x35) =====
    void MeleeHit(T6ClientScriptWorld? world, in Event e, bool playerView, uint heldWeapon)
    {
        if (world == null || e.Image is not { } image) return;
        int target = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum));
        if ((e.Parm & 4) != 0)
        {
            EntitySound(world, target, T6CgMediaSounds.Hash(T6CgMediaSounds.MeleeDogHit));
            // CG_DogBloodEvent (cg_weapons.cpp 1256-1265): bolt cgMedia.fxDogBlood to target.
            if (world.ScriptFx.Bound)
            {
                uint fxDef = NamedFx(world, "impacts/fx_deathfx_dogbite");
                if (fxDef != 0) world.ScriptFx.PlayOnTag(fxDef, target, "");
            }
            else
                Blocked(e.Code, "CG_DogBloodEvent (the dog bite's blood); the hit sounds and the shield's damage notify are delivered");
            return;
        }
        if (DeployedRiotshield(world, target) || (e.Parm & 2) != 0)
        {
            if ((e.Parm & 1) != 0) EntitySound(world, target, T6CgMediaSounds.Hash(T6CgMediaSounds.MeleeKnifeHitShield));
            if (world.ScriptRuntime is { Started: true } runtime)
            {
                GscVm.Scr_AddConstString(runtime.Instance, runtime.Instance.scr_const!["mod_melee"]);
                GscVm.Scr_AddConstString(runtime.Instance, runtime.Instance.scr_const!["back"]);
                Notify(world, target, "damage", 2);
            }
            return;
        }
        var def = MeleeDef(world, e, playerView, heldWeapon);
        EntitySound(world, target, def?.meleeHitSound != null ? T6CgMediaSounds.Hash(def.meleeHitSound)
            : T6CgMediaSounds.Hash((e.Parm & 1) != 0 ? T6CgMediaSounds.MeleeKnifeHit : T6CgMediaSounds.MeleeHit));
        if (world.ScriptFx.Bound && def != null)
        {
            int surfType = image[GL.entityState_s.surfType];
            if (surfType == 0 && CentType(world, target) is 1 or 2 or 0x10 or 0x12) surfType = 7;
            uint impactFx = ImpactEffectForWeapon(world, def, surfType, 0);
            if (impactFx != 0)
                world.ScriptFx.Play(impactFx, OrientedFrame(Origin(world, e), T6ServerGame.DirToByte(Vector3.UnitZ)), world.ClientTime);
        }
    }

    // ---- bullet hits ----

    const string BulletHitRest = "the impact effects and marks (CG_ImpactEffectForWeapon's effect, FX_PlayOrientedEffectWithMarkEntity / " +
        "FX_PlayBoltedEffect), the deployed riot shield hit effect and BulletTrajectoryEffects (tracers, whizby); " +
        "the face / damage notifies, the headshot sound and the impact sound are delivered";

    // ===== CG_BulletHitEvent (recovered 004c4130) from EV_BULLET_HIT / EV_BULLET_HIT_SHIELD =====
    // (source otherEntityNum, target groundEntityNum, nextState.weapon, start lerp.u, position, the ByteToDir normal,
    // surfType, un1.scale as the impact flags, hitContents 0, the bone of index). EV_BULLET_HIT's position is relative
    // to the target's pose. With sv_clientSideBullets a hit on a player or an actor is followed by its exit hit; a hit
    // on water while the view is under it is the exit side, and none when the shot goes up.
    void BulletHit(T6ClientScriptWorld? world, in Event e, LuiCodCgame? cg)
    {
        Blocked(e.Code, BulletHitRest);
        if (world == null || e.Image is not { } image) return;
        int source = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum));
        int target = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.groundEntityNum));
        Vector3 position = Origin(world, e);
        if (e.Code == 0x3e) position += world.CentPose(target).Origin;
        int surfType = image[GL.entityState_s.surfType];
        int flags = image[GL.entityState_s.un1];
        if (world.Engine.Dvars is { } dvars && dvars.FindVar("sv_clientSideBullets"u8) is not 0 and var clientSide && dvars.GetBool(clientSide) &&
            CentType(world, target) is 1 or 0x10 && (flags & 4) == 0)
            BulletHitInternal(world, e, cg, source, target, position, surfType, flags | 4);
        if (surfType == 0x14 &&
            BinaryPrimitives.ReadInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.waterlevel)) >= 6)
        {
            int u = GL.entityState_s.lerp + GL.LerpEntityState.u;
            // The z of normalize(position - start): 1 / length, 1 for a zero length; a shot that does not go down ends here.
            Vector3 delta = position - new Vector3(BitConverter.ToSingle(image, u), BitConverter.ToSingle(image, u + 4), BitConverter.ToSingle(image, u + 8));
            float length = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z);
            if (0f <= -length) length = 1f;
            if (0f <= delta.Z * (1f / length)) return;
            flags |= 4;
        }
        BulletHitInternal(world, e, cg, source, target, position, surfType, flags);
    }

    // ===== CG_BulletHitEvent_Internal (recovered 004c3c60), hitContents 0 =====
    void BulletHitInternal(T6ClientScriptWorld world, in Event e, LuiCodCgame? cg, int source, int target, Vector3 position, int surfType, int flags)
    {
        if ((e.Weapon & 0xff) >= defs.LastParsedWeaponIndex + 1 || defs.VariantOrNull(e.Weapon)?.WeapDef is not { } def) return;
        if (ValidCentity(world, target))
        {
            if (CentType(world, target) is 0x10 or 1) NotifyString(world, target, "face", "face_pain");
            else if (DeployedRiotshield(world, target) && world.ScriptRuntime is { Started: true } runtime)
            {
                GscVm.Scr_AddConstString(runtime.Instance, runtime.Instance.scr_const!["mod_pistol_bullet"]);
                GscVm.Scr_AddConstString(runtime.Instance, runtime.Instance.scr_const!["back"]);
                Notify(world, target, "damage", 2);
            }
        }
        uint alias = 0;
        // A vehicle's projectile weapon has no impact effect or sound of its own here.
        if (!(CentType(world, source) == 0xe && def.weapType == T6WeapType.WEAPTYPE_PROJECTILE))
        {
            // CG_ImpactEffectForWeapon: a vehicle armor / tread hit takes cgMedia.weaponImpactsTankArmorSound / TreadSound
            // when that alias exists (T6CgMediaSounds.ImpactSound).
            alias = T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, surfType, flags, out _);
        }
        if ((world.Game.SessionModeStateForPmove & 0x10) != 0 && IsPositionInZeroGravity(world, position))
        {
            // CG_IsPositionInZeroGravity (004a0c40): Zombies zero-gravity volume surface remap (flesh -> 0x1b, else 0x0c).
            surfType = surfType == 7 ? 0x1b : 0x0c;
            if (!(CentType(world, source) == 0xe && def.weapType == T6WeapType.WEAPTYPE_PROJECTILE))
            {
                alias = T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, surfType, flags, out _);
            }
        }
        if (cg?.nextSnap is { } snap && snap.ps.clientNum == source && (flags & 2) != 0 && (flags & 1) != 0)
            EntitySound(world, source, T6CgMediaSounds.Hash(T6CgMediaSounds.Headshot));
        if (world.ScriptFx.Bound && !(CentType(world, source) == 0xe && def.weapType == T6WeapType.WEAPTYPE_PROJECTILE))
        {
            uint impactFx = ImpactEffectForWeapon(world, def, surfType, flags);
            if (impactFx != 0)
                world.ScriptFx.Play(impactFx, OrientedFrame(position, unchecked((uint)e.Parm)), world.ClientTime);
        }
        if (alias != 0) world.AudioContext.PlayOneShot(new(0, 0x3fe, alias, position, 0, 1));
        if (source != localClient && e.Image is { } hitImg && world.AudioContext.PlayWhizbyHandler is { } whizby)
        {
            int u = GL.entityState_s.lerp + GL.LerpEntityState.u;
            Vector3 shotStart = new(BitConverter.ToSingle(hitImg, u), BitConverter.ToSingle(hitImg, u + 4), BitConverter.ToSingle(hitImg, u + 8));
            whizby(shotStart, position, def.whizbySound, def.crackSound);
        }
    }

    const string FireExplodeRest = "the explosion marks, DynEntCl_ExplosionEvent and CG_ExplosionEvent's physics impulses and " +
        "destructible events; the effect, the ragdoll impulses, the explode notify and the sound are delivered";
    const string ExplosionRest = "the explosion effects and marks (CG_ImpactEffectForWeapon's effect, projExplosionEffect), " +
        "Ragdoll_ExplosionEvent / DynEntCl_ExplosionEvent and CG_ExplosionEvent's physics impulses and destructible events; " +
        "the explode notify, the sounds, the rumble and the camera shake are delivered";

    // ===== CG_ProjectileExplosionEvent (recovered 0043c4c0, source_part23.cpp 2514-2591) at cent->pose.origin =====
    // In retail's order: CG_ExplosionEvent, impact FX + sound, projExplosionEffect + projExplosionSound,
    // explosionRumble at the position, camera shake.
    void ProjectileExplosion(T6ClientScriptWorld? world, in Event e, uint weapon, int mod)
    {
        Blocked(e.Code, ExplosionRest);
        if (world == null) return;
        var def = defs.Def(weapon);
        ExplosionNotify(world, e, mod, defs.Variant(weapon).szInternalName);
        int surfType = e.Image is { } image ? image[GL.entityState_s.surfType] : 0;
        Vector3 origin = Origin(world, e);
        T6FxScheduling.Frame? frame = world.ScriptFx.Bound ? OrientedFrame(origin, unchecked((uint)e.Parm)) : null;
        if (frame is { } fxFrame)
        {
            uint impactFx = ImpactEffectForWeapon(world, def, surfType, 0);
            if (impactFx != 0) world.ScriptFx.Play(impactFx, fxFrame, world.ClientTime);
        }
        WorldSound(world, e, T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, surfType));
        if (frame is { } projFrame && def.projExplosionEffect != 0)
            world.ScriptFx.Play(def.projExplosionEffect, projFrame, world.ClientTime);
        WorldSound(world, e, T6CgMediaSounds.Hash(def.projExplosionSound));
        if (!string.IsNullOrEmpty(def.explosionRumble))
            world.Rumble.PlayRumbleInternal(Encoding.Latin1.GetBytes(def.explosionRumble), false, T6ClientRumble.SourcePosition, 0, origin);
        if (def.explosionCameraShakeDuration != 0 && def.explosionCameraShakeRadius != 0 && world.Engine.cgArray is { } cg)
            world.CameraShake.StartShakeCamera(cg.time, new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]),
                def.explosionCameraShakeScale, def.explosionCameraShakeDuration, origin, def.explosionCameraShakeRadius);
    }

    // ===== EV_CUSTOM_EXPLODE (recovered 0043cea0, switchD caseD_4c, cg_event.cpp 1931-2005) =====
    // CG_ExplosionEvent(MOD_EXPLOSIVE), the impact FX + sound, projExplosionEffect (or 2..5 by period / laserSensor team),
    // then projExplosionSound unless the entity is a 0x4000-flagged one launched 200 ms ago or more.
    void CustomExplosion(T6ClientScriptWorld? world, in Event e, uint weapon)
    {
        Blocked(e.Code, ExplosionRest);
        if (world == null) return;
        var def = defs.Def(weapon);
        ExplosionNotify(world, e, 0xf, defs.Variant(weapon).szInternalName);
        byte[]? image = e.Image;
        int surfType = image?[GL.entityState_s.surfType] ?? 0;
        if (world.ScriptFx.Bound)
        {
            Vector3 poseOrigin = Origin(world, e);
            T6FxScheduling.Frame poseFrame = OrientedFrame(poseOrigin, unchecked((uint)e.Parm));
            if (!def.isLaserSensor)
            {
                uint impactFx = ImpactEffectForWeapon(world, def, surfType, 0);
                if (impactFx != 0) world.ScriptFx.Play(impactFx, poseFrame, world.ClientTime);
            }
            uint projFx = def.projExplosionEffect;
            if (projFx != 0 && image != null)
            {
                if (!def.isLaserSensor)
                {
                    int period = Read32(image, GL.entityState_s.lerp + GL.LerpEntityState.u + 4);
                    projFx = period switch
                    {
                        0x31 => def.projExplosionEffect2,
                        0x32 => def.projExplosionEffect3,
                        0x33 => def.projExplosionEffect5,
                        0x34 => def.projExplosionEffect4,
                        _ => def.projExplosionEffect,
                    };
                }
                else
                {
                    int team = image[GL.entityState_s.un1];
                    var cg = world.Engine.cgArray;
                    int owner = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction)) >> 4;
                    bool enemy = team == 0
                        ? cg != null && cg.clientNum != owner
                        : cg?.nextSnap is { } snap && (uint)snap.ps.clientNum < (uint)cg.clientinfo.Length && team != cg.clientinfo[snap.ps.clientNum].team;
                    if (enemy) projFx = def.projExplosionEffect2;
                }
                if (projFx != 0)
                {
                    int trBase = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    Vector3 baseOrigin = new(BitConverter.ToSingle(image, trBase), BitConverter.ToSingle(image, trBase + 4), BitConverter.ToSingle(image, trBase + 8));
                    int launch = Read32(image, GL.entityState_s.lerp + GL.LerpEntityState.u);
                    world.ScriptFx.Play(projFx, OrientedFrame(baseOrigin, unchecked((uint)e.Parm)), launch != 0 ? launch : world.ClientTime);
                }
            }
        }
        WorldSound(world, e, T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, surfType));
        if (def.projExplosionSound == null) return;
        uint flags = image == null ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        int launchTime = image == null ? 0 : Read32(image, GL.entityState_s.lerp + GL.LerpEntityState.u);
        if ((flags & 0x4000) == 0 || (world.Engine.cgArray?.time ?? e.Time) - launchTime < 200)
            WorldSound(world, e, T6CgMediaSounds.Hash(def.projExplosionSound));
    }

    /// <summary>cg_modNames (recovered 00bd8790): scr_const mod_unknown + mod.</summary>
    static readonly string[] ModNames =
    [
        "mod_unknown", "mod_pistol_bullet", "mod_rifle_bullet", "mod_grenade", "mod_grenade_splash", "mod_projectile",
        "mod_projectile_splash", "mod_melee", "mod_bayonet", "mod_head_shot", "mod_crush", "mod_telefrag", "mod_falling",
        "mod_suicide", "mod_trigger_hurt", "mod_explosive", "mod_impact", "mod_burned", "mod_hit_by_object", "mod_drown", "mod_gas",
    ];

    // ===== CG_ExplosionEvent (recovered 0043c050), its script half =====
    // level notify "explode" (localClientNum, origin, mod, weaponName [, the owner entity when its centity is valid]):
    // the owner is the event entity's lerp.faction owner index. The area query that follows (impulses on physics
    // bodies, destructible events) belongs to the client physics and destructible owners.
    void ExplosionNotify(T6ClientScriptWorld world, in Event e, int mod, string? weaponName)
    {
        if (world.ScriptRuntime is not { Started: true } runtime) return;
        var instance = runtime.Instance;
        uint count = 4;
        if (e.Image is { } image)
        {
            int owner = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction)) >> 4;
            if (ValidCentity(world, owner))
            {
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, owner, 0, 0));
                ++count;
            }
        }
        Vector3 origin = Origin(world, e);
        GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(weaponName ?? ""));
        GscVm.Scr_AddConstString(instance, instance.scr_const![ModNames[mod]]);
        GscVm.Scr_AddVector(instance, [origin.X, origin.Y, origin.Z]);
        GscVm.Scr_AddInt(instance, 0);
        GscVm.Scr_NotifyId(instance, 0, instance.gScrVarPub.levelId, instance.scr_const!["explode"], count);
    }

    // CG_PlaySound(localClientNum, 0x3fe, &cent->pose.origin, 0, false, 1.0, alias): on the world sound entity at the
    // event entity's pose origin. CG_PlaySoundWithHandle rejects alias 0.
    void WorldSound(T6ClientScriptWorld world, in Event e, uint alias)
    {
        if (alias != 0) world.AudioContext.PlayOneShot(new(0, 0x3fe, alias, Origin(world, e), 0, 1));
    }

    // CG_PlaySound(localClientNum, entity, NULL origin, 0, false, 1.0, SND_HashName(name)): on the entity's pose.
    void WeaponSound(T6ClientScriptWorld? world, in Event e, uint weapon, bool playerView,
        Func<T6WeaponDef, string?> other, Func<T6WeaponDef, string?> player)
    {
        if (world == null) return;
        if ((weapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        string? name = (playerView ? player : other)(defs.Def(weapon));
        uint alias = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes(name ?? ""));
        if (alias == 0) return; // CG_PlaySoundWithHandle rejects hash 0
        world.AudioContext.PlayOneShot(new(0, e.Number, alias, Origin(world, e), 0, 1));
    }

    // ===== EV_SOUND_ALIAS (004f1bd4) / EV_SOUND_ALIAS_NOTIFY (004f1c20): CG_PlaySound of loopSoundId on otherEntityNum =====
    // At lerp.pos.trBase, or at the tag configstring 0xa41 + un3 of that entity's DObj when un3 names one.
    void SoundAlias(T6ClientScriptWorld? world, in Event e, bool notifyOnComplete)
    {
        if (world == null || e.Image is not { } image) return;
        int entity = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum));
        uint alias = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId));
        int at = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
        Vector3 origin = new(BitConverter.ToSingle(image, at), BitConverter.ToSingle(image, at + 4), BitConverter.ToSingle(image, at + 8));
        int tagIndex = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.un3));
        if (tagIndex != 0)
        {
            string tag = Encoding.Latin1.GetString(world.Engine.gameState.Get(0xa41 + tagIndex));
            var packet = world.FindPacketEntity(entity);
            bool predicted = entity == world.ClientNum;
            if (!world.HasClientDObj(entity))
                Print($"playsoundontag could not find dobj for ent {entity}");
            else if (world.DObjs.TryTag(new(entity, predicted ? 0 : packet?.Generation ?? 0, predicted, tag, world.ClientTime), out var pose))
                origin = pose.Origin;
            else Print($"playsoundontag could not find tag {tag} on ent {entity}");
        }
        if (alias == 0) return;
        var oneShot = new T6ClientAudioContext.OneShot(0, entity, alias, origin, 0, 1);
        if (notifyOnComplete && world.AudioContext.PlayWithNotifyHandler is { } notifyHandler)
            notifyHandler(oneShot, () =>
            {
                if (world.ScriptRuntime is not { Started: true } runtime) return;
                uint str = runtime.Instance.sl.SL_FindString("sounddone\0"u8);
                if (str != 0) GscVm.CScr_NotifyNum(runtime.Instance, 0, entity, 0, str, 0);
            });
        else
            world.AudioContext.PlayOneShot(oneShot);
    }

    // ---- effects ----

    // cent->pose.origin, which CG_CheckEvents brought to cg.time before the entity's events (CG_CalcEntityLerpPositions
    // and CG_LinkTransformForEntity): what CG_EntityEvent (0043cea0) gives the position rumbles (0x71 / 0x73), CG_PlayFx
    // (FX_PlayOrientedEffect at cent->pose.origin) and, through CG_PlaySound's null origin, the weapon sounds.
    // EV_SOUND_ALIAS alone reads nextState.lerp.pos.trBase (SoundAlias).
    Vector3 Origin(T6ClientScriptWorld world, in Event e)
    {
        if (e.Lane is Source.Predicted or Source.Unpredictable)
            return e.State is { } state ? state.Origin : default;
        return world.CentPose(e.Number).Origin;
    }

    static byte[] RumbleName(T6ClientScriptWorld world, int index) => world.Rumble.ConfigString(index);

    // ===== CG_PlayFx (recovered 0043c970) =====
    // Effect configstring 0x636 + parm (1..0xc3) at the centity's pose origin, oriented by lerp.apos.trBase.
    void PlayFx(T6ClientScriptWorld? world, in Event e)
    {
        if (world == null || e.Image is not { } image) return;
        if ((uint)(e.Parm - 1) >= 0xc3)
        {
            Print($"ERROR: CG_PlayFx called with invalid effect id {e.Parm}");
            return;
        }
        if (!world.ScriptFx.Bound) { Blocked(e.Code, "the client FX scene is not mounted in this host"); return; }
        int at = GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase;
        Span<float> angles = [BitConverter.ToSingle(image, at), BitConverter.ToSingle(image, at + 4), BitConverter.ToSingle(image, at + 8)];
        Span<float> axis = stackalloc float[9], q = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        GscBuiltinsCommon.AxisToQuat(axis, q);
        world.ScriptFx.Play(world.ScriptFx.Definition(e.Parm), new(Origin(world, e), new(q[0], q[1], q[2], q[3])), world.ClientTime);
    }

    // LAB_0043d6c8 of CG_EntityEvent: an event of the predicted client that arrived for another one.
    void JustForClient(int code, int client) =>
        Print($"Event {T6EntityEventNames.Name(code)} just for client {client} was received by a different client");

    // ===== CG_UseOffHand (004c97b0): a player's offhand throw =====
    // The weapon's fire sound at tag_flash of the view model (the viewed player) or of the entity's DObj, else at the
    // entity's trajectory; the viewed player's preparation effects bolt to the view model.
    void UseOffHand(T6ClientScriptWorld? world, in Event e, bool playerView)
    {
        if (world == null || e.Type != 1) return;
        uint weapon = unchecked((uint)e.Parm);
        if ((weapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(weapon);
        var cg = world.Engine.cgArray;
        bool viewed = cg?.nextSnap is { } next && e.Number == next.ps.clientNum;
        Vector3? origin = null;
        if (viewed) origin = world.DObjs.SampleTag(new(0x700, 0, false, "tag_flash", world.ClientTime))?.Origin;
        else if (world.FindPacketEntity(e.Number) is { } packet && world.HasClientDObj(e.Number))
            origin = world.DObjs.SampleTag(new(e.Number, packet.Generation, false, "tag_flash", world.ClientTime))?.Origin;
        if (origin == null)
        {
            // nextState.lerp.pos at cg.time (its base for a stationary or interpolated trajectory).
            if (e.Image is { } image)
                origin = T6MissilePresentation.Evaluate(new T6MissilePresentation.State(e.Number, e.Generation, image, false, 0, null).Pos,
                    world.ClientTime, name => { var dvars = world.Engine.Dvars!; return dvars.GetFloat(dvars.FindVar(Encoding.Latin1.GetBytes(name))); });
            else origin = e.State?.Origin ?? default;
        }
        uint alias = T6SndEmitterCommands.HashName(Encoding.Latin1.GetBytes((playerView ? def.fireSoundPlayer : def.fireSound) ?? ""));
        if (alias != 0) world.AudioContext.PlayOneShot(new(0, e.Number, alias, origin.Value, 0, 1));
        if (playerView && (def.tagFlash_preparationEffect != 0 || def.tagFx_preparationEffect != 0))
        {
            if (world.ScriptFx.Bound)
            {
                if (def.tagFlash_preparationEffect != 0)
                    world.ScriptFx.PlayOnTag(def.tagFlash_preparationEffect, 0x700, "tag_flash");
                if (def.tagFx_preparationEffect != 0)
                    world.ScriptFx.PlayOnTag(def.tagFx_preparationEffect, 0x700, "tag_fx");
            }
            else
                Blocked(e.Code, "the preparation effects bolted to the view model (CG_PlayBoltedEffect on tag_flash / tag_fx); its sound is played");
        }
    }

    // ===== CG_PlayFxOnTag (recovered 0043c9e0) =====
    // Configstring 0x6fa + parm is "%03d%s": the effect id and the tag; CG_PlayBoltedEffect on the entity's DObj.
    void PlayFxOnTag(T6ClientScriptWorld? world, in Event e)
    {
        if (world == null) return;
        byte[] pair = world.Engine.gameState.Get(0x6fa + e.Parm).ToArray();
        if (pair.Length < 3) return;
        int id = pair[2] - 0x14d0 + (pair[1] + pair[0] * 10) * 10;
        if ((uint)(id - 1) >= 0xc3) return; // cgs.fxs[id] is NULL outside the registered effects
        if (!world.ScriptFx.Bound) { Blocked(e.Code, "the client FX scene is not mounted in this host"); return; }
        string tag = Encoding.Latin1.GetString(pair, 3, pair.Length - 3).TrimEnd('\0');
        world.ScriptFx.PlayOnTag(world.ScriptFx.Definition(id), e.Number, tag);
    }

    // ===== EV_DTP_LAND (recovered cg_event.cpp 1561-1599) =====
    // Without perk 38: the land sound and the slide loop. Always: the "dtp_rumble" rumble on
    // the entity, the arm slide / puff effects (cgMedia effects, blocked) and the "dtp_land" notify with the local client.
    void DtpLand(T6ClientScriptWorld? world, in Event e, LuiCodCgame? cg, int client, bool playerView)
    {
        if (world == null) return;
        bool perk = cg != null && (uint)client < (uint)cg.clientinfo.Length && cg.ClientHasPerk(client, 0x26, LuiCod.VisWeaponHasPerk);
        if (!perk)
        {
            Vector3 origin = Origin(world, e);
            if (playerView && (world.Game.SessionModeStateForPmove & 0x10) != 0)
            {
                if (world.ScriptRuntime is { Started: true } zmRuntime)
                {
                    GscVm.Scr_AddInt(zmRuntime.Instance, e.Parm);
                    Notify(world, e.Number, "dtplandsoundplayer", 1);
                }
            }
            else
            {
                EntitySound(world, e.Number, T6CgMediaSounds.DtpLandSound(e.Parm, playerView), origin);
            }
            EntitySound(world, e.Number, T6CgMediaSounds.DtpSlideLoopSound(e.Parm, playerView), origin);
        }
        world.Rumble.PlayRumbleInternal("dtp_rumble"u8, false, T6ClientRumble.SourceEntity, e.Number, default);
        if (world.ScriptFx.Bound)
        {
            if (playerView)
            {
                uint slide1 = NamedFx(world, "bio/player/fx_player_arm_dust_slide");
                uint slide2 = NamedFx(world, "bio/player/fx_player_arm_dust_slide_rk");
                if (slide1 != 0) world.ScriptFx.PlayOnTag(slide1, 0x700, "j_elbow_le");
                if (slide2 != 0) world.ScriptFx.PlayOnTag(slide2, 0x700, "j_wrist_le");
            }
            else
            {
                uint puff = NamedFx(world, "bio/player/fx_player_dust_inair");
                if (puff != 0) world.ScriptFx.PlayOnTag(puff, e.Number, "j_elbow_le");
            }
        }
        else
            Blocked(e.Code, "the arm slide / puff effects (cgMedia.fxDtpArmSlide*, fxPuff); the sounds, the rumble and the dtp_land notify are delivered");
        if (world.ScriptRuntime is { Started: true } runtime)
        {
            GscVm.Scr_AddInt(runtime.Instance, 0);
            Notify(world, e.Number, "dtp_land", 1);
        }
    }

    // ===== CG_ItemPickup (source_part22.cpp 1545-1564) =====
    void ItemPickup(T6ClientScriptWorld? world, uint weapon)
    {
        if (WeaponSelect is not { } select || PredictedPlayerState?.Invoke() is not { } ps) return;
        var def = defs.Def(weapon);
        if (def.weapClass == T6WeapClass.WEAPCLASS_ITEM) return;
        if (def.offhandClass == T6OffhandClass.OFFHAND_CLASS_NONE)
        {
            if (select.WeaponSelect == 0 || (select.WeaponSelect & 0xff) == 0)
                select.SelectWeaponIndex(weapon, ps, defs);
        }
        else
        {
            int offhandPrimary = world?.PredictedPlayerState is { Length: >= GL.playerState_s.offhandPrimary + 4 } psImg
                ? BinaryPrimitives.ReadInt32LittleEndian(psImg.AsSpan(GL.playerState_s.offhandPrimary)) : 0;
            if (select.EquippedOffHand == 0 || (select.EquippedOffHand & 0xff) == 0 || offhandPrimary == 1)
            {
                select.SetEquippedOffHand(weapon);
                select.Cgame?.MenuShowNotify(1);
            }
        }
    }

    // ===== CG_CheckForAirburstReset (cg_weapons.cpp 1109-1155) =====
    void CheckForAirburstReset(LuiCodCgame? cg)
    {
        if (cg == null) return;
        var ps = PredictedPlayerState?.Invoke() ?? snapshotState;
        if (ps == null) return;
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            uint w = ps.HeldWeapons[i].Weapon;
            uint idx = w & 0xff;
            if (w != 0 && idx != 0 && idx < defs.LastParsedWeaponIndex + 1 && defs.Def(w).bAirburstWeapon)
                return;
        }
        cg.airburstMarkDistance = 0;
    }

    // ===== CG_PullBackWeapon (cg_weapons.cpp 3675-3695) =====
    void PullBackWeapon(T6ClientScriptWorld world, uint weapon)
    {
        if ((weapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(weapon);
        if (def.tagFlash_preparationEffect == 0 && def.tagFx_preparationEffect == 0) return;
        if (!world.ScriptFx.Bound) return;
        if (def.tagFlash_preparationEffect != 0)
            world.ScriptFx.PlayOnTag(def.tagFlash_preparationEffect, 0x700, "tag_flash");
        if (def.tagFx_preparationEffect != 0)
            world.ScriptFx.PlayOnTag(def.tagFx_preparationEffect, 0x700, "tag_fx");
    }

    // ===== CG_EjectWeaponBrass (cg_weapons.cpp 1273-1321) =====
    void EjectWeaponBrass(T6ClientScriptWorld? world, in Event e, bool playerView)
    {
        if (e.Type == 1 || e.Type >= 0x15 || world == null || !world.ScriptFx.Bound) return;
        uint idx = e.Weapon & 0xff;
        if (e.Weapon == 0 || idx == 0 || idx >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(e.Weapon);
        int handle = playerView ? 0x700 : e.Number;
        uint fxDef = playerView ? def.viewShellEjectEffect : def.worldShellEjectEffect;
        if (fxDef != 0) world.ScriptFx.PlayOnTag(fxDef, handle, "tag_brass");
    }

    // ===== CG_MeleeBloodEvent (cg_weapons.cpp 3030-3089) =====
    void MeleeBloodEvent(T6ClientScriptWorld? world, in Event e, uint heldWeapon)
    {
        if (e.Parm is not (1 or 2) || world == null) return;
        if (!world.ScriptFx.Bound) { Blocked(e.Code, "CG_MeleeBloodEvent (the blood on the viewed player's screen)"); return; }
        string tag = e.Parm == 1 ? "tag_knife_fx" : "tag_bayonet";
        var def = MeleeDef(world, e, true, heldWeapon);
        uint fxDef = def?.meleeImpactEffect ?? 0;
        if (fxDef == 0) fxDef = def?.meleeImpactNoBloodEffect ?? 0;
        if (fxDef == 0) fxDef = NamedFx(world, "impacts/fx_flesh_hit_knife_mp");
        if (fxDef == 0) fxDef = NamedFx(world, "impacts/fx_flesh_hit_knife_noblood");
        if (fxDef != 0) world.ScriptFx.PlayOnTag(fxDef, 0x700, tag);
    }

    // ===== EV_NIGHTVISION_WEAR / EV_NIGHTVISION_REMOVE (cg_event.cpp 1359-1388) =====
    void NightVisionSound(T6ClientScriptWorld? world, in Event e, uint heldWeapon, bool playerView, bool wear)
    {
        if (world == null || (heldWeapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(heldWeapon);
        if (playerView)
        {
            string? playerSound = wear ? def.nightVisionWearSoundPlayer : def.nightVisionRemoveSoundPlayer;
            uint psEFlags = e.State?.EFlags ?? snapshotState?.EFlags ?? 0;
            if ((psEFlags & 0x300u) != 0 || string.IsNullOrEmpty(playerSound))
                EntitySound(world, e.Number, T6CgMediaSounds.Hash(wear ? T6CgMediaSounds.NightVisionOn : T6CgMediaSounds.NightVisionOff), Origin(world, e));
            EntitySound(world, e.Number, T6CgMediaSounds.Hash(playerSound), Origin(world, e));
        }
        else
            EntitySound(world, e.Number, T6CgMediaSounds.Hash(wear ? def.nightVisionWearSound : def.nightVisionRemoveSound), Origin(world, e));
    }

    // ===== CG_IsClientControlledMissile (cg_weapons.cpp 2967-2985) =====
    bool IsClientControlledMissile(T6ClientScriptWorld world)
    {
        byte[]? psImg = world.PredictedPlayerState;
        if (psImg == null || psImg.Length < GL.playerState_s.viewlocked_entNum + 2) return false;
        uint eFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(psImg.AsSpan(GL.playerState_s.eFlags2));
        short viewlocked = BinaryPrimitives.ReadInt16LittleEndian(psImg.AsSpan(GL.playerState_s.viewlocked_entNum));
        if ((eFlags2 & 0x10000000u) == 0 || viewlocked == 0x3ff) return false;
        var packet = world.FindPacketEntity(viewlocked);
        if (packet == null) return false;
        uint w = BinaryPrimitives.ReadUInt32LittleEndian(packet.Image.AsSpan(GL.entityState_s.weapon));
        uint idx = w & 0xff;
        return w != 0 && idx != 0 && idx < defs.LastParsedWeaponIndex + 1 && defs.Def(w).guidedMissileType == 2; // MISSILE_GUIDANCE_HELLFIRE
    }

    // ===== EV_BOLT_IMPACT (cg_event.cpp 1663-1692) =====
    void BoltImpact(T6ClientScriptWorld? world, in Event e, uint heldWeapon)
    {
        if (world == null || e.Image is not { } image) return;
        if ((heldWeapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(heldWeapon);
        int surfType = image[GL.entityState_s.surfType];
        uint sound = T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, surfType, 0, out _);
        if (world.ScriptFx.Bound)
        {
            uint fxDef = ImpactEffectForWeapon(world, def, surfType, 0);
            if (fxDef != 0)
            {
                int ground = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.groundEntityNum));
                int groundType = ValidCentity(world, ground) ? CentType(world, ground) : 0;
                if (groundType is 1 or 2 or 0x10 or 0x12)
                {
                    string? bone = MapHitLocationToRagdollBoneName(image[GL.entityState_s.index]);
                    world.ScriptFx.PlayOnTag(fxDef, ground, bone ?? "");
                }
                else
                {
                    int at = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    Vector3 pos = new(BitConverter.ToSingle(image, at), BitConverter.ToSingle(image, at + 4), BitConverter.ToSingle(image, at + 8));
                    world.ScriptFx.Play(fxDef, OrientedFrame(pos, unchecked((uint)e.Parm)), world.ClientTime);
                }
            }
        }
        WorldSound(world, e, sound);
    }

    // ===== EV_BOLT_IMPALE (cg_event.cpp 1693-1740) =====
    void BoltImpale(T6ClientScriptWorld? world, in Event e, uint heldWeapon)
    {
        if (world == null || (heldWeapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        var def = defs.Def(heldWeapon);
        uint sound = T6CgMediaSounds.ImpactSound(world.Game.Database.Memory, def, 7, 0, out _);
        if (world.ScriptFx.Bound)
        {
            uint fxDef = ImpactEffectForWeapon(world, def, 7, 0);
            if (fxDef != 0)
                world.ScriptFx.Play(fxDef, OrientedFrame(Origin(world, e), unchecked((uint)e.Parm)), world.ClientTime);
        }
        WorldSound(world, e, sound);
    }

    // ===== EV_PROJECTILE_PASS_THROUGH (cg_event.cpp 1887-1925) =====
    void ProjectilePassThrough(T6ClientScriptWorld? world, in Event e, uint heldWeapon)
    {
        if (world == null || e.Image is not { } image || !world.ScriptFx.Bound) return;
        if ((heldWeapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        int other = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum));
        if (!ValidCentity(world, other) || CentType(world, other) is not (1 or 2 or 0x10 or 0x12)) return;
        uint fxDef = defs.Def(heldWeapon).projExplosionEffect2;
        if (fxDef == 0) return;
        string? bone = MapHitLocationToRagdollBoneName(image[GL.entityState_s.index]);
        if (bone != null && world.HasClientDObj(other))
        {
            if (world.ScriptFx.PlayOnTag(fxDef, other, bone) != 0) return;
        }
        int u = GL.entityState_s.lerp + GL.LerpEntityState.u;
        Vector3 pos = new(BitConverter.ToSingle(image, u + 12), BitConverter.ToSingle(image, u + 16), BitConverter.ToSingle(image, u + 20));
        world.ScriptFx.Play(fxDef, OrientedFrame(pos, unchecked((uint)e.Parm)), world.ClientTime);
    }

    // ===== CG_ImpactEffectForWeapon (cg_weapons.cpp 2764-2924), its FX half =====
    static uint ImpactEffectForWeapon(T6ClientScriptWorld world, T6WeaponDef def, int surfType, int impactFlags) =>
        ImpactEffectForWeapon(world.Game.Database, def, surfType, impactFlags);

    internal static uint ImpactEffectForWeapon(XAssetDatabase db, T6WeaponDef def, int surfType, int impactFlags)
    {
        int type = (impactFlags & 8) != 0 ? 1 : (int)def.impactType;
        bool exit = (impactFlags & 4) != 0;
        bool smallOverride = (impactFlags & 8) != 0;
        int tableIndex = type switch
        {
            1 => exit ? 1 : (smallOverride ? 2 : 0),
            2 => exit ? 4 : 3,
            3 => exit ? 8 : 7,
            4 => exit ? 10 : 9,
            5 => exit ? 6 : 5,
            6 => 0xb,
            7 or 8 => 0xc,
            9 => 0xd,
            10 => 0xe,
            0xb => 0xf,
            0xc => 0x10,
            0xd => 0x11,
            0xe => exit ? 0x13 : (smallOverride ? 2 : 0x13),
            0xf => 0x14,
            _ => -1,
        };
        return tableIndex < 0 ? 0u : ImpactTableFx(db, tableIndex, surfType, impactFlags);
    }

    internal static uint ResolveImpactFxHeader(XAssetDatabase db)
    {
        if (db.Find(XAssetType.ImpactFx, "") is { Header: not 0 } empty) return empty.Header;
        if (db.Find(XAssetType.ImpactFx, "default") is { Header: not 0 } def) return def.Header;
        foreach (var entry in db.AssetsOfType(XAssetType.ImpactFx))
            if (entry.Header != 0) return entry.Header;
        return 0u;
    }

    // cgMedia.fx->table[tableIndex] (CG_RegisterImpactEffects_FastFile: DB_FindXAssetHeader(ASSET_TYPE_IMPACT_FX, "")).
    static uint ImpactTableFx(T6ClientScriptWorld world, int tableIndex, int surfType, int impactFlags) =>
        ImpactTableFx(world.Game.Database, tableIndex, surfType, impactFlags);

    internal static uint ImpactTableFx(XAssetDatabase db, int tableIndex, int surfType, int impactFlags)
    {
        if ((uint)tableIndex >= 22 || (uint)surfType >= 32) return 0u;
        uint header = ResolveImpactFxHeader(db);
        if (header == 0) return 0u;
        var mem = db.Memory;
        uint tablePtr = mem.U32(header + L.FxImpactTable.table);
        if (tablePtr == 0) return 0u;
        uint entry = tablePtr + (uint)(tableIndex * L.FxImpactEntry.Size);
        if (surfType != 7)
            return mem.U32(entry + L.FxImpactEntry.nonflesh + (uint)(surfType * 4));
        int fleshIdx = ((impactFlags & 1) * 2) | ((impactFlags & 2) != 0 ? 1 : 0);
        return mem.U32(entry + L.FxImpactEntry.flesh + (uint)(fleshIdx * 4));
    }

    static uint NamedFx(T6ClientScriptWorld world, string name) =>
        world.Game.Database.Find(XAssetType.Fx, name)?.Header ?? 0u;

    static T6FxScheduling.Frame OrientedFrame(Vector3 origin, uint dirByte)
    {
        var o = T6ClientSmokeGrenades.Axis(dirByte);
        Span<float> axis = [o.Forward.X, o.Forward.Y, o.Forward.Z, o.Right.X, o.Right.Y, o.Right.Z, o.Up.X, o.Up.Y, o.Up.Z];
        Span<float> q = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, q);
        return new(origin, new(q[0], q[1], q[2], q[3]));
    }

    static T6FxScheduling.Frame AnglesFrame(Vector3 origin, Vector3 angles)
    {
        Span<float> a = [angles.X, angles.Y, angles.Z];
        Span<float> axis = stackalloc float[9], q = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis(a, axis);
        GscBuiltinsCommon.AxisToQuat(axis, q);
        return new(origin, new(q[0], q[1], q[2], q[3]));
    }

    // ===== MapHitLocationToRagdollBoneName (DynEntity_client.cpp 3079-3144; hitLocation_t in ghidra_types.h 19722) =====
    static string? MapHitLocationToRagdollBoneName(int hitLoc) => hitLoc switch
    {
        1 or 2 => "j_head",           // HITLOC_HELMET (1) / HITLOC_HEAD (2)
        3 => "j_neck",                // HITLOC_NECK (3)
        4 => "j_spineupper",          // HITLOC_TORSO_UPR (4)
        6 => "j_spinelower",          // HITLOC_TORSO_LWR (6)
        7 => "j_elbow_ri",            // HITLOC_R_ARM_UPR (7)
        8 => "j_elbow_le",            // HITLOC_L_ARM_UPR (8)
        9 or 11 => "j_wrist_ri",      // HITLOC_R_ARM_LWR (9) / HITLOC_R_HAND (11)
        10 or 12 => "j_wrist_le",     // HITLOC_L_ARM_LWR (10) / HITLOC_L_HAND (12)
        13 => "j_knee_ri",            // HITLOC_R_LEG_UPR (13)
        14 => "j_knee_le",            // HITLOC_L_LEG_UPR (14)
        15 or 17 => "j_ankle_ri",     // HITLOC_R_LEG_LWR (15) / HITLOC_R_FOOT (17)
        16 or 18 => "j_ankle_le",     // HITLOC_L_LEG_LWR (16) / HITLOC_L_FOOT (18)
        20 => "tag_weapon_left",      // HITLOC_SHIELD (20)
        _ => null,
    };

    static float DvarFloat(ILuiCodDvars dvars, ReadOnlySpan<byte> name)
    {
        uint d = dvars.FindVar(name);
        return d != 0 ? dvars.GetFloat(d) : 0f;
    }

    static int DvarInt(ILuiCodDvars dvars, ReadOnlySpan<byte> name)
    {
        uint d = dvars.FindVar(name);
        return d != 0 ? dvars.GetInt(d) : 0;
    }

    static short Read16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset, 2));
    static int Read32(byte[] image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset, 4));
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The cgame's entity event dispatcher (CG_EntityEvent); a world without a client has none.</summary>
    internal T6ClientEntityEvents? EntityEvents { get; set; }
    // gbFootstepDoSound / gbFootstepDoFootstepFX: what the playAIFootstep callback leaves for CG_ProcessFootstepEvents.
    internal bool FootstepDoSound = true, FootstepDoFootstepFX = true;

    public void ProcessFootstepEvents() => EntityEvents?.ProcessFootstepEvents();
}

// The footstep callback's answers (CG_ProcessFootstepEvents sets both before playAIFootstep and reads them after).
internal static class T6ClientFootstepBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c2120 (recovered 004821c0): CScr_FootstepDoNothing =====
        GscNatives.Register(0x007c2120, (GscBuiltinFunction)(instance => Set(instance, 0x007c2120, false, false)));
        // ===== t6mp 007c2130 (recovered 004821d0): CScr_FootstepDoEverything =====
        GscNatives.Register(0x007c2130, (GscBuiltinFunction)(instance => Set(instance, 0x007c2130, true, true)));
        // ===== t6mp 007c2140 (recovered 004821e0): CScr_FootstepDoSound =====
        GscNatives.Register(0x007c2140, (GscBuiltinFunction)(instance => Set(instance, 0x007c2140, true, null)));
        // ===== t6mp 007c2150 (recovered 004821f0): CScr_FootstepDoFootstepFX =====
        GscNatives.Register(0x007c2150, (GscBuiltinFunction)(instance => Set(instance, 0x007c2150, null, true)));
        // ===== t6mp 007c2080 / t6zm 007c1660: usefootsteptable(aiTypeIndex, table) =====
        // ===== t6mp 007c20d0 / t6zm 007c16b0: usefootstepfxtable(aiTypeIndex, table) =====
        // The index argument is narrowed to its low byte; index 0 or an unloaded AI type does nothing, otherwise the
        // type's +24 (FootstepTableDef, asset 57) / +28 (FootstepFXTableDef, asset 58) becomes
        // DB_FindXAssetHeader(type, table, allowCreateDefault 1).
        GscNatives.Register(0x007c2080, (GscBuiltinFunction)(instance => UseTable(instance, 0x007c2080, fx: false)));
        GscNatives.Register(0x007c20d0, (GscBuiltinFunction)(instance => UseTable(instance, 0x007c20d0, fx: true)));
        GscNatives.Register(0x007c2160, (GscBuiltinFunction)SetDemoLockOnValues);
        // ===== t6mp 007c2050 (recovered 004820b0): CScr_ScriptCallbackOnFootstepEvent(aiTypeIndex) =====
        // The low byte of argument 0 selects the AI type; index 0 or an unloaded type does nothing, otherwise the type's
        // bAITypeGeneratesFootstepCallback (+64) is set: CG_ProcessFootstepEvents then runs playAIFootstep for its steps.
        GscNatives.Register(0x007c2050, (GscBuiltinFunction)(instance =>
        {
            byte index = unchecked((byte)GscVm.Scr_GetInt(instance, 0));
            if (index != 0 && T6ClientEntityQueryBuiltins.World(instance, 0x007c2050).AIType(index) is { } type)
                type.GeneratesFootstepCallback = true;
        }));
    }

    // ===== t6mp 007c2160 / t6zm 007c1740: setdemolockonvalues(aiTypeIndex, f, i, f, f, i, f, f) =====
    // The low byte of argument 0 selects the AI type; index 0 or an unloaded type reads nothing else. The values are read
    // and stored in argument order into the type's +0x24..+0x3c.
    static void SetDemoLockOnValues(GscInstance instance)
    {
        byte index = unchecked((byte)GscVm.Scr_GetInt(instance, 0));
        if (index == 0 || T6ClientEntityQueryBuiltins.World(instance, 0x007c2160).AIType(index) is not { } type) return;
        type.DemoLockOn24 = (float)GscVm.Scr_GetFloat(instance, 1);
        type.DemoLockOn28 = GscVm.Scr_GetInt(instance, 2);
        type.DemoLockOn2C = (float)GscVm.Scr_GetFloat(instance, 3);
        type.DemoLockOn30 = (float)GscVm.Scr_GetFloat(instance, 4);
        type.DemoLockOn34 = GscVm.Scr_GetInt(instance, 5);
        type.DemoLockOn38 = (float)GscVm.Scr_GetFloat(instance, 6);
        type.DemoLockOn3C = (float)GscVm.Scr_GetFloat(instance, 7);
    }

    static void UseTable(GscInstance instance, uint address, bool fx)
    {
        byte index = unchecked((byte)GscVm.Scr_GetInt(instance, 0));
        string table = System.Text.Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
        T6ClientEntityQueryBuiltins.World(instance, address).UseActorFootstepTable(index, table, fx);
    }

    static void Set(GscInstance instance, uint address, bool? sound, bool? effects)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, address);
        if (sound is { } doSound) world.FootstepDoSound = doSound;
        if (effects is { } doEffects) world.FootstepDoFootstepFX = doEffects;
    }
}
