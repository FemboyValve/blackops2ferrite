using System.Diagnostics;
using System.Numerics;
using System.Text;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// PM-level differential check of the shared weapon state machine (<see cref="T6PmWeapon"/>) against the retail dedicated
/// server (Tests/WeaponOracle/pm_oracle.py: unicorn, the weapon routines only). Random weapon states and command sequences
/// run on both sides step by step (PM_UpdateAimDownSightFlag, PM_AdjustAimSpreadScale, PM_Weapon, the order PmoveSingle
/// calls them in); after each step the whole playerState_s image and the log of the outside effects (animation script
/// events, console text, traces) must agree byte for byte. The scripted traces make the trace-dependent paths (planting,
/// tactical insertion) reproducible on both sides.
/// </summary>
internal static class T6PmWeaponOracle
{
    const int PsSize = GL.playerState_s.Size;
    const int LogSlots = 9;

    // The scripted results of the traces of one step.
    sealed record StepScript(
        byte[] Cmd, byte[] OldCmd, int Msec, float Frametime, int AlmostGroundPlane, int ProneChange, int LocalClient,
        bool HostMigration, (float Fraction, uint Sflags, uint Contents, int HitId) Plant,
        (float Fraction, uint Sflags, uint StartSolid) Down, (float Fraction, uint AllSolid, uint StartSolid) PlayerTrace,
        Vector3 GroundNormal, List<(int Offset, uint Value)> Pokes);

    sealed record CaseScript(uint Session, uint Platform, byte[] Ps, List<(string Name, double Value)> Overrides, List<StepScript> Steps);

    sealed class OracleHost(IT6WeaponDefs defs, T6WeaponDvars dvars) : IT6PmWeaponHost
    {
        public StepScript? Step;
        public readonly List<int[]> Log = [];

        static int F(float v) => unchecked((int)BitConverter.SingleToUInt32Bits(v));

        void Add(int kind, params int[] values)
        {
            var row = new int[LogSlots];
            row[0] = kind;
            for (int i = 0; i < values.Length && i + 1 < LogSlots; ++i)
                row[i + 1] = values[i];
            Log.Add(row);
        }

        public void AnimScriptEvent(T6Pmove pm, T6Pml pml, int animEvent, int isContinue, int force) => Add(1, animEvent, isContinue, force);

        public uint PlayerWeapon(T6Pmove pm)
        {
            // pmoveHandlers[1].getPlayerWeapon = G_GetPlayerWeapon: the viewmodel weapon for a player that is neither on a
            // turret nor on a vehicle weapon (the generator keeps eFlags 0x300 / 0x4000 clear).
            if ((pm.Ps.EFlags & 0x300) != 0 || T6BgWeaponsPs.UsingVehicleWeapon(dvars, pm.Ps))
                throw new T6WeaponTrap(0x0062d5d0, "G_GetPlayerWeapon for a turret / vehicle weapon");
            return T6BgWeaponsPs.GetViewmodelWeapon(defs, pm.Ps);
        }

        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
            throw new T6WeaponTrap(0x0087e7a0, "the PM_Weapon oracle does not exercise the riotshield placement traces (riot_oracle.py does)");
        public int PlayerStandingViewHeight => 60;

        public bool HostMigrationActive => Step!.HostMigration;
        public bool IsClientConsole => false;

        public void CbufAddText(int localClientNum, string text)
        {
            int hash = 0;
            foreach (char c in text)
                hash += c;
            Add(2, localClientNum, hash * 31 + text.Length);
        }

        public void ComErrorDrop(string text)
        {
            Add(3, 0);
            throw new ComErrorException();
        }

        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask)
        {
            Add(5, F(start.X), F(start.Y), F(start.Z), F(end.X), F(end.Y), F(end.Z), unchecked((int)contentMask));
            var s = Step!.Down;
            return new T6Trace(s.Fraction, Vector3.Zero, s.Sflags, 0, 0, false, s.StartSolid != 0, false);
        }

        public void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
            int passEntityNum, int contentMask)
        {
            Add(6, F(start.X), F(start.Y), F(start.Z), passEntityNum, contentMask);
            var s = Step!.PlayerTrace;
            results.Fraction = s.Fraction;
            results.AllSolid = s.AllSolid != 0;
            results.StartSolid = s.StartSolid != 0;
        }

        public IT6MantleAnims? MantleAnims => null;

        public T6PlantTrace PlantTrace(T6Pmove pm, Vector3 start, Vector3 end)
        {
            Add(4, F(start.X), F(start.Y), F(start.Z), F(end.X), F(end.Y), F(end.Z), 0x3ff, 0x800a31);
            var s = Step!.Plant;
            return new T6PlantTrace(s.Fraction, s.Sflags, s.Contents, s.HitId);
        }
    }

    sealed class ComErrorException : Exception;

    public static int Run(XMemory z, BgWeapons registry, IT6WeaponDefs defs, string python, string script, string workDir,
        Action<bool, string> check, int caseCount = 400, int stepsPerCase = 24, int seed = 20260102)
    {
        var image = T6WeaponOracle.WriteImage(z, registry, defs, workDir);
        var random = new Random(seed);
        var baseDvars = new T6WeaponDvars();

        // dvars the retail code reads that the weapon dvar table does not carry (the movement dvars)
        var dvarEntries = new List<object>();
        for (int i = 0; i < T6WeaponDvars.Names.Length; ++i)
            dvarEntries.Add(new { name = T6WeaponDvars.Names[i], kind = T6WeaponDvars.Kinds[i].ToString(), value = baseDvars.Get(T6WeaponDvars.Names[i]) });
        var movement = new T6MovementDvars();
        dvarEntries.Add(new { name = "mantle_enable", kind = "b", value = movement.MantleEnable ? 1.0 : 0.0 });
        dvarEntries.Add(new { name = "dtp", kind = "b", value = movement.Dtp ? 1.0 : 0.0 });

        string metaPath = Path.Combine(workDir, "pm.meta.json");
        var metaBase = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(File.ReadAllText(image.MetaPath))!;
        metaBase["sniper"] = defs.PlayerAnimTypeSniper;
        metaBase["sniperRearclip"] = defs.PlayerAnimTypeSniperRearclip;
        metaBase["dvars"] = System.Text.Json.JsonSerializer.SerializeToNode(dvarEntries);
        File.WriteAllText(metaPath, metaBase.ToJsonString());

        using var mem = new T6GameMemory();
        var generator = new Generator(defs, image.Weapons, registry, random);
        var cases = new List<CaseScript>();
        for (int c = 0; c < caseCount; ++c)
            cases.Add(generator.Case(mem, stepsPerCase));

        string casesPath = Path.Combine(workDir, "pm.cases.bin");
        WriteCases(casesPath, cases);
        string resultsPath = Path.Combine(workDir, "pm.results.bin");
        File.Delete(resultsPath);
        var psi = new ProcessStartInfo(python, $"\"{script}\" \"{metaPath}\" \"{image.BinPath}\" \"{casesPath}\" \"{resultsPath}\"")
        { RedirectStandardOutput = true, RedirectStandardError = true };
        using (var p = Process.Start(psi)!)
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0 || !File.Exists(resultsPath))
            {
                check(false, "pm oracle failed: " + output);
                return 1;
            }
            if (output.Contains("emulator error") || output.Contains("not found"))
                Console.WriteLine(output.TrimEnd());
        }

        // ---- the managed side, step by step, compared with the retail results ----
        byte[] results = File.ReadAllBytes(resultsPath);
        int offset = 0;
        int steps = 0, mismatches = 0, errors = 0, comErrors = 0;
        var firstMismatches = new List<string>();
        var traps = new Dictionary<string, int>();
        for (int c = 0; c < cases.Count; ++c)
        {
            var script_ = cases[c];
            var dvars = new T6WeaponDvars();
            foreach (var (name, value) in script_.Overrides)
                dvars.Set(name, value);
            var host = new OracleHost(defs, dvars);
            var weapon = new T6PmWeapon(defs, dvars, host);
            var pm = new T6Pmove { SessionModeState = script_.Session, Dvars = new T6MovementDvars() };
            LoadPs(mem, script_.Ps, pm.Ps);
            // the whole case's results are consumed up front so an early exit keeps the file position
            var stepResults = new List<(uint Status, byte[] Ps, List<int[]> Log)>();
            for (int s = 0; s < script_.Steps.Count; ++s)
            {
                uint st = BitConverter.ToUInt32(results, offset);
                offset += 4;
                byte[] psCopy = results.AsSpan(offset, PsSize).ToArray();
                offset += PsSize;
                int logCount = BitConverter.ToInt32(results, offset);
                offset += 4;
                var log = new List<int[]>();
                for (int l = 0; l < logCount; ++l)
                {
                    var row = new int[LogSlots];
                    for (int k = 0; k < LogSlots; ++k)
                        row[k] = BitConverter.ToInt32(results, offset + 4 * (l * LogSlots + k));
                    log.Add(row);
                }
                offset += logCount * LogSlots * 4;
                stepResults.Add((st, psCopy, log));
            }
            for (int s = 0; s < script_.Steps.Count; ++s)
            {
                var step = script_.Steps[s];
                host.Step = step;
                host.Log.Clear();
                ApplyStep(pm, step);
                if (step.Pokes.Count != 0)
                {
                    // an outside change between commands (damage, a script giving ammo, ...): patched into the image both sides share
                    byte[] image_ = StorePs(mem, pm.Ps, 2);
                    foreach (var (pokeOffset, pokeValue) in step.Pokes)
                        BitConverter.TryWriteBytes(image_.AsSpan(pokeOffset), pokeValue);
                    LoadPs(mem, image_, pm.Ps);
                }
                string before = Describe(defs, pm, step);
                string failure = "";
                bool comError = false, trapped = false;
                try
                {
                    weapon.UpdateAimDownSightFlag(pm, PmlOf(step));
                    weapon.AdjustAimSpreadScale(pm, PmlOf(step));
                    weapon.WeaponThrustCheck(pm, PmlOf(step));
                    weapon.PmWeapon(pm, PmlOf(step));
                }
                catch (ComErrorException)
                {
                    comError = true;
                }
                catch (T6WeaponTrap trap)
                {
                    // an untranscribed path reached: the loud trap is the expected outcome, the case ends (not a mismatch)
                    traps[trap.Message] = traps.GetValueOrDefault(trap.Message) + 1;
                    trapped = true;
                }
                var (status, expectedPsArray, expectedLog) = stepResults[s];
                ReadOnlySpan<byte> expectedPs = expectedPsArray;
                ++steps;
                if (trapped)
                    break;
                if (status == 2)
                {
                    ++errors;
                    break;
                }
                if (failure.Length != 0)
                {
                    ++mismatches;
                    if (firstMismatches.Count < 12)
                        firstMismatches.Add($"case {c} step {s}: {failure}");
                    break;
                }
                bool retailComError = status == 1;
                if (retailComError)
                {
                    ++comErrors;
                    if (!comError)
                    {
                        ++mismatches;
                        firstMismatches.Add($"case {c} step {s}: retail raised Com_Error, the port did not");
                    }
                    break;
                }
                if (comError)
                {
                    ++mismatches;
                    if (firstMismatches.Count < 12)
                        firstMismatches.Add($"case {c} step {s}: the port raised Com_Error, retail did not");
                    break;
                }
                string difference = Compare(mem, pm.Ps, expectedPs, host.Log, expectedLog);
                if (difference.Length != 0)
                {
                    ++mismatches;
                    if (firstMismatches.Count < 12)
                        firstMismatches.Add($"case {c} step {s}: {difference}" + "\n          before: " + before);
                    break;
                }
            }
        }
        foreach (string line in firstMismatches)
            Console.WriteLine("     " + line);
        foreach (var (message, hits) in traps.OrderByDescending(t => t.Value))
            Console.WriteLine($"     trapped x{hits}: {message}");
        check(mismatches == 0 && errors == 0,
            $"pm oracle: {cases.Count} cases / {steps} steps compared against the retail server, {mismatches} mismatching, {errors} emulator errors, {comErrors} Com_Error agreed");
        return mismatches == 0 && errors == 0 ? 0 : 1;
    }

    /// <summary>The inputs of a step in one line (for a mismatch report).</summary>
    static string Describe(IT6WeaponDefs defs, T6Pmove pm, StepScript step)
    {
        var ps = pm.Ps;
        var def = defs.Def(ps.WeaponData);
        return $"w={ps.WeaponData:x} state={ps.Weaponstate}/{ps.WeaponstateLeft} time={ps.WeaponTime}/{ps.WeaponTimeLeft} delay={ps.WeaponDelay} pmType={ps.PmType} pmFlags={ps.PmFlags:x} " +
               $"weapFlags={ps.WeapFlags:x} eFlags={ps.EFlags:x}/{ps.EFlags2:x} pos={ps.FWeaponPosFrac} aim={ps.AimSpreadScale} spreadOvr={ps.SpreadOverride}/{ps.SpreadOverrideState} " +
               $"vel=({ps.Velocity.X},{ps.Velocity.Y}) ground={ps.GroundEntityNum} qs={ps.QuickScopeTimer} msec={step.Msec} ft={step.Frametime} " +
               $"ang=({pm.Cmd.AnglesPitch},{pm.Cmd.AnglesYaw})<-({pm.Oldcmd.AnglesPitch},{pm.Oldcmd.AnglesYaw}) move=({pm.Cmd.Forwardmove},{pm.Cmd.Rightmove}) " +
               $"decay={def.fHipSpreadDecayRate} turnAdd={def.fHipSpreadTurnAdd} moveAdd={def.fHipSpreadMoveAdd} cmdBits={pm.Cmd.ButtonBits0:x}/{pm.Cmd.ButtonBits1:x}";
    }

    static T6Pml PmlOf(StepScript step)
    {
        var pml = new T6Pml { Msec = step.Msec, Frametime = step.Frametime, AlmostGroundPlane = step.AlmostGroundPlane };
        pml.GroundTrace.Normal = step.GroundNormal;
        return pml;
    }

    static void ApplyStep(T6Pmove pm, StepScript step)
    {
        pm.Cmd = ReadCmd(step.Cmd);
        pm.Oldcmd = ReadCmd(step.OldCmd);
        pm.ProneChange = step.ProneChange;
        pm.LocalClientNum = step.LocalClient;
    }

    /// <summary>usercmd_s (GL.usercmd_s) to the managed command.</summary>
    static T6UserCmd ReadCmd(byte[] b)
    {
        uint U32(int o) => BitConverter.ToUInt32(b, o);
        short I16(int o) => BitConverter.ToInt16(b, o);
        return new T6UserCmd
        {
            ServerTime = unchecked((int)U32(GL.usercmd_s.serverTime)),
            ButtonBits0 = U32(GL.usercmd_s.button_bits),
            ButtonBits1 = U32(GL.usercmd_s.button_bits + 4),
            AnglesPitch = unchecked((int)U32(GL.usercmd_s.angles)),
            AnglesYaw = unchecked((int)U32(GL.usercmd_s.angles + 4)),
            WeaponData = U32(GL.usercmd_s.weapon),
            OffHandWeapon = U32(GL.usercmd_s.offHandWeapon),
            LastWeaponAltModeSwitch = U32(GL.usercmd_s.lastWeaponAltModeSwitch),
            Forwardmove = unchecked((sbyte)b[GL.usercmd_s.forwardmove]),
            Rightmove = unchecked((sbyte)b[GL.usercmd_s.rightmove]),
            MeleeChargeEnt = BitConverter.ToUInt16(b, GL.usercmd_s.meleeChargeEnt),
            MeleeChargeDist = b[GL.usercmd_s.meleeChargeDist],
            AirburstMarkDistance = BitConverter.ToUInt16(b, GL.usercmd_s.airburstMarkDistance),
            LastInput = BitConverter.ToUInt16(b, GL.usercmd_s.lastInput),
        };
    }

    static void LoadPs(T6GameMemory mem, byte[] bytes, T6PlayerState ps)
    {
        uint client = T6GameMemory.Client(0);
        bytes.CopyTo(mem.Bytes(client, PsSize));
        T6PlayerStateBridge.Load(mem, client, ps);
        T6PlayerStateWeaponBridge.Load(mem, client, ps);
        T6PlayerStateAnimBridge.Load(mem, client, ps);
    }

    static byte[] StorePs(T6GameMemory mem, T6PlayerState ps, int slot)
    {
        uint client = T6GameMemory.Client(slot);
        mem.Clear(client, PsSize);
        T6PlayerStateBridge.Store(mem, client, ps);
        T6PlayerStateWeaponBridge.Store(mem, client, ps);
        T6PlayerStateAnimBridge.Store(mem, client, ps);
        return mem.Bytes(client, PsSize).ToArray();
    }

    static string Compare(T6GameMemory mem, T6PlayerState ps, ReadOnlySpan<byte> expected, List<int[]> ourLog, List<int[]> retailLog)
    {
        byte[] ours = StorePs(mem, ps, 1);
        var diffs = new List<string>();
        for (int i = 0; i < PsSize; i += 4)
        {
            uint a = BitConverter.ToUInt32(ours, i), b = BitConverter.ToUInt32(expected.Slice(i, 4));
            if (a != b)
                diffs.Add($"+{i:x} {FieldAt(i)}: port {a:x8} retail {b:x8}");
        }
        string text = "";
        if (diffs.Count != 0)
            text = $"playerState differs at {diffs.Count} dwords: {string.Join("; ", diffs.Take(6))}";
        if (ourLog.Count != retailLog.Count || ourLog.Where((row, i) => !row.AsSpan().SequenceEqual(retailLog[i])).Any())
        {
            string Show(List<int[]> l) => string.Join(" | ", l.Take(4).Select(r => string.Join(",", r.Select(v => v.ToString("x")))));
            text += $" log differs: port [{Show(ourLog)}] retail [{Show(retailLog)}]";
        }
        return text;
    }

    static readonly (int Offset, string Name)[] PlayerStateFields = typeof(GL.playerState_s)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(int) && f.Name != "Size")
        .Select(f => ((int)f.GetRawConstantValue()!, f.Name)).OrderBy(f => f.Item1).ToArray();

    /// <summary>The playerState_s member holding a byte offset (nearest member at or below it).</summary>
    static string FieldAt(int offset)
    {
        string name = "?";
        int start = 0;
        foreach (var (o, n) in PlayerStateFields)
        {
            if (o > offset)
                break;
            name = n;
            start = o;
        }
        return offset == start ? name : $"{name}+{offset - start}";
    }

    static void WriteCases(string path, List<CaseScript> cases)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(0x31434d50u);
        w.Write(cases.Count);
        foreach (var c in cases)
        {
            w.Write(c.Steps.Count);
            w.Write(c.Session);
            w.Write(c.Platform);
            w.Write(c.Ps.Length);
            w.Write(c.Ps);
            w.Write(c.Overrides.Count);
            foreach (var (name, value) in c.Overrides)
            {
                byte[] n = Encoding.ASCII.GetBytes(name);
                w.Write(n.Length);
                w.Write(n);
                w.Write(value);
            }
            foreach (var s in c.Steps)
            {
                w.Write(s.Cmd);
                w.Write(s.OldCmd);
                w.Write(s.Msec);
                w.Write(s.Frametime);
                w.Write(s.AlmostGroundPlane);
                w.Write(s.ProneChange);
                w.Write(s.LocalClient);
                w.Write(s.HostMigration ? 1u : 0u);
                w.Write(s.Plant.Fraction);
                w.Write(s.Plant.Sflags);
                w.Write(s.Plant.Contents);
                w.Write(s.Plant.HitId);
                w.Write(s.Down.Fraction);
                w.Write(s.Down.Sflags);
                w.Write(s.Down.StartSolid);
                w.Write(s.PlayerTrace.Fraction);
                w.Write(s.PlayerTrace.AllSolid);
                w.Write(s.PlayerTrace.StartSolid);
                w.Write(s.GroundNormal.X);
                w.Write(s.GroundNormal.Y);
                w.Write(s.GroundNormal.Z);
                w.Write(s.Pokes.Count);
                foreach (var (pokeOffset, pokeValue) in s.Pokes)
                {
                    w.Write(pokeOffset);
                    w.Write(pokeValue);
                }
            }
        }
    }

    /// <summary>The random weapon states and command sequences.</summary>
    sealed class Generator(IT6WeaponDefs defs, uint[] weapons, BgWeapons registry, Random r)
    {
        readonly List<uint> primaries = [], grenades = [], melees = [], shields = [], all = [];
        // weapons by the state-machine feature they exercise
        readonly Dictionary<string, List<uint>> categories = [];

        bool reported;

        void Categorize(string name, uint w)
        {
            if (!categories.TryGetValue(name, out var list))
                categories[name] = list = [];
            list.Add(w);
        }

        bool Chance(double p) => r.NextDouble() < p;
        int Pick(int n) => r.Next(n);
        T Pick<T>(List<T> list) => list[r.Next(list.Count)];

        void Classify()
        {
            if (all.Count != 0)
                return;
            foreach (uint w in weapons)
            {
                if ((w & 0xff) == 0)
                    continue;
                var def = defs.Def(w);
                all.Add(w);
                var variant = defs.Variant(w);
                int fireType = T6BgWeapons.GetFireType(defs, w);
                if (fireType == T6FireType.WEAPON_FIRETYPE_CHARGESHOT) Categorize("chargeshot", w);
                if (fireType is >= T6FireType.WEAPON_FIRETYPE_BURSTFIRE2 and <= T6FireType.WEAPON_FIRETYPE_JETGUN) Categorize("burst", w);
                if (def.bContinuousFire) Categorize("contfire", w);
                if (def.mountableWeapon) Categorize("mountable", w);
                if (T6BgWeapons.IsDualWield(defs, w)) Categorize("dualwield", w);
                if (def.bBoltAction) Categorize("bolt", w);
                if (T6BgWeapons.IsSegmentedReload(defs, w)) Categorize("segmented", w);
                if (def.overheatWeapon != 0) Categorize("overheat", w);
                if (def.fuelTankWeapon) Categorize("fuel", w);
                if (def.weapType == T6WeapType.WEAPTYPE_GRENADE && def.holdButtonToThrow) Categorize("holdthrow", w);
                if (def.hasDetonator) Categorize("detonator", w);
                if (def.plantable) Categorize("plantable", w);
                if (variant.bAntiQuickScope) Categorize("quickscope", w);
                if (def.bAirburstWeapon) Categorize("airburst", w);
                if (def.isTacticalInsertion != 0) Categorize("tacticalinsertion", w);
                if (def.aimDownSight && def.overlayReticle != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE) Categorize("sniper", w);
                if (def.adsFireOnly) Categorize("adsfireonly", w);
                if (def.bClipOnly) Categorize("cliponly", w);
                if (def.bNoPartialReload) Categorize("nopartialreload", w);
                if (def.guidedMissileType != 0 || def.requireLockonToFire) Categorize("guided", w);
                if (def.iIntroFireLength != 0) Categorize("intro", w);
                if (def.bHasBayonet || def.bUseAsMelee) Categorize("bayonet", w);
                if (def.weapType == T6WeapType.WEAPTYPE_GRENADE || def.weapType == T6WeapType.WEAPTYPE_MINE)
                    grenades.Add(w);
                else if (def.weapType == T6WeapType.WEAPTYPE_MELEE)
                    melees.Add(w);
                else if (def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD)
                    shields.Add(w);
                else if (def.inventoryType is T6InventoryType.WEAPINVENTORY_PRIMARY or T6InventoryType.WEAPINVENTORY_ALTMODE)
                    primaries.Add(w);
            }
        }

        public CaseScript Case(T6GameMemory mem, int stepCount)
        {
            Classify();
            var ps = new T6PlayerState();
            uint session = Chance(0.2) ? 0x10u : 0u;
            if (!reported)
            {
                reported = true;
                Console.WriteLine("     weapon categories: " + string.Join(", ", categories.Select(c => c.Key + " " + c.Value.Count)));
            }
            uint current;
            if (Chance(0.4))
                current = Pick(primaries);
            else if (Chance(0.8))
            {
                var names = categories.Keys.ToList();
                current = Pick(categories[Pick(names)]);
            }
            else
                current = Chance(0.5) ? Pick(grenades) : Chance(0.5) ? Pick(melees) : Pick(shields);
            var held = new List<uint> { current };
            uint alt = T6BgWeapons.GetAltWeapon(defs, current);
            if ((alt & 0xff) != 0)
                held.Add(alt);
            uint dual = T6BgWeapons.GetDualWieldWeapon(defs, current);
            if ((dual & 0xff) != 0)
                held.Add(dual);
            uint offhand = Chance(0.8) ? Pick(grenades) : Pick(primaries);
            uint melee = melees.Count != 0 && Chance(0.85) ? Pick(melees) : Pick(all);
            held.Add(offhand);
            held.Add(melee);
            for (int i = r.Next(3); i > 0; --i)
                held.Add(Chance(0.3) ? Pick(grenades) : Pick(primaries));
            foreach (uint w in held.Distinct().Take(T6PlayerState.MaxHeldWeapons).ToList())
            {
                int slot = ps.HeldWeapons.ToList().FindIndex(h => h.Weapon == 0);
                if (slot < 0)
                    break;
                ps.HeldWeapons[slot].Weapon = w;
                ps.HeldWeapons[slot].HeldBefore = Chance(0.7);
                ps.HeldWeapons[slot].NeedsRechamber = Chance(0.1);
                ps.HeldWeapons[slot].QuickReload = Chance(0.2);
                ps.HeldWeapons[slot].OverHeating = Chance(0.05);
                ps.HeldWeapons[slot].HeatPercent = Chance(0.1) ? 100f : r.Next(100);
                int clipSize = Math.Max(1, T6BgWeaponsAmmo.GetClipSize(defs, new T6WeaponDvars(), w));
                ps.AmmoInClip[slot] = Chance(0.2) ? 0 : r.Next(clipSize + 1);
                ps.AmmoNotInClip[slot] = Chance(0.2) ? 0 : r.Next(200);
            }
            ps.WeaponData = current;
            ps.OffHandWeaponData = offhand;
            ps.MeleeWeaponData = melee;
            ps.LastWeaponAltModeSwitch = Chance(0.2) ? alt : 0;
            ps.PmType = Chance(0.85) ? 0 : Pick(new List<int> { 1, 5, 6, 7, 8, 9, 10, 11 });
            ps.Weaponstate = Chance(0.35) ? 0 : r.Next(0x41);
            ps.WeaponstateLeft = Chance(0.5) ? 0 : r.Next(0x41);
            ps.WeaponTime = Chance(0.4) ? 0 : r.Next(1500);
            ps.WeaponTimeLeft = Chance(0.6) ? 0 : r.Next(1500);
            ps.WeaponDelay = Chance(0.7) ? 0 : r.Next(900);
            ps.WeaponDelayLeft = Chance(0.8) ? 0 : r.Next(900);
            ps.BRunLeftGun = Chance(0.1) && (dual & 0xff) != 0;
            ps.Waterlevel = Chance(0.9) ? r.Next(3) : 4;
            ps.GroundEntityNum = Chance(0.2) ? 0x3ff : 0x3fe;
            ps.FWeaponPosFrac = Chance(0.4) ? 0f : Chance(0.5) ? 1f : (float)r.NextDouble();
            ps.AimSpreadScale = r.Next(256);
            ps.SpreadOverride = r.Next(60);
            ps.SpreadOverrideState = Chance(0.9) ? 0 : r.Next(3);
            ps.Speed = 190;
            ps.Perks0 = RandomBits(0.25);
            ps.Perks1 = RandomBits(0.25);
            ps.OtherFlags = (Chance(0.8) ? 4u : 0u) | (Chance(0.05) ? 0x400u : 0u) | (Chance(0.1) ? 0x40u : 0u);
            ps.EFlags = (Chance(0.2) ? 4u : 0u) | (Chance(0.1) ? 8u : 0u);
            ps.EFlags2 = (Chance(0.15) ? 0x400u : 0u) | (Chance(0.05) ? 0x40000u : 0u) | (Chance(0.03) ? 0x10000000u : 0u) | (Chance(0.1) ? 0x400000u : 0u);
            ps.LinkFlags = Chance(0.03) ? 4u : 0u;
            ps.PmFlags = PmFlags();
            ps.WeapFlags = WeapFlags();
            ps.ViewHeightCurrent = Chance(0.7) ? 60f : 40f;
            ps.ViewHeightTarget = Chance(0.8) ? 60 : 40;
            ps.Origin = new Vector3(r.Next(-500, 500), r.Next(-500, 500), r.Next(0, 200));
            ps.Velocity = Chance(0.5) ? Vector3.Zero : new Vector3(r.Next(-300, 300), r.Next(-300, 300), r.Next(-100, 100));
            ps.ViewanglesPitch = r.Next(-80, 80);
            ps.ViewanglesYaw = r.Next(-180, 180);
            ps.Leanf = Chance(0.8) ? 0f : (float)(r.NextDouble() * 2 - 1);
            ps.ClientNum = 0;
            ps.CursorHintEntIndex = 0x3ff;
            ps.VehicleStateEntity = 0x3ff;
            ps.SlideTime = 0;
            ps.JumpTime = Chance(0.1) ? -r.Next(500) : 0;
            ps.MantleStateFlags = Chance(0.05) ? 0x40 : 0;
            ps.MoverEntityNum = 0x3ff;
            ps.HoldBreathTimer = Chance(0.3) ? r.Next(5000) : 0;
            ps.HoldBreathScale = 1f + (float)r.NextDouble();
            ps.QuickScopeTimer = Chance(0.2) ? r.Next(600) : 0;
            ps.QuickScopeScale = Chance(0.5) ? 1f : 1f + (float)r.NextDouble();
            ps.ChargeShotLevel = (uint)r.Next(5);
            ps.ChargeShotTimer = r.Next(2000);
            ps.ShotsFiredFromChamber = (uint)r.Next(3);
            ps.IntroShotsFired = r.Next(5);
            ps.WeaponShotCount = (uint)r.Next(4);
            ps.WeaponShotCountLeft = (uint)r.Next(4);
            ps.GrenadeTimeLeft = Chance(0.2) ? r.Next(3000) - 100 : 0;
            ps.ThrowBackGrenadeOwner = Chance(0.9) ? 0x3ff : r.Next(18);
            ps.DamageCount = Chance(0.1) ? 1 : 0;
            ps.AdsZoomLatchState = Chance(0.3);
            ps.AdsZoomLatchTime = r.Next(2000);
            ps.WeaponSpinLerp = Chance(0.5) ? 0f : (float)r.NextDouble();
            ps.WeapAnim = r.Next(2) * 0x400;
            ps.WeapAnimLeft = r.Next(2) * 0x400;
            ps.Gravity = 800;
            ps.PredictableEventSequence = r.Next(256);

            var overrides = new List<(string, double)>();
            if (Chance(0.3))
            {
                var d = new T6WeaponDvars();
                foreach (string name in new[] { "perk_weapReloadMultiplier", "perk_weapRateMultiplier", "perk_weapSwitchMultiplier",
                    "perk_weapMeleeMultiplier", "perk_weapTossMultiplier", "perk_weapEquipmentUseMultiplier" })
                    if (Chance(0.4))
                        overrides.Add((name, Chance(0.15) ? 0.0 : 0.25 + r.NextDouble() * 2));
                foreach (string name in new[] { "player_adsExitDelay" })
                    if (Chance(0.5))
                        overrides.Add((name, r.Next(300)));
                foreach (string name in new[] { "bg_aqs", "adsZeroSpread", "tu_enforceRechamberOnSwitch", "tu12_zm_stack_fire_fix",
                    "tu12_zm_stop_firing_when_overheated", "bg_chargeShotUseOneAmmoForMultipleBullets", "tu14_bg_chargeShotExponentialAmmoPerChargeLevel",
                    "bg_chargeShotFireWhenQueueReachesMax", "bg_chargeShotDischargeWhenQueueReachesMax", "tu5_uav_ads_fix", "cg_useWeaponBasedVariableZoom",
                    "bg_disableWeaponPlantingInWater", "player_scopeExitOnDamage", "tu6_player_jump_blocks_tac_insert", "player_bayonetLaunchProof" })
                    if (Chance(0.3))
                        overrides.Add((name, Chance(0.5) ? 1.0 : 0.0));
                _ = d;
            }
            byte[] psBytes = StorePs(mem, ps, 0);

            var steps = new List<StepScript>();
            var cmd = new byte[68];
            uint time = (uint)r.Next(100000);
            for (int s = 0; s < stepCount; ++s)
            {
                byte[] old = cmd;
                cmd = NextCmd(old, ref time, ps, held);
                int msec = Chance(0.8) ? 8 : r.Next(1, 40);
                steps.Add(new StepScript(cmd, old, msec, 0.001f * msec,
                    Chance(0.8) ? 0 : 1, Chance(0.1) ? 1 : 0, Chance(0.85) ? 0 : -1, Chance(0.05),
                    (Chance(0.7) ? 1f : (float)r.NextDouble(), Chance(0.7) ? 0u : (Chance(0.5) ? 0x1400000u : 0x600000u), Chance(0.2) ? 0x200u : 0u, Chance(0.8) ? 0x3fe : r.Next(18)),
                    (Chance(0.6) ? 1f : (float)r.NextDouble(), Chance(0.5) ? 0u : (Chance(0.5) ? 0x600000u : 0x1400000u), Chance(0.1) ? 1u : 0u),
                    (Chance(0.8) ? 1f : (float)r.NextDouble(), Chance(0.05) ? 1u : 0u, Chance(0.05) ? 1u : 0u),
                    Chance(0.4) ? Vector3.Zero : new Vector3((float)(r.NextDouble() - 0.5) * 0.4f, (float)(r.NextDouble() - 0.5) * 0.4f, 0.6f + (float)r.NextDouble() * 0.4f),
                    Chance(0.35) ? RandomPokes(ps, time, held) : []));
            }
            return new CaseScript(session, 0, psBytes, overrides, steps);
        }

        /// <summary>Outside changes between two commands (the server game and the scripts write the playerState too).</summary>
        List<(int Offset, uint Value)> RandomPokes(T6PlayerState ps, uint serverTime, List<uint> held)
        {
            var pokes = new List<(int, uint)>();
            for (int n = 1 + r.Next(3); n > 0; --n)
            {
                switch (r.Next(14))
                {
                    case 0: pokes.Add((GL.playerState_s.weapFlags, WeapFlags())); break;
                    case 1: pokes.Add((GL.playerState_s.pm_flags, PmFlags())); break;
                    case 2: pokes.Add((GL.playerState_s.waterlevel, (uint)(Chance(0.8) ? 0 : r.Next(5)))); break;
                    case 3: pokes.Add((GL.playerState_s.groundEntityNum, Chance(0.3) ? 0x3ffu : 0x3feu)); break;
                    case 4: pokes.Add((GL.playerState_s.ammoInClip + 4 * r.Next(T6PlayerState.MaxHeldWeapons), (uint)(Chance(0.3) ? 0 : r.Next(40)))); break;
                    case 5: pokes.Add((GL.playerState_s.ammoNotInClip + 4 * r.Next(T6PlayerState.MaxHeldWeapons), (uint)(Chance(0.3) ? 0 : r.Next(200)))); break;
                    case 6: pokes.Add((GL.playerState_s.slideTime, serverTime)); pokes.Add((GL.playerState_s.pm_flags, PmFlags() | T6PmFlags.VehicleSession)); break;
                    case 7: pokes.Add((GL.playerState_s.eFlags, (Chance(0.3) ? 4u : 0u) | (Chance(0.2) ? 8u : 0u))); break;
                    case 8: pokes.Add((GL.playerState_s.perks, RandomBits(0.25))); break;
                    case 9: pokes.Add((GL.playerState_s.damageCount, (uint)r.Next(2))); break;
                    case 10: pokes.Add((GL.playerState_s.jumpTime, unchecked((uint)(Chance(0.5) ? 0 : -r.Next(400))))); break;
                    case 11: pokes.Add((GL.playerState_s.fWeaponPosFrac, BitConverter.SingleToUInt32Bits(Chance(0.5) ? 1f : (float)r.NextDouble()))); break;
                    case 12: pokes.Add((GL.playerState_s.weapon, Pick(held))); break;
                    default: pokes.Add((GL.playerState_s.weaponstate, (uint)r.Next(0x41))); pokes.Add((GL.playerState_s.weaponTime, (uint)r.Next(1200))); break;
                }
            }
            return pokes;
        }

        uint RandomBits(double density)
        {
            uint v = 0;
            for (int i = 0; i < 32; ++i)
                if (Chance(density))
                    v |= 1u << i;
            return v;
        }

        uint PmFlags()
        {
            uint f = 0;
            void Bit(uint mask, double p)
            {
                if (Chance(p))
                    f |= mask;
            }
            Bit(T6PmFlags.Prone, 0.1);
            Bit(T6PmFlags.Ducked, 0.1);
            Bit(T6PmFlags.Mantle, 0.03);
            Bit(T6PmFlags.Ladder, 0.02);
            Bit(T6PmFlags.Ads, 0.2);
            Bit(T6PmFlags.WeaponProneRaise, 0.05);
            Bit(T6PmFlags.WeaponFrozen, 0.02);
            Bit(T6PmFlags.WeaponFrozen2, 0.02);
            Bit(T6PmFlags.LadderWas, 0.02);
            Bit(T6PmFlags.Sprint, 0.1);
            Bit(T6PmFlags.MeleeCharge, 0.05);
            Bit(T6PmFlags.Dive, 0.03);
            Bit(T6PmFlags.VehicleSession, 0.05);
            return f;
        }

        uint WeapFlags()
        {
            uint f = 0;
            foreach (uint mask in new[] { T6WeapFlag.ForcedReload, T6WeapFlag.OffhandActive, T6WeapFlag.HoldingBreath, T6WeapFlag.FriendlyInSights,
                T6WeapFlag.AdsDisabled, T6WeapFlag.WeaponsDisabled, T6WeapFlag.OffhandDisabled, T6WeapFlag.CyclingDisabled,
                T6WeapFlag.TriggerPullPendingRight, T6WeapFlag.TriggerPullPendingLeft, T6WeapFlag.DeployRequested, T6WeapFlag.Deployed,
                T6WeapFlag.SwimLowered, T6WeapFlag.TvGuidedFired, T6WeapFlag.DualReloadLeft, T6WeapFlag.HolsteredForOffhand,
                T6WeapFlag.RaiseAfterOffhand, T6WeapFlag.TvGuidedInFlight, T6WeapFlag.RiotshieldHeld, T6WeapFlag.PlacementBlocked,
                T6WeapFlag.Charging, T6WeapFlag.FriendlyFireOverride, 0x40u })
                if (Chance(0.06))
                    f |= mask;
            return f;
        }

        byte[] NextCmd(byte[] old, ref uint time, T6PlayerState ps, List<uint> held)
        {
            var b = new byte[68];
            time += (uint)r.Next(8, 30);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.serverTime), time);
            uint bits0 = BitConverter.ToUInt32(old, GL.usercmd_s.button_bits);
            uint bits1 = BitConverter.ToUInt32(old, GL.usercmd_s.button_bits + 4);
            // buttons (LSB shifts of the word, as the weapon code names them): hold the previous state with some probability
            void Button(ref uint word, int shift, double press)
            {
                if (Chance(0.55))
                    return;
                if (Chance(press))
                    word |= 1u << shift;
                else
                    word &= ~(1u << shift);
            }
            Button(ref bits0, 31, 0.4);    // attack
            Button(ref bits0, 0x14, 0.25); // ADS
            Button(ref bits0, 0x11, 0.1);  // lethal offhand
            Button(ref bits0, 0x10, 0.1);  // tactical offhand
            Button(ref bits0, 0x1d, 0.1);  // melee
            Button(ref bits0, 7, 0.05);    // left hand fire / melee
            Button(ref bits0, 0x1b, 0.1);  // reload
            Button(ref bits0, 0x12, 0.2);  // hold breath
            Button(ref bits0, 0x1e, 0.05);
            Button(ref bits0, 3, 0.05);
            Button(ref bits0, 0xd, 0.05);
            Button(ref bits0, 1, 0.05);
            Button(ref bits0, 0, 0.05);
            Button(ref bits0, 0x18, 0.1);
            Button(ref bits1, 0xe, 0.1);
            Button(ref bits1, 0xb, 0.1);
            Button(ref bits1, 0xc, 0.1);
            Button(ref bits1, 0x19, 0.03);
            Button(ref bits1, 0x1e, 0.05);
            Button(ref bits1, 31, 0.05);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.button_bits), bits0);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.button_bits + 4), bits1);
            uint weapon = Chance(0.7) ? ps.WeaponData : Chance(0.5) ? Pick(held) : Pick(all);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.weapon), weapon);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.offHandWeapon), Chance(0.6) ? ps.OffHandWeaponData : Pick(held));
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.lastWeaponAltModeSwitch), Chance(0.7) ? 0u : Pick(held));
            b[GL.usercmd_s.forwardmove] = Chance(0.5) ? (byte)0 : unchecked((byte)r.Next(-127, 128));
            b[GL.usercmd_s.rightmove] = Chance(0.5) ? (byte)0 : unchecked((byte)r.Next(-127, 128));
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.angles), (uint)(BitConverter.ToUInt32(old, GL.usercmd_s.angles) + (uint)r.Next(-300, 300)) & 0xffff);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.angles + 4), (uint)(BitConverter.ToUInt32(old, GL.usercmd_s.angles + 4) + (uint)r.Next(-3000, 3000)) & 0xffff);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.meleeChargeEnt), (ushort)(Chance(0.8) ? 0x3ff : r.Next(18)));
            b[GL.usercmd_s.meleeChargeDist] = (byte)r.Next(120);
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.airburstMarkDistance), (ushort)r.Next(500));
            BitConverter.TryWriteBytes(b.AsSpan(GL.usercmd_s.lastInput), (ushort)(Chance(0.7) ? 0 : 1));
            return b;
        }
    }
}
