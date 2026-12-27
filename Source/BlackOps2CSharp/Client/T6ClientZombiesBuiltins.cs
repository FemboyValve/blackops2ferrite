using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The Zombies client-script builtins of the cgame (instance 1). Each is keyed by its canonical MP builtin-table address
// (GscBuiltins.g.cs) and carries the t6zm body it ports; the t6zm table entry is the canonical id's {min, max} row.
internal static class T6ClientZombiesBuiltins
{
    internal static void Register()
    {
        // ===== t6zm 007cda10 (canonical 007ce2c0): resetzombieboxweapons() =====
        // memset of the 32 twelve-byte box-weapon records (0x180 bytes at 011201b0) and the count (01120180) = 0.
        GscNatives.Register(0x007ce2c0, (GscBuiltinFunction)(instance =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007cda10).ResetZombieBoxWeapons()));
        // ===== t6zm 007cda30 CScr_AddZombieBoxWeapon (canonical 007ce2e0): addzombieboxweapon(weapon, model, upgraded) =====
        GscNatives.Register(0x007ce2e0, (GscBuiltinFunction)AddZombieBoxWeapon);
        // ===== t6zm 007c0ac0 (canonical 007c14f0, client table {1, 2}): getweaponmodel(weapon [, index]) =====
        GscNatives.Register(0x007c14f0, (GscBuiltinFunction)GetWeaponModel);
        // ===== t6mp 00445790: findstaticmodelindex(origin) (T6ClientScriptWorld.FindStaticModelIndex) =====
        GscNatives.Register(0x00445790, (GscBuiltinFunction)(instance =>
        {
            Span<float> origin = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, origin);
            if (T6ClientEntityQueryBuiltins.World(instance, 0x00445790).FindStaticModelIndex(origin) is int index)
                GscVm.Scr_AddInt(instance, index);
        }));
        // ===== t6mp 007cd690 (CScr_GetDynEntArray 00490870 -> SCR_DynEnt_GetDynEntityArray 00542d70): getdynentarray([targetname]) =====
        // Retail walks cm.dynEntCount / cm.dynEntDefList and adds one script entity per dynent whose targetname matches (every one with no argument). NOT RETAIL: the client keeps no
        // map dynent list (createdynentandlaunch's dynents are fire-and-forget), so the array is empty; the script that asks (ambient / destructible setup) then finds no dynents.
        GscNatives.Register(0x007cd690, (GscBuiltinFunction)(instance => GscVm.Scr_MakeArray(instance)));
        // ===== t6zm 007c0fe0 (canonical 007c1a10): sessionmodeisonlinegame() =====
        // Scr_AddBool(Com_SessionMode_IsOnlineGame (t6zm 0060bb60: sSessionModeState & 4) != 0).
        GscNatives.Register(0x007c1a10, (GscBuiltinFunction)(instance =>
            GscVm.Scr_AddBool(instance, (instance.host!.sSessionModeState & 4) != 0)));
        // ===== t6zm 007cd9f0 (canonical 007ce2a0): getserverhighestclientfieldversion() =====
        // Scr_AddBool(dword_11FCB98): the highest client-field version of the received game state, pushed unnormalized.
        GscNatives.Register(0x007ce2a0, (GscBuiltinFunction)(instance =>
            GscVm.Scr_AddInt(instance, T6ClientEntityQueryBuiltins.World(instance, 0x007cd9f0).ServerHighestClientFieldVersion)));
        // ===== t6zm 007cd330 (canonical 007cdbe0): setworldfogactivebank(localClientNum, bank) =====
        // CScr_GetLocalClientNum, then 0068b8a0: the cg's active world fog bank (refdef.worldFogMode, cg +0x64632) = bank.
        GscNatives.Register(0x007cdbe0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cd330);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            world.SetWorldFogActiveBank(unchecked((ushort)GscVm.Scr_GetInt(instance, 1)));
        }));
        // ===== t6zm 0041d3d0 (canonical 004a5110, client table {6, 8}): createdynentandlaunch(localClientNum, model, origin,
        //      angles, launchOrigin, force [, fx [, unused]]) (retail CScr_CreateDynEntAndLaunch 00490af0) =====
        GscNatives.Register(0x004a5110, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x0041d3d0);
            GscVm.Scr_GetInt(instance, 0);                                                       // 0041d3da
            string name = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 1))).TrimEnd('\0');
            int modelIndex = world.ClientModelIndex(name);                                       // 0041d3f0 005a48f0
            if (modelIndex < 0)
            {
                GscVm.Scr_Error(instance, $"model '{name}' not precached\n", true);
                return;
            }
            Span<float> origin = stackalloc float[3], angles = stackalloc float[3],
                launchOrigin = stackalloc float[3], force = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 2, origin);
            GscVm.Scr_GetVector(instance, 3, angles);
            GscVm.Scr_GetVector(instance, 4, launchOrigin);
            GscVm.Scr_GetVector(instance, 5, force);
            int fxId = GscVm.Scr_GetNumParam(instance) > 6 ? GscVm.Scr_GetInt(instance, 6) : 0;  // 0041d46f
            if (GscVm.Scr_GetNumParam(instance) > 7)
                GscVm.Scr_GetInt(instance, 7);                                                   // 0041d48c
            world.LaunchClientDynEnt(modelIndex,
                new(origin[0], origin[1], origin[2]),
                new(angles[0], angles[1], angles[2]),
                new(launchOrigin[0], launchOrigin[1], launchOrigin[2]),
                new(force[0], force[1], force[2]),
                fxId);
        }));
        // ===== t6zm 007bd7e0 (canonical 007be200): ismaturecontentenabled() (server CScr_IsMatureContentEnabled 00477e70) =====
        // Scr_AddInt(client instance, GamerProfile_GetFeature(9)) (t6zm 00535760: case 9 is s_gpGlob.isMatureContentEnabled,
        // 1 from the static initializer 005d0500 until the cg_mature profile update changes it).
        GscNatives.Register(0x007be200, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007bd7e0);
            GscVm.Scr_AddInt(instance, world.Engine.GamerProfile.isMatureContentEnabled ? 1 : 0);   // 007bd7e2..007bd7ed
        }));
        // ===== t6zm 007cdbe0 (canonical 007ce490, client table {2, 2}): setburn(localClientNum, seconds) =====
        // CScr_GetLocalClientNum (Scr_GetInt(1, 0); outside [0, 1) Scr_Error "Trying to get a local client index ..."), then
        // seconds = Scr_GetFloat(1, 1): below 0 is Scr_ParamError(1, 1, "Time must be positive") (0c10850); then
        // CG_SetBurn(lcn, cvttss2si(seconds * 1000.0f)) (0048bba0: the burn record and CG_SetupFlameFX(lcn, 1)).
        GscNatives.Register(0x007ce490, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cdbe0);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            float seconds = (float)GscVm.Scr_GetFloat(instance, 1);
            if (0.0f > seconds)
                GscVm.Scr_ParamError(instance, 1, "Time must be positive");
            (world.Engine.cgArray ?? throw new GscTrapException(0x0048bba0, "setburn has no cgame owner."))
                .CG_SetBurn(0, T6PmoveMath.Cvttss2si(seconds * 1000.0f));
        }));
        // ===== t6zm 007ceeb0.. (canonical 007cf610): <entity> processclientfieldsasifnew() =====
        // A non-entity reference is Scr_Error "not an entity". The centity is the predicted player entity when self is
        // the local client's predicted client number (00580040), else cg_entities[self] (refused on a dedicated server).
        GscNatives.Register(0x007cf610, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ceeb0);
            if (reference.classnum != 0)
            {
                GscVm.Scr_Error(instance, "not an entity", false);
                return;
            }
            if (reference.client != 0)
                throw new GscTrapException(0x007ceeb0, "processclientfieldsasifnew: additional local clients have no centity owner");
            world.ProcessClientFieldsAsIfNew(reference.entnum);
        }));
        // ===== t6zm 007cd380 (canonical 007cdc30): getworldfogscriptid(localClientNum) =====
        // CScr_GetLocalClientNum, then Scr_AddBool(CG_GetWorldFogVolumeScriptID(lcn)) (t6zm 00798630, pushed unnormalized).
        GscNatives.Register(0x007cdc30, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cd380);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, world.WorldFogVolumeScriptId());
        }));
        // ===== t6zm 007c6f60 (canonical 007c79e0): <player> getlocalclientnumber() =====
        // Only a local player (00600170: an active local client whose snapshot's ps.otherFlags & 6 and ps.clientNum is self)
        // answers: Scr_AddBool(cg.localClientNum) for the active client whose cg.clientNum is self; none: no result.
        // Anything else: Scr_Error "You can only call GetLocalClientNumber on players.".
        GscNatives.Register(0x007c79e0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c6f60);
            if (!world.IsLocalPlayerEntity(reference.entnum))
            {
                GscVm.Scr_Error(instance, "You can only call GetLocalClientNumber on players.", false);
                return;
            }
            if (world.LocalClientUiActive && world.HasSnapshot && world.ClientNum == reference.entnum)
                GscVm.Scr_AddInt(instance, 0);
        }));
        // ===== t6zm 004576d0 (canonical 0042f6b0): isspectating(localClientNum [, ignoreThirdPerson]) =====
        // A demo answers its free-move / third-person camera. Otherwise true when the predicted player state's otherFlags
        // & 0x1a, unless the second parameter is nonzero, cg.renderingThirdPerson (+0x480a0) is 0 and otherFlags & 2.
        GscNatives.Register(0x0042f6b0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x004576d0);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            if (world.DemoPlaying)
                throw new GscTrapException(0x004576f5, "isspectating: demo playback cameras are not ported");
            uint otherFlags = BinaryPrimitives.ReadUInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.otherFlags));
            bool spectating = (GscVm.Scr_GetNumParam(instance) <= 1 || GscVm.Scr_GetInt(instance, 1) == 0 ||
                world.RenderingThirdPerson != 0 || (otherFlags & 2) == 0) && (otherFlags & 0x1a) != 0;
            GscVm.Scr_AddBool(instance, spectating);
        }));
        // ===== t6zm 007c1e00 / 007c1e20 / 007c1e40 / 007c1e60 (canonical 007c2820 / 007c2840 / 007c2860 / 007c2880):
        //       demoisanyfreemovecamera / demoismoviecamera / demoiseditcamera / demoisdollycamera() =====
        // Scr_AddBool of the demo player's camera predicate; with no demo playing (Demo_IsPlaying 00430a70: state 2) the
        // demo cameras are inactive. Demo playback is not ported: a playing demo is refused.
        foreach (var (key, body, name) in new (uint, uint, string)[] { (0x007c2820, 0x007c1e00, "Demo_IsAnyFreeMoveCamera"),
            (0x007c2840, 0x007c1e20, "Demo_IsMovieCamera"), (0x007c2860, 0x007c1e40, "Demo_IsCameraEditMode"),
            (0x007c2880, 0x007c1e60, "Demo_IsDollyCamera") })
            GscNatives.Register(key, (GscBuiltinFunction)(instance =>
            {
                if (T6ClientEntityQueryBuiltins.World(instance, body).DemoPlaying)
                    throw new GscTrapException(body, $"{name}: demo playback cameras are not ported");
                GscVm.Scr_AddBool(instance, false);
            }));
        // ===== t6zm 007ccf60 (canonical 007cd9e0): sethidegumpalpha(localClientNum [, color]) =====
        // cg +0x87668 = 1, the alpha (+0x87678) = 1.0, its start time (+0x8767c) = the demo's Sys_Milliseconds or cg.time,
        // and with a second parameter the color vector (+0x8766c).
        GscNatives.Register(0x007cd9e0, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ccf60);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            if (world.DemoPlaying)
                throw new GscTrapException(0x007ccf94, "sethidegumpalpha: demo playback clock is not ported");
            Span<float> color = stackalloc float[3];
            bool hasColor = GscVm.Scr_GetNumParam(instance) > 1;
            if (hasColor) GscVm.Scr_GetVector(instance, 1, color);
            world.SetHideGumpAlpha(hasColor ? new System.Numerics.Vector3(color[0], color[1], color[2]) : null);
        }));
        // ===== t6zm 007c6f10 (canonical 007c7990): <entity> geteyeapprox() =====
        // The self entity is not read: cg.nextSnap's ps.origin with ps.viewHeightCurrent (+0x208) added to z.
        GscNatives.Register(0x007c7990, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c6f10);
            byte[] ps = world.NextSnapshotPlayerState ?? throw new GscTrapException(0x007c6f10, "geteyeapprox: cg.nextSnap is NULL");
            Span<float> eye = stackalloc float[3];
            for (int i = 0; i < 3; ++i)
                eye[i] = BitConverter.ToSingle(ps, GL.playerState_s.origin + i * 4);
            eye[2] += BitConverter.ToSingle(ps, 0x208);
            GscVm.Scr_AddVector(instance, eye);
        }));
        // ===== t6zm 007ceb70 (canonical 007cf2e0): <entity> setalphafadeforname(alpha) =====
        // Scr_GetFloat(0) into the local client's 18-entry name record table (00548920: 01071f50 + 360 * localClientNum,
        // 20 bytes per client) at +16 of the self entity number's record. The self reference's local client selects the
        // table; the entity number is not range-checked by the original (a client number by authored use).
        GscNatives.Register(0x007cf2e0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007ceb70);
            float alpha = (float)GscVm.Scr_GetFloat(instance, 0);
            if (reference.client != 0)
                throw new GscTrapException(0x007ceb70, "setalphafadeforname: additional local clients have no name record table");
            if ((uint)reference.entnum >= 18)
                throw new GscTrapException(0x007ceb8e, $"setalphafadeforname: entity {reference.entnum} lies outside the 18-record name table");
            world.NameAlphaFade[reference.entnum] = alpha;
        }));
        // ===== t6zm 007ceba0 / 007cec20 (canonical 007cf310 / 007cf390): <player> usealternateaimparams() /
        //       clearalternateaimparams() =====
        // Not a local player (00600170): Scr_Error "You can only call UseAlternateAim on players." / "...ClearAlternateAim...".
        // In a Zombies session (Com_SessionMode_IsMode(4)) the active local client whose cg.nextSnap is set and whose
        // cg.clientNum is self gets cg +0x84448 = 1 / 0 (the aim-assist parameter set); none: Scr_Error
        // "UseAlternateAimParams had no effect..." / "ClearAlternateAimParams had no effect...". Otherwise nothing.
        foreach (var (key, body, use) in new (uint, uint, bool)[] { (0x007cf310, 0x007ceba0, true), (0x007cf390, 0x007cec20, false) })
            GscNatives.Register(key, (GscBuiltinMethod)((instance, reference) =>
            {
                var world = T6ClientEntityQueryBuiltins.World(instance, body);
                string name = use ? "UseAlternateAim" : "ClearAlternateAim";
                if (!world.IsLocalPlayerEntity(reference.entnum))
                {
                    GscVm.Scr_Error(instance, $"You can only call {name} on players.", false);
                    return;
                }
                if ((instance.host!.sSessionModeState & 0x10) == 0) return;
                if (!(world.LocalClientUiActive && world.HasSnapshot && world.ClientNum == reference.entnum))
                {
                    GscVm.Scr_Error(instance, $"{name}Params had no effect...", false);
                    return;
                }
                world.UseAlternateAimParams = use;
            }));
        // ===== t6zm 007cce60 (canonical 007cd8e0): usealternatereviveicon(enabled) =====
        // The revive icon material in use (dword_11165D4) becomes the alternate (011165D8) or the default (011165DC).
        GscNatives.Register(0x007cd8e0, (GscBuiltinFunction)(instance =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007cce60).UseAlternateReviveIcon = GscVm.Scr_GetInt(instance, 0) != 0));
    }

    // The weapon (BG_GetWeaponForFullName over the registered weapons): none -> "" (the "none" compare's result is
    // unused). With two or more parameters the index argument is kept when it is <= 0xff (unsigned) and the variant's
    // world model of that index (+0x394) is set, else 0. The third-parameter arm (the weapon definition's model array)
    // is outside the client table's {1, 2} parameter range. The answer is that world model's name.
    static void GetWeaponModel(GscInstance instance)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c0ac0);
        uint weapon = world.Game.G_GetWeaponForFullName(Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 0)));
        if ((byte)weapon == 0)
        {
            GscVm.Scr_AddString(instance, "\0"u8);
            return;
        }
        uint index = 0;
        uint parameters = GscVm.Scr_GetNumParam(instance);
        if (parameters >= 2)
        {
            index = unchecked((uint)GscVm.Scr_GetInt(instance, 1));
            if (index > 0xff || world.Game.WorldModelName(weapon, (int)index) is null) index = 0;
        }
        if (parameters == 3)
            throw new GscTrapException(0x007c0b33, "getweaponmodel: the three-parameter arm is outside the client table's range");
        GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes((world.Game.WorldModelName(weapon, (int)index) ?? "") + "\0"));
    }

    // Arguments are read in order (weapon string, model string, int). The first record whose model index is 0 receives
    // CG_GetModelIndex(model, 0) and (arg2 == 1); when no record is free the builtin returns having written nothing.
    // The weapon is BG_GetWeaponForFullName over the client's registered weapons; none: Scr_Error "AddZombieBoxWeapon:
    // Failed to find weapon %s" (nonterminal, after the model/flag writes). Otherwise the count increments and the
    // record's weapon definition is BG_GetWeaponDef(weapon).
    static void AddZombieBoxWeapon(GscInstance instance)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cda30);
        string weaponName = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 0));
        string model = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
        int upgraded = GscVm.Scr_GetInt(instance, 2);
        int slot = world.FreeZombieBoxWeaponSlot();
        if (slot < 0) return;
        world.SetZombieBoxWeaponModel(slot, unchecked((ushort)world.ClientModelIndex(model)), upgraded == 1);
        uint weapon = world.Game.G_GetWeaponForFullName(weaponName);
        if ((byte)weapon == 0)
            GscVm.Scr_Error(instance, $"AddZombieBoxWeapon: Failed to find weapon {weaponName}", false);
        world.SetZombieBoxWeapon(slot, weapon);
    }
}

internal sealed partial class T6ClientScriptWorld
{
    // cg state the Zombies client builtins write; their consumers are the cgame view/HUD owners.
    internal void SetWorldFogActiveBank(ushort bank) =>
        (engine.cgArray ?? throw new InvalidOperationException("setworldfogactivebank has no cgame refdef owner.")).refdefWorldFogMode = bank;
    internal readonly float[] NameAlphaFade = new float[18]; // 01071f50 + 20 * client + 16 (setalphafadeforname)
    internal bool UseAlternateReviveIcon;              // dword_11165D4 selects 011165D8 over 011165DC
    internal bool UseAlternateAimParams;               // cg +0x84448 (usealternateaimparams / clearalternateaimparams)
    internal bool HideGumpActive;                      // cg +0x87668
    internal float HideGumpAlpha;                      // cg +0x87678
    internal int HideGumpStartTime;                    // cg +0x8767c
    internal System.Numerics.Vector3 HideGumpColor;    // cg +0x8766c

    internal Action<uint, System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, uint>? LaunchDynEntHandler { get; set; }
    internal int ClientDynEntLaunchCount { get; private set; }

    /// <summary>DynEntCl_CreateEntityModel for EV_CREATE_DYNENT: model header, origin, angles, hit point (pos.trDelta), force (apos.trDelta), FX header (0: none).</summary>
    internal Action<uint, System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, uint>? CreateDynEntHandler { get; set; }
    internal int ScriptDynEntCreateCount { get; private set; }

    internal void CreateScriptDynEnt(int modelIndex, System.Numerics.Vector3 origin, System.Numerics.Vector3 angles,
        System.Numerics.Vector3 hitPoint, System.Numerics.Vector3 force, int fxId)
    {
        RequireGameplayPhase();
        uint modelHeader = modelIndex >= 0 ? ReceivedModel(modelIndex) : 0;
        if (modelHeader == 0) return;
        ++ScriptDynEntCreateCount;
        uint fxHeader = fxId > 0 && fxId < 0xc4 && ScriptFx.Bound ? ScriptFx.Definition(fxId) : 0;
        CreateDynEntHandler?.Invoke(modelHeader, origin, angles, hitPoint, force, fxHeader);
    }

    internal void LaunchClientDynEnt(int modelIndex, System.Numerics.Vector3 origin, System.Numerics.Vector3 angles,
        System.Numerics.Vector3 launchOrigin, System.Numerics.Vector3 force, int fxId)
    {
        RequireGameplayPhase();
        uint modelHeader = modelIndex >= 0 ? ReceivedModel(modelIndex) : 0;
        if (modelHeader == 0) return;
        ++ClientDynEntLaunchCount;
        uint fxHeader = fxId > 0 && fxId < 0xc4 && ScriptFx.Bound ? ScriptFx.Definition(fxId) : 0;
        LaunchDynEntHandler?.Invoke(modelHeader, origin, angles, launchOrigin, force, fxHeader);
    }

    internal void SetHideGumpAlpha(System.Numerics.Vector3? color)
    {
        RequireGameplayPhase();
        HideGumpActive = true;
        HideGumpAlpha = 1.0f;
        HideGumpStartTime = ClientTime;
        if (color is { } value) HideGumpColor = value;
    }

    // ===== t6zm 00798630 (t6mp 004e46b0, bytes 1.0): CG_GetWorldFogVolumeScriptID(lcn) =====
    // Over rgp.world's fog volumes (worldFogVolumeCount +308, read as a short; worldFogVolumes +312, 100 bytes each;
    // worldFogVolumePlanes +320): the first volume whose control word (+12) shares a bit with the active bank (cg +0x64632)
    // and whose planes (first = control >> 16, count = ((control >> 8) & 0xff) + 1) all have
    // vieworg.y * n.y + vieworg.x * n.x + vieworg.z * n.z + d <= 0 for the refdef origin answers its script id (+32, a
    // ushort); none -1.
    internal int WorldFogVolumeScriptId()
    {
        RequireGameplayPhase();
        var memory = game.Database.Memory;
        uint world = LevelGfxWorld();
        short count = unchecked((short)memory.I32(world + L.GfxWorld.worldFogVolumeCount));
        if (memory.I32(world + L.GfxWorld.worldFogVolumeCount) == 0) return -1;
        var cg = engine.cgArray ?? throw new InvalidOperationException("getworldfogscriptid has no cgame refdef owner.");
        uint volumes = memory.U32(world + L.GfxWorld.worldFogVolumes), planes = memory.U32(world + L.GfxWorld.worldFogVolumePlanes);
        uint bank = cg.refdefWorldFogMode;
        for (short volume = 0; volume < count; ++volume)
        {
            uint at = volumes + (uint)(volume * L.GfxWorldFogVolume.Size);
            uint control = memory.U32(at + L.GfxWorldFogVolume.control);
            if ((bank & control) == 0) continue;
            bool inside = true;
            uint plane = planes + (control >> 16) * 16;
            for (uint i = 0; i < ((control >> 8) & 0xff) + 1; ++i, plane += 16)
            {
                float d = cg.refdefVieworg[1] * memory.F32(plane + 4) + cg.refdefVieworg[0] * memory.F32(plane);
                d += cg.refdefVieworg[2] * memory.F32(plane + 8);
                if (d + memory.F32(plane + 12) > 0.0f) { inside = false; break; }
            }
            if (inside) return memory.U16(at + L.GfxWorldFogVolume.controlEx);
        }
        return -1;
    }

    // ===== t6mp 00445790 (recovered 0047f520): CScr_FindStaticModelIndex(origin) =====
    // The first of rgp.world's dpvs.smodelDrawInsts (0x98 bytes each) whose placement origin lies within distance 1.0
    // (00ad3b7c) of origin: dy*dy + dx*dx + dz*dz < 1.0 in float, in that order. No match pushes nothing (undefined).
    internal int? FindStaticModelIndex(ReadOnlySpan<float> origin)
    {
        RequireGameplayPhase();
        var memory = game.Database.Memory;
        uint dpvs = LevelGfxWorld() + L.GfxWorld.dpvs;
        uint count = memory.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint inst = memory.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        for (uint i = 0; i < count; ++i, inst += L.GfxStaticModelDrawInst.Size)
        {
            uint at = inst + L.GfxStaticModelDrawInst.placement + L.GfxPlacement.origin;
            float dx = origin[0] - memory.F32(at), dy = origin[1] - memory.F32(at + 4), dz = origin[2] - memory.F32(at + 8);
            if (dy * dy + dx * dx + dz * dz < 1.0f)
                return (int)i;
        }
        return null;
    }

    internal void ProcessClientFieldsAsIfNew(int entity)
    {
        RequireGameplayPhase();
        var cg = engine.cgArray ?? throw new InvalidOperationException("processclientfieldsasifnew has no cgame owner.");
        byte[] snapMatch = cg.snap?.matchState.image ?? throw new GscTrapException(0x007cef22, "processclientfieldsasifnew: cg.snap is NULL");
        byte[] nextMatch = cg.nextSnap?.matchState.image ?? throw new GscTrapException(0x007cef22, "processclientfieldsasifnew: cg.nextSnap is NULL");
        byte[] image = entity == cg.predictedPlayerState.clientNum
            ? PredictedEntityImage ?? throw new GscTrapException(0x007ceec3, "processclientfieldsasifnew: no predicted player entity image")
            : RequireEntity(entity).Image;
        int eType = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        FieldCallbacks.ProcessAsIfNew(0, entity, eType, snapMatch, nextMatch, eType == 1 ? cg.snap.ps.image : null);
    }

    // rgp.world: the level's GfxWorld (the level zone's one GfxWorld asset).
    uint levelGfxWorld_;
    uint LevelGfxWorld()
    {
        if (levelGfxWorld_ != 0) return levelGfxWorld_;
        var zone = game.Database.LevelZone ?? throw new InvalidOperationException("The cgame has no loaded level zone (rgp.world).");
        var worlds = zone.OfType(XAssetType.GfxWorld).ToArray();
        if (worlds.Length != 1) throw new InvalidDataException($"The level zone has {worlds.Length} GfxWorld assets (rgp.world).");
        return levelGfxWorld_ = worlds[0].Header;
    }

    internal int ServerHighestClientFieldVersion => unchecked((int)protocol().HighestVersion);
    internal int RenderingThirdPerson => engine.cgArray?.renderingThirdPerson ?? 0;
    internal byte[]? NextSnapshotPlayerState => engine.cgArray?.nextSnap?.ps.image;

    // t6zm 00600170: the entity is an active local client's player: its cg.nextSnap ps.otherFlags & 6 and ps.clientNum.
    internal bool IsLocalPlayerEntity(int entity)
    {
        RequireGameplayPhase();
        if (!LocalClientUiActive || NextSnapshotPlayerState is not { } ps) return false;
        uint otherFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags));
        return (otherFlags & 6) != 0 && BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum)) == entity;
    }

    // The cgame box-weapon table (t6zm 011201b0, 32 x {ushort modelIndex +0, WeaponDef* +4, bool upgraded +8}) and its
    // count (01120180), read by the mystery-box presentation (t6zm 00578240). The weapon is kept as its index; its
    // WeaponDef is the client's registered definition of that index.
    internal readonly record struct ZombieBoxWeapon(ushort ModelIndex, uint Weapon, bool Upgraded);
    readonly ZombieBoxWeapon[] zombieBoxWeapons = new ZombieBoxWeapon[32];
    internal int ZombieBoxWeaponCount { get; private set; }
    internal ReadOnlySpan<ZombieBoxWeapon> ZombieBoxWeapons => zombieBoxWeapons;

    internal void ResetZombieBoxWeapons()
    {
        RequireGameplayPhase();
        Array.Clear(zombieBoxWeapons);
        ZombieBoxWeaponCount = 0;
    }

    internal int FreeZombieBoxWeaponSlot()
    {
        RequireGameplayPhase();
        return Array.FindIndex(zombieBoxWeapons, record => record.ModelIndex == 0);
    }

    internal void SetZombieBoxWeaponModel(int slot, ushort modelIndex, bool upgraded) =>
        zombieBoxWeapons[slot] = zombieBoxWeapons[slot] with { ModelIndex = modelIndex, Upgraded = upgraded };

    internal void SetZombieBoxWeapon(int slot, uint weapon)
    {
        ++ZombieBoxWeaponCount;
        zombieBoxWeapons[slot] = zombieBoxWeapons[slot] with { Weapon = weapon };
    }
}
