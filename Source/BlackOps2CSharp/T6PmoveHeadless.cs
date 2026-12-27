using System.Diagnostics;
using System.Globalization;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>
/// The movement probe without the engine: loads a level zone from the retail install, extracts its collision (the same
/// extraction that publishes the world document) and runs a <c>T6_MOVE_PROBE_SCRIPT</c> through the local player's
/// simulation (<see cref="T6LocalPlayerSim"/>: the usercmd builder and the shared retail pmove) over the static clip map.
/// It exercises exactly the code the game runs; only the input source and the world's entities differ.
///   BlackOps2CSharpTests pmove &lt;install&gt; &lt;map&gt; "&lt;probe script&gt;" [--rate N] [--transcript FILE]
/// The script is the <see cref="T6MoveProbe"/> grammar (<c>tp x y z yaw pitch; hold s f r [sprint] [jump] [crouch]
/// [prone]</c> — a dive is <c>sprint</c> until sprint is active, then one <c>sprint prone</c> hold);
/// the simulation steps at <c>--rate</c> Hz (default 64, the engine's tick rate) and logs the playerState every
/// 50 ms in the live probe's format.
/// </summary>
public static class T6PmoveHeadless
{
    /// <summary>
    /// Diagnostic: grid points of the level whose standing headroom is between the crouch and the stand hull (a ceiling that
    /// lets a crouched player in and keeps a standing one out), for the stance probes. Each point drops the stand hull from
    /// z 400 to the floor, then measures the clear height above it with the hull's footprint.
    /// </summary>
    static void FindLowCeilings(Ferrite.Managed.CollisionQueryGeometry geometry, float x0, float y0, float x1, float y1, float step,
        Action<string> log)
    {
        var mins = new System.Numerics.Vector3(-15f, -15f, 0f);
        var maxs = new System.Numerics.Vector3(15f, 15f, 1f);
        int found = 0;
        for (float y = y0; y <= y1; y += step)
            for (float x = x0; x <= x1; x += step)
            {
                T6Trace down = T6CmTrace.StaticHandlerTrace(geometry, new(x, y, 400f), mins, maxs, new(x, y, -400f), 0x2818011);
                if (down.StartSolid || down.Fraction >= 1f)
                    continue;
                float floor = 400f - 800f * down.Fraction;
                T6Trace up = T6CmTrace.StaticHandlerTrace(geometry, new(x, y, floor + 0.125f), mins, maxs, new(x, y, floor + 200f), 0x2818011);
                float head = 200f * up.Fraction;
                if (!up.StartSolid && head is >= 52f and < 69f)
                {
                    log($"low-ceiling x={x} y={y} floor={floor:F3} headroom={head:F2}");
                    if (++found >= 40)
                        return;
                }
            }
    }

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        double rate = 64.0;
        string? transcript = null;
        int listSpawns = 0;
        float[]? ceilingScan = null;
        string? weaponName = null;
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--rate" && i + 1 < args.Length)
                rate = double.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--find-low-ceilings" && i + 5 < args.Length)
            {
                ceilingScan = [.. args[(i + 1)..(i + 6)].Select(a => float.Parse(a, CultureInfo.InvariantCulture))];
                i += 5;
            }
            else if (args[i] == "--weapon" && i + 1 < args.Length)
                weaponName = args[++i];
            else if (args[i] == "--spawns" && i + 1 < args.Length)
                listSpawns = int.Parse(args[++i]);
            else if (args[i] == "--transcript" && i + 1 < args.Length)
                transcript = args[++i];
            else
                positional.Add(args[i]);
        }
        if (positional.Count != 3)
        {
            Console.Error.WriteLine("usage: pmove <install> <map> \"<probe script>\" [--rate N] [--transcript FILE]");
            return 2;
        }
        string install = positional[0], map = positional[1];
        Environment.SetEnvironmentVariable("T6_MOVE_PROBE", "1");
        Environment.SetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT", positional[2]);
        T6MoveProbe probe = T6MoveProbe.FromEnvironment() ?? throw new InvalidOperationException("no probe");

        var lines = new List<string>();
        void Log(string line)
        {
            lines.Add(line);
            Console.WriteLine(line);
        }

        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        // --weapon: the retail client boot up to the weapon registry (as T6WeaponsHeadless), so the pmove runs with its weapon state machine.
        T6UiAssets? ui = null;
        LuiCodHost? luiHost = null;
        if (weaponName is not null)
        {
            ui = new T6UiAssets(database, images);
            ui.InitFontIconHandles();
            luiHost = new LuiCodHost(ui, new LuiRenderRecordingSink());
            luiHost.Print = text => { };
            luiHost.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
            luiHost.LoadedFraction = () => 1.0f;
            luiHost.SetTime(1000);
            luiHost.ComInit();
            luiHost.PrepareFrontEnd();
            database.LoadMpFrontEnd();
            luiHost.Init(frontEnd: true);
        }
        using var luiHostScope = luiHost;
        database.LoadLevelFastFiles(map);
        T6WorldExtractor.CollisionData collision = T6WorldExtractor.ExtractCollision(
            database.LevelZone ?? throw new InvalidOperationException($"no level zone for {map}"), map);
        Log($"level {map}: {collision.Triangles} triangles, {collision.Brushes} brushes ({watch.ElapsedMilliseconds} ms)");

        // The map's team-deathmatch spawns (cm.mapEnts): where a probe script can stand on open floor.
        string entities = System.Text.Encoding.Latin1.GetString(T6ServerGame.ReadMapEntityString(database, database.LevelZone!));
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(entities,
                     @"\{[^}]*""classname""\s+""mp_tdm_spawn[^""]*""[^}]*\}").Take(listSpawns))
            Log("spawn " + string.Join(' ', System.Text.RegularExpressions.Regex.Matches(m.Value, @"""(origin|angles)""\s+""([^""]*)""")
                .Select(g => g.Groups[1].Value + "=" + g.Groups[2].Value)));

        if (ceilingScan is { } scan)
            FindLowCeilings(collision.Geometry, scan[0], scan[1], scan[2], scan[3], scan[4], Log);

        IT6PmoveWorld world = new T6StaticPmoveWorld(collision.Geometry);
        T6ZoneWeaponDefs? weaponDefs = null;
        uint weapon = 0;
        IDisposable? engineScope = null;
        if (luiHost is not null)
        {
            engineScope = luiHost.Enter();
            var registry = luiHost.Engine.Weapons;
            weaponDefs = new T6ZoneWeaponDefs(database.Memory, registry);
            registry.BG_ClearWeaponDef();
            uint ResolveFullName(byte[] n) => registry.BG_GetWeaponForName(n.AsSpan(0, Array.IndexOf(n, (byte)0)), null);
            registry.BG_GetWeaponForFullName("defaultweapon_mp", ResolveFullName);
            registry.BG_LoadWeaponTable("_mp", null, false);
            weapon = registry.BG_GetWeaponForFullName(weaponName!, ResolveFullName);
            Log($"weapon {weaponName}: index {weapon & 0xff}, {registry.bg_numWeapons} weapons registered");
            world = new T6WeaponPmoveWorld(world, weaponDefs);
        }
        var sim = new T6LocalPlayerSim(world);
        T6CollisionMap clip = sim.LoadClipMap(collision.ClipMapBlob);
        Log($"t6.clipmap: {clip.Clip.Brushes.Length} brushes, {clip.Clip.Partitions.Length} partitions");
        sim.Spawn(System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, 0f, 0f);
        if (weaponDefs is not null)
        {
            // The weapon hooks must now be the live ones: a gun with no ammo is not available (the permissive default is true).
            IT6PmoveHooks hooks = sim.Host;
            sim.Ps.WeaponData = weapon;
            sim.Ps.HeldWeapons[0] = new T6HeldWeapon { Weapon = weapon };
            sim.Ps.AmmoInClip[0] = 30;
            // The client's weapon selection (cg.weaponSelect) seeds from the playerState, so usercmd.weapon is the held gun.
            sim.InitialWeaponSnapshot();
            bool before = hooks.WeaponAmmoAvailable(sim.Ps);
            sim.Host.AttachWeapons(weaponDefs, new T6WeaponDvars());   // the registered defaults; a live provider is the game's
            bool after = hooks.WeaponAmmoAvailable(sim.Ps);
            Log($"weapon hooks: WeaponAmmoAvailable(no ammo) permissive={before} attached={after}");
            if (before == after)
                Log("FAIL: the weapon hooks did not change after AttachWeapons");
        }

        double dt = 1.0 / rate;
        int logged = -1;
        for (int step = 0; step < 1_000_000; ++step)
        {
            T6ProbeFrame frame = probe.Next(dt);
            if (probe.StepLog is { } stepLog)
                Log(stepLog);
            if (frame.Done)
                break;
            if (frame.Teleport is { } teleport)
                sim.Teleport(teleport);
            // Logged before the step, as the live probe does: the state the frame's command starts from.
            int slot = (int)(probe.Time * 20);
            if (slot != logged)
            {
                logged = slot;
                Log(sim.ProbeLine(probe.Time));
            }
            sim.Step(frame.Input, dt);
        }
        engineScope?.Dispose();
        if (transcript is not null)
            File.WriteAllLines(transcript, lines);
        return 0;
    }
}
