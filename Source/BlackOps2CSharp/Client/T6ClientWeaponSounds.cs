using System.Numerics;

namespace T6.Game;

// ============================================================================
// The cgame's weapon sounds, transcribed from the retail client (recovered sources in I:\github\BlackOps2):
//
//   BG_GetOverriddenSound           00876490 (source_part11.cpp:1290)  the attachment soundOverrides bitmask
//   BG_AttachmentOverridesSound     00876470 (source_part09.cpp:2771)
//   BG_FireFinalKillcamSound        00876580 (bg_weapons_util.cpp:83)
//   BG_FireSoundStart               008765d0 (bg_weapons_util.cpp:107)
//   CG_FireWeapon (the sound half)  004c19f0 (cg_weapons.cpp:1542)     the CG_WeaponFireSingle arguments
//   CG_WeaponFireSingle             004c3060 (cg_weapons.cpp:5642)     direct shot or the automatic-fire simulation
//   CG_SndWeaponFire                004c2430 (source_part24.cpp:2724)  the fire / fire-start alias and the shell casing
//   CG_SndPingAutoSim               004c28c0 (source_part24.cpp:2490)  g_snd_autosims[64]
//   CG_SndUpdateAutoSim             004c2ae0 (cg_weapons.cpp:4581)     the simulated shots, snd_autosim_window masking
//   CG_UpdateLoopingFireSounds      0049ed80 (cg_sound.cpp:1851)       full-auto fire loops, the vehicle and gunner seats
//   CG_UpdateMinigunSpin            004baeb0 (cg_weapons.cpp:4821)     the clientinfo spin lerps the spin sounds read
//   CG_UpdateMinigunSounds          004ba950 (source_part26.cpp:259)
//   CG_UpdateJetgunSounds           004ba4c0 (source_part26.cpp:9)
//   CG_UpdateMinigunTurretSounds    004b9fc0 (cg_weapons.cpp:4922)     from CG_Turret_UpdateMinigun 004331c0
//   CG_Turret_UpdateTurretRotationSound 0049f360 (cg_sound.cpp:1811)
//   CG_Turret_OverheatUpdate        00432e20 (cg_ents_mp.cpp:1977)     the sound (the bolted effect is not ported)
//   CG_FlameSourceUpdate            0049e8f0 (cg_sound.cpp:42) with Flame_Class_Source_Sound 0076a8f0 (flame_sound.cpp)
//   CG_RangeFinderUpdate's sound    004b02c0 (cg_weapon_attachments.cpp:186)
//
// Every sound goes through SND_PlayInternal / SND_Playback (ISoundSink.Play): a looping alias already playing on the same
// entity continues (SND_ContinueLoopingSound 007c1540) and a looping voice nobody continued during a sound frame fades
// out over its alias fadeOut or stops (SNDL_UpdateLoopingSounds 007cb2a0, ISoundSink.EndLoopFrame). That is the retail
// lifetime of every loop here; CG_PumpEntityLoopSound (cg_sound.cpp:506) only carries entityState.loopSoundId.
//
// Retail floats used below (decoded from the data image): DCONSTcg_hudSplitscreenCompassScale = 1.0,
// DCONSTcg_hudLegacySplitscreenScale = 2.0, MINIMUM_Z_NEAR_DEPTHHACK = 0.1, DCONSTshardShatterSizeLimitScale = 0.2,
// ACTOR_MAX_LOOK_PITCH_RATE = 0.8, __real_3f7fff00 = 0.99998474, __real_37803e84 = 1.5288e-05,
// recovered_float32_from_bits(0x3f060a92) = 0.52359879 (pi / 6).
// ============================================================================

/// <summary>eAttachmentOverrideSounds and the attachment-unique sound override (BG_GetOverriddenSound).</summary>
internal static class T6WeaponSoundOverride
{
    internal const int Fire = 0, FirePlayer = 1, FireLoop = 2, FireLoopPlayer = 3, FireLoopEnd = 4, FireLoopEndPlayer = 5,
        FireStart = 6, FireStop = 7, FireStartPlayer = 8, FireStopPlayer = 9, FireLast = 10, FireLastPlayer = 11;

    // attachmentOverrideSoundFieldOffsets (00bdb54c, 12 ints in the data image): 0x100, 0x104, ... 0x12c, the
    // WeaponAttachmentUnique sound names in enumerator order.
    static string? Field(T6WeaponAttachmentUnique unique, int soundOverride) => soundOverride switch
    {
        Fire => unique.fireSound,
        FirePlayer => unique.fireSoundPlayer,
        FireLoop => unique.fireLoopSound,
        FireLoopPlayer => unique.fireLoopSoundPlayer,
        FireLoopEnd => unique.fireLoopEndSound,
        FireLoopEndPlayer => unique.fireLoopEndSoundPlayer,
        FireStart => unique.fireStartSound,
        FireStop => unique.fireStopSound,
        FireStartPlayer => unique.fireStartSoundPlayer,
        FireStopPlayer => unique.fireStopSoundPlayer,
        FireLast => unique.fireLastSound,
        FireLastPlayer => unique.fireLastSoundPlayer,
        _ => throw new ArgumentOutOfRangeException(nameof(soundOverride)),
    };

    /// <summary>SND_HashName: 0 for a NULL or empty name.</summary>
    internal static uint Hash(string? name) => T6CgMediaSounds.Hash(name);

    // ===== 00876470: BG_AttachmentOverridesSound =====
    static bool AttachmentOverridesSound(int soundOverride, T6WeaponAttachmentUnique? attachment, T6WeaponAttachmentUnique baseAttachment) =>
        attachment != null && attachment.Address != baseAttachment.Address &&
        ((uint)attachment.soundOverrides & 1u << (soundOverride & 0x1f)) != 0;

    // ===== 00876490: BG_GetOverriddenSound(weapon, weapVariantDef, soundOverride, defaultSound) =====
    // Only a weapon with attachments (attachments[0] != NULL) that does not ignore them, and whose base unique
    // (attachmentUniques[0]) flags the override, looks further: a silencer's unique (attachmentUniques[0x17]) first, then
    // the first of the weapon's three uniques (BG_GetWeaponAttachmentUniques) other than the base one that flags it.
    // When none does, the default name is taken.
    internal static uint GetOverriddenSound(IT6WeaponDefs defs, uint weapon, int soundOverride, string? defaultSound)
    {
        var variant = defs.Variant(weapon);
        if (defs.AttachmentOrNull(weapon, 0) == null || variant.bIgnoreAttachments)
            return Hash(defaultSound);
        var uniques = T6BgWeapons.AttachmentUniques(defs, weapon);                                 // 008764d2 008756a0
        var baseAttachment = defs.AttachmentUniqueOrNull(weapon, 0)
            ?? throw new T6WeaponTrap(0x008764e0, $"weapon {weapon & 0xff}: attachmentUniques[0] is NULL (retail reads its soundOverrides)");
        uint bit = 1u << (soundOverride & 0x1f);
        if (((uint)baseAttachment.soundOverrides & bit) == 0)
            return Hash(defaultSound);
        if (T6BgWeapons.WeaponHasAttachment(defs, weapon, T6AttachmentType.ATTACHMENT_SILENCER))  // 00876505 008755e0
        {
            var silencer = defs.AttachmentUniqueOrNull(weapon, 0x17);
            if (AttachmentOverridesSound(soundOverride, silencer, baseAttachment))
                return Hash(Field(silencer!, soundOverride));
        }
        for (int i = 0; i < 3; ++i)
        {
            var unique = uniques[i];
            if (unique != null && unique.Address != baseAttachment.Address && ((uint)unique.soundOverrides & bit) != 0)
                return Hash(Field(unique, soundOverride));
        }
        return Hash(defaultSound);
    }

    // ===== 00876580: BG_FireFinalKillcamSound =====
    internal static uint FireFinalKillcamSound(IT6WeaponDefs defs, uint weapon)
    {
        var def = defs.Def(weapon);
        uint alias = GetOverriddenSound(defs, weapon, Fire, def.fireKillcamSound);
        return alias != 0 ? alias : GetOverriddenSound(defs, weapon, Fire, def.fireSound);
    }

    // ===== 008765d0: BG_FireSoundStart(weapon, player) =====
    internal static uint FireSoundStart(IT6WeaponDefs defs, uint weapon, bool player)
    {
        var def = defs.Def(weapon);
        return player
            ? GetOverriddenSound(defs, weapon, FireStartPlayer, def.fireStartSoundPlayer)
            : GetOverriddenSound(defs, weapon, FireStart, def.fireStartSound);
    }
}

/// <summary>
/// The cgame weapon sound owner of one local client: the fire events' sounds, the automatic-fire simulation and the
/// per-frame weapon loops (full-auto fire, minigun / jetgun spin, turrets). <see cref="Frame"/> runs once a client frame.
/// </summary>
internal sealed class T6ClientWeaponSounds
{
    /// <summary>The sound system calls the cgame makes (SND_PlayInternal and the sound commands).</summary>
    internal interface ISoundSink
    {
        /// <summary>SND_PlayInternal / SND_Playback (volume 1): the playback id, or -1. A looping alias already playing on
        /// <paramref name="entity"/> continues there (SND_ContinueLoopingSound) and takes the new origin.</summary>
        int Play(uint alias, int entity, Vector3 origin, int fadeMs);
        /// <summary>SND_COMMAND_STOP_ALIAS (StopSoundAliasesOnEnt).</summary>
        void StopAlias(int entity, uint alias);
        /// <summary>SND_COMMAND_SET_PLAYBACK_PITCH (SNDL_SetPlaybackPitch 007ca320).</summary>
        void SetPlaybackPitch(int playbackId, float pitch);
        /// <summary>SNDL_UpdateLoopingSounds (007cb2a0): a loop not continued since the last call fades out or stops.</summary>
        void EndLoopFrame();
    }

    /// <summary>The cg_t / cgs words the weapon sounds read, refreshed by the host before each use.</summary>
    internal sealed class Cgame
    {
        public int ClientNum;                    // cg.clientNum (the local client)
        public int Time;                         // cg.time
        public int FrameTime;                    // cg.frametime
        public uint NextSnapOtherFlags;          // cg.nextSnap->ps.otherFlags
        public int NextSnapClientNum;            // cg.nextSnap->ps.clientNum
        public uint PredictedOtherFlags;         // cg.predictedPlayerState.otherFlags
        public uint PredictedEFlags;             // cg.predictedPlayerState.eFlags
        public int PredictedVehiclePos;          // cg.predictedPlayerState.vehiclePos
        public int ViewlockedEntNum = 0x3ff;     // cg.predictedPlayerState.viewlocked_entNum
        public bool InKillCam;                   // cg.inKillCam != 0
        public bool KillCamEntityEnabled;        // CG_KillCamEntityEnabled
        public int KillCamEntity = 0x3ff;        // cg.killCamEntity
        public uint MatchUIVisibilityFlags;      // cg.matchUIVisibilityFlags
        public bool DoubleTap;                   // ps.perks bit 0x34, or BG_WeaponHasPerk(viewmodel weapon, 0x34)
        public Vector3 ViewOrigin;               // cg.refdef.vieworg
        public bool Paused;                      // cl_paused / cg_paused
        public bool DemoPlaying;                 // demo.state == DEMO_STATE_PLAYING (no demo playback in the port)
    }

    /// <summary>The centity words read of an entity (its nextState, pose and the flag word +0x378 bit 1).</summary>
    internal readonly record struct Entity(int Number, int Generation, short EType, uint EFlags, uint EFlags2, uint Weapon,
        int UseCount, int ClientNum, Vector3 Origin, byte SubState, short AnimState, byte MeleeWeaponCamo,
        int TurretOverheating, bool Valid);

    /// <summary>One shot as CG_WeaponFireSingle packs it (snd_weapon_shot).</summary>
    internal readonly record struct Shot(int Shooter, uint Weapon, Vector3 Origin, Vector3 Direction, string Tag,
        int BurstCount, bool ShooterIsPlayer, bool ShooterIsLocalPlayer, bool LeftGun, bool IsLastShotInClip, bool IsTurret,
        bool DoubleTap, bool FakeFire, bool FirstShotOfBurst)
    {
        internal int Entity => Shooter & 0xfff;
        internal bool KillcamHandle => (Shooter >> 20 & 1) != 0;
    }

    readonly IT6WeaponDefs defs;
    readonly ISoundSink sink;
    readonly Action<string>? print;

    /// <summary>The cgame words; the host refreshes it before the events and the frame.</summary>
    internal Cgame Cg { get; } = new();
    /// <summary>cg_entitiesArray[lcn][number] (the local player: cg.predictedPlayerEntity); null for an entity not in the snapshot.</summary>
    internal Func<int, Entity?>? EntityState { get; set; }
    /// <summary>bgs.clientinfo[client].team (0 TEAM_BAD without one).</summary>
    internal Func<int, int>? ClientTeam { get; set; }
    /// <summary>bgs.clientinfo[client].attachedVehEntNum (0x3ff on foot).</summary>
    internal Func<int, int>? AttachedVehEntNum { get; set; }
    /// <summary>bgs.clientinfo[client].attachedVehSeat.</summary>
    internal Func<int, int>? AttachedVehSeat { get; set; }
    /// <summary>bg_vehicleDefs[index]: gunnerWeaponIndex[4], or null without a def.</summary>
    internal Func<int, ushort[]?>? VehicleGunnerWeapons { get; set; }
    /// <summary>CG_GetLoopingSoundPosition (0049ed20): tag_flash of the entity's DObj, null without one (the pose origin is used).</summary>
    internal Func<int, Vector3?>? TagFlash { get; set; }
    /// <summary>Dvar_GetFloat / Dvar_GetBool of a registered client dvar; null for the registered default.</summary>
    internal Func<string, float?>? FloatDvar { get; set; }
    internal Func<string, bool?>? BoolDvar { get; set; }

    // bgs.clientinfo[client]: wasFiring[5], weaponSpinLerp, lastWeaponSpinLerp.
    sealed class ClientSounds
    {
        internal readonly bool[] WasFiring = new bool[5];
        internal float WeaponSpinLerp, LastWeaponSpinLerp;
    }
    readonly ClientSounds[] clients = Enumerable.Range(0, 64).Select(_ => new ClientSounds()).ToArray();

    // The turret centity words: pose.turret.minigunRotationSpeed and field38_0x378 bits (0x2000 of word 0: the overheat
    // sound played; 0x10 of word 1: the fire loop running).
    sealed class TurretSounds
    {
        internal int Generation;
        internal T6ClientTurretPose Pose;
        internal bool OverheatPlayed, FireLooping;
    }
    readonly Dictionary<int, TurretSounds> turrets = [];

    // g_snd_autosims[64] / g_snd_autosim_history[64] / snd_autosim_frame / CG_SndUpdateAutoSim's static oldTime.
    sealed class AutoSim
    {
        internal Shot Shot;
        internal uint LastPing, LastShot, FireTime;
        internal ushort ShotCount, EventCount;
        internal bool Used, IsNew;
    }
    readonly AutoSim[] autosims = Enumerable.Range(0, 64).Select(_ => new AutoSim()).ToArray();
    readonly uint[] historyFrame = new uint[64];
    readonly Shot[] historyShot = new Shot[64];
    uint autosimFrame = 5;   // CG_SndAutoSimReset's start (cl_main.cpp:3771 runs it at client init)
    int autosimOldTime;

    internal T6ClientWeaponSounds(IT6WeaponDefs defs, ISoundSink sink, Action<string>? print = null)
    {
        this.defs = defs; this.sink = sink; this.print = print;
    }

    /// <summary>
    /// CG_SndAutoSimReset (004c2830; CG_Init, CG_MapRestart, the client restart): g_snd_autosims and
    /// g_snd_autosim_history cleared, snd_autosim_frame = 5. CG_SndUpdateAutoSim's static oldTime is not reset.
    /// </summary>
    internal void Reset()
    {
        for (int i = 0; i < autosims.Length; ++i) autosims[i] = new AutoSim();
        Array.Clear(historyFrame);
        Array.Clear(historyShot);
        autosimFrame = 5;
    }

    float Float(string name, float registered) => FloatDvar?.Invoke(name) ?? registered;
    bool Bool(string name, bool registered) => BoolDvar?.Invoke(name) ?? registered;
    Entity? Ent(int number) => EntityState?.Invoke(number);
    int FireType(uint weapon) => T6BgWeapons.GetFireType(defs, weapon);
    static bool IsBurstOrCharge(int fireType) => fireType > 1 && (fireType < 6 || fireType == T6FireType.WEAPON_FIRETYPE_CHARGESHOT);

    // ===== 0049dd80: CG_SndEntHandle(localClientNum, entIndex) =====
    // entIndex | (useCount & 0x1f) << 12 | localClientNum << 17 | world << 19 | killcam << 20 | (team & 0xf) << 21: the
    // world bit for entity 0x3fe or an event entity (eType > 0x14), the killcam bit while cg.inKillCam or
    // predictedPlayerState.otherFlags 2, the team of a player entity.
    internal int SndEntHandle(int entIndex)
    {
        uint killcam = Cg.InKillCam || (Cg.PredictedOtherFlags & 2) != 0 ? 1u : 0u;
        var ent = Ent(entIndex);
        short eType = ent?.EType ?? 0;
        uint team = eType == 1 ? (uint)(ClientTeam?.Invoke(ent!.Value.ClientNum) ?? 0) : 0u;
        uint world = entIndex == 0x3fe || eType > 0x14 ? 1u : 0u;
        uint useCount = (uint)(ent?.UseCount ?? 0);
        const uint localClientNum = 0;
        return unchecked((int)((((useCount & 0x1f) | ((((killcam | (team & 0xf) * 2) * 2 | world) * 4 | localClientNum & 3) << 5)) << 12)
            | ((uint)entIndex & 0xfff)));
    }

    void Play(uint alias, int entity, Vector3 origin, int fadeMs = 0)
    {
        if (alias != 0) sink.Play(alias, entity, origin, fadeMs);
    }

    // CG_PlaySoundWithHandle (0049e000): -1 for alias 0.
    int PlayWithHandle(uint alias, int entity, Vector3 origin) => alias == 0 ? -1 : sink.Play(alias, entity, origin, 0);

    void StopAlias(int entity, uint alias)
    {
        if (alias != 0) sink.StopAlias(entity, alias);   // CG_StopSoundAlias (0049e6e0): nothing for alias 0
    }

    // ===== 004c19f0: CG_FireWeapon, the arguments of CG_WeaponFireSingle (cg_weapons.cpp:1592..1706) =====
    // ps is cg.predictedPlayerState for the player fire events (CG_EntityEvent 0x1f..0x24) and cg.nextSnap->ps for the
    // turret events 0x38 / 0x39; both read here as the Cgame words.
    internal void FireWeapon(in T6ClientWeaponEvents.Fire fire, Vector3 origin, Vector3 direction)
    {
        uint weapon = fire.Weapon;
        if ((weapon & 0xff) == 0 || (weapon & 0xff) >= defs.LastParsedWeaponIndex + 1) return;
        int number = fire.Entity;
        // local_30: the shot is from the player the client views (nextSnap ps.otherFlags 6).
        bool shooterIsPlayer = (Cg.NextSnapOtherFlags & 6) != 0 && number == Cg.NextSnapClientNum;
        // bVar3: a player entity of a local client, unless the killcam follows another entity.
        bool shooterIsLocalPlayer = fire.EntityType == 1 && number == Cg.ClientNum;
        if (Cg.KillCamEntityEnabled && Cg.KillCamEntity != number) shooterIsLocalPlayer = false;
        bool usingVehicleWeapon = LocalPlayerUsingVehicleWeapon(fire.EntityType, number, fire.Event);
        bool usingTurret = fire.EntityType == 0xb && (Cg.PredictedEFlags & 0x300) != 0 && Cg.ViewlockedEntNum == number;
        if (usingVehicleWeapon || usingTurret) { shooterIsLocalPlayer = true; shooterIsPlayer = true; }
        // Demo_IsAnyFreeMoveCamera: the port plays no demos.
        bool lastShot = fire.Event is 0x21 or 0x23;
        int fireType = FireType(weapon);
        bool firstShotOfBurst = IsBurstOrCharge(fireType) && fire.Parm == 1;
        WeaponFireSingle(SndEntHandle(number), weapon, shooterIsPlayer, shooterIsLocalPlayer, fire.Left, lastShot, origin,
            direction, fire.Tag, Cg.DoubleTap, fire.Event == 0x1f, firstShotOfBurst);
    }

    // ===== 004c14f0: CG_FireWeapon_LocalPlayerUsingVehicleWeapon, for the events CG_EntityEvent passes to CG_FireWeapon =====
    // The 0xca..0xd1 gunner events and 0xc9 / 0x3a..0x3d do not reach the port's fire consumer; of them only 0x20 is left.
    bool LocalPlayerUsingVehicleWeapon(int eType, int number, int ev)
    {
        if (eType is 0xe or 0xc or 0xd or 0xf && (Cg.PredictedEFlags & 0x4000) != 0 &&
            Bool("player_disableWeaponsOnVehicle", true) && Cg.ViewlockedEntNum == number && ev == 0x20)
            return true;
        return false;
    }

    // ===== 004c3060: CG_WeaponFireSingle =====
    internal void WeaponFireSingle(int shooter, uint weapon, bool shooterIsPlayer, bool shooterIsLocalPlayer, bool leftGun,
        bool isLastShotInClip, Vector3 origin, Vector3 direction, string tag, bool doubleTap, bool scriptedWeaponFire,
        bool firstShotOfBurst)
    {
        var def = defs.Def(weapon);
        bool isTurret = def.weapClass == T6WeapClass.WEAPCLASS_TURRET;
        var shot = new Shot(shooter, weapon, origin, direction, tag, 0, shooterIsPlayer, shooterIsLocalPlayer, leftGun,
            isLastShotInClip, isTurret, doubleTap, false, firstShotOfBurst);
        int fireType = FireType(weapon);
        // leftGun is reused as "automatic": any fire type but single shot and charge shot.
        bool automatic = fireType != T6FireType.WEAPON_FIRETYPE_SINGLESHOT && fireType != T6FireType.WEAPON_FIRETYPE_CHARGESHOT;
        bool simulate = Bool("snd_autoSim", true) && automatic;
        bool killcam = shot.KillcamHandle;
        if (!isTurret && shooterIsLocalPlayer && !killcam) simulate = false;
        if (Cg.DemoPlaying && automatic) simulate = true;
        if (firstShotOfBurst && killcam) simulate = false;
        if (!shooterIsLocalPlayer && IsBurstOrCharge(fireType) && !string.IsNullOrEmpty(def.fireStartSound))
        {
            SndWeaponFire(shot);
            return;
        }
        if (simulate && !scriptedWeaponFire)
        {
            SndPingAutoSim(shot);
            return;
        }
        SndWeaponFire(shot);
    }

    /// <summary>CG_SndWeaponFire's choice of the fire alias and the fire-start alias (0 for none).</summary>
    internal static (uint Fire, uint Start) FireAliases(IT6WeaponDefs defs, in Shot shot, int viewlockedEntNum, uint matchUIVisibilityFlags)
    {
        uint weapon = shot.Weapon;
        var def = defs.Def(weapon);
        uint fire, start = 0;
        bool killcamMatch = (matchUIVisibilityFlags & 3) != 0;
        // The local player, or the entity the predicted player is view-locked to (a turret / vehicle he uses).
        if (!shot.ShooterIsLocalPlayer && viewlockedEntNum != (shot.Shooter & 0xfff))
        {
            // The last shot's alias is taken as it is: no attachment override.
            if (shot.IsLastShotInClip && !string.IsNullOrEmpty(def.fireLastSound))
                fire = T6WeaponSoundOverride.Hash(def.fireLastSound);
            else if (!killcamMatch)
                fire = T6WeaponSoundOverride.GetOverriddenSound(defs, weapon, T6WeaponSoundOverride.Fire, def.fireSound);
            else
                fire = T6WeaponSoundOverride.FireFinalKillcamSound(defs, weapon);
            if (shot.FirstShotOfBurst && !string.IsNullOrEmpty(def.fireStartSound))
                start = T6WeaponSoundOverride.Hash(def.fireStartSound);
        }
        else
        {
            if (shot.IsLastShotInClip && !string.IsNullOrEmpty(def.fireLastSoundPlayer))
                fire = T6WeaponSoundOverride.Hash(def.fireLastSoundPlayer);
            else if (!killcamMatch)
                fire = T6WeaponSoundOverride.GetOverriddenSound(defs, weapon, T6WeaponSoundOverride.FirePlayer, def.fireSoundPlayer);
            else
            {
                fire = T6WeaponSoundOverride.GetOverriddenSound(defs, weapon, T6WeaponSoundOverride.FirePlayer, def.fireKillcamSoundPlayer);
                if (fire == 0)
                    fire = T6WeaponSoundOverride.GetOverriddenSound(defs, weapon, T6WeaponSoundOverride.FirePlayer, def.fireSoundPlayer);
            }
            if (shot.FirstShotOfBurst)
                start = T6WeaponSoundOverride.GetOverriddenSound(defs, weapon, T6WeaponSoundOverride.FireStartPlayer, def.fireStartSoundPlayer);
        }
        return (fire, start);
    }

    // ===== 004c2430: CG_SndWeaponFire =====
    // SetWeaponFxFlags (the muzzle flash / brass bits of a non-fake shot) is T6ClientWeaponEvents' half of CG_FireWeapon.
    // A fake shot (CG_FakeFireWeapon, the fakefire script call) would also run CG_SndWeaponFakeFire; the port has no
    // fake-fire producer, so every shot here is a real one.
    internal void SndWeaponFire(in Shot shot)
    {
        var def = defs.Def(shot.Weapon);
        var (fire, start) = FireAliases(defs, shot, Cg.ViewlockedEntNum, Cg.MatchUIVisibilityFlags);
        if (fire == 0 && def.fireLoopSoundPlayer == null && def.fireLoopSound == null) return;
        int entity = shot.Entity;
        Play(fire, entity, shot.Origin);
        Play(start, entity, shot.Origin);
        // The shell casing: "<shellCasing>_<surface>" at the shooter's pose. The surface is the one of the LOCAL client's
        // clientinfo (cg.clientNum), for any player shooter; "default" for any other entity.
        var ent = Ent(entity);
        string surface = "default";
        if (ent is { EType: 1 })
        {
            int type = ClientSurfaceType?.Invoke(Cg.ClientNum) ?? 0;
            if ((uint)(type - 1) < 0x1f) surface = T6.Content.T6SurfaceTypes.InfoParms[type - 1].Name;
        }
        string? casing = shot.ShooterIsLocalPlayer ? def.shellCasingPlayer : def.shellCasing;
        if (!string.IsNullOrEmpty(casing))
            Play(T6WeaponSoundOverride.Hash($"{casing}_{surface}"), entity, ent?.Origin ?? Vector3.Zero);
    }

    /// <summary>bgs.clientinfo[client].surfaceType (CG_AddPlayerFootstepEvent writes it).</summary>
    internal Func<int, int>? ClientSurfaceType { get; set; }

    // ===== 004c28c0: CG_SndPingAutoSim =====
    // A shot of an automatic weapon refreshes the simulation of its (shooter, weapon, tag): its ping timer restarts and its
    // event count grows (a single / charge shot or a burst past its length restarts the shot count). A new simulation
    // starts at once (isNew) and then shoots every BG_GetFireTime (times perk_weapRateMultiplier with double tap).
    internal void SndPingAutoSim(in Shot shot)
    {
        AutoSim? free = null;
        foreach (var sim in autosims)
        {
            if (!sim.Used)
            {
                free ??= sim;
                continue;
            }
            if (sim.Shot.Shooter != shot.Shooter || sim.Shot.Weapon != shot.Weapon || sim.Shot.Tag != shot.Tag) continue;
            sim.LastPing = 0;
            if (sim.Shot.FakeFire) sim.ShotCount = 0;
            ushort events = sim.EventCount;
            bool restart = FireType(shot.Weapon) switch
            {
                T6FireType.WEAPON_FIRETYPE_SINGLESHOT or T6FireType.WEAPON_FIRETYPE_CHARGESHOT => events != 0,
                T6FireType.WEAPON_FIRETYPE_BURSTFIRE2 => events >= 2,
                T6FireType.WEAPON_FIRETYPE_BURSTFIRE3 => events >= 3,
                T6FireType.WEAPON_FIRETYPE_BURSTFIRE4 => events >= 4,
                T6FireType.WEAPON_FIRETYPE_BURSTFIRE5 => events >= 5,
                _ => false,
            };
            if (restart) { sim.ShotCount = 0; sim.EventCount = 0; }
            sim.EventCount++;
            sim.Shot = shot;
            return;
        }
        if (free != null)
        {
            uint fireTime = (uint)T6BgWeapons.GetFireTime(defs, shot.Weapon);
            if (shot.DoubleTap)
            {
                float multiplier = Float("perk_weapRateMultiplier", 0.75f);
                // ROUND(fVar3 * local_c): the x87 fistp of the float product (round to nearest even).
                fireTime = unchecked((uint)(long)MathF.Round((float)(int)fireTime * multiplier, MidpointRounding.ToEven));
            }
            free.Shot = shot;
            free.LastPing = 0;
            free.FireTime = fireTime;
            free.Used = true;
            free.IsNew = true;
            free.ShotCount = 0;
            free.EventCount = 1;
            free.LastShot = fireTime;
            return;
        }
        print?.Invoke("WARNING: ran out of automatic sims???");
        SndWeaponFire(shot);
    }

    // ===== 004c2ab0: CG_SndKillAutoSimEnt(handle): every simulation of that shooter handle ends =====
    internal void SndKillAutoSimEnt(int handle)
    {
        foreach (var sim in autosims)
            if (sim.Shot.Shooter == handle) sim.Used = false;
    }

    /// <summary>The simulated shots waiting for the next update (g_snd_autosim_history entries with a frame).</summary>
    internal int PendingAutoSimShots => historyFrame.Count(frame => frame != 0);
    internal int ActiveAutoSims => autosims.Count(sim => sim.Used);

    // ===== 004c2ae0: CG_SndUpdateAutoSim =====
    internal void SndUpdateAutoSim()
    {
        ++autosimFrame;
        int dt = unchecked(Cg.Time - autosimOldTime);
        autosimOldTime = Cg.Time;
        if (Cg.Paused) return;
        foreach (var sim in autosims)
        {
            if (!sim.Used) continue;
            sim.LastPing = unchecked(sim.LastPing + (uint)dt);
            if (sim.LastPing >= 0xc9)
            {
                sim.Used = false;   // no fire event for 200 ms
                continue;
            }
            var ent = Ent(sim.Shot.Entity);
            short eType = ent?.EType ?? 0;
            uint eFlags = ent?.EFlags ?? 0;
            if ((eType == 1 || eType == 0x10) && (eFlags & 0x40) == 0 && !sim.Shot.IsLastShotInClip)
            {
                sim.Used = false;   // a player or actor that stopped firing (lerp.eFlags 0x40)
                continue;
            }
            int fireType = FireType(sim.Shot.Weapon);
            if (IsBurstOrCharge(fireType) && fireType <= sim.ShotCount)
            {
                if (fireType + 1 <= sim.ShotCount) { sim.Used = false; sim.LastShot = 0; sim.ShotCount = 0; }
                continue;
            }
            if (sim.Shot.FakeFire && sim.ShotCount >= (uint)sim.Shot.BurstCount)
            {
                sim.Used = false;
                continue;
            }
            if (!sim.IsNew) sim.LastShot = unchecked(sim.LastShot + (uint)dt);
            if (sim.FireTime > sim.LastShot && !sim.IsNew) continue;
            sim.LastShot = 0;
            for (int i = 0; i < historyFrame.Length; ++i)
            {
                if (historyFrame[i] != 0) continue;
                historyFrame[i] = autosimFrame;
                historyShot[i] = sim.Shot;
                break;
            }
            sim.ShotCount++;
            sim.IsNew = false;
            if (sim.Shot.FakeFire) sim.LastPing = 0;
        }
        // snd_autosim_window: of two pending shots of one weapon whose directions from the view differ by less than pi / 6,
        // the farther one is dropped.
        if (Bool("snd_autosim_window", true))
        {
            float window = BitConverter.UInt32BitsToSingle(0x3f060a92);
            for (int i = 0; i < historyFrame.Length; ++i)
            {
                if (historyFrame[i] == 0) continue;
                for (int j = 0; j < historyFrame.Length; ++j)
                {
                    if (historyFrame[j] == 0 || i == j || historyShot[i].Weapon != historyShot[j].Weapon) continue;
                    Vector3 a = historyShot[i].Origin - Cg.ViewOrigin, b = historyShot[j].Origin - Cg.ViewOrigin;
                    float la = MathF.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z), lb = MathF.Sqrt(b.Y * b.Y + b.X * b.X + b.Z * b.Z);
                    if (!(la < lb)) continue;
                    if (0.0f <= -la) la = 1.0f;
                    if (0.0f <= -lb) lb = 1.0f;
                    float ia = 1.0f / la, ib = 1.0f / lb;
                    float dot = b.Y * ib * a.Y * ia + b.X * ib * a.X * ia + ib * b.Z * a.Z * ia;
                    if (MathF.Acos(dot) < window)
                    {
                        historyFrame[j] = 0;
                        break;
                    }
                }
            }
        }
        for (int i = 0; i < historyFrame.Length; ++i)
        {
            if (historyFrame[i] != unchecked(autosimFrame - 1)) continue;
            SndWeaponFire(historyShot[i]);
            historyFrame[i] = 0;
        }
    }

    // ===== 0049ed20: CG_GetLoopingSoundPosition =====
    Vector3 LoopingSoundPosition(in Entity cent) => TagFlash?.Invoke(cent.Number) ?? cent.Origin;

    // CG_GetClientWeapon (004c5980): the client's DObj weapon on foot (the port reads the entity's weapon), a seat's
    // gunner weapon in a vehicle, else none.
    uint ClientWeapon(in Entity cent)
    {
        int vehicle = AttachedVehEntNum?.Invoke(cent.ClientNum) ?? 0x3ff;
        if (vehicle == 0x3ff) return cent.Weapon;
        int seat = AttachedVehSeat?.Invoke(cent.ClientNum) ?? 0;
        if (seat is > 0 and < 5 && Ent(vehicle) is { Valid: true } veh && VehicleGunnerWeapons?.Invoke(veh.SubState) is { } guns)
            return (uint)(guns[seat - 1] & 0xff);
        return 0;
    }

    bool PlayerView(int number) => (Cg.NextSnapOtherFlags & 6) != 0 && number == Cg.NextSnapClientNum;

    /// <summary>
    /// The per-frame weapon sounds: CG_SndUpdateAutoSim, CG_Player's CG_UpdateMinigunSpin / CG_UpdateLoopingFireSounds for
    /// every player entity, CG_Turret's sounds for every turret entity, then the end of the sound frame.
    /// </summary>
    internal void Frame(IEnumerable<Entity> players, IEnumerable<Entity> turretEntities, bool rangeFinderLoop = false)
    {
        SndUpdateAutoSim();
        foreach (var cent in players)
            Player(cent);
        foreach (var cent in turretEntities)
            Turret(cent);
        // CG_RangeFinderUpdate (cg_weapon_attachments.cpp:186): CG_PlaySound(lcn, cg.clientNum, NULL, ...,
        // cgMedia.rangeFinderLoopSound) every frame the target finder holds an enemy; the loop ends when that stops.
        if (rangeFinderLoop && Ent(Cg.ClientNum) is { } self)
            Play(T6WeaponSoundOverride.Hash("fly_range_finder_lp"), Cg.ClientNum, self.Origin);
        sink.EndLoopFrame();
    }

    // ===== 0046aad0: CG_Player, the sound calls (cg_players_mp.cpp:359..378, 554..562) =====
    // A hidden player (lerp.eFlags 0x20) has none (zombies' spin update aside); a dead one (0x40000) only while in a
    // vehicle (0x4000). The DObj test of a live player is the host's: a player entity reaches here with its model.
    void Player(in Entity cent)
    {
        if ((cent.EFlags & 0x20) != 0) return;
        if ((cent.EFlags & 0x40000) != 0 && (cent.EFlags & 0x4000) == 0) return;
        UpdateMinigunSpin(cent);
        UpdateLoopingFireSounds(cent);
    }

    // ===== 004baeb0: CG_UpdateMinigunSpin =====
    void UpdateMinigunSpin(in Entity cent)
    {
        if (Cg.Paused) return;
        var client = clients[cent.ClientNum & 63];
        uint weapon = ClientWeapon(cent);
        if ((weapon & 0xff) == 0) { client.LastWeaponSpinLerp = client.WeaponSpinLerp = 0; return; }
        var def = defs.Def(weapon);
        int fireType = FireType(weapon);
        if (fireType != T6FireType.WEAPON_FIRETYPE_MINIGUN && fireType != T6FireType.WEAPON_FIRETYPE_JETGUN)
        {
            client.LastWeaponSpinLerp = 0;
            client.WeaponSpinLerp = 0;
            return;
        }
        bool spread = def.weapClass == T6WeapClass.WEAPCLASS_SPREAD || def.weapClass == T6WeapClass.WEAPCLASS_PISTOL_SPREAD;
        float rate;
        if (((cent.EFlags2 & 0x400000) == 0 || spread) && (cent.EFlags & 0x40) == 0)
            rate = -(def.iSpinDownTime != 0 ? 1.0f / (float)def.iSpinDownTime : 1.0f);
        else
            rate = def.iSpinUpTime != 0 ? 1.0f / (float)def.iSpinUpTime : 1.0f;
        client.LastWeaponSpinLerp = client.WeaponSpinLerp;
        float lerp = (float)Cg.FrameTime * rate + client.WeaponSpinLerp;
        float clamped = 0.0f <= lerp - 1.0f ? 1.0f : lerp;
        if (0.0f <= -lerp) clamped = 0.0f;
        client.WeaponSpinLerp = clamped;
        // The barrel angle (weaponSpin) is the weapon model's; only the sounds read the lerps here.
        if (fireType == T6FireType.WEAPON_FIRETYPE_MINIGUN) UpdateMinigunSounds(cent, weapon, def);
        else UpdateJetgunSounds(cent, weapon, def);
    }

    /// <summary>bgs.clientinfo[client].weaponSpinLerp / lastWeaponSpinLerp.</summary>
    internal (float Spin, float Last) SpinLerp(int client) => (clients[client & 63].WeaponSpinLerp, clients[client & 63].LastWeaponSpinLerp);
    internal bool WasFiring(int client, int seat) => clients[client & 63].WasFiring[seat];

    // The vehicle half of the spin sounds: the vehicle is the sound's entity; a gunner seat (1..4) whose weapon is not a
    // minigun has none, else the vehicle's tag_flash. The def index is the PLAYER entity's un2.animState.subState, as
    // retail reads it.
    bool SpinSoundSource(in Entity cent, out int entity, out Vector3 origin, out int seatIndex)
    {
        seatIndex = -1;
        origin = cent.Origin;
        entity = cent.ClientNum;
        if ((cent.EFlags & 0x4000) == 0) return true;
        int vehicle = AttachedVehEntNum?.Invoke(cent.ClientNum) ?? 0x3ff;
        var veh = Ent(vehicle);
        entity = veh?.Number ?? vehicle;
        int seat = AttachedVehSeat?.Invoke(cent.ClientNum) ?? 0;
        if (seat is > 0 and < 5)
        {
            seatIndex = seat - 1;
            ushort[]? guns = VehicleGunnerWeapons?.Invoke(cent.SubState);
            uint gun = guns == null ? 0 : (uint)(guns[seat - 1] & 0xff);
            if (gun == 0 || FireType(gun) != T6FireType.WEAPON_FIRETYPE_MINIGUN) return false;
            if (veh is { } v) origin = LoopingSoundPosition(v);
        }
        return true;
    }

    static float ClampPitch(float pitch)
    {
        float clamped = 0.0f <= pitch - 2.0f ? 2.0f : pitch;
        if (0.0f <= 0.1f - pitch) clamped = 0.1f;
        return clamped;
    }

    // ===== 004ba950: CG_UpdateMinigunSounds =====
    void UpdateMinigunSounds(in Entity cent, uint weapon, T6WeaponDef def)
    {
        var client = clients[cent.ClientNum & 63];
        bool playerView = PlayerView(cent.Number);
        if (Cg.KillCamEntityEnabled) return;
        if (!SpinSoundSource(cent, out int entity, out Vector3 origin, out int seat)) return;
        float loopStart = Float("snd_minigun_loop_start", 0.12f);
        if (loopStart < client.WeaponSpinLerp)
        {
            int playback = PlayWithHandle(T6WeaponSoundOverride.Hash(playerView ? def.spinLoopSoundPlayer : def.spinLoopSound), entity, origin);
            if (def.applySpinPitch)
            {
                float start = Float("snd_minigun_pitch_start", 0.69f), end = Float("snd_minigun_pitch_end", 1.0f);
                sink.SetPlaybackPitch(playback, ClampPitch(client.WeaponSpinLerp * (end - start) + start));
            }
        }
        if (0.0f < client.WeaponSpinLerp - client.LastWeaponSpinLerp && client.LastWeaponSpinLerp < loopStart)
            Play(T6WeaponSoundOverride.Hash(playerView ? def.startSpinSoundPlayer : def.startSpinSound), entity, origin);
        float spin = client.WeaponSpinLerp, last = client.LastWeaponSpinLerp;
        if (spin - last < 0.0f)
        {
            if (spin <= 0.8f || last <= BitConverter.UInt32BitsToSingle(0x3f7fff00))
                StopAlias(entity, T6WeaponSoundOverride.Hash(playerView ? def.startSpinSoundPlayer : def.startSpinSound));
            else
                Play(T6WeaponSoundOverride.Hash(playerView ? def.stopSpinSoundPlayer : def.stopSpinSound), entity, origin);
        }
        int lane = seat < 0 ? 0 : seat + 1;
        if (1.0f <= client.WeaponSpinLerp && (cent.EFlags & 0x40) != 0)
        {
            Play(T6WeaponSoundOverride.Hash(playerView ? def.fireLoopSoundPlayer : def.fireLoopSound), entity, origin);
            if (!client.WasFiring[lane])
                Play(T6WeaponSoundOverride.FireSoundStart(defs, weapon, playerView), entity, origin);
            client.WasFiring[lane] = true;
        }
        if (client.WasFiring[lane] && (client.WeaponSpinLerp - client.LastWeaponSpinLerp < 0.0f ||
            (1.0f <= client.WeaponSpinLerp && (cent.EFlags & 0x40) == 0)))
        {
            client.WasFiring[lane] = false;
            Play(T6WeaponSoundOverride.Hash(playerView ? def.fireLoopEndSoundPlayer : def.fireLoopEndSound), entity, origin);
            StopAlias(entity, T6WeaponSoundOverride.FireSoundStart(defs, weapon, playerView));
        }
    }

    // ===== 004ba4c0: CG_UpdateJetgunSounds =====
    void UpdateJetgunSounds(in Entity cent, uint weapon, T6WeaponDef def)
    {
        var client = clients[cent.ClientNum & 63];
        bool playerView = PlayerView(cent.Number);
        if (Cg.KillCamEntityEnabled) return;
        if (!SpinSoundSource(cent, out int entity, out Vector3 origin, out _)) return;
        float loopStart = Float("snd_jetgun_loop_start", 0.06f);
        if (client.WeaponSpinLerp <= loopStart)
        {
            if (loopStart < client.LastWeaponSpinLerp)
                Play(T6WeaponSoundOverride.Hash(playerView ? def.stopSpinSoundPlayer : def.stopSpinSound), entity, origin);
        }
        else
        {
            float start = Float("snd_jetgun_pitch_start", 1.0f), end = Float("snd_jetgun_pitch_end", 1.13f);
            int playback = PlayWithHandle(T6WeaponSoundOverride.Hash(playerView ? def.spinLoopSoundPlayer : def.spinLoopSound), entity, origin);
            if (def.applySpinPitch)
            {
                float pitch = (end - start) * client.WeaponSpinLerp + start;
                float clamped = pitch - 2.0f < 0.0f ? pitch : 2.0f;
                if (0.0f <= 0.1f - pitch) clamped = 0.1f;
                sink.SetPlaybackPitch(playback, clamped);
            }
        }
        float spin = client.WeaponSpinLerp, last = client.LastWeaponSpinLerp;
        if (0.0f < spin - last && spin < 0.2f && last < BitConverter.UInt32BitsToSingle(0x37803e84))
            Play(T6WeaponSoundOverride.Hash(playerView ? def.startSpinSoundPlayer : def.startSpinSound), entity, origin);
        spin = client.WeaponSpinLerp; last = client.LastWeaponSpinLerp;
        if (spin - last < 0.0f && (spin <= 0.8f || last <= BitConverter.UInt32BitsToSingle(0x3f7fff00)))
            StopAlias(entity, T6WeaponSoundOverride.Hash(playerView ? def.startSpinSoundPlayer : def.startSpinSound));
    }

    // ===== 0049ed80: CG_UpdateLoopingFireSounds =====
    void UpdateLoopingFireSounds(in Entity cent)
    {
        var client = clients[cent.ClientNum & 63];
        int entitynum = cent.Number;
        bool playerView = PlayerView(entitynum);
        if ((cent.EFlags & 0x4000) != 0 && Bool("player_disableWeaponsOnVehicle", true))
        {
            VehicleLoopingFireSounds(cent, client, playerView);
            return;
        }
        uint weapon = ClientWeapon(cent);
        if ((weapon & 0xff) == 0 || FireType(weapon) != T6FireType.WEAPON_FIRETYPE_FULLAUTO) return;
        var def = defs.Def(weapon);
        Vector3 origin = Vector3.Zero;
        string? alias;
        if ((cent.EFlags & 0x40) == 0)
        {
            if (!client.WasFiring[0]) return;
            origin = LoopingSoundPosition(cent);
            client.WasFiring[0] = false;
            alias = playerView ? def.fireLoopEndSoundPlayer : def.fireLoopEndSound;
        }
        else
        {
            // The start alias is played before the loop position is read: at the zeroed local, the world origin.
            if (!client.WasFiring[0])
                Play(T6WeaponSoundOverride.Hash(playerView ? def.fireStartSoundPlayer : def.fireStartSound), entitynum, origin);
            origin = LoopingSoundPosition(cent);
            client.WasFiring[0] = true;
            alias = playerView ? def.fireLoopSoundPlayer : def.fireLoopSound;
        }
        Play(T6WeaponSoundOverride.Hash(alias), entitynum, origin);
    }

    // CG_UpdateLoopingFireSounds' vehicle branch (cg_sound.cpp:1887..1992): the vehicle's own full-auto weapon in
    // wasFiring[0], each gunner seat's in wasFiring[1 + seat] (state bit 0x20 << seat), all on the vehicle entity.
    void VehicleLoopingFireSounds(in Entity cent, ClientSounds client, bool playerView)
    {
        int vehicleNumber = AttachedVehEntNum?.Invoke(cent.ClientNum) ?? 0x3ff;
        if (Ent(vehicleNumber) is not { } veh) return;
        ushort[]? guns = VehicleGunnerWeapons?.Invoke(veh.SubState);
        if ((veh.Weapon & 0xff) != 0 && FireType(veh.Weapon) == T6FireType.WEAPON_FIRETYPE_FULLAUTO)
        {
            var def = defs.Def(veh.Weapon);
            string? alias = null;
            bool play = true;
            Vector3 origin = cent.Origin;
            if ((veh.EFlags & 0x40) == 0)
            {
                if (!client.WasFiring[0]) play = false;
                else
                {
                    origin = LoopingSoundPosition(veh);
                    client.WasFiring[0] = false;
                    alias = playerView ? def.fireLoopEndSoundPlayer : def.fireLoopEndSound;
                }
            }
            else
            {
                origin = LoopingSoundPosition(veh);
                client.WasFiring[0] = true;
                alias = playerView ? def.fireLoopSoundPlayer : def.fireLoopSound;
            }
            if (play) Play(T6WeaponSoundOverride.Hash(alias), veh.Number, origin);
        }
        if (guns == null) return;
        for (int seat = 0; seat < 4; ++seat)
        {
            uint gun = (uint)(guns[seat] & 0xff);
            if (gun == 0 || FireType(gun) != T6FireType.WEAPON_FIRETYPE_FULLAUTO) continue;
            var def = defs.Def(gun);
            if (((0x20 << seat) & veh.AnimState) == 0)
            {
                if (!client.WasFiring[seat + 1]) continue;
                Vector3 origin = LoopingSoundPosition(veh);
                client.WasFiring[seat + 1] = false;
                Play(T6WeaponSoundOverride.Hash(playerView ? def.fireLoopEndSoundPlayer : def.fireLoopEndSound), veh.Number, origin);
                StopAlias(veh.Number, T6WeaponSoundOverride.FireSoundStart(defs, gun, playerView));
            }
            else
            {
                Vector3 origin = LoopingSoundPosition(veh);
                if (!client.WasFiring[seat + 1])
                    Play(T6WeaponSoundOverride.FireSoundStart(defs, gun, playerView), veh.Number, origin);
                client.WasFiring[seat + 1] = true;
                Play(T6WeaponSoundOverride.Hash(playerView ? def.fireLoopSoundPlayer : def.fireLoopSound), veh.Number, origin);
            }
        }
    }

    // ===== 004332d0: CG_Turret, the sound calls (source_part25.cpp:797..835) =====
    void Turret(in Entity cent)
    {
        if ((cent.EFlags & 0x20) != 0) return;
        if ((cent.Weapon & 0xff) == 0) return;   // bg_weaponVariantDefs[weapon]->weapDef == NULL: the null weapon has none here
        if (!turrets.TryGetValue(cent.Number, out var turret) || turret.Generation != cent.Generation)
            turrets[cent.Number] = turret = new TurretSounds { Generation = cent.Generation };
        var def = defs.Def(cent.Weapon);
        if (cent.TurretOverheating == 0) turret.OverheatPlayed = false;
        else TurretOverheatUpdate(cent, turret, def);
        TurretRotationSound(cent, def);
        // CG_Turret_UpdateMinigun (004331c0) with CG_UpdateMinigunTurretSounds; Demo_IsTimeStopped: no demos.
        if (FireType(cent.Weapon) == T6FireType.WEAPON_FIRETYPE_MINIGUN)
        {
            float last = turret.Pose.MinigunRotationSpeed;
            Span<byte> state = stackalloc byte[GL.entityState_s.Size];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(state[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)..], cent.EFlags);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(state[(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)..], cent.EFlags2);
            T6ClientTurret.UpdateMinigun(ref turret.Pose, state, true, def.iSpinUpTime, def.iSpinDownTime, def.spinRate, Cg.FrameTime);
            UpdateMinigunTurretSounds(cent, turret, def, last, turret.Pose.MinigunRotationSpeed);
        }
    }

    // ===== 00432e20: CG_Turret_OverheatUpdate =====
    // Once an overheat: overheatSound (overheatSoundPlayer for the turret the player is on) at the pose. The bolted
    // worldLastShotEjectEffect / viewLastShotEjectEffect at tag_flash is the effects owner's and is not played here.
    void TurretOverheatUpdate(in Entity cent, TurretSounds turret, T6WeaponDef def)
    {
        if (turret.OverheatPlayed) return;
        bool player = Cg.ViewlockedEntNum == cent.Number;
        Play(T6WeaponSoundOverride.Hash(player ? def.overheatSoundPlayer : def.overheatSound), cent.Number, cent.Origin);
        turret.OverheatPlayed = true;
    }

    // ===== 0049f360: CG_Turret_UpdateTurretRotationSound =====
    // lerp.u byte 28 bit 0x40 (the union's player.meleeWeaponCamo word, the turret's rotating flag) loops rotateLoopSound.
    void TurretRotationSound(in Entity cent, T6WeaponDef def)
    {
        bool player = PlayerView(cent.Number) || Cg.ViewlockedEntNum == cent.Number;
        if ((cent.MeleeWeaponCamo & 0x40) != 0)
            Play(T6WeaponSoundOverride.Hash(player ? def.rotateLoopSoundPlayer : def.rotateLoopSound), cent.Number, cent.Origin);
    }

    // ===== 004b9fc0: CG_UpdateMinigunTurretSounds =====
    // The spin sounds go to the entity numbered by the turret's nextState.clientNum (local_14), the fire sounds of a
    // turret the player does not use to the turret itself.
    void UpdateMinigunTurretSounds(in Entity cent, TurretSounds turret, T6WeaponDef def, float lastSpeed, float speed)
    {
        int entity = cent.ClientNum;
        bool player = PlayerView(cent.Number);
        if (!player) player = Cg.ViewlockedEntNum == cent.Number;
        if (Cg.KillCamEntityEnabled) player = true;
        Vector3 origin = Vector3.Zero;
        if ((cent.EFlags & 0x4000) != 0)
        {
            int vehicle = AttachedVehEntNum?.Invoke(cent.ClientNum) ?? 0x3ff;
            var veh = Ent(vehicle);
            origin = cent.Origin;
            entity = veh?.Number ?? vehicle;
            int seat = AttachedVehSeat?.Invoke(cent.ClientNum) ?? 0;
            if (seat is > 0 and < 5)
            {
                ushort[]? guns = VehicleGunnerWeapons?.Invoke(cent.SubState);
                uint gun = guns == null ? 0 : (uint)(guns[seat - 1] & 0xff);
                if (gun == 0 || FireType(gun) != T6FireType.WEAPON_FIRETYPE_MINIGUN) return;
                if (veh is { } v) origin = LoopingSoundPosition(v);
            }
        }
        float loopStart = Float("snd_minigun_loop_start", 0.12f);
        if (loopStart < speed)
        {
            int playback = PlayWithHandle(T6WeaponSoundOverride.Hash(player ? def.spinLoopSoundPlayer : def.spinLoopSound), entity, origin);
            if (def.applySpinPitch)
            {
                float start = Float("snd_minigun_pitch_start", 0.69f), end = Float("snd_minigun_pitch_end", 1.0f);
                float pitch = (end - start) * speed + start;
                float clamped = pitch - 2.0f < 0.0f ? pitch : 2.0f;
                if (0.0f <= 0.1f - pitch) clamped = 0.1f;
                sink.SetPlaybackPitch(playback, clamped);
            }
        }
        if (lastSpeed < 0.2f && 0.2f <= speed)
            Play(T6WeaponSoundOverride.Hash(player ? def.startSpinSoundPlayer : def.startSpinSound), entity, origin);
        if (lastSpeed == 1.0f && speed < 1.0f)
            Play(T6WeaponSoundOverride.Hash(player ? def.stopSpinSoundPlayer : def.stopSpinSound), entity, origin);
        if ((cent.EFlags & 0x40) == 0)
        {
            if (!turret.FireLooping) return;
            origin = LoopingSoundPosition(cent);
            turret.FireLooping = false;
            if (!player) entity = cent.Number;
            Play(T6WeaponSoundOverride.Hash(player ? def.fireLoopEndSoundPlayer : def.fireLoopEndSound), entity, origin);
            return;
        }
        origin = LoopingSoundPosition(cent);
        if (!turret.FireLooping)
            Play(T6WeaponSoundOverride.Hash(player ? def.fireStartSoundPlayer : def.fireStartSound), player ? entity : cent.Number, origin);
        turret.FireLooping = true;
        if (!player) entity = cent.Number;
        Play(T6WeaponSoundOverride.Hash(player ? def.fireLoopSoundPlayer : def.fireLoopSound), entity, origin);
    }

    // ===== 0076a8f0: Flame_Class_Source_Sound + 0049e8f0: CG_FlameSourceUpdate =====
    /// <summary>flameSource_t's sound words.</summary>
    internal sealed class FlameSource
    {
        public int EntityNum;
        public Vector3 Origin;
        public Vector3 FlameSoundPoint;
        public int LastSoundTime;
        public bool WasFiring;
    }

    /// <summary>flameTable's four sound names (Load_flameTable: flameOffLoopSound, flameIgniteSound, flameOnLoopSound,
    /// flameCooldownSound).</summary>
    internal readonly record struct FlameSounds(string? OffLoop, string? Ignite, string? OnLoop, string? Cooldown);

    internal const int FlameTurnOn = 1, FlameTurnOff = 2, FlameIsFiring = 4;   // snd_flame_source_flags

    /// <summary>
    /// Flame_Class_Source_Sound: the sound point is the point of the current stream's fuel segment (first to last fuel
    /// vertex) nearest the predicted player, else the source origin; the flags compare the firing state with the last
    /// one. <paramref name="fuelSegment"/>: the stream's first and last fuel vertices, null without a stream chunk.
    /// </summary>
    internal void FlameSourceSound(FlameSource source, bool isFiring, int time, in FlameSounds table,
        (Vector3 First, Vector3 Last)? fuelSegment, Vector3 predictedOrigin)
    {
        if (source.LastSoundTime == 0)
        {
            source.LastSoundTime = time;
            source.FlameSoundPoint = source.Origin;
        }
        if (fuelSegment is not { } segment)
            source.FlameSoundPoint = source.Origin;
        else
        {
            Vector3 a = segment.First, d = segment.Last - segment.First;
            float lengthSq = d.Y * d.Y + d.X * d.X + d.Z * d.Z;
            Vector3 point = a;
            if (1.0f <= lengthSq)
            {
                float t = ((predictedOrigin.Y - a.Y) * d.Y + (predictedOrigin.X - a.X) * d.X + (predictedOrigin.Z - a.Z) * d.Z) / lengthSq;
                if (0.0f <= t)
                {
                    point = segment.Last;
                    if (t <= 1.0f) point = new(d.X * t + a.X, d.Y * t + a.Y, a.Z + d.Z * t);
                }
            }
            Vector3 toPlayer = point - predictedOrigin;
            if (toPlayer.Y * toPlayer.Y + toPlayer.X * toPlayer.X + toPlayer.Z * toPlayer.Z < float.MaxValue)
                source.FlameSoundPoint = point;
        }
        int flags;
        if (!source.WasFiring) flags = isFiring ? FlameTurnOn | FlameIsFiring : 0;
        else flags = isFiring ? FlameIsFiring : FlameTurnOff;
        source.WasFiring = isFiring;
        source.LastSoundTime = time;
        FlameSourceUpdate(source.EntityNum, source.Origin, source.FlameSoundPoint, flags, table);
    }

    // ===== 0049e8f0: CG_FlameSourceUpdate =====
    // Turning on stops the cooldown and plays the ignition at the source; turning off stops the ignition and plays the
    // cooldown; the on or off loop is continued at the flame point with a 350 ms fade (0x15e).
    internal void FlameSourceUpdate(int entityNum, Vector3 sourcePosition, Vector3 flamePosition, int flags, in FlameSounds table)
    {
        if ((flags & FlameTurnOn) != 0)
        {
            StopAlias(entityNum, T6WeaponSoundOverride.Hash(table.Cooldown));
            Play(T6WeaponSoundOverride.Hash(table.Ignite), entityNum, sourcePosition);
        }
        if ((flags & FlameTurnOff) != 0)
        {
            StopAlias(entityNum, T6WeaponSoundOverride.Hash(table.Ignite));
            Play(T6WeaponSoundOverride.Hash(table.Cooldown), entityNum, sourcePosition);
        }
        Play(T6WeaponSoundOverride.Hash((flags & FlameIsFiring) == 0 ? table.OffLoop : table.OnLoop), entityNum, flamePosition, 0x15e);
    }
}
