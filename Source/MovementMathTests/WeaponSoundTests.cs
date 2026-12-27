using System.Numerics;
using T6.Game;

// The cgame weapon sounds (Client/T6ClientWeaponSounds.cs): BG_GetOverriddenSound, CG_SndWeaponFire's alias choice,
// CG_WeaponFireSingle's routing, CG_SndPingAutoSim / CG_SndUpdateAutoSim, CG_UpdateLoopingFireSounds and the minigun
// spin sounds, over in-memory weapon definitions and a recording sound sink.
static class WeaponSoundTests
{
    sealed class Sink : T6ClientWeaponSounds.ISoundSink
    {
        internal readonly List<(string Kind, uint Alias, int Entity, Vector3 Origin, float Value)> Calls = [];
        int next = 1;
        public int Play(uint alias, int entity, Vector3 origin, int fadeMs) { Calls.Add(("play", alias, entity, origin, fadeMs)); return next++; }
        public void StopAlias(int entity, uint alias) => Calls.Add(("stop", alias, entity, default, 0));
        public void SetPlaybackPitch(int playbackId, float pitch) => Calls.Add(("pitch", 0, playbackId, default, pitch));
        public void EndLoopFrame() => Calls.Add(("frame", 0, 0, default, 0));
        internal IEnumerable<uint> Played => Calls.Where(c => c.Kind == "play").Select(c => c.Alias);
    }

    // Weapons: 1 full-auto rifle (fire time 100 ms), 2 burst-3 rifle with a fire-start sound, 3 single-shot pistol,
    // 4 a minigun. Attachment field 23 is the silencer, 5 another attachment; uniques 0 (base), 5, 23 (silencer).
    sealed class Defs : IT6WeaponDefs
    {
        readonly Dictionary<uint, T6WeaponVariantDef> variants = [];
        internal readonly T6WeaponAttachmentUnique Base = new() { Address = 0x100, soundOverrides = 1 << T6WeaponSoundOverride.Fire | 1 << T6WeaponSoundOverride.FirePlayer | 1 << T6WeaponSoundOverride.FireStartPlayer };
        internal readonly T6WeaponAttachmentUnique Grip = new() { Address = 0x200, soundOverrides = 1 << T6WeaponSoundOverride.Fire, fireSound = "wpn_grip_npc" };
        internal readonly T6WeaponAttachmentUnique Silencer = new()
        {
            Address = 0x300, soundOverrides = 1 << T6WeaponSoundOverride.Fire | 1 << T6WeaponSoundOverride.FirePlayer | 1 << T6WeaponSoundOverride.FireStartPlayer,
            fireSound = "wpn_sup_npc", fireSoundPlayer = "wpn_sup_plr", fireStartSoundPlayer = "wpn_sup_start_plr",
        };
        internal bool IgnoreAttachments;

        internal Defs()
        {
            Add(1, T6FireType.WEAPON_FIRETYPE_FULLAUTO, 100);
            Add(2, T6FireType.WEAPON_FIRETYPE_BURSTFIRE3, 80, fireStart: "wpn_burst_start_npc");
            Add(3, T6FireType.WEAPON_FIRETYPE_SINGLESHOT, 200);
            Add(4, T6FireType.WEAPON_FIRETYPE_MINIGUN, 50);
            variants[4].WeapDef!.iSpinUpTime = 500;
            variants[4].WeapDef!.iSpinDownTime = 1000;
            variants[4].WeapDef!.applySpinPitch = true;
        }

        void Add(uint index, int fireType, int fireTime, string? fireStart = null) => variants[index] = new T6WeaponVariantDef
        {
            WeapDef = new T6WeaponDef
            {
                fireType = fireType, iFireTime = fireTime, weapType = T6WeapType.WEAPTYPE_BULLET,
                fireSound = $"wpn_{index}_npc", fireSoundPlayer = $"wpn_{index}_plr",
                fireLastSound = $"wpn_{index}_last_npc", fireLastSoundPlayer = $"wpn_{index}_last_plr",
                fireKillcamSound = $"wpn_{index}_kc_npc", fireKillcamSoundPlayer = index == 3 ? null : $"wpn_{index}_kc_plr",
                fireStartSound = fireStart, fireStartSoundPlayer = $"wpn_{index}_start_plr",
                fireLoopSound = $"wpn_{index}_loop_npc", fireLoopSoundPlayer = $"wpn_{index}_loop_plr",
                fireLoopEndSound = $"wpn_{index}_loopend_npc", fireLoopEndSoundPlayer = $"wpn_{index}_loopend_plr",
                shellCasing = $"wpn_{index}_shell", shellCasingPlayer = $"wpn_{index}_shell_plr",
                spinLoopSound = $"wpn_{index}_spin_npc", spinLoopSoundPlayer = $"wpn_{index}_spin_plr",
                startSpinSound = $"wpn_{index}_spinup_npc", startSpinSoundPlayer = $"wpn_{index}_spinup_plr",
                stopSpinSound = $"wpn_{index}_spindown_npc", stopSpinSoundPlayer = $"wpn_{index}_spindown_plr",
            },
        };

        public T6WeaponVariantDef? VariantOrNull(uint weaponData)
        {
            if (!variants.TryGetValue(weaponData & 0xff, out var v)) return null;
            v.bIgnoreAttachments = IgnoreAttachments;
            return v;
        }
        public T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field) =>
            field is 0 or 5 or 23 ? new T6WeaponAttachment { fFireTimeScale = 1f, attachmentType = (int)field } : null;
        public T6WeaponAttachment DefaultAttachment => new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index) => index switch { 0 => Base, 5 => Grip, 23 => Silencer, _ => null };
        public int SharedAmmoCap(int index) => 0;
        public bool HasGunModel(uint weaponData, int index) => false;
        public string? XAnimName(uint weaponData, int slot) => null;
        public IT6AttachmentTable AttachmentTable => throw new NotSupportedException();
        public int LastParsedWeaponIndex => 4;
        public int PlayerAnimTypeSniper => -1;
        public int PlayerAnimTypeSniperRearclip => -1;
    }

    static uint H(string name) => T6WeaponSoundOverride.Hash(name);

    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"WeaponSoundTests: {label}");
        }

        var defs = new Defs();
        const uint Silenced = 1 | 23u << 8, Gripped = 1 | 5u << 8, GripSilenced = 1 | 5u << 8 | 23u << 14;

        // ---- BG_GetOverriddenSound (00876490) ----
        Check("no attachments: the default name",
            T6WeaponSoundOverride.GetOverriddenSound(defs, 1, T6WeaponSoundOverride.Fire, "wpn_1_npc") == H("wpn_1_npc"));
        Check("the silencer unique (attachmentUniques[0x17]) overrides first",
            T6WeaponSoundOverride.GetOverriddenSound(defs, GripSilenced, T6WeaponSoundOverride.Fire, "wpn_1_npc") == H("wpn_sup_npc"));
        Check("another attachment's unique overrides when it flags the sound",
            T6WeaponSoundOverride.GetOverriddenSound(defs, Gripped, T6WeaponSoundOverride.Fire, "wpn_1_npc") == H("wpn_grip_npc"));
        Check("an override the base unique does not flag keeps the default",
            T6WeaponSoundOverride.GetOverriddenSound(defs, Silenced, T6WeaponSoundOverride.FireLast, "wpn_1_last_npc") == H("wpn_1_last_npc"));
        Check("a flagged override no attachment unique carries keeps the default",
            T6WeaponSoundOverride.GetOverriddenSound(defs, Gripped, T6WeaponSoundOverride.FirePlayer, "wpn_1_plr") == H("wpn_1_plr"));
        defs.IgnoreAttachments = true;
        Check("bIgnoreAttachments: the default",
            T6WeaponSoundOverride.GetOverriddenSound(defs, Silenced, T6WeaponSoundOverride.Fire, "wpn_1_npc") == H("wpn_1_npc"));
        defs.IgnoreAttachments = false;
        Check("BG_FireSoundStart(player) takes the overridden fireStartSoundPlayer",
            T6WeaponSoundOverride.FireSoundStart(defs, Silenced, true) == H("wpn_sup_start_plr"));
        Check("BG_FireSoundStart(npc) uses fireStartSound (null: 0)", T6WeaponSoundOverride.FireSoundStart(defs, 1, false) == 0);
        Check("BG_FireFinalKillcamSound: fireKillcamSound", T6WeaponSoundOverride.FireFinalKillcamSound(defs, 1) == H("wpn_1_kc_npc"));

        // ---- CG_SndWeaponFire's aliases (004c2430) ----
        T6ClientWeaponSounds.Shot Shot(int entity, uint weapon, bool local, bool last = false, bool first = false) =>
            new(entity, weapon, Vector3.Zero, Vector3.Zero, "tag_flash", 0, local, local, false, last, false, false, false, first);
        var remote = T6ClientWeaponSounds.FireAliases(defs, Shot(3, Silenced, false), 0x3ff, 0);
        Check("remote shot: the overridden fireSound", remote.Fire == H("wpn_sup_npc") && remote.Start == 0);
        var local = T6ClientWeaponSounds.FireAliases(defs, Shot(0, Silenced, true), 0x3ff, 0);
        Check("local shot: the overridden fireSoundPlayer", local.Fire == H("wpn_sup_plr"));
        Check("the view-locked entity counts as the player",
            T6ClientWeaponSounds.FireAliases(defs, Shot(40, 1, false), 40, 0).Fire == H("wpn_1_plr"));
        Check("the last shot's alias is taken raw, without the silencer override",
            T6ClientWeaponSounds.FireAliases(defs, Shot(3, Silenced, false, last: true), 0x3ff, 0).Fire == H("wpn_1_last_npc") &&
            T6ClientWeaponSounds.FireAliases(defs, Shot(0, Silenced, true, last: true), 0x3ff, 0).Fire == H("wpn_1_last_plr"));
        Check("final killcam (matchUIVisibilityFlags & 3): fireKillcamSound",
            T6ClientWeaponSounds.FireAliases(defs, Shot(3, 1, false), 0x3ff, 2).Fire == H("wpn_1_kc_npc") &&
            T6ClientWeaponSounds.FireAliases(defs, Shot(0, 1, true), 0x3ff, 1).Fire == H("wpn_1_kc_plr"));
        Check("final killcam without fireKillcamSoundPlayer falls back to fireSoundPlayer",
            T6ClientWeaponSounds.FireAliases(defs, Shot(0, 3, true), 0x3ff, 1).Fire == H("wpn_3_plr"));
        Check("first shot of a burst: remote fireStartSound raw, local the overridden fireStartSoundPlayer",
            T6ClientWeaponSounds.FireAliases(defs, Shot(3, 2, false, first: true), 0x3ff, 0).Start == H("wpn_burst_start_npc") &&
            T6ClientWeaponSounds.FireAliases(defs, Shot(0, Silenced, true, first: true), 0x3ff, 0).Start == H("wpn_sup_start_plr"));

        // ---- CG_WeaponFireSingle (004c3060) routing and the autosim (004c28c0 / 004c2ae0) ----
        var sink = new Sink();
        var entities = new Dictionary<int, T6ClientWeaponSounds.Entity>();
        T6ClientWeaponSounds.Entity Player(int number, uint weapon, bool firing, Vector3 origin = default) =>
            new(number, 1, 1, firing ? 0x40u : 0u, 0, weapon, 0, number, origin, 0, 0, 0, 0, true);
        var sounds = new T6ClientWeaponSounds(defs, sink)
        {
            EntityState = n => entities.TryGetValue(n, out var e) ? e : null,
            BoolDvar = _ => null, FloatDvar = _ => null,
        };
        sounds.Cg.ClientNum = 0;
        sounds.Cg.NextSnapClientNum = 0;
        sounds.Cg.NextSnapOtherFlags = 6;
        entities[0] = Player(0, 1, true);
        entities[3] = Player(3, 1, true, new(100, 0, 0));
        sounds.WeaponFireSingle(sounds.SndEntHandle(0), 1, true, true, false, false, Vector3.Zero, Vector3.Zero, "tag_flash", false, false, false);
        Check("the local player's automatic shot plays at once (fire + shell casing)",
            sink.Played.SequenceEqual([H("wpn_1_plr"), H("wpn_1_shell_plr_default")]) && sounds.ActiveAutoSims == 0);
        sink.Calls.Clear();
        int shooter = sounds.SndEntHandle(3);
        sounds.WeaponFireSingle(shooter, 1, false, false, false, false, new(100, 0, 0), Vector3.Zero, "tag_flash", false, false, false);
        Check("a remote automatic shot starts a simulation, nothing plays yet", !sink.Played.Any() && sounds.ActiveAutoSims == 1);
        sounds.Cg.Time = 1000;
        sounds.SndUpdateAutoSim();   // CG_SndUpdateAutoSim's static oldTime starts at 0: dt 1000
        Check("the first update after a long gap drops the simulation (lastPing >= 0xc9)", sounds.ActiveAutoSims == 0);
        sounds.WeaponFireSingle(shooter, 1, false, false, false, false, new(100, 0, 0), Vector3.Zero, "tag_flash", false, false, false);
        sounds.Cg.Time = 1016; sounds.SndUpdateAutoSim();
        Check("a new simulation shoots on its first update (isNew), played the next update", !sink.Played.Any() && sounds.PendingAutoSimShots == 1);
        sounds.Cg.Time = 1032; sounds.SndUpdateAutoSim();
        Check("the pending shot plays one update later", sink.Played.Count(a => a == H("wpn_1_npc")) == 1);
        for (int t = 1048; t <= 1180; t += 16)
        {
            if ((t - 1000) % 48 == 0) sounds.WeaponFireSingle(shooter, 1, false, false, false, false, new(100, 0, 0), Vector3.Zero, "tag_flash", false, false, false);
            sounds.Cg.Time = t; sounds.SndUpdateAutoSim();
        }
        int shots = sink.Played.Count(a => a == H("wpn_1_npc"));
        Check($"the simulation fires every fireTime while pinged ({shots} shots by 1180 ms)", shots == 2);
        entities[3] = Player(3, 1, false, new(100, 0, 0));
        sounds.Cg.Time = 1196; sounds.SndUpdateAutoSim();
        Check("a player who stopped firing (eFlags 0x40 clear) ends the simulation", sounds.ActiveAutoSims == 0);
        sink.Calls.Clear();
        entities[3] = Player(3, 2, true, new(100, 0, 0));
        sounds.WeaponFireSingle(shooter, 2, false, false, false, false, new(100, 0, 0), Vector3.Zero, "tag_flash", false, false, true);
        Check("a remote burst weapon with a fireStartSound plays at once with its start alias",
            sink.Played.Take(2).SequenceEqual([H("wpn_2_npc"), H("wpn_burst_start_npc")]) && sounds.ActiveAutoSims == 0);
        sink.Calls.Clear();
        sounds.WeaponFireSingle(shooter, 3, false, false, false, false, new(100, 0, 0), Vector3.Zero, "tag_flash", false, false, false);
        Check("a single-shot weapon is never simulated", sink.Played.First() == H("wpn_3_npc") && sounds.ActiveAutoSims == 0);

        // ---- CG_UpdateLoopingFireSounds (0049ed80) ----
        sounds.Reset();
        sink.Calls.Clear();
        entities[0] = Player(0, 1, true, new(5, 5, 5));
        sounds.Frame([entities[0]], []);
        Check("firing starts: fireStartSoundPlayer at the world origin, then the loop at the player",
            sink.Calls[0] is ("play", var a0, 0, var o0, _) && a0 == H("wpn_1_start_plr") && o0 == Vector3.Zero &&
            sink.Calls[1] is ("play", var a1, 0, var o1, _) && a1 == H("wpn_1_loop_plr") && o1 == new Vector3(5, 5, 5) &&
            sink.Calls[^1].Kind == "frame" && sounds.WasFiring(0, 0));
        sink.Calls.Clear();
        sounds.Frame([entities[0]], []);
        Check("while firing only the loop is continued", sink.Played.SequenceEqual([H("wpn_1_loop_plr")]));
        sink.Calls.Clear();
        entities[0] = Player(0, 1, false, new(5, 5, 5));
        sounds.Frame([entities[0]], []);
        Check("stopping plays the loop end once", sink.Played.SequenceEqual([H("wpn_1_loopend_plr")]) && !sounds.WasFiring(0, 0));
        sink.Calls.Clear();
        sounds.Frame([entities[0]], []);
        Check("idle: nothing", !sink.Played.Any());
        sink.Calls.Clear();
        entities[3] = Player(3, 1, true, new(1, 2, 3));
        sounds.Frame([entities[3]], []);
        Check("another player's loop takes the third-person aliases",
            sink.Played.SequenceEqual([H("wpn_1_loop_npc")]));

        // ---- CG_UpdateMinigunSpin (004baeb0) / CG_UpdateMinigunSounds (004ba950) ----
        sounds.Reset();
        sink.Calls.Clear();
        sounds.Cg.FrameTime = 50;
        entities[0] = Player(0, 4, true);
        sounds.Frame([entities[0]], []);
        var (spin, last) = sounds.SpinLerp(0);
        Check("the spin lerp rises by frametime / iSpinUpTime", MathF.Abs(spin - 0.1f) < 1e-6f && last == 0f);
        Check("spinning up from rest plays startSpinSoundPlayer; no loop below snd_minigun_loop_start",
            sink.Played.SequenceEqual([H("wpn_4_spinup_plr")]));
        sink.Calls.Clear();
        sounds.Frame([entities[0]], []);
        Check("past the loop start the spin loop plays with its pitch",
            sink.Calls[0] is ("play", var sp, 0, _, _) && sp == H("wpn_4_spin_plr") &&
            sink.Calls[1] is ("pitch", _, _, _, var pitch) && MathF.Abs(pitch - (0.2f * (1.0f - 0.69f) + 0.69f)) < 1e-6f);
        for (int i = 0; i < 10; ++i) sounds.Frame([entities[0]], []);
        Check("at full spin while firing: the fire loop and wasFiring", sounds.WasFiring(0, 0) && sounds.SpinLerp(0).Spin == 1f &&
            sink.Played.Contains(H("wpn_4_loop_plr")));
        sink.Calls.Clear();
        entities[0] = Player(0, 4, false);
        sounds.Frame([entities[0]], []);
        Check("spinning down from full: stopSpinSound and the fire loop end, the start sound stopped",
            sink.Played.Contains(H("wpn_4_spindown_plr")) && sink.Played.Contains(H("wpn_4_loopend_plr")) &&
            sink.Calls.Any(c => c.Kind == "stop" && c.Alias == T6WeaponSoundOverride.FireSoundStart(defs, 4, true)) && !sounds.WasFiring(0, 0));

        // ---- CG_FlameSourceUpdate (0049e8f0) ----
        sink.Calls.Clear();
        var flame = new T6ClientWeaponSounds.FlameSource { EntityNum = 7, Origin = new(1, 0, 0) };
        var table = new T6ClientWeaponSounds.FlameSounds("flame_off_lp", "flame_ignite", "flame_on_lp", "flame_cool");
        sounds.FlameSourceSound(flame, true, 100, table, null, Vector3.Zero);
        Check("turning on stops the cooldown, ignites at the source, loops on at the flame point with 350 ms",
            sink.Calls[0] is ("stop", var c0, 7, _, _) && c0 == H("flame_cool") &&
            sink.Calls[1] is ("play", var c1, 7, _, _) && c1 == H("flame_ignite") &&
            sink.Calls[2] is ("play", var c2, 7, _, 350f) && c2 == H("flame_on_lp"));
        sink.Calls.Clear();
        sounds.FlameSourceSound(flame, false, 116, table, null, Vector3.Zero);
        Check("turning off stops the ignition, plays the cooldown and the off loop",
            sink.Calls.Select(c => (c.Kind, c.Alias)).SequenceEqual([("stop", H("flame_ignite")), ("play", H("flame_cool")), ("play", H("flame_off_lp"))]));

        Console.WriteLine($"Weapon sounds: PASS ({checks} checks).");
    }
}
