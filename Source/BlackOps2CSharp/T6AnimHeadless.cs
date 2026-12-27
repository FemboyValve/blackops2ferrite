using System.Globalization;
using System.Numerics;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>
/// Headless player animation selection check (no renderer, no Ferrite session): the retail client boot up to the MP startup zones
/// and BG_ClearWeaponDef (the registry that loads mp/playeranimtypes.txt), then the local player simulation
/// (<see cref="T6LocalPlayerSim"/>: usercmd builder + the shared retail pmove) over a level's static collision with the player
/// animation script attached (<see cref="T6AnimScriptFactory"/>). A probe script drives the player through idle (stand, crouch,
/// prone), walk, sprint and jump; every frame the legs / torso animation the pmove chose is logged by name and the phases are
/// asserted against the names the script resolves to (Docs/T6ModelAnimScope.md section 8.3).
///   BlackOps2CSharpTests anim &lt;install&gt; &lt;map&gt; [--log]
/// </summary>
public static class T6AnimHeadless
{
    const string WeaponName = "an94_mp";
    const int AnimNumberMask = ~0x400;   // BG_PlayAnim's toggle bit (ANIM_TOGGLEBIT)

    /// <summary>The probe script: stand idle, crouch, prone, back up and out, walk, strafe, sprint, jump, idle.</summary>
    const string Script = "hold 0.6 0 0; hold 0.4 0 0 crouch; hold 0.6 0 0; hold 0.4 0 0 prone; hold 1.0 0 0; hold 0.4 0 0 prone; " +
        "hold 0.6 0 0; hold 1.0 1 0; hold 1.0 0 1; hold 1.0 1 0 sprint; hold 0.2 0 0 jump; hold 1.2 0 0; hold 0.6 0 0";

    /// <summary>
    /// TEST DOUBLE: the weapon the movement code carries is index 0 (PM_GetMaxSpeed's weapon move speed scales are not ported
    /// for any other weapon yet, so a rifle-carrying player cannot walk), while the animation script must see the rifle's
    /// definition: index 0 reads as the given weapon here. Everything else is the registry's.
    /// </summary>
    sealed class WeaponZeroAs(IT6WeaponDefs inner, uint weapon) : IT6WeaponDefs
    {
        uint Map(uint weaponData) => (weaponData & 0xff) == 0 ? weapon : weaponData;
        public T6WeaponVariantDef? VariantOrNull(uint weaponData) => inner.VariantOrNull(Map(weaponData));
        public T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field) => inner.AttachmentOrNull(Map(weaponData), field);
        public T6WeaponAttachment DefaultAttachment => inner.DefaultAttachment;
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index) => inner.AttachmentUniqueOrNull(Map(weaponData), index);
        public int SharedAmmoCap(int index) => inner.SharedAmmoCap(index);
        public bool HasGunModel(uint weaponData, int index) => inner.HasGunModel(Map(weaponData), index);
        public string? XAnimName(uint weaponData, int slot) => inner.XAnimName(Map(weaponData), slot);
        public IT6AttachmentTable AttachmentTable => inner.AttachmentTable;
        public int LastParsedWeaponIndex => inner.LastParsedWeaponIndex;
        public int PlayerAnimTypeSniper => inner.PlayerAnimTypeSniper;
        public int PlayerAnimTypeSniperRearclip => inner.PlayerAnimTypeSniperRearclip;
    }

    public static int Run(string[] args)
    {
        bool log = args.Contains("--log");
        args = [.. args.Where(a => a != "--log")];
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: anim <install> <map> [--log]");
            return 2;
        }
        string install = args[0], map = args[1];
        int failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
            if (!ok)
                ++failures;
        }

        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        using var host = new LuiCodHost(ui, new LuiRenderRecordingSink());
        host.Print = text => { };
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        host.LoadedFraction = () => 1.0f;
        host.SetTime(1000);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        database.LoadLevelFastFiles(map);
        T6WorldExtractor.CollisionData collision = T6WorldExtractor.ExtractCollision(
            database.LevelZone ?? throw new InvalidOperationException($"no level zone for {map}"), map);

        using (host.Enter())
        {
            var registry = host.Engine.Weapons;
            var defs = new T6ZoneWeaponDefs(database.Memory, registry);
            registry.BG_ClearWeaponDef();
            // G_SetupWeaponDef's first step: the default weapon (index 1); the static pmove world knows no other.
            uint ResolveFullName(byte[] n) => registry.BG_GetWeaponForName(n.AsSpan(0, Array.IndexOf(n, (byte)0)), null);
            registry.BG_GetWeaponForFullName("defaultweapon_mp", ResolveFullName);
            // The player's weapon: a registered rifle, so the anim type is the one a rifleman has (the default stub's is "hold").
            uint weapon = registry.BG_GetWeaponForFullName(WeaponName, ResolveFullName);
            Check(weapon != 0, $"{WeaponName} registers (BG_GetWeaponForFullName)");
            T6AnimScriptData data = T6AnimScriptFactory.Data(database, registry);
            Console.WriteLine($"anim script: {data.Animations.Count} animations, {data.ItemCount} items; weapon 0 playerAnimType {defs.Def(0).playerAnimType} ({registry.g_playerAnimTypeNames[defs.Def(0).playerAnimType]})");

            var sim = new T6LocalPlayerSim(new T6StaticPmoveWorld(collision.Geometry));
            Console.WriteLine($"player weapon {WeaponName}: playerAnimType {defs.Def(weapon).playerAnimType} ({registry.g_playerAnimTypeNames[defs.Def(weapon).playerAnimType]})");
            sim.LoadClipMap(collision.ClipMapBlob);
            Check(T6AnimScriptFactory.Attach(sim.Host, database, registry, new WeaponZeroAs(defs, weapon)) && sim.Host.AnimScripts is T6AnimScriptHost, "the factory attaches the anim script host");

            string entities = System.Text.Encoding.Latin1.GetString(T6ServerGame.ReadMapEntityString(database, database.LevelZone!));
            var spawn = System.Text.RegularExpressions.Regex.Match(entities, @"\{[^}]*""classname""\s+""mp_tdm_spawn[^""]*""[^}]*\}");
            var origin = System.Text.RegularExpressions.Regex.Match(spawn.Value, @"""origin""\s+""([^""]*)""").Groups[1].Value
                .Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            sim.Spawn(new Vector3(origin[0], origin[1], origin[2] + 8f), Vector3.Zero, 0f, 0f);

            Environment.SetEnvironmentVariable("T6_MOVE_PROBE", "1");
            Environment.SetEnvironmentVariable("T6_MOVE_PROBE_SCRIPT", Script);
            T6MoveProbe probe = T6MoveProbe.FromEnvironment() ?? throw new InvalidOperationException("no probe");
            const double dt = 1.0 / 64.0;
            string Name(int anim) => (anim & AnimNumberMask) == 0 ? "-" : data.Animations[anim & AnimNumberMask].Name;   // 0 = none / "no torso animation"
            var seen = new List<(double Time, string Legs, string Torso, string Stance, bool Ground)>();
            string? last = null;
            for (int step = 0; step < 100_000; ++step)
            {
                T6ProbeFrame frame = probe.Next(dt);
                if (frame.Done)
                    break;
                if (frame.Teleport is { } teleport)
                    sim.Teleport(teleport);
                sim.Step(frame.Input, dt);
                var ps = sim.Ps;
                string legs = Name(ps.LegsAnim), torso = Name(ps.TorsoAnim);
                string stance = (ps.EFlags & T6EFlags.ProneStance) != 0 ? "prone" : (ps.EFlags & T6EFlags.Crouching) != 0 ? "crouch" : "stand";
                string line = $"{legs} / {torso}";
                if (line != last || log)
                    Console.WriteLine($"t={probe.Time:F3} cmdtime={ps.CommandTime} {stance} ground={ps.GroundEntityNum:x} vel={ps.Velocity.Length():F0} legs={legs}({ps.LegsAnimDuration}ms) torso={torso}({ps.TorsoAnimDuration}ms)");
                last = line;
                seen.Add((probe.Time, legs, torso, stance, ps.GroundEntityNum == 0x3fe));
            }

            Check(seen.Count > 0, $"{seen.Count} frames simulated");
            Check(seen.Any(s => s.Legs != "-"), "the pmove chose a legs animation");
            Check(seen.Select(s => s.Legs).Distinct().Count() >= 6, $"{seen.Select(s => s.Legs).Distinct().Count()} distinct legs animations over the script");
            // The idle animations of an anim type "default" rifleman, as the script's first valid items select them (section 8.1).
            foreach (var (stance, expected) in new[] { ("stand", "pb_stand_alert"), ("crouch", "pb_crouch_alert"), ("prone", "pb_prone_aim") })
                Check(seen.Any(s => s.Stance == stance && s.Ground && s.Legs == expected), $"an idle {stance} frame selects {expected}");
            // Stance changes play the transition animations (BG_AnimScriptEvent from PM_CheckDuck / BG_CheckProne).
            foreach (string transition in new[] { "pb_prone2stand" })
                Check(seen.Any(s => s.Legs == transition), $"the prone to stand event selects {transition}");
            // The landing (PM_CrashLand's ANIM_ET_LAND event) plays a *_land animation.
            Check(seen.Any(s => s.Legs.EndsWith("_land", StringComparison.Ordinal)), "a landing selects a *_land animation");
            // Not asserted yet: walk / strafe / sprint selection. PM_ApplyMovementAnimations / PM_ApplyLegAnimations are not
            // ported in the pmove (T6Footsteps), so no movement animation is chosen while moving (ledger A-5).
        }
        Console.WriteLine(failures == 0 ? "anim check passed" : $"{failures} failures");
        return failures == 0 ? 0 : 1;
    }
}
