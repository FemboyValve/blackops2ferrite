using System.Numerics;
using T6.Content;

namespace T6.Game;

/// <summary>
/// Verification suite for the weapon attachment system: BG_GetHideTags, viewmodel attachment assembly &amp; hidePartBits,
/// dual-wield left-gun default tag, server player DObj world attachments &amp; hidePartBits, Wire v9 HidePartBits
/// round-trip, and client weapon attachment runtime (RangeFinder, WeaponDobjInfo, weaponParam0/3/4).
/// </summary>
internal static class T6WeaponAttachmentSystemTests
{
    [HudSuite("weapon-attachments")]
    static void CheckWeaponAttachmentSystem(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(game, null);
        var defs = (T6ZoneWeaponDefs)game.WeaponDefs;
        const string hands = "c_usa_mp_fbi_longsleeve_viewhands";

        // 1. BG_GetHideTags & attachment hide-tag merging on real retail MP weapons.
        uint an94 = game.G_GetWeaponForFullName("an94_mp");
        uint an94Reflex = game.G_GetWeaponForFullName("an94_mp+reflex");
        uint an94Silencer = game.G_GetWeaponForFullName("an94_mp+silencer");
        uint an94Combo = game.G_GetWeaponForFullName("an94_mp+reflex+silencer");
        rig.Check((an94 & 0xff) != 0 && an94Reflex != an94 && an94Silencer != an94 && an94Combo != an94Reflex,
            "weapon-attachments: an94_mp base, +reflex, +silencer, and +reflex+silencer resolve to distinct weapon words");

        string[] baseHide = T6BgWeaponsAttach.GetHideTagNames(defs, game.Database, an94);
        string[] reflexHide = T6BgWeaponsAttach.GetHideTagNames(defs, game.Database, an94Reflex);
        rig.Check(reflexHide.Length > 0 && !baseHide.SequenceEqual(reflexHide),
            "weapon-attachments: equipping +reflex changes BG_GetHideTags (iron sights / optic hide tags)");

        // 2. Viewmodel composition (T6WeaponViewParts): optic adds attachment model, dual-wield left gun uses tag_weapon1.
        var an94Parts = T6WeaponViewParts.Build(defs, new(an94, hands, 0, false, 0));
        var an94ReflexParts = T6WeaponViewParts.Build(defs, new(an94Reflex, hands, 0, false, 0));
        rig.Check(an94ReflexParts.Parts.Count > an94Parts.Parts.Count,
            "weapon-attachments: +reflex adds viewmodel attachment part(s)");
        rig.CheckEqual(an94Parts.LeftGunPartIndex, -1, "weapon-attachments: non-dual-wield LeftGunPartIndex is -1");

        uint kardDw = game.G_GetWeaponForFullName("kard_dw_mp");
        var dualParts = T6WeaponViewParts.Build(defs, new(kardDw, hands, 0, false, 0));
        rig.Check(dualParts.LeftGunPartIndex > 1 && dualParts.Parts[dualParts.LeftGunPartIndex].Tag == "tag_weapon1",
            "weapon-attachments: dual-wield records LeftGunPartIndex on tag_weapon1");
        bool leftAttachmentsUseWeapon1 = dualParts.Parts.Skip(dualParts.LeftGunPartIndex + 1)
            .Where(p => p.Parent == dualParts.LeftGunPartIndex)
            .All(p => !string.Equals(p.Tag, "j_gun", StringComparison.OrdinalIgnoreCase));
        rig.Check(leftAttachmentsUseWeapon1,
            "weapon-attachments: dual-wield left-gun attachments do not fall back to right-gun j_gun");

        // 3. CG_SetWeaponHidePartBits / ComputeHidePartBits (global modelIndex=-1 and scoped modelIndex=leftGun).
        string[][] syntheticBones =
        [
            ["j_mainroot", "tag_weapon", "tag_weapon1"],
            ["j_gun", "tag_iron_sight", "tag_clip"],
            ["j_gun", "tag_iron_sight", "tag_clip"],
        ];
        uint[] bits = new uint[5];
        var hiddenCalls = new List<(int Model, int Bone)>();
        T6WeaponPresentation.ComputeHidePartBits(syntheticBones, ["tag_iron_sight"], -1, bits, (m, b) => hiddenCalls.Add((m, b)));
        rig.CheckEqual(hiddenCalls.Count, 1, "weapon-attachments: modelIndex=-1 hides first matching bone in DObj order");
        rig.Check(hiddenCalls[0] == (1, 1) && bits[0] == (0x80000000u >> 4),
            "weapon-attachments: global bone 4 sets bit 0x08000000 in word 0");
        T6WeaponPresentation.ComputeHidePartBits(syntheticBones, ["tag_iron_sight"], 2, bits, (m, b) => hiddenCalls.Add((m, b)));
        rig.Check(hiddenCalls.Count == 2 && hiddenCalls[1] == (2, 1) && bits[0] == ((0x80000000u >> 4) | (0x80000000u >> 7)),
            "weapon-attachments: scoped modelIndex=2 hides dual-wield left gun bone 7");

        // 4. Server player DObj world attachments + hidePartBits + Wire v9 round-trip.
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint ent1 = T6GameMemory.Ent(1);
        uint client1 = game.mem.U32(ent1 + GE.client);
        game.mem.I16(ent1 + GE.s_eType) = 1;
        game.mem.U32(client1 + GL.playerState_s.weapon) = an94Reflex;
        string? bodyModel = null;
        foreach (var entry in game.Database.AssetsOfType(T6.Content.Loader.XAssetType.XModel))
        {
            if (!game.Database.IsDefault(T6.Content.Loader.XAssetType.XModel, entry.Name) &&
                entry.Name.StartsWith("c_", StringComparison.OrdinalIgnoreCase) &&
                entry.Name.EndsWith("_fb", StringComparison.OrdinalIgnoreCase))
            {
                bodyModel = entry.Name;
                break;
            }
        }
        rig.Check(bodyModel is not null, "weapon-attachments: loaded zone provides a player body model");
        typeof(T6ServerGame).GetMethod("G_SetModel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(game, [ent1, bodyModel!]);
        typeof(T6ServerGame).GetMethod("UpdatePlayerModel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(game, [ent1]);
        var dobj1 = game.Com_GetServerDObj(1);
        rig.Check(dobj1 is not null && dobj1.Models.Length >= 2,
            "weapon-attachments: player server DObj attaches world weapon + attachment models");
        bool anyHideBit = dobj1 is not null && dobj1.HidePartBits.Any(w => w != 0);
        rig.Check(anyHideBit,
            "weapon-attachments: BG_UpdatePlayerDObj populates server DObj hidePartBits for attached weapon");

        byte[] packet = game.BuildPlayerPresentation(0);
        var compositions = new T6PlayerDObjCompositions(_ => { });
        compositions.Snapshot(new ServerSnapshot
        {
            ServerTime = game.svs_time + 50,
            PlayerState = [],
            MatchState = [],
            ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.PlayerPresentationExtension] = packet },
        });
        var comp1 = compositions.Find(1);
        rig.Check(comp1 is not null && dobj1 is not null && comp1.HidePartBits.SequenceEqual(dobj1.HidePartBits),
            "weapon-attachments: Wire v9 round-trips player DObj HidePartBits to client compositions");

        // 5. Client weapon attachments: RangeFinder, shader constants (weaponParam0/3/4), WeaponDobjInfo & ReticleType.
        uint an94Rf = game.G_GetWeaponForFullName("an94_mp+rangefinder");
        rig.Check(T6ClientWeaponAttachments.HasRangeFinderAttachment(defs, an94Rf) &&
                  !T6ClientWeaponAttachments.HasRangeFinderAttachment(defs, an94),
            "weapon-attachments: HasRangeFinderAttachment detects +rangefinder only");
        rig.Check(T6ClientWeaponAttachments.RangeFinderEnabled(defs, an94Rf, 1.0f) &&
                  !T6ClientWeaponAttachments.RangeFinderEnabled(defs, an94Rf, 0.5f),
            "weapon-attachments: CG_RangeFinderEnabled requires full ADS (fWeaponPosFrac == 1.0)");

        var rfState = new T6ClientWeaponAttachments.RangeFinderState();
        bool sound1 = T6ClientWeaponAttachments.UpdateRangeFinder(defs, an94Rf, 1.0f, 0, 1000,
            Vector3.Zero, Vector3.UnitX, 100,
            (_, _) => new(true, new Vector3(240f, 0f, 0f), IsEnemy: true, TargetHasColdBlooded: false),
            ref rfState);
        rig.Check(!sound1 && rfState.TimerActive && rfState.StartTime == 1000 && rfState.TraceHitDistance == 20 && rfState.TraceHitEnemy,
            "weapon-attachments: CG_RangeFinderUpdate starts timer and computes distance in feet (240 in = 20 ft)");

        bool sound2 = T6ClientWeaponAttachments.UpdateRangeFinder(defs, an94Rf, 1.0f, 0, 1050,
            Vector3.Zero, Vector3.UnitX, 100,
            (_, _) => new(true, new Vector3(240f, 0f, 0f), IsEnemy: true, TargetHasColdBlooded: false),
            ref rfState);
        rig.Check(sound2, "weapon-attachments: CG_RangeFinderUpdate plays loop sound once time > startTime");

        var constants = new T6ClientShaderConstantSet();
        T6ClientWeaponAttachments.SetWeaponSharedShaderConstants(constants, 30, 0, 1.0f);
        T6ClientWeaponAttachments.SetRangeFinderShaderConstants(constants, in rfState, 1050);
        T6ClientWeaponAttachments.SetWeaponHeatConstants(constants, 0.5f);
        T6ClientWeaponAttachments.SetWeaponMmsConstants(constants, new Vector2(0.1f, 0.2f), new Vector2(2.0f, 4.0f));
        int p0 = constants.Alloc("weaponParam0"u8), p3 = constants.Alloc("weaponParam3"u8), p4 = constants.Alloc("weaponParam4"u8);
        rig.Check(constants.Value[p0] == new Vector4(30f, 0f, 1f, 1f),
            "weapon-attachments: weaponParam0 carries (ammo, emp, rangeFinder, adsRatio)");
        rig.Check(constants.Value[p3].X == 0.5f,
            "weapon-attachments: weaponParam3.x carries normalized weapon heat");
        rig.Check(constants.Value[p4] == new Vector4(0.1f, 0.2f, 0.5f, 0.25f),
            "weapon-attachments: weaponParam4 carries MMS sonar view offset and reciprocal scale");

        // Cold Blooded suppresses Target Finder enemy lock.
        bool soundCold = T6ClientWeaponAttachments.UpdateRangeFinder(defs, an94Rf, 1.0f, 0, 1100,
            Vector3.Zero, Vector3.UnitX, 100,
            (_, _) => new(true, new Vector3(240f, 0f, 0f), IsEnemy: true, TargetHasColdBlooded: true),
            ref rfState);
        rig.Check(!soundCold && !rfState.TraceHitEnemy && !rfState.TimerActive,
            "weapon-attachments: Cold Blooded (perk 0x2a) prevents Target Finder lock");

        // WeaponDobjInfo + ReticleType mapping.
        var dobjInfo = new T6ClientWeaponAttachments.WeaponDobjInfo();
        dobjInfo.AddWeapon(defs.Def(an94Reflex), 1u << 1);
        dobjInfo.OrBaseAttachmentMask(2);
        dobjInfo.AddAttachmentUnique(new T6WeaponAttachmentUnique { attachmentType = T6ClientWeaponAttachments.AttachmentTacKnife }, 3, hasAdditional: false);
        rig.Check(dobjInfo.GetSlotModelMask(T6ClientWeaponAttachments.WeaponSlot.Held) == ((1u << 1) | (1u << 2)) &&
                  dobjInfo.GetSlotModelMask(T6ClientWeaponAttachments.WeaponSlot.Melee) == (1u << 3),
            "weapon-attachments: WeaponDobjInfo assigns base attachments to Held and TacKnife to Melee");
        rig.Check(T6ClientWeaponAttachments.ResolveReticleTypes(T6ClientWeaponAttachments.AttachmentReflex, "t6_attach_optic_rmr_view").SequenceEqual([T6ClientWeaponAttachments.ReticleType.Rmr]) &&
                  T6ClientWeaponAttachments.ResolveReticleTypes(T6ClientWeaponAttachments.AttachmentDualOptic, null).SequenceEqual([T6ClientWeaponAttachments.ReticleType.ComboUp, T6ClientWeaponAttachments.ReticleType.ComboDown]),
            "weapon-attachments: ResolveReticleTypes maps Reflex/RMR and DualOptic accurately");

        // 6. T6WeaponViewParts.DObjInfo masks match ChangeViewmodelDobj + AddViewmodelWeaponAttachments.
        rig.Check(an94ReflexParts.DObjInfo.NumModelMasks >= 2 &&
                  an94ReflexParts.DObjInfo.GetSlotModelMask(T6ClientWeaponAttachments.WeaponSlot.Held) != 0,
            "weapon-attachments: T6WeaponViewParts builds WeaponDobjInfo masks for gun + attachments");
        uint knife = game.G_GetWeaponForFullName("knife_mp");
        var knifeParts = T6WeaponViewParts.Build(defs, new(knife, hands, 0, false, 0));
        rig.Check(knifeParts.DObjInfo.GetSlotModelMask(T6ClientWeaponAttachments.WeaponSlot.Melee) != 0,
            "weapon-attachments: knife_mp registers in WeaponDobjInfo Melee slot");

        // 7. WeaponOptions (mp/weaponoptions.csv): camoLookupTable, reticles, meleeCamo, pattern & material camo overrides.
        var weaponOptions = new T6ClientWeaponOptions();
        weaponOptions.Init(game.Database, isZombies: false);
        rig.Check(weaponOptions.Initialized, "weapon-attachments: WeaponOptions::InitWeaponOptions loads mp/weaponoptions.csv");
        int patternCamoId = -1, materialCamoId = -1;
        for (int c = 1; c < T6ClientWeaponOptions.MaxCamoLookup; ++c)
        {
            var entry = weaponOptions.GetCamoLookup(c);
            if (entry.Index <= 0) continue;
            if (!entry.IsMaterialCamo && patternCamoId < 0) patternCamoId = c;
            if (entry.IsMaterialCamo && materialCamoId < 0) materialCamoId = c;
        }
        rig.Check(patternCamoId > 0 && materialCamoId > 0,
            "weapon-attachments: weaponoptions.csv populates both pattern and material camo lookup entries");
        rig.Check(weaponOptions.GetReticle(T6ClientWeaponAttachments.ReticleType.Reflex, 0).ReticleMaterial != 0,
            "weapon-attachments: weaponoptions.csv loads base Reflex reticle material");
        rig.Check(weaponOptions.IsValidRenderOption(game.Database.Memory, defs, (uint)patternCamoId, an94Reflex),
            "weapon-attachments: IsValidRenderOption accepts valid pattern camo on an94_mp");

        var patternResolved = weaponOptions.Resolve(game.Database.Memory, defs, (uint)patternCamoId, 0,
            an94ReflexParts.DObjInfo, firstPerson: true);
        rig.Check(patternResolved.HasWeaponParam2 && patternResolved.WeaponParam2.W == 1.0f && patternResolved.PatternCamos.Count > 0,
            "weapon-attachments: pattern camo resolves solid/pattern image swaps and weaponParam2.w == 1");

        // Resolve custom reticle swap on an94_mp+reflex (reticle index 1 -> bits 7..12 = 1 << 7).
        var reticleResolved = weaponOptions.Resolve(game.Database.Memory, defs, 1u << 7, 0,
            an94ReflexParts.DObjInfo, firstPerson: true);
        var reticlePartOverrides = T6ClientWeaponOptions.ResolvePartMaterialOverrides(game.Database,
            an94ReflexParts.Parts.Select(p => p.Model).ToArray(), reticleResolved);
        rig.Check(reticleResolved.MaterialSwaps.Count > 0 && reticlePartOverrides.Count > 0,
            "weapon-attachments: custom Reflex reticle resolves live skeletal part material slot override");

        // 8. Laser sight (cg_laser.cpp): queue cap, tag_laser->tag_flash fallback, ADS fade, EMP suppression.
        var laser = new T6ClientLaser();
        for (int i = 0; i < 120; ++i) laser.Add(i);
        rig.CheckEqual(laser.QueuedCount, T6ClientLaser.MaxQueuedLasers,
            "weapon-attachments: CG_LaserAdd caps queue at 96 entities");

        uint an94Laser = game.G_GetWeaponForFullName("an94_mp+steadyaim");
        rig.Check(T6BgWeaponsAttach.IsLaserSight(defs, an94Laser) && !T6BgWeaponsAttach.IsLaserSight(defs, an94),
            "weapon-attachments: BG_IsLaserSight detects +steadyaim laser sight");

        var beamHip = T6ClientLaser.ComputeBeam(defs, an94Laser, otherFlags: 0, adsFrac: 0.0f,
            Vector3.Zero, T6ClientLaser.LaserOwner.Player, T6ClientLaser.LaserDvars.Default,
            tag => tag == "tag_flash"
                ? (true, new Vector3(10, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ)
                : (false, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
            (_, _) => (true, 0.2f));
        rig.Check(beamHip is { HitSurface: true, Alpha: 1.0f } && MathF.Abs(beamHip.Value.End.X - 310f) < 0.01f &&
                  beamHip.Value.FlareRadius > beamHip.Value.Radius,
            "weapon-attachments: CG_LaserDraw falls back to tag_flash, traces 20% of 1500u, and widens flare");

        var beamAds = T6ClientLaser.ComputeBeam(defs, an94Laser, otherFlags: 0, adsFrac: 1.0f,
            Vector3.Zero, T6ClientLaser.LaserOwner.Player, T6ClientLaser.LaserDvars.Default,
            tag => (true, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
            (_, _) => (false, 1.0f));
        rig.Check(beamAds is null, "weapon-attachments: laserFadeADS fades beam out at full ADS");

        var beamEmp = T6ClientLaser.ComputeBeam(defs, an94Laser, otherFlags: 1u << 6, adsFrac: 0.0f,
            Vector3.Zero, T6ClientLaser.LaserOwner.Player, T6ClientLaser.LaserDvars.Default,
            tag => (true, Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ),
            (_, _) => (false, 1.0f));
        rig.Check(beamEmp is null, "weapon-attachments: EMP (otherFlags bit 6) suppresses laser sight");

        // 9. Third-person riotshield: G_RefreshRiotshieldAttach + UpdatePlayerModel yields exactly 1 shield model (held and stowed).
        uint riotshield = game.G_GetWeaponForFullName("riotshield_mp");
        rig.Check((riotshield & 0xff) != 0, "weapon-attachments: riotshield_mp resolves to a valid weapon");
        var refreshRiotshield = typeof(T6ServerGame).GetMethod("G_RefreshRiotshieldAttach",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var updatePlayerModel = typeof(T6ServerGame).GetMethod("UpdatePlayerModel",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        int CountShieldModels(int slot)
        {
            var dobj = game.Com_GetServerDObj(slot);
            if (dobj is null) return 0;
            int count = 0;
            foreach (uint header in dobj.Models)
            {
                string name = game.Database.Memory.CString(game.Database.Memory.U32(header + T6.Content.Loader.L.XModel.name));
                if (name.Contains("shield", StringComparison.OrdinalIgnoreCase)) ++count;
            }
            return count;
        }
        game.mem.U32(client1 + GL.playerState_s.heldWeapons + GL.PlayerHeldWeapon.weapon) = riotshield;
        game.mem.U32(client1 + GL.playerState_s.weapon) = riotshield;
        game.mem.U32(client1 + GL.playerState_s.stowedWeapon) = 0;
        refreshRiotshield.Invoke(game, [ent1]);
        updatePlayerModel.Invoke(game, [ent1]);
        rig.CheckEqual(CountShieldModels(1), 1,
            "weapon-attachments: held riotshield_mp yields exactly 1 shield model in player DObj");
        game.mem.U32(client1 + GL.playerState_s.weapon) = an94;
        game.mem.U32(client1 + GL.playerState_s.stowedWeapon) = 0;
        refreshRiotshield.Invoke(game, [ent1]);
        updatePlayerModel.Invoke(game, [ent1]);
        rig.CheckEqual(CountShieldModels(1), 1,
            "weapon-attachments: stowed riotshield_mp yields exactly 1 shield model in player DObj");
    }

    [HudSuite("thirdperson-melee-anim")]
    static void CheckThirdPersonMeleeAnim(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(game, null);
        uint rifle = game.G_GetWeaponForFullName("an94_mp");
        uint knife = game.G_GetWeaponForFullName("knife_mp");
        rig.Check((rifle & 0xff) != 0 && (knife & 0xff) != 0,
            "thirdperson-melee-anim: an94_mp and knife_mp resolve to valid weapons");
        if ((rifle & 0xff) == 0 || (knife & 0xff) == 0) return;

        // Production order (GServerPmove, T6ClientConnection, T6ListenServerHost, T6RemoteClientSession):
        // AttachWeapons runs BEFORE T6AnimScriptFactory.Attach populates host.AnimScripts.
        var host = new T6PmoveHost(new ServerPmoveWorld(game), new T6MovementDvars());
        host.BindShellShockParameters(game.ShellShockParameters);
        host.AttachWeapons(game.WeaponDefs, game.LiveWeaponDvars.Values);
        rig.Check(host.AnimScripts is null,
            "thirdperson-melee-anim: AnimScripts is null when AttachWeapons runs");
        rig.Check(T6AnimScriptFactory.Attach(host, game.Database, game.WeaponRegistry, game.WeaponDefs),
            "thirdperson-melee-anim: T6AnimScriptFactory.Attach succeeds after AttachWeapons");

        var pm = new T6Pmove { Dvars = host.Dvars, SessionModeState = game.SessionModeStateForPmove };
        pm.Ps.ClientNum = 0;
        pm.Ps.WeaponData = rifle;
        pm.Ps.MeleeWeaponData = knife;
        pm.Ps.HeldWeapons[0].Weapon = rifle;
        pm.Ps.HeldWeapons[1].Weapon = knife;
        pm.Cmd.WeaponData = rifle;
        pm.Oldcmd.WeaponData = rifle;
        pm.Cmd.ButtonBits0 = 1u << 29;
        pm.Oldcmd.ButtonBits0 = 0;
        var pml = new T6Pml { Msec = 50, Frametime = 0.05f, Holdrand = 1u };

        host.Weapons!.PmWeapon(pm, pml);

        rig.CheckEqual(pm.Ps.Weaponstate, 0x13,
            "thirdperson-melee-anim: melee button transitions Weaponstate to WEAPON_MELEE_INIT (0x13)");
        rig.Check(pm.Ps.TorsoAnim != 0,
            "thirdperson-melee-anim: KnifeMelee anim script event sets non-zero TorsoAnim");
        rig.Check(pm.Ps.TorsoTimer > 0,
            "thirdperson-melee-anim: KnifeMelee anim script event sets positive TorsoTimer");
        var sampler = new T6PlayerPoseSampler(game.Database, game.WeaponRegistry);
        rig.Check((sampler.AnimationFlags(pm.Ps.TorsoAnim) & 0x400) != 0,
            "thirdperson-melee-anim: selected knife melee torso animation carries FlagKnifeMelee (0x400)");

        // Verify server player DObj (UpdatePlayerModel) attaches the knife world model on tag_weapon_left when usingKnife is true.
        rig.ConnectPlayer(0, 1);
        uint ent0 = T6GameMemory.Ent(0);
        uint client0 = game.mem.U32(ent0 + GE.client);
        game.mem.I16(ent0 + GE.s_eType) = 1;
        game.mem.U32(client0 + GL.playerState_s.weapon) = rifle;
        game.mem.U32(client0 + GL.playerState_s.meleeWeapon) = knife;
        game.mem.I16(client0 + GL.playerState_s.torsoAnim) = 0;
        string? bodyModel = null;
        foreach (var entry in game.Database.AssetsOfType(T6.Content.Loader.XAssetType.XModel))
        {
            if (!game.Database.IsDefault(T6.Content.Loader.XAssetType.XModel, entry.Name) &&
                entry.Name.StartsWith("c_", StringComparison.OrdinalIgnoreCase) &&
                entry.Name.EndsWith("_fb", StringComparison.OrdinalIgnoreCase))
            {
                bodyModel = entry.Name;
                break;
            }
        }
        rig.Check(bodyModel is not null, "thirdperson-melee-anim: loaded zone provides a player body model");
        if (bodyModel is null) return;
        typeof(T6ServerGame).GetMethod("G_SetModel", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(game, [ent0, bodyModel]);
        var updatePlayerModel = typeof(T6ServerGame).GetMethod("UpdatePlayerModel",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;

        updatePlayerModel.Invoke(game, [ent0]);
        var dobjIdle = game.Com_GetServerDObj(0);
        int idleCount = dobjIdle?.Models.Length ?? 0;

        game.mem.I16(client0 + GL.playerState_s.torsoAnim) = (short)pm.Ps.TorsoAnim;
        updatePlayerModel.Invoke(game, [ent0]);
        var dobjKnife = game.Com_GetServerDObj(0);
        uint knifeWorldModel = game.Database.Memory.U32(game.WeaponDefs.Def(knife).worldModel);
        rig.Check(dobjKnife is not null && dobjKnife.Models.Length == idleCount + 1 &&
                  dobjKnife.Models.Contains(knifeWorldModel),
            "thirdperson-melee-anim: UpdatePlayerModel attaches knife worldModel on tag_weapon_left while usingKnife is true");

        game.mem.I16(client0 + GL.playerState_s.torsoAnim) = 0;
        updatePlayerModel.Invoke(game, [ent0]);
        var dobjAfter = game.Com_GetServerDObj(0);
        rig.Check(dobjAfter is not null && dobjAfter.Models.Length == idleCount &&
                  !dobjAfter.Models.Contains(knifeWorldModel),
            "thirdperson-melee-anim: UpdatePlayerModel detaches knife worldModel once knife torso animation ends");
    }
}
