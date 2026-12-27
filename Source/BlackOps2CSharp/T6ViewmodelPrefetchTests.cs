using Ferrite.Managed;

namespace T6.Game;

// hud suites "viewmodel-prefetch" (the view DObj composition and the residency policy over the real mp_raid weapon
// definitions, with a recording preload sink) and "viewmodel-script-fx" (an effect bolted to the view DObj handle).
//   BlackOps2CSharpTests hud <install> mp_raid viewmodel-prefetch viewmodel-script-fx
internal sealed partial class T6ServerGame
{
    sealed class RecordingPreloadSink : T6ViewmodelPrefetch.ISink
    {
        internal sealed record Request(ulong Id, string Class, string[] Identities, Action<AssetBundleAck> Loaded);
        public readonly List<T6ViewmodelPrefetch.PreloadClass> Classes = [];
        public readonly List<Request> Loads = [];
        public readonly List<ulong> Released = [];
        public readonly Dictionary<ulong, Request> Live = [];
        public Func<string, AssetBundleAdmission> Admit = _ => AssetBundleAdmission.Admitted;

        public void DefineClass(T6ViewmodelPrefetch.PreloadClass preloadClass) => Classes.Add(preloadClass);
        public AssetBundleAdmission Load(ulong bundleId, string preloadClass, IReadOnlyList<string> identities,
            Action<AssetBundleAck> onLoaded)
        {
            var load = new Request(bundleId, preloadClass, [.. identities], onLoaded);
            Loads.Add(load);
            var admission = Admit(preloadClass);
            if (admission == AssetBundleAdmission.Admitted) Live.Add(bundleId, load);
            return admission;
        }
        public void Release(ulong bundleId)
        {
            Released.Add(bundleId);
            Live.Remove(bundleId);
        }
        // The engine's publication point: every live bundle of a class completes.
        public void Complete(string preloadClass)
        {
            foreach (var load in Live.Values.Where(load => load.Class == preloadClass).ToArray())
                load.Loaded(new(load.Id, 1, AssetBundleAckStatus.Loaded, (uint)load.Identities.Length, (uint)load.Identities.Length, 1));
        }
        public IEnumerable<Request> LiveIn(string preloadClass) => Live.Values.Where(load => load.Class == preloadClass);
    }

    [HudSuite("viewmodel-prefetch")]
    static void CheckViewmodelPrefetch(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        var defs = (T6ZoneWeaponDefs)g.WeaponDefs;
        const string hands = "c_usa_mp_fbi_longsleeve_viewhands";
        uint tar21 = g.G_GetWeaponForFullName("tar21_mp"), smaw = g.G_GetWeaponForFullName("smaw_mp");
        uint mp7 = g.G_GetWeaponForFullName("mp7_mp"), knife = g.G_GetWeaponForFullName("knife_mp");
        uint kard = g.G_GetWeaponForFullName("kard_dw_mp");
        rig.Check((tar21 & 0xff) != 0 && (smaw & 0xff) != 0 && (mp7 & 0xff) != 0 && (knife & 0xff) != 0 && (kard & 0xff) != 0,
            "the weapon table registers the loadout, pickup and dual-wield fixtures");

        // ---- the composition (CG_UpdateViewModel's DObj models) ----
        var hip = T6WeaponViewParts.Build(defs, new(tar21, hands, 0, false, 0));
        rig.Check(hip.Set.StartsWith("w~tar21_mp", StringComparison.Ordinal), "the parts publish the weapon's animation set");
        rig.Check(hip.Parts.Count >= 2 && hip.Parts[0].Model == hands && hip.Parts[0].Parent == -1 &&
            hip.Parts[0].Identity == T6.Content.T6ContentPlugin.SkeletalIdentity(hands, hip.Set),
            "the hands are the DObj's first model, published with the weapon's set");
        rig.Check(hip.Parts[1].Model == defs.GunModelName(tar21) && hip.Parts[1].Parent == 0 && hip.Parts[1].Tag == "tag_weapon",
            "gunXModel attaches to the hands at tag_weapon");
        rig.Check(hip.Parts.Skip(2).All(part => part.Parent == 1 && part.FallbackParent == 0),
            "the view attachments attach to the gun, else to the hands");
        var handless = T6WeaponViewParts.Build(defs, new(tar21, null, 0, false, 0));
        rig.Check(handless.Parts[0].Model == defs.GunModelName(tar21) && handless.Parts[0].Parent == -1 &&
            handless.Identities.SequenceEqual(hip.Identities.Skip(1)),
            "without scripted hands the gun is the root and every other identity is unchanged");
        var knifeParts = T6WeaponViewParts.Build(defs, new(knife, hands, 0, false, 0));
        rig.Check(knifeParts.Parts.Count >= 2 && knifeParts.Parts[1].Tag == "tag_knife_attach", "a melee weapon attaches at tag_knife_attach");
        var dual = T6WeaponViewParts.Build(defs, new(kard, hands, 0, false, 0));
        uint left = T6BgWeapons.GetDualWieldWeapon(defs, kard);
        rig.Check(dual.Set.Contains("|" + defs.Variant(left).szInternalName, StringComparison.Ordinal) &&
            dual.Parts.Any(part => part.Model == defs.GunModelName(left) && part.Parent == 0 && part.Tag == "tag_weapon1"),
            "a dual-wield weapon adds the left gun at tag_weapon1 and its set");

        uint gunless = g.G_GetWeaponForFullName("cobra_20mm_mp");
        rig.Check((gunless & 0xff) != 0 && defs.GunModelName(gunless) is null &&
            T6WeaponViewParts.Build(defs, new(gunless, hands, 0, false, 0)).Parts.Count == 0,
            "a weapon without gunXModel has no view DObj (CG_UpdateViewModel returns before Com_ClientDObjCreate)");

        // ---- the policy ----
        var sink = new RecordingPreloadSink();
        var printed = new List<string>();
        var prefetch = new T6ViewmodelPrefetch(defs, sink, printed.Add);
        rig.Check(sink.Classes.Select(c => c.Name).SequenceEqual(["t6.viewmodel.held", "t6.viewmodel.class", "t6.viewmodel.world",
            "t6.viewmodel.precached"]), "the four sources are preload classes");
        rig.Check(sink.Classes.All(c => c.Priority < AsyncLoadPriority.High && c.BudgetBytes > 0) &&
            sink.Classes.Select(c => c.Priority).SequenceEqual(sink.Classes.Select(c => c.Priority).OrderDescending()),
            "held > class > world > precached, all below the presentation's on-demand request");
        string held = T6ViewmodelPrefetch.HeldClass.Name, classes = T6ViewmodelPrefetch.ClassLoadoutClass.Name,
            world = T6ViewmodelPrefetch.WorldItemClass.Name, precached = T6ViewmodelPrefetch.PrecachedItemClass.Name;
        uint[] precachedItems = [g.G_GetWeaponForFullName("knife_held_mp"), g.G_GetWeaponForFullName("minigun_mp")];
        string handsIdentity = T6.Content.T6ContentPlugin.SkeletalIdentity(hands, hip.Set);
        // A hands part: the hands model under any weapon set.
        bool IsHandsPart(string identity) =>
            identity.StartsWith(T6.Content.T6ContentPlugin.SkeletalIdentity(hands, null) + "/", StringComparison.Ordinal);

        // Before the first spawn: the class loadouts, without hands (the server picks them at spawn).
        prefetch.Update(new(null, null, [tar21, smaw], [], precachedItems));
        rig.Check(sink.LiveIn(classes).Count() == 2 && sink.Live.Count == 2, "class select: the classes' weapons are acquired before spawn");
        var tarClass = sink.LiveIn(classes).First();
        rig.Check(tarClass.Identities.SequenceEqual(prefetch.Identities(new(T6ViewmodelPrefetch.Source.ClassLoadout, tar21, null, 0, 0))) &&
            !tarClass.Identities.Any(IsHandsPart),
            "a class weapon before spawn prefetches the gun and its attachments (hip and ADS), not a guessed hands part");
        var adsOnly = T6WeaponViewParts.Build(defs, new(tar21, null, 0, true, 0)).Identities;
        rig.Check(adsOnly.All(identity => tarClass.Identities.Contains(identity)), "the ADS composition is resident too");
        int loadsBefore = sink.Loads.Count;
        prefetch.Update(new(null, null, null, [], precachedItems));
        rig.Check(sink.Loads.Count == loadsBefore && sink.Released.Count == 0, "an unchanged candidate set loads and releases nothing");

        // Spawn: the loadout is granted and the hands are set in the same snapshot.
        var ps = new T6PlayerState();
        ps.HeldWeapons[0].Weapon = tar21;
        ps.HeldWeapons[1].Weapon = smaw;
        ps.HeldWeapons[2].Weapon = knife;
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(sink.LiveIn(held).Count() == 3, "loadout grant: every held weapon is acquired the frame it is held");
        rig.Check(sink.LiveIn(held).All(load => load.Identities.Any(IsHandsPart)), "held weapons include the scripted hands part");
        rig.Check(sink.LiveIn(held).Any(load => load.Identities.Contains(handsIdentity)), "the TAR-21 hands part is the presentation's identity");
        rig.Check(sink.LiveIn(classes).Count() == 2 && !sink.LiveIn(classes).Any(load => load.Identities.Any(IsHandsPart)) &&
            sink.Released.Count == 0, "the class bundles keep their hands-less parts while the granted loadout loads");
        rig.Check(!sink.LiveIn(precached).Any(), "precached items wait until the loadout is resident");
        sink.Complete(held);
        rig.Check(printed.Any(line => line.Contains("t6.viewmodel.held tar21_mp", StringComparison.Ordinal) && line.Contains("Loaded")),
            "a completed bundle is reported");
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(sink.LiveIn(classes).Count() == 2 && sink.LiveIn(classes).All(load => load.Identities.Any(IsHandsPart)) &&
            sink.Released.Count == 2, "once the held loadout is resident, the class bundles take the hands (the hands-less ones released)");
        rig.Check(!sink.LiveIn(precached).Any(), "precached items wait for the class bundles too");
        sink.Complete(classes);
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(sink.LiveIn(precached).Count() == 2, "precached items follow once the loadout and the classes are resident");

        // A weapon with no view model is never a bundle.
        int gunlessLoads = sink.Loads.Count;
        prefetch.Update(new(ps, hands, null, [gunless], precachedItems));
        rig.Check(sink.Loads.Count == gunlessLoads, "a candidate without view parts requests nothing");

        // A pickup in the snapshot, then picked up / gone.
        prefetch.Update(new(ps, hands, null, [mp7], precachedItems));
        rig.Check(sink.LiveIn(world).Count() == 1, "a weapon item in the snapshot is acquired");
        int released = sink.Released.Count;
        ps.HeldWeapons[3].Weapon = mp7;
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(!sink.LiveIn(world).Any() && sink.Released.Count == released + 1 && sink.LiveIn(held).Count() == 4,
            "the item leaves the world set and its weapon is now held");

        // Script take / drop: the weapon stops being a candidate.
        ps.HeldWeapons[3].Weapon = 0;
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(sink.LiveIn(held).Count() == 3, "a weapon no longer held is released");

        // An alt mode (the grenade launcher of a TAR-21 with +gl) shows the attachments of the weapon it is switched from.
        uint tarGl = g.G_GetWeaponForFullName("tar21_mp+gl"), launcher = T6BgWeapons.GetAltWeapon(defs, tarGl);
        rig.Check((tarGl & 0xff) != 0 && (launcher & 0xff) != 0 &&
            defs.Def(launcher).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE, "the TAR-21 +gl fixture has an alt-mode launcher");
        ps.HeldWeapons[3].Weapon = tarGl;
        ps.HeldWeapons[4].Weapon = launcher;
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(prefetch.Held.Any(candidate => candidate.Source == T6ViewmodelPrefetch.Source.Held && candidate.Weapon == launcher &&
            candidate.LastAltModeSwitch == tarGl), "a held alt mode is prefetched with its switch source's attachments");
        ps.HeldWeapons[3].Weapon = ps.HeldWeapons[4].Weapon = 0;
        prefetch.Update(new(ps, hands, null, [], precachedItems));

        // Budget refusal: the engine refuses (never evicts); the policy keeps the fallback and does not retry every frame.
        sink.Admit = preloadClass => preloadClass == world ? AssetBundleAdmission.BudgetExceeded : AssetBundleAdmission.Admitted;
        prefetch.Update(new(ps, hands, null, [mp7], precachedItems));
        int refusedLoads = sink.Loads.Count;
        prefetch.Update(new(ps, hands, null, [mp7], precachedItems));
        rig.Check(prefetch.Refused.Count == 1 && sink.Loads.Count == refusedLoads, "a refused bundle is not re-requested while nothing was released");
        sink.Admit = _ => AssetBundleAdmission.Admitted;
        prefetch.Update(new(ps, hands, null, [], precachedItems));
        rig.Check(prefetch.Refused.Count == 0, "a refused candidate that is no longer wanted is forgotten");

        // Map change: every bundle is released.
        prefetch.Dispose();
        rig.Check(sink.Live.Count == 0, "the world boundary releases every bundle");
    }

    [HudSuite("viewmodel-script-fx")]
    static void CheckViewmodelScriptFx(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        string[] gun = ["tag_origin", "j_gun", "tag_flash"];
        // CG_PlayBoltedEffect (t6mp 004971e0): the bone lookup only runs on an existing DObj.
        var (model, bone, flat) = T6WeaponPresentation.ScriptFxBone(null, "tag_flash");
        rig.Check(model == -1 && bone == -1 && flat == 0x1ff, "no view DObj yet: the effect takes bone 0x1ff (the view weapon placement)");
        (model, bone, flat) = T6WeaponPresentation.ScriptFxBone([gun], "tag_flash");
        rig.Check(model == 0 && bone == 2 && flat == 2, "an existing view DObj binds the named tag");
        (model, bone, flat) = T6WeaponPresentation.ScriptFxBone([gun], "tag_absent");
        rig.Check(model == -1 && flat == 0x1ff, "a tag the DObj lacks plays at the DObj orientation, not refused");

        // The runtime plays a 0x1ff bolt on the view handle from the placement the resolver supplies (FX_GetBoneOrientation
        // takes handle >= 0x700 with bone 0x1ff from cg.viewModelAxis): the effect exists while the parts load.
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, flash);
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        var placement = new T6FxScheduling.Frame(new(1, 2, 3), System.Numerics.Quaternion.Identity);
        runtime.ResolveBolt = (binding, _) => binding.Bolt is { DObj: 0x700, Bone: 0x1ff }
            ? new(true, 0, placement) : default;
        int handle = runtime.PlayBolted(flash, 50, new(new(0x700, 0x1ff, 0x3ff), T6FxScheduling.Frame.Identity, 0, new object()));
        rig.Check(handle != 0 && runtime.Inspect(handle) is { } played && played.Current.Origin == placement.Origin,
            "a view-handle effect without a DObj plays at the view weapon placement");
    }
}
