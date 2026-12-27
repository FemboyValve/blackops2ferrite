using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientEntityEventTests
{
    // The client entity event dispatcher (T6ClientEntityEvents): the ring walks of CG_CheckPlayerstateEvents and
    // CG_AddPacketEntities' event loop, ResetEntity_Internal's sequence seeding, and CG_EntityEvent's cases over the
    // map's real client scripts, rumble files and footstep tables.
    [HudSuite("client-entity-events")]
    static void Events(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
        var defs = rig.Game.WeaponDefs;
        uint weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");

        // ---- the walks, without a cgame ----
        {
            var events = new T6ClientWeaponEvents(defs, 0).Events;
            var reports = new List<string>();
            var stances = new List<T6Stance>();
            events.Report = reports.Add;
            events.ForceStance = stances.Add;
            events.QueueLandings = true;
            var ps = new T6PlayerState { ClientNum = 0, WeaponData = weapon, OtherFlags = 4 };
            events.Prediction(ps);
            ps.PredictableEvents[0] = 9; ps.PredictableEvents[1] = 0x89 + 3; ps.PredictableEventParms[1] = 12;
            ps.PredictableEventSequence = 2;
            events.Prediction(ps); events.Prediction(ps);
            rig.Check(stances.Count == 1 && stances[0] == T6Stance.Crouch, "EV_STANCE_FORCE_CROUCH of the predicted client reaches CL_SetStance once");
            var landings = events.TakeLandings();
            rig.Check(landings.Count == 1 && landings[0] == (0x8c, 12) && events.TakeLandings().Count == 0,
                "a landing event of the predicted client is kept once for the view (cg.landChange / cg.landTime)");
            rig.Check(events.Seen[9] == 1 && events.Seen[0x8c] == 1, "each predictable event is dispatched once");

            // A player entity that is new in the snapshot starts at its sequence; a general entity replays its ring.
            events.Snapshot(Packet(100, 0, (1, 1, 1, 3, [8, 9, 10], 5, 0), (40, 1, 0, 2, [0x47, 0x47], 0, 0)), ps);
            rig.Check(stances.Count == 1 && events.Seen[8] == 0, "ResetEntity_Internal: a new player's events are not replayed");
            rig.CheckEqual(events.Seen[0x47], 2, "ResetEntity_Internal: a new general entity's ring is replayed from 0");
            rig.CheckEqual(reports.Count(text => text.Contains("EV_GRENADE_BOUNCE")), 1, "a blocked event is reported once per event number");
            // Another client's force-stance and landing events are not this client's.
            events.Snapshot(Packet(150, 0, (1, 1, 1, 5, [0x8a, 9, 10, 8], 5, 0), (40, 1, 0, 2, [0x47, 0x47], 0, 0)), ps);
            rig.Check(stances.Count == 1 && events.Seen[8] == 1 && events.Seen[10] == 1 && events.Seen[0x8a] == 0 && events.TakeLandings().Count == 0,
                "CG_CheckEntEvents dispatches the two new events of another client; they force no stance and dip no view");
            // More than four new events: only the last four of the ring.
            events.Snapshot(Packet(200, 0, (1, 1, 1, 15, [0x88, 0x88, 0x88, 0x88], 5, 0)), ps);
            rig.CheckEqual(events.Seen[0x88], 4, "CG_CheckEntEvents clamps to the last four events");
            // ET_FX has no events; an event entity runs its event once per incarnation.
            int before = events.Seen[0x56];
            events.Snapshot(Packet(250, 0, (50, 1, 8, 3, [0x56, 0x56, 0x56], 0, 0), (60, 1, 0x15 + 0x56, 0, [], 0, 0)), ps);
            events.Snapshot(Packet(300, 0, (50, 1, 8, 4, [0x56, 0x56, 0x56, 0x56], 0, 0), (60, 1, 0x15 + 0x56, 0, [], 0, 0)), ps);
            rig.CheckEqual(events.Seen[0x56] - before, 1, "ET_FX is skipped by the event loop; an event entity's event runs once");
            events.Snapshot(Packet(350, 0, (60, 2, 0x15 + 0x56, 0, [], 0, 0)), ps);
            rig.CheckEqual(events.Seen[0x56] - before, 2, "a new incarnation of an event entity runs its event again");
            // The unpredictable ring.
            events.Snapshot(Packet(400, 1, [0x0a]), ps);
            rig.Check(stances.Count == 2 && stances[1] == T6Stance.Prone, "the unpredictable ring is dispatched on the predicted player entity");
            // The server restart bit resets the centities.
            events.Snapshot(Packet(450, 1, [0x0a], 4), ps);
            rig.Check(stances.Count == 2, "a restart snapshot re-seeds the unpredictable sequence without replaying it");
            for (int code = 1; code < T6EntityEventNames.Names.Length; ++code)
                if (string.IsNullOrEmpty(T6EntityEventNames.Name(code)) || string.IsNullOrEmpty(T6ClientEntityEvents.BlockedOwner(code)))
                    rig.Check(false, $"event {code:x} has a name and an owner entry");
        }

        // ---- CG_EntityEvent over the real client scripts ----
        var instance = rig.Game.clientInst;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var engine = rig.ClientEngine;
        var oldCg = engine.cgArray;
        int oldFlags = engine.clientUIActiveFlags;
        var savedRumbles = Enumerable.Range(0, T6ClientRumble.MaxInfos).Select(index =>
            engine.gameState.Get(T6ClientRumble.FirstConfigString + index).ToArray()).ToArray();
        var cg = new LuiCodCgame { clientNum = 0, time = 1000 };
        engine.cgArray = cg;
        engine.clientUIActiveFlags = 1;
        var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        // CG_ProcessEntity asks for the players' DObjs (playerspawned): this fixture has no presentation, none exists.
        world.DObjs.BindExistence(_ => false);
        try
        {
            if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
            string[] names = ["damage_heavy", "dtp_rumble", "grenade_rumble", "riotshield_impact"];
            for (int index = 0; index < T6ClientRumble.MaxInfos; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index,
                    index >= 1 && index <= names.Length ? Encoding.Latin1.GetBytes(names[index - 1]) : []);
            runtime.Load(rig.Game.Database.LevelZone!.Name, "tdm");
            runtime.Start();
            var receiver = new T6ClientWeaponEvents(defs, 0);
            var events = receiver.Events;
            var reports = new List<string>();
            events.Report = reports.Add;
            events.World = () => world;
            world.EntityEvents = events;
            float water = -100000f;
            events.WaterHeight = (_, _, _) => water;
            var fires = new List<T6ClientWeaponEvents.Fire>();
            receiver.Fired += (fire, _) => fires.Add(fire);
            var ps = new T6PlayerState { ClientNum = 0, WeaponData = weapon, OtherFlags = 4, Origin = new(10, 20, 30) };
            byte[] psImage = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(psImage.AsSpan(GL.playerState_s.otherFlags), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(psImage.AsSpan(GL.playerState_s.weapon), weapon);
            world.AdmitPrediction(psImage);
            var first = Packet(1000, 0, (5, 1, 1, 0, [], 5, 0));
            world.AdmitSnapshot(first, _ => null);
            cg.nextSnap ??= new();
            events.Prediction(ps);
            events.Snapshot(first, ps);
            runtime.Frame();

            // The script callbacks of the predicted player: jump, land, foliage (clientscripts/mp/_footsteps).
            rig.Check(runtime.HasCallback("CodeCallback_PlayerJump") && runtime.HasCallback("CodeCallback_PlayerLand") &&
                runtime.HasCallback("CodeCallback_PlayerFoliage"), "the client scripts define the jump / land / foliage callbacks");
            // _footsteps plays its sounds on the entity: the evaluated pose owner of the presentation.
            world.AudioContext.CaptureEvaluatedSoundPose = _ => new(11, 13, 17);
            Predict(ps, events, (0x88, 3), (0x89 + 3, 20), (0xa9 + 4, 30), (0x01, 0));
            runtime.Frame();
            rig.Check(events.Seen[0x88] == 1 && events.Seen[0x8c] == 1 && events.Seen[0xad] == 1 && events.Seen[1] == 1,
                "EV_JUMP, both landing kinds and EV_FOLIAGE_SOUND run their script callbacks without a trap");
            // The same on another player's entity.
            var second = Packet(1050, 0, (5, 1, 1, 3, [0x88, 0x8c, 0x01], 5, 0));
            world.AdmitSnapshot(second, _ => null);
            events.Snapshot(second, ps);
            runtime.Frame();
            rig.Check(events.Seen[0x88] == 2 && events.Seen[1] == 2, "the callbacks run for a packet player entity too");

            // EV_EARTHQUAKE on an event entity starts a camera shake (CG_StartShakeCamera), no longer a blocked case.
            byte[] shakeRecords = new byte[4 * 0x24];
            var shakeSet = new T6CameraShakeSet(shakeRecords);
            world.CameraShakeOwner = () => shakeSet;
            var quake = Packet(1075, 0, (5, 1, 1, 3, [0x88, 0x8c, 0x01], 5, 0), (61, 1, 0x15 + 0x69, 0, [], 0, 0));
            world.AdmitSnapshot(quake, _ => null);
            events.Snapshot(quake, ps);
            rig.Check(events.Seen[0x69] == 1 && !reports.Any(text => text.Contains("EV_EARTHQUAKE")), "EV_EARTHQUAKE reaches the camera shake owner");
            // The fire case stays the weapon consumer's, with the script notifies around it.
            Predict(ps, events, (0x20, 7));
            rig.Check(fires.Count == 1 && fires[0].Event == 0x20 && fires[0].Parm == 7, "EV_FIRE_WEAPON reaches CG_FireWeapon's consumer");
            // One weapon sound & weapon raise: recoil reset + weaponForcedSelect clear, no blocked report.
            events.QueueLandings = true;
            int recoilResets = 0;
            events.ResetRecoil = () => ++recoilResets;
            Predict(ps, events, (0x12, 0), (0x18, 0), (0x19, 0));
            var raiseQueued = events.TakeLandings();
            var viewCg = new T6CgView
            {
                Time = 1000,
                WeaponRecoilAngles = new(1, 2, 3),
                WeaponRecoilSpeed = new(4, 5, 6),
                LastFov = 65f,
            };
            foreach (var (ev, parm) in raiseQueued) T6View.EntityEventLanding(viewCg, ev, parm);
            rig.Check(events.Seen[0x12] == 1 && events.Seen[0x18] == 1 && events.Seen[0x19] == 1 &&
                recoilResets == 2 && raiseQueued.Count == 2 &&
                viewCg.WeaponRecoilAngles == Vector3.Zero && viewCg.WeaponRecoilSpeed == Vector3.Zero &&
                !reports.Any(text => text.Contains("EV_RAISE_WEAPON") || text.Contains("EV_FIRST_RAISE_WEAPON")),
                "EV_RELOAD plays through the one-shot owner; EV_RAISE_WEAPON / EV_FIRST_RAISE_WEAPON reset view recoil without a blocked report");

            // EV_RAISE_PICKUP_WEAPON (CG_CheckForAirburstReset), EV_WEAPON_SWITCH_STARTED, EV_START_CAMERA_TWEEN.
            cg.airburstMarkDistance = 42;
            events.WeaponLaserOff = true;
            Predict(ps, events, (0x1a, 0), (0x1d, 0), (0xd2, 500));
            foreach (var (ev, parm) in events.TakeLandings()) T6View.EntityEventLanding(viewCg, ev, parm);
            rig.Check(cg.airburstMarkDistance == 0 && !events.WeaponLaserOff &&
                viewCg.TweenStartTime == 1000 && MathF.Abs(viewCg.TweenDuration - 0.5f) < 1e-5f && viewCg.TweenStartFov == 65f &&
                !reports.Any(text => text.Contains("EV_RAISE_PICKUP_WEAPON") || text.Contains("EV_WEAPON_SWITCH_STARTED") || text.Contains("EV_START_CAMERA_TWEEN")),
                "EV_RAISE_PICKUP_WEAPON resets airburstMarkDistance, EV_WEAPON_SWITCH_STARTED clears weaponLaserOff, EV_START_CAMERA_TWEEN starts view tween");
            events.QueueLandings = false;
            events.ResetRecoil = null;

            // Riot shield deploy / explosive impact / explosive splash camera shakes + rumble, and pickup/offhand/bolt/nightvision events.
            Array.Clear(shakeRecords);
            Predict(ps, events, (0x33, 0), (0x41, 0), (0x42, 100), (0x0b, (int)weapon), (0x0c, (int)weapon), (0x10, 0), (0x31, 0), (0x6d, 0), (0x6e, 0), (0x6f, 0));
            Dispatch(0xde, weapon, 5, 0);
            Dispatch(0xdf, weapon, 7, 0);
            rig.Check(!reports.Any(text => text.Contains("EV_DEPLOY_RIOTSHIELD") || text.Contains("EV_EXPLOSIVE_IMPACT_ON_SHIELD") ||
                text.Contains("EV_EXPLOSIVE_SPLASH_ON_SHIELD") || text.Contains("EV_ITEM_PICKUP") || text.Contains("EV_AMMO_PICKUP") ||
                text.Contains("EV_EMPTY_OFFHAND") || text.Contains("EV_SWITCH_OFFHAND") || text.Contains("EV_BOLT_IMPACT") ||
                text.Contains("EV_BOLT_IMPALE") || text.Contains("EV_MISSILE_REMOTE_BOOST")),
                "shield shakes, pickup/offhand, bolt impact/impale, nightvision and missile boost events dispatch without blocked reports");

            // Footsteps: queued unless the view is under water, then the footstep table's alias.
            Predict(ps, events, (0x81, 3));
            rig.CheckEqual(events.Footsteps.Count, 1, "CG_AddPlayerFootstepEvent queues a step");
            rig.Check(events.Footsteps[0] is { Predicted: true, EntityType: 1, PlayerView: true, MoveType: 1, Surface: 3 },
                "the queued step carries the view, the movement type and the surface");
            water = 100000f;
            Predict(ps, events, (0x82, 3));
            rig.CheckEqual(events.Footsteps.Count, 1, "a step is not queued while the view origin is under water");
            foreach (string table in (string[])["default_1st_person", "default_3rd_person", "default_1st_person_quiet", "default_3rd_person_quiet", "default_3rd_person_loud"])
                rig.Check(Enumerable.Range(1, 0x1f).Any(surface => T6ClientEntityEvents.FootstepAlias(world, table, surface, 1) != 0),
                    $"the footstep table {table} has run aliases");
            runtime.Frame();
            rig.CheckEqual(events.Footsteps.Count, 0, "CG_ProcessFootstepEvents consumes the queue in the script frame");
            // A step of a slot outside the snapshot (the spectator's own slot 0; a departed entity) is no trap.
            cg.snap ??= new();
            events.Footsteps.Add(new(true, 0, 1, true, 1, 3, false, false));
            events.Footsteps.Add(new(false, 900, 1, false, 1, 3, false, false));
            runtime.Frame();
            rig.CheckEqual(events.Footsteps.Count, 0, "a footstep without an admitted packet centity is processed");

            // Rumble: the configstring's rumble on the entity's client, on a position, stop and stop all.
            world.RegisterRumbles();
            var rumble = world.Rumble;
            rig.Check(rumble.Infos[1].RumbleNameIndex != 0 && rumble.Infos[2].RumbleNameIndex != 0, "the test rumbles are registered");
            Predict(ps, events, (0x70, 1));
            rig.Check(rumble.Active.Count(active => active.RumbleInfo == rumble.Infos[1] && !active.Loop &&
                active.SourceType == T6ClientRumble.SourceEntity && active.EntityNum == 0) == 1, "EV_PLAY_RUMBLE_ON_ENT plays on the event's client");
            rig.Check(rumble.Infos[3].Broadcast != 0, "grenade_rumble is a broadcast rumble (a position can play it)");
            Predict(ps, events, (0x73, 3));
            rig.Check(rumble.Active.Count(active => active.RumbleInfo == rumble.Infos[3] && active.Loop &&
                active.SourceType == T6ClientRumble.SourcePosition && active.Position == new Vector3(10, 20, 30)) == 1,
                "EV_PLAY_RUMBLELOOP_ON_POS plays at the entity's origin");
            Predict(ps, events, (0x74, 1));
            rig.Check(!rumble.Active.Any(active => active.RumbleInfo == rumble.Infos[1] && active.SourceType == T6ClientRumble.SourceEntity),
                "EV_STOP_RUMBLE stops the client's rumble of that name");
            Predict(ps, events, (0xd8, 0));
            rig.Check(rumble.Active.Any(active => active.RumbleInfo == rumble.Infos[2] && active.EntityNum == 0),
                "EV_DTP_LAND plays dtp_rumble on the entity");
            Predict(ps, events, (0x75, 0));
            rig.Check(!rumble.Active.Any(active => active.RumbleInfo != null), "EV_STOP_ALL_RUMBLES");

            // Effects: without a mounted FX scene the event is reported, never played elsewhere.
            var third = Packet(1100, 0, (5, 1, 1, 3, [0x88, 0x8c, 0x01], 5, 0), (70, 1, 0x15 + 0x56, 0, [], 0, 1), (71, 1, 0x15 + 0x56, 0, [], 0, 0x200));
            world.AdmitSnapshot(third, _ => null);
            events.Snapshot(third, ps);
            rig.Check(reports.Any(text => text.Contains("EV_PLAY_FX") && text.Contains("FX scene")),
                "EV_PLAY_FX without a mounted FX scene is reported");
            rig.Check(reports.Any(text => text.Contains("invalid effect id 512")), "CG_PlayFx rejects an effect id outside 1..0xc3");
            // EV_GRENADE_BOUNCE: the weapon's bounce alias of the surface; the bounce effect is what stays reported.
            var memory = rig.Game.Database.Memory;
            uint frag = rig.Game.G_GetWeaponForFullName("frag_grenade_mp");
            var fragDef = defs.Def(frag);
            rig.Check(fragDef.bounceSound != 0 && T6CgMediaSounds.BounceSound(memory, fragDef, 5) != 0 &&
                T6CgMediaSounds.BounceSound(memory, fragDef, 5) == T6CgMediaSounds.Hash(memory.CString(memory.U32(fragDef.bounceSound + 5 * 4))) &&
                T6CgMediaSounds.BounceSound(memory, fragDef, 32) == 0,
                "the frag grenade's bounce sound table names an alias for a surface type and none past its 32 entries");
            Dispatch(0x47, frag, 5, 0);
            rig.Check(events.Seen[0x47] == 1 && reports.Any(text => text.Contains("EV_GRENADE_BOUNCE") && text.Contains("bounce effect")),
                "EV_GRENADE_BOUNCE plays its sound through the one-shot owner and reports the effect half");

            // The explosion events: the explode notify, the impact and explosion sounds, the rumble and the shake.
            rig.CheckEqual(T6CgMediaSounds.SurfaceSound(T6CgMediaSounds.GrenadeExplode, 5), T6CgMediaSounds.Hash("wpn_grenade_explode_concrete"),
                "a surface sound is <prefix>_<infoParms name>");
            rig.CheckEqual(T6CgMediaSounds.SurfaceSound(T6CgMediaSounds.GrenadeExplode, 0), T6CgMediaSounds.Hash("wpn_grenade_explode_default"),
                "surface type 0 is the default alias");
            rig.CheckEqual(T6CgMediaSounds.SurfaceSound(T6CgMediaSounds.GrenadeExplode, 32), 0u, "no alias past the 32 entries of a surface table");
            rig.Check(fragDef.impactType == T6ImpactType.IMPACT_TYPE_GRENADE_EXPLODE &&
                T6CgMediaSounds.ImpactSound(memory, fragDef, 5) == T6CgMediaSounds.Hash("wpn_grenade_explode_concrete"),
                "the frag grenade's impact sound is the grenade explosion table's");
            Array.Clear(shakeRecords);
            foreach (var active in rumble.Active) active.RumbleInfo = null;
            int vmTop = instance.gScrVmPub.top;
            Dispatch(0x48, frag, 5, 0);
            rig.Check(events.Seen[0x48] == 1 && instance.gScrVmPub.top == vmTop && instance.gScrVmPub.inparamcount == 0,
                "EV_GRENADE_EXPLODE notifies level explode and leaves the client VM stack as it was");
            rig.Check(reports.Any(text => text.Contains("EV_GRENADE_EXPLODE") && text.Contains("explosion effects")),
                "the explosion's effects, marks and impulses are what stays reported");
            rig.Check(fragDef.explosionRumble != "grenade_rumble" ||
                rumble.Active.Any(active => active.RumbleInfo == rumble.Infos[3] && active.SourceType == T6ClientRumble.SourcePosition),
                $"the weapon's explosion rumble ({fragDef.explosionRumble}) plays at the explosion");
            rig.Check((fragDef.explosionCameraShakeDuration != 0 && fragDef.explosionCameraShakeRadius != 0) == shakeRecords.Any(value => value != 0),
                $"the weapon's explosion camera shake starts exactly when it has a duration and a radius ({fragDef.explosionCameraShakeDuration}, {fragDef.explosionCameraShakeRadius})");
            foreach (int explosion in (int[])[0x49, 0x4a, 0x4b, 0x4c, 0x4d, 0x50, 0x51, 0x52])
                Dispatch(explosion, frag, 5, 0);
            rig.Check(instance.gScrVmPub.top == vmTop && instance.gScrVmPub.inparamcount == 0 &&
                ((int[])[0x49, 0x4a, 0x4b, 0x4c, 0x4d, 0x50, 0x51, 0x52]).All(explosion => events.Seen[explosion] == 1),
                "every explosion case runs without a trap and balances the VM stack");

            // Melee and bullet hits: the sounds and notifies; a hit on the admitted player 5 notifies its face.
            var mp7 = defs.Def(weapon);
            rig.Check(T6CgMediaSounds.ImpactSound(memory, mp7, 5, 8, out bool armor) == T6CgMediaSounds.Hash("prj_bullet_impact_small_concrete") && !armor,
                "impact flag 8 is a small bullet impact whatever the weapon");
            rig.Check(T6CgMediaSounds.ImpactSound(memory, mp7, 5, 8 | 4, out _) == T6CgMediaSounds.Hash("prj_bullet_impact_small_exit_concrete"),
                "impact flag 4 takes the exit table");
            rig.Check(T6CgMediaSounds.ImpactSound(memory, mp7, 5, 0, out _) == T6CgMediaSounds.ImpactSound(memory, mp7, 5),
                "without flags the impact sound is the weapon's impact type's");
            T6CgMediaSounds.ImpactSound(memory, mp7, 5, 0x10, out armor);
            rig.Check(armor, "a vehicle armor hit is reported as the override it is");
            void Hit(byte[] image, int source, int target, byte flags)
            {
                BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum), (short)source);
                BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.groundEntityNum), (short)target);
                image[GL.entityState_s.un1] = flags;
            }
            vmTop = instance.gScrVmPub.top;
            Dispatch(0x3e, weapon, 7, 0, image => Hit(image, 0, 5, 3));
            Dispatch(0x3f, weapon, 5, 0, image => Hit(image, 0, 0x3ff, 0));
            Dispatch(0x43, weapon, 7, 0, image => Hit(image, 0, 0x3ff, 0));
            Dispatch(0x44, weapon, 5, 0, image => Hit(image, 0, 5, 0));
            Dispatch(0x40, weapon, 5, 0);
            rig.Check(events.Seen[0x3e] == 1 && events.Seen[0x3f] == 1 && events.Seen[0x43] == 1 && events.Seen[0x44] == 1 && events.Seen[0x40] == 1 &&
                instance.gScrVmPub.top == vmTop && instance.gScrVmPub.inparamcount == 0,
                "the bullet hit cases run without a trap and balance the VM stack");
            rig.Check(reports.Any(text => text.Contains("EV_BULLET_HIT (") && text.Contains("tracers")) &&
                reports.Any(text => text.Contains("EV_BULLET_HIT_CLIENT_SHIELD") && text.Contains("delayed shield hit view effects")),
                "the impact effects, tracers and the delayed shield view effects are what stays reported (the shield rumble, shake and sound are delivered)");
            rig.Check(rumble.Active.Any(active => active.RumbleInfo != null && active.SourceType == T6ClientRumble.SourceEntity) ||
                !Enumerable.Range(0, T6ClientRumble.MaxInfos).Any(index => Encoding.Latin1.GetString(rumble.ConfigString(index)) == "riotshield_impact"),
                "a bullet on the viewed player's shield plays riotshield_impact when the level registers it");
            foreach (int parm in (int[])[0, 1, 2, 3, 4])
            {
                Dispatch(0x35, weapon, 0, parm, image => Hit(image, 5, 0, 0));
                Dispatch(0x36, weapon, 0, parm, image => Hit(image, 5, 0, 0));
            }
            Dispatch(0x27, weapon, 0, 0);
            Dispatch(0x37, weapon, 0, 0);
            rig.Check(events.Seen[0x35] == 5 && events.Seen[0x36] == 5 && events.Seen[0x27] == 1 && events.Seen[0x37] == 1 &&
                instance.gScrVmPub.top == vmTop && instance.gScrVmPub.inparamcount == 0,
                "the melee cases run without a trap and balance the VM stack");
            rig.Check(reports.Any(text => text.Contains("EV_MELEE_HIT") && text.Contains("CG_DogBloodEvent")) &&
                !reports.Any(text => text.Contains("EV_MELEE_MISS")), "a melee miss is whole; a dog's melee hit reports its blood event");

            // An event entity's one event, with the weapon, surface type and parameter the case reads.
            void Dispatch(int code, uint eventWeapon, byte surfType, int parm, Action<byte[]>? write = null)
            {
                byte[] image = new byte[GL.entityState_s.Size];
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), 80);
                BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)(0x15 + code));
                BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.weapon), eventWeapon);
                image[GL.entityState_s.surfType] = surfType;
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.eventParm), parm);
                write?.Invoke(image);
                events.EntityEvent(new(T6ClientEntityEvents.Source.EventEntity, 80, 1, 0x15 + code, 0, code, parm, cg.time, eventWeapon, image, null));
            }
            foreach (string text in reports) Console.WriteLine("  report: " + text);
        }
        finally
        {
            runtime.Dispose();
            world.ClearLevel();
            for (int index = 0; index < T6ClientRumble.MaxInfos; ++index)
                engine.gameState.Modified(T6ClientRumble.FirstConfigString + index, savedRumbles[index]);
            engine.cgArray = oldCg;
            engine.clientUIActiveFlags = oldFlags;
        }

        // New predictable events on the predicted player.
        static void Predict(T6PlayerState ps, T6ClientEntityEvents events, params (int Event, int Parm)[] added)
        {
            foreach (var (code, parm) in added)
            {
                int slot = ps.PredictableEventSequence & 3;
                ps.PredictableEvents[slot] = code; ps.PredictableEventParms[slot] = parm;
                ps.PredictableEventSequence = ps.PredictableEventSequence + 1 & 0xff;
                events.Prediction(ps);
            }
        }
    }

    // A snapshot: the unpredictable ring of the player state and entities (slot, generation, type, sequence, the ring's
    // events with parm 0, clientNum, eventParm).
    static ServerSnapshot Packet(int time, int unpredictable, byte[] unpredictableEvents, int flags,
        params (int Slot, int Generation, int Type, int Sequence, byte[] Events, int Client, int Parm)[] entities)
    {
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
        {
            writer.Write(1); writer.Write(entities.Length);
            foreach (var entity in entities)
            {
                byte[] image = new byte[GL.entityState_s.Size];
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), entity.Slot);
                BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)entity.Type);
                BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eventSequence), (short)entity.Sequence);
                // The ring as the server leaves it: event i of the sequence in slot i & 3 (the given events are the last ones).
                for (int n = 0; n < entity.Events.Length; ++n)
                    image[GL.entityState_s.events + (entity.Sequence - entity.Events.Length + n & 3)] = entity.Events[n];
                image[GL.entityState_s.clientNum] = (byte)entity.Client;
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.eventParm), entity.Parm);
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), (ushort)entity.Generation);
                writer.Write(entity.Slot); writer.Write(entity.Generation); writer.Write(image.Length); writer.Write(image);
            }
        }
        byte[] player = new byte[GL.playerState_s.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(player.AsSpan(GL.playerState_s.otherFlags), 4);
        BinaryPrimitives.WriteInt16LittleEndian(player.AsSpan(GL.playerState_s.unpredictableEventSequence), (short)unpredictable);
        for (int n = 0; n < unpredictableEvents.Length; ++n)
            BinaryPrimitives.WriteInt32LittleEndian(player.AsSpan(GL.playerState_s.unpredictableEvents + (unpredictable - unpredictableEvents.Length + n & 3) * 4), unpredictableEvents[n]);
        return new ServerSnapshot { ServerTime = time, SnapFlags = flags, PlayerState = player,
            MatchState = new byte[GL.MatchState.Size], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
    }

    static ServerSnapshot Packet(int time, int unpredictable, byte[] unpredictableEvents, int flags = 0) =>
        Packet(time, unpredictable, unpredictableEvents, flags, []);

    static ServerSnapshot Packet(int time, int flags,
        params (int Slot, int Generation, int Type, int Sequence, byte[] Events, int Client, int Parm)[] entities) =>
        Packet(time, 0, [], flags, entities);
}
