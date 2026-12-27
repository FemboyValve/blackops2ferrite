using T6.Content;
using T6.Content.Loader;

// anim-script <install> [map]: loads the multiplayer database, parses the rawfile mp/playeranim.script with
// T6PlayerAnimScript and checks the tree against independent counts of the text, against the zone's weapon slot
// count, and the animation names it uses against the loaded XAnimParts; also the T6WeaponAnimSlots / IT6AnimDriver
// port through a recording driver.
internal static class AnimScriptCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests anim-script <install> [map]");
            return 2;
        }
        string install = args[0];
        int failures = 0;
        void Expect(bool condition, string text)
        {
            Console.WriteLine($"  {(condition ? "ok  " : "FAIL")} {text}");
            if (!condition)
                ++failures;
        }

        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        if (args.Length > 1)
            database.LoadMpLevel(args[1]);
        var zone = database.Zones.Last();
        var raw = database.Find(XAssetType.RawFile, "mp/playeranim.script") ?? throw new InvalidDataException("no mp/playeranim.script");
        int length = zone.I32(raw.Header + L.RawFile.len);
        string text = System.Text.Encoding.Latin1.GetString(zone.Bytes(zone.U32(raw.Header + L.RawFile.buffer), length));

        var file = T6PlayerAnimScript.Parse(text);
        var items = file.States.SelectMany(s => s.MoveTypes).SelectMany(m => m.Items).ToList();
        var eventItems = file.Events.SelectMany(e => e.Items).ToList();
        var commands = items.SelectMany(i => i.Commands).Concat(eventItems.SelectMany(i => i.Commands)).ToList();
        Console.WriteLine($"mp/playeranim.script: {length} bytes: {file.Defines.Count} defines, {file.Directives.Count + file.States.Sum(s => s.Directives.Count + s.MoveTypes.Sum(m => m.Directives.Count))} directives, " +
            $"{file.States.Count} states, {file.States.Sum(s => s.MoveTypes.Count)} movement types, {items.Count} state items, {file.Events.Count} events, " +
            $"{eventItems.Count} event items, {commands.Count} commands");

        // Independent counts: a command is a line starting with both / legs / torso / turret outside comments.
        var uncommented = string.Join('\n', StripComments(text).Split('\n'));
        int Count(string part) => uncommented.Split('\n').Count(l => l.TrimStart().StartsWith(part + " ", StringComparison.Ordinal));
        foreach (string part in new[] { "both", "legs", "torso", "turret" })
            Expect(commands.Count(c => c.Part == part) == Count(part), $"'{part}' commands parsed ({commands.Count(c => c.Part == part)}) equal the uncommented lines starting with it ({Count(part)})");
        Expect(commands.All(c => c.Part is "both" or "legs" or "torso" or "turret"), "every command part is both / legs / torso / turret");
        Expect(file.States.Count == 1 && file.States[0].Name.Equals("COMBAT", StringComparison.OrdinalIgnoreCase), "one state, COMBAT (animStateStr)");
        Expect(file.Defines.Count == 3 && file.Defines.All(d => d.Expression.Count >= 1), "three defines (movestatus, weaponclass, playerAnimType)");
        Expect(items.All(i => i.Conditions.Count != 0), "every item has conditions");
        Expect(items.Concat(eventItems).Count(i => i.Conditions.Any(c => c.IsDefault)) > 0, "default items exist");

        // The animations the script names are XAnimParts of the loaded zones (a name retail leaves unresolved prints a warning).
        var names = commands.Select(c => c.Animation).Where(a => !a.Equals("none", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = names.Where(n => database.Find(XAssetType.XAnimParts, n) is not { IsDefault: false }).Order(StringComparer.Ordinal).ToList();
        Console.WriteLine($"  {names.Count} distinct animation names, {missing.Count} not loaded: {string.Join(", ", missing.Take(8))}{(missing.Count > 8 ? ", ..." : "")}");
        Expect(names.Count - missing.Count > names.Count / 2, "most script animations are loaded XAnimParts");

        // The anim tree rawfile (zlib-container .atr) and the script's names against it (Scr_FindAnim).
        var atrRaw = database.Find(XAssetType.RawFile, "animtrees/multiplayer.atr") ?? throw new InvalidDataException("no animtrees/multiplayer.atr");
        int atrLength = zone.I32(atrRaw.Header + L.RawFile.len);
        string atrText = T6AnimTree.DecodeAtr(zone.Bytes(zone.U32(atrRaw.Header + L.RawFile.buffer), atrLength));
        var tree = T6AnimTree.Parse(atrText, "multiplayer.atr");
        int leaves = tree.Animations.Count();
        Console.WriteLine($"animtrees/multiplayer.atr: {atrLength} bytes -> {atrText.Length} chars, {tree.Roots.Count} roots ({string.Join(", ", tree.Roots.Select(r => r.Name))}), {leaves} animations");
        Expect(tree.Roots.Select(r => r.Name).SequenceEqual(["head", "main", "turning"]) && tree.FindGroup("torso") is { Children.Count: > 100 } && tree.FindGroup("legs") is { Children.Count: > 100 },
            "tree roots head / main / turning with torso and legs groups");
        Expect(tree.FindGroup("head")!.Flags == (T6AnimNodeFlags.Client | T6AnimNodeFlags.Separate) && tree.FindGroup("standSAWgunner_aim")!.Flags == (T6AnimNodeFlags.Complete | T6AnimNodeFlags.NonLoopSyncTime),
            "node properties map to the XAnim flag bits (head: client separate; aim grids: complete nonloopsync)");
        var notInTree = names.Where(n => tree.FindAnimation(n) is null && tree.FindGroup(n) is null).ToList();
        Expect(notInTree.Count == 0, $"every animation the script names is a tree animation or blend group ({names.Count(n => tree.FindGroup(n) is not null && tree.FindAnimation(n) is null)} are groups; {notInTree.Count} are in neither: {string.Join(", ", notInTree.Take(5))})");

        // The resolved script: every condition resolves against the t6mp tables, every animation against the anim tree.
        var typesRaw = database.Find(XAssetType.RawFile, "mp/playeranimtypes.txt") ?? throw new InvalidDataException("no mp/playeranimtypes.txt");
        string typesText = System.Text.Encoding.Latin1.GetString(zone.Bytes(zone.U32(typesRaw.Header + L.RawFile.buffer), zone.I32(typesRaw.Header + L.RawFile.len)));
        var inputs = new ZoneInputs(zone, database, [.. typesText.Split('\n').Select(l => l.Trim()).Where(l => l.Length != 0)]);
        T6AnimScriptData? resolved = null;
        try
        {
            resolved = T6AnimScriptBuilder.Build(file, inputs);
            Expect(true, $"the script resolves: {resolved.Animations.Count} animations, {resolved.ItemCount} items, {resolved.Vehicles.Count} vehicles ({string.Join(", ", resolved.Vehicles)})");
        }
        catch (Exception e)
        {
            Expect(false, $"the script resolves: {e.Message}");
        }
        if (resolved is not null)
        {
            Expect(resolved.ItemCount == items.Count + eventItems.Count, $"every item resolved ({resolved.ItemCount})");
            Expect(resolved.ScriptAnims[0].Sum(s => s.Items.Count) == items.Count && resolved.ScriptEvents.Sum(s => s.Items.Count) == eventItems.Count, "items land in their state / event scripts");
            Expect(resolved.Animations.Count(a => a.Duration == 0) == resolved.MissingAnimations.Count && resolved.MissingAnimations.Count == missing.Count, $"animations without a length are exactly the unloaded ones ({resolved.MissingAnimations.Count})");
            Expect(resolved.Animations.Any(a => (a.Flags & T6AnimScriptBuilder.FlagGrenadeAnim) != 0) && resolved.Animations.Any(a => (a.Flags & T6AnimScriptBuilder.FlagCrouch) != 0),
                "usage flags are derived (grenadeAnim, crouch)");
            Console.WriteLine($"  defines: {string.Join("; ", resolved.Defines.Select(d => $"{T6AnimTables.Conditions[d.Key].Name}: {string.Join(", ", d.Value.Select(v => $"{v.Name}=0x{v.Bits:x}"))}"))}");

            // Selection: the first valid item of the idle script for a standing / crouching / prone default-type player.
            int defaultType = inputs.PlayerAnimTypes.ToList().FindIndex(t => t.Equals("default", StringComparison.OrdinalIgnoreCase));
            var env = new FixedEnvironment(defaultType, weaponClass: 0);
            var conditions = new T6AnimClientConditions();
            string Name(T6AnimScriptCommand? c) => c is null ? "-" : resolved.Animations[c.AnimIndex[0]].Name;
            var command = T6AnimScriptSelect.Animation(resolved, conditions, new T6AnimPmoveInput { ViewHeightTarget = 0x3b }, env, moveType: 1);
            Expect(command is { BodyPart: [3, 0] }, $"idle, standing, default anim type selects a 'both' command: {Name(command)}");
            var crouchCommand = T6AnimScriptSelect.Animation(resolved, conditions, new T6AnimPmoveInput { ViewHeightTarget = 0x28 }, env, moveType: 1);
            var proneCommand = T6AnimScriptSelect.Animation(resolved, conditions, new T6AnimPmoveInput { ViewHeightTarget = 0x16 }, env, moveType: 1);
            Expect(crouchCommand is not null && proneCommand is not null && new[] { Name(command), Name(crouchCommand), Name(proneCommand) }.Distinct().Count() == 3,
                $"stance changes the animation: {Name(command)} / {Name(crouchCommand)} / {Name(proneCommand)}");
            uint holdrand = 1;
            var fire = T6AnimScriptSelect.Event(resolved, conditions, new T6AnimPmoveInput { ViewHeightTarget = 0x3b }, env, scriptEvent: 2, ref holdrand);
            Expect(holdrand != 1, $"the fireweapon event advances the retail LCG and selects: {Name(fire)}");
        }

        // Condition table and bit parse against known values.
        Expect(T6AnimTables.Conditions.Length == 25 && T6AnimTables.Conditions[10].Name == "STANCE" && T6AnimTables.Conditions[10].Values.SequenceEqual(["STAND", "CROUCH", "PRONE"]), "t6mp condition table: 25 conditions, STANCE = STAND / CROUCH / PRONE");
        Expect(T6BgString.Hash("a") == 'a' * 119 && T6BgString.Hash("Ab") == 'a' * 119 + 'b' * 120, "BG_StringHashValue is sum(lower(c) * (i + 119))");
        var noDefines = new Dictionary<int, List<(string Name, uint Bits)>>();
        string[] classes = T6AnimTables.Conditions[1].Values;
        Expect(T6AnimScriptBuilder.ParseConditionBits(["pistol", "AND", "pistol_spread"], classes, 1, noDefines, out _, out _) == ((1u << Array.IndexOf(classes, "PISTOL")) | (1u << Array.IndexOf(classes, "PISTOL_SPREAD"))), "weaponclass pistol AND pistol_spread is the union");
        Expect(T6AnimScriptBuilder.ParseConditionBits(["all", "NOT", "mg"], classes, 1, noDefines, out _, out _) == ~(1u << Array.IndexOf(classes, "MG")), "all NOT mg is everything but mg");

        // Weapon slots.
        Expect(T6WeaponAnimFiles.Count == 88 && (int)T6WeaponAnimFile.AdsUpOtherScope == 87, "weapAnimFiles_t has 88 slots");
        var slots = new string?[T6WeaponAnimFiles.Count];
        slots[(int)T6WeaponAnimFile.Idle] = "viewmodel_x_idle";
        slots[(int)T6WeaponAnimFile.Fire] = "viewmodel_x_fire";
        Expect(T6WeaponAnimSlots.ClipFor(slots, T6WeaponAnimFile.Fire) == "viewmodel_x_fire", "a filled slot names its clip");
        Expect(T6WeaponAnimSlots.ClipFor(slots, T6WeaponAnimFile.Reload) == "viewmodel_x_idle", "an empty slot falls back to idle");
        var driver = new T6RecordingAnimDriver("viewhands");
        driver.KnownClips.UnionWith(["viewmodel_x_idle", "viewmodel_x_fire"]);
        var handle = T6WeaponAnimSlots.Play(driver, slots, T6WeaponAnimFile.Fire, new T6AnimPlay { Rate = 1.5f });
        Expect(handle.IsValid && driver.Calls is ["play viewmodel_x_fire w=1 r=1.5 loop=False add=False"], "Play goes through the driver port");
        try
        {
            driver.Play("no_such_clip", new T6AnimPlay());
            Expect(false, "an unknown clip throws");
        }
        catch (KeyNotFoundException)
        {
            Expect(true, "an unknown clip throws");
        }

        // #FOR_ALL_VEHICLES: the enclosed block is parsed once per #ADD_VEHICLE, %vehicle_name is the vehicle, '+' joins names.
        const string vehicleScript = "DEFINES\n#ADD_VEHICLE jeep tank drivers 1\n#ADD_VEHICLE huey default drivers 1 gunners 2\nANIMATIONS\nSTATE COMBAT\n{\nidle\n{\n#FOR_ALL_VEHICLES\nvehicle_name %vehicle_name, vehicle_seat_to gunner1\n{\nboth %vehicle_name + _gunner_aim turretanim\n}\n#END_FOR_ALL_VEHICLES\n}\n}\n";
        var vehicleFile = T6PlayerAnimScript.Parse(vehicleScript);
        var vehicleItems = vehicleFile.States[0].MoveTypes[0].Items;
        Expect(vehicleItems.Count == 2 && vehicleItems[0].Commands[0].Animation == "jeep_gunner_aim" && vehicleItems[1].Commands[0].Animation == "huey_gunner_aim" &&
            vehicleItems[1].ConditionTokens[1] == "huey,", "#FOR_ALL_VEHICLES expands once per vehicle with %vehicle_name replaced and '+' joined");
        var vehicleData = T6AnimScriptBuilder.Build(vehicleFile, new SyntheticInputs());
        Expect(vehicleData.ScriptAnims[0][1].Items.Select(i => i.Conditions[0]).SequenceEqual([new T6AnimScriptCondition(18, 0), new T6AnimScriptCondition(18, 1)]) &&
            (vehicleData.Animations[0].Flags & T6AnimScriptBuilder.FlagTurret) != 0, "vehicle_name resolves to the #ADD_VEHICLE index; turretanim marks the animation");
        try
        {
            T6PlayerAnimScript.Parse("ANIMATIONS\nSTATE COMBAT\n{\nidle\n{\nvehicle_name %vehicle_name\n{\nboth x\n}\n}\n}\n");
            Expect(false, "rejects %vehicle_name outside a loop");
        }
        catch (InvalidDataException)
        {
            Expect(true, "rejects %vehicle_name outside a loop");
        }

        // BG_PlayAnim / BG_ExecuteCommand on a synthetic script: legs + torso, the toggle bit, timers, continue, force.
        const string playScript = "DEFINES\nANIMATIONS\nSTATE COMBAT\n{\nidle\n{\nstance crouch\n{\nlegs la\ntorso ta\n}\ndefault\n{\nboth ba\n}\n}\n}\nEVENTS\nfireweapon\n{\ndefault\n{\ntorso fa weaponTimeScale\n}\n}\n";
        var playData = T6AnimScriptBuilder.Build(T6PlayerAnimScript.Parse(playScript), new SyntheticInputs());
        int ba = playData.AnimationIndex("ba"), la = playData.AnimationIndex("la"), ta = playData.AnimationIndex("ta"), fa = playData.AnimationIndex("fa");
        var playEnv = new T6AnimPlayEnvironment();
        var playState = new PlayState();
        var playConditions = new T6AnimClientConditions();
        var evalEnv = new FixedEnvironment(0, 0);
        var standInput = new T6AnimPmoveInput { ViewHeightTarget = 0x3b, WeaponTime = 500 };
        Expect(T6BgPlayAnim.AnimScriptAnimation(playState, standInput, playData, playConditions, evalEnv, playEnv, 1, 0) == 1 &&
            playState.LegsAnim == (0x400 | ba) && playState.TorsoAnim == 0 && playState.LegsAnimDuration == 1000 + 0x32 && playState.LegsTimer == 0,
            "BG_AnimScriptAnimation: a 'both' command sets legsAnim = toggle | number, the duration, no timer (setTimer 0)");
        Expect(T6BgPlayAnim.AnimScriptAnimation(playState, standInput, playData, playConditions, evalEnv, playEnv, 1, 0) == 0 && playState.LegsAnim == (0x400 | ba),
            "the same animation again (continue) changes nothing");
        var crouchInput = new T6AnimPmoveInput { ViewHeightTarget = 0x28 };
        int pairResult = T6BgPlayAnim.AnimScriptAnimation(playState, crouchInput, playData, playConditions, evalEnv, playEnv, 1, 0);
        Expect(pairResult == 0 &&
            playState.LegsAnim == la && playState.TorsoAnim == (0x400 | ta), $"a legs + torso command plays both parts, and (as in retail, the torso call overwrites the changed flag) reports 0 (legs {playState.LegsAnim:x} vs {la:x}, torso {playState.TorsoAnim:x} vs {0x400 | ta:x})");
        playState.LegsTimer = 100;
        var blocked = T6BgPlayAnim.AnimScriptAnimation(playState, standInput, playData, playConditions, evalEnv, playEnv, 1, 0);
        Expect(blocked == 0 && playState.LegsAnim == la, "a running legs timer (>= 0x32) blocks the change");
        Expect(T6BgPlayAnim.AnimScriptAnimation(playState, standInput, playData, playConditions, evalEnv, playEnv, 1, 1) == 1 && (playState.LegsAnim & ~0x400) == ba, "force overrides the timer");
        uint rand = 7;
        playState.TorsoTimer = 0;
        int fired = T6BgPlayAnim.AnimScriptEvent(playState, standInput, playData, playConditions, evalEnv, playEnv, 2, 0, 0, ref rand);
        Expect((playData.Animations[fa].Flags & T6AnimScriptBuilder.FlagWeaponTimeScale) != 0 && Math.Abs(playData.Animations[fa].ForceAnimRate - 1.66f) < 1e-6f &&
            (playState.TorsoAnim & ~0x400) == fa && playState.TorsoTimer == (int)(1050 / 1.66f) && fired == -1,
            "BG_AnimScriptEvent scales a weapon-timed animation to the weapon time (1000 ms / 500 ms, clamped to 1.66), plays the torso part with its timer");

        // Structural errors are loud.
        foreach (var (bad, why) in new[] { ("ANIMATIONS\nSTATE COMBAT\n{\nidle\n{\ndefault\n{\nboth a\n}\n}\n", "missing '}'"),
                     ("ANIMATIONS\nSTATE COMBAT\n{\nidle\n{\ndefault\n{\nboth\n}\n}\n}\n", "command without an animation"),
                     ("hello\n", "text before a mode keyword"), ("DEFINES\nset x y\n", "malformed define") })
        {
            try
            {
                T6PlayerAnimScript.Parse(bad);
                Expect(false, $"rejects {why}");
            }
            catch (InvalidDataException)
            {
                Expect(true, $"rejects {why}");
            }
        }
        Console.WriteLine(failures == 0 ? "anim-script checks passed" : $"{failures} anim-script failure(s)");
        return failures == 0 ? 0 : 1;
    }

    sealed class ZoneInputs(LoadedZone zone, XAssetDatabase database, IReadOnlyList<string> types) : IT6AnimScriptInputs
    {
        public IReadOnlyList<string> PlayerAnimTypes { get; } = types;
        public int StanceAllowMovementInterruptTime => 200;
        public float AnimationMoveSpeed(string animation) => 0f;

        // XAnimParts length: numframes / framerate seconds (the tree entry's length; ledger A-4 for the exact rounding).
        public int? AnimationDuration(string animation)
        {
            if (database.Find(XAssetType.XAnimParts, animation) is not { IsDefault: false } entry)
                return null;   // in the tree, but its XAnimParts is in a zone this level does not load
            float frames = zone.U16(entry.Header + L.XAnimParts.numframes);
            float rate = zone.F32(entry.Header + L.XAnimParts.framerate);
            return rate > 0 ? Math.Max(1, (int)(frames / rate * 1000f)) : 1;
        }
    }

    sealed class PlayState : IT6AnimPlayerState
    {
        public int LegsAnim { get; set; }
        public int TorsoAnim { get; set; }
        public int LegsAnimDuration { get; set; }
        public int TorsoAnimDuration { get; set; }
        public int LegsTimer { get; set; }
        public int TorsoTimer { get; set; }
        public int MoveType { get; set; }
    }

    sealed class SyntheticInputs : IT6AnimScriptInputs
    {
        public IReadOnlyList<string> PlayerAnimTypes { get; } = ["none", "default"];
        public int StanceAllowMovementInterruptTime => 200;
        public float AnimationMoveSpeed(string animation) => 0f;
        public int? AnimationDuration(string animation) => 1000;
    }

    sealed class FixedEnvironment(int playerAnimType, int weaponClass) : IT6AnimEvalEnvironment
    {
        public int PlayerAnimType(uint weaponData) => playerAnimType;
        public int WeaponClass(uint weaponData) => weaponClass;
        public bool HasBayonet(uint weaponData) => false;
        public bool HasPerk(T6AnimPmoveInput ps, int perk) => false;
        public bool ViewmodelWeaponHasPerk(T6AnimPmoveInput ps, int perk) => false;
        public bool PerksBit18(T6AnimPmoveInput ps) => false;
        public bool ZombieMode => false;
        public int ReviveeAnimTypeIndex => -1;
        public int VehicleAnimSetIndex(T6AnimPmoveInput ps) => -2;
        public float PlayerStrafeAnimCosAngle => 0.5f;
        public float PlayerSlopeAnimAngle => 30f;
        public float PlayerRunThreshold => 110f;
        public float PlayerMoveThreshold => 2f;
        public float PlayerKnockbackMoveThreshold => 160f;
    }

    static string StripComments(string text)
    {
        var builder = new System.Text.StringBuilder();
        foreach (string line in text.Split('\n'))
        {
            int slash = line.IndexOf("//", StringComparison.Ordinal);
            builder.Append(slash >= 0 ? line[..slash] : line).Append('\n');
        }
        return builder.ToString();
    }
}
