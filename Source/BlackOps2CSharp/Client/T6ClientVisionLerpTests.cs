using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientVisionLerpTests
{
    // The vision set machine (T6ClientVisionSetMachine.cs): the retail differential of the lerp arithmetic and the
    // mode transitions (Tests/ViewOracle/client_vision_lerp_oracle.py, the unchanged client routines in unicorn), then
    // the parts no oracle covers: the fixed names, the configstring handlers, the mode a view selects, the refdef
    // values and the three script builtins.
    [HudSuite("client-vision-lerp")]
    static void Lerp(T6HudRig rig)
    {
        Oracle(rig);
        Machine(rig);
        Builtins(rig);
    }

    // record(seed) of the oracle script.
    static byte[] Record(long seed)
    {
        byte[] data = new byte[T6ClientVisionSets.RecordSize];
        foreach (var field in T6ClientVisionSets.Fields)
        {
            int count = field.Type switch { 2 => 3, 3 => 4, _ => 1 };
            for (int component = 0; component < count; ++component)
            {
                int at = field.Offset + component * 4;
                uint h = unchecked((uint)((ulong)seed * 2654435761UL + (ulong)at * 40503UL));
                if (field.Type == 0) data[at] = (byte)(h >> 9 & 1);
                else if (field.Type == 4) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), h);
                else BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), ((int)((h >> 7) % 4001) - 2000) / 16.0f);
            }
        }
        return data;
    }

    static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    static float F(JsonElement bits) => BitConverter.UInt32BitsToSingle(bits.GetUInt32());

    static void Oracle(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null && fixture == null; directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_vision_lerp.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_vision_lerp.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { fixture = candidate; break; }
            }
        rig.Check(fixture != null, "the client vision lerp fixture (Tests/ViewOracle/Data/client_vision_lerp.json) is present");
        if (fixture == null) return;
        using var document = JsonDocument.Parse(File.ReadAllBytes(fixture));
        var root = document.RootElement;
        rig.Check(root.GetProperty("hooks").GetArrayLength() == 0 && root.GetProperty("patches").GetArrayLength() == 0,
            "the fixture ran the unchanged client routines");

        int bad = 0, count = 0;
        foreach (var row in root.GetProperty("lerpFloat").EnumerateArray())
        {
            float actual = T6ClientVisionSets.LerpFloat(F(row[1]), F(row[2]), F(row[3]), row[0].GetInt32());
            if (BitConverter.SingleToUInt32Bits(actual) != row[4].GetUInt32()) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 1000, $"LerpFloat (t6mp 007d8a10) matches the client bit for bit in {count} cases ({bad} differ)");

        bad = count = 0;
        foreach (var row in root.GetProperty("custom").EnumerateArray())
        {
            var seeds = row.GetProperty("seeds");
            byte[] result = Record(seeds[2].GetInt64());
            T6ClientVisionSets.LerpFields(F(row.GetProperty("fraction")), Record(seeds[0].GetInt64()), Record(seeds[1].GetInt64()),
                row.GetProperty("style").GetInt32(), result);
            if (Convert.ToHexString(result).ToLowerInvariant() != row.GetProperty("result").GetString()) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 50, $"UpdateVarsLerpCustom (t6mp 007d8be0) matches the client in {count} records ({bad} differ)");

        bad = count = 0;
        foreach (var row in root.GetProperty("lerp").EnumerateArray())
        {
            var seeds = row.GetProperty("seeds");
            var owner = new T6ClientVisionSets(_ => null);
            var cg = new LuiCodCgame();
            owner.SeedMode(cg, T6ClientVisionSets.ModeServer, Record(seeds[2].GetInt64()), Record(seeds[0].GetInt64()),
                Record(seeds[1].GetInt64()), new() { TimeStart = row.GetProperty("start").GetInt32(),
                    TimeDuration = row.GetProperty("duration").GetInt32(), Style = row.GetProperty("style").GetInt32() });
            owner.UpdateVarsLerp(cg, T6ClientVisionSets.ModeServer, row.GetProperty("time").GetInt32());
            if (Convert.ToHexString(owner.Current(cg, T6ClientVisionSets.ModeServer)).ToLowerInvariant() != row.GetProperty("result").GetString() ||
                !SameLerp(owner.Lerp(cg, T6ClientVisionSets.ModeServer), row.GetProperty("lerpAfter"))) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 60, $"UpdateVarsLerp (t6mp 007d90f0) matches the client in {count} timed lerps ({bad} differ)");

        bad = count = 0;
        foreach (var row in root.GetProperty("startLerp").EnumerateArray())
        {
            var (owner, cg) = Seeded();
            int mode = row.GetProperty("mode").GetInt32(), index = row.GetProperty("index").GetInt32();
            cg.time = row.GetProperty("time").GetInt32();
            owner.SeedMode(cg, mode, Record(2000 + index), Record(3000 + index), Record(4000 + index),
                new() { TimeStart = 7, TimeDuration = 9, LerpFraction = 0.75f, Style = row.GetProperty("styleBefore").GetInt32() });
            bool result = owner.StartLerpTo(cg, mode, row.GetProperty("style").GetInt32(), row.GetProperty("name").GetString()!,
                row.GetProperty("duration").GetInt32());
            if (result != (row.GetProperty("result").GetInt32() != 0) || !SameMode(owner, cg, mode, row.GetProperty("after"))) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 30, $"CG_VisionSetStartLerp_To (t6mp 00592180) matches the client in {count} transitions ({bad} differ)");

        bad = count = 0;
        foreach (var row in root.GetProperty("lerpTo").EnumerateArray())
        {
            var (owner, cg) = Seeded();
            int mode = row.GetProperty("mode").GetInt32(), index = row.GetProperty("index").GetInt32();
            owner.SeedMode(cg, mode, Record(2000 + index), Record(3000 + index), Record(4000 + index),
                new() { TimeStart = 7, TimeDuration = 9, LerpFraction = 0.75f, Style = T6ClientVisionSets.StyleToSmooth });
            bool result = owner.LerpTo(cg, mode, row.GetProperty("to").GetString()!, row.GetProperty("fromName").GetString()!,
                F(row.GetProperty("fraction")));
            if (result != (row.GetProperty("result").GetInt32() != 0) || !SameMode(owner, cg, mode, row.GetProperty("after"))) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 20, $"CG_VisionSetLerp_To (t6mp 006bb7e0) matches the client in {count} transitions ({bad} differ)");

        bad = count = 0;
        foreach (var row in root.GetProperty("update").EnumerateArray())
        {
            var (owner, cg) = Seeded();
            int index = row.GetProperty("index").GetInt32();
            cg.time = row.GetProperty("time").GetInt32();
            cg.visionNameNaked = row.GetProperty("naked").GetString()!;
            owner.SeedFlare(row.GetProperty("flare").GetString()!, F(row.GetProperty("last")));
            int mode = 0;
            foreach (var data in row.GetProperty("lerp").EnumerateArray())
            {
                owner.SeedMode(cg, mode, Record(index * 100 + mode), Record(index * 100 + 10 + mode), Record(index * 100 + 20 + mode),
                    new() { TimeStart = data[0].GetInt32(), TimeDuration = data[1].GetInt32(), LerpFraction = F(data[2]), Style = data[3].GetInt32() });
                ++mode;
            }
            owner.Update(cg, new(row.GetProperty("perk").GetBoolean(), F(row.GetProperty("ratio")), F(row.GetProperty("increase")),
                F(row.GetProperty("decrease"))));
            bool same = cg.visionNameNaked == row.GetProperty("nakedAfter").GetString() &&
                BitConverter.SingleToUInt32Bits(owner.FlareRatioLastFrame) == row.GetProperty("lastAfter").GetUInt32();
            mode = 0;
            foreach (var after in row.GetProperty("after").EnumerateArray()) same &= SameMode(owner, cg, mode++, after);
            if (!same) ++bad;
            ++count;
        }
        rig.Check(bad == 0 && count >= 40, $"CG_VisionSetsUpdate (t6mp 0044dc10) matches the client in {count} frames of eight modes ({bad} differ)");

        static (T6ClientVisionSets, LuiCodCgame) Seeded()
        {
            var owner = new T6ClientVisionSets(_ => null);
            string[] cached = ["default", "flare", "alpha", "beta"];
            for (int slot = 0; slot < cached.Length; ++slot) owner.SeedPreloaded(slot, cached[slot], Record(1000 + slot));
            return (owner, new LuiCodCgame());
        }

        static bool SameLerp(T6ClientVisionSets.LerpData actual, JsonElement expected) =>
            actual.TimeStart == expected[0].GetInt32() && actual.TimeDuration == expected[1].GetInt32() &&
            BitConverter.SingleToUInt32Bits(actual.LerpFraction) == expected[2].GetUInt32() && actual.Style == expected[3].GetInt32();

        static bool SameMode(T6ClientVisionSets owner, LuiCodCgame cg, int mode, JsonElement expected) =>
            Sha(owner.Current(cg, mode)) == expected.GetProperty("current").GetString() &&
            Sha(owner.From(mode)) == expected.GetProperty("fromRecord").GetString() &&
            Sha(owner.To(mode)) == expected.GetProperty("to").GetString() &&
            SameLerp(owner.Lerp(cg, mode), expected.GetProperty("lerp"));
    }

    static void Machine(T6HudRig rig)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in new[] { "default", "infrared", "tvguided_mp", "camera_spike_mp", "flare", "mp_night", "laststand", "server_set" })
            files[$"vision/{name}.vision"] = Encoding.Latin1.GetBytes(
                $"r_filmEnable 1\nvc_LIB \"{name.Length} 2 3 4\"\nvc_FBM \"5 6 7 {name.Length}\"\nr_filmLut 3\nr_reviveFX_enable 1\n" +
                "r_reviveFX_edgeColorTemp 0.5\nr_reviveFX_edgeScale \"5 6 7\"\nr_reviveFX_edgeAmount 0.75\n" +
                $"r_primaryLightUseTweaks {(name == "laststand" ? 1 : 0)}\nr_primaryLightTweakDiffuseStrength 1.5\n" +
                "r_primaryLightTweakSpecularStrength 2.5\nr_postEmissiveBrightening 2\n");
        int loads = 0;
        var owner = new T6ClientVisionSets(path => { ++loads; return files.GetValueOrDefault(path); });
        var cg = new LuiCodCgame { time = 500 };
        const int None = T6ClientVisionSets.StyleNone, Smooth = T6ClientVisionSets.StyleToSmooth;

        owner.InitVisionSets();
        rig.Check(owner.InfraredName == "infrared" && owner.TvguidedName == "tvguided_mp" && owner.ExtraCamName == "camera_spike_mp" &&
            owner.FlareName == "flare", "CG_InitVisionSets names the infrared, tvguided, extra camera and flare sets");
        rig.Check(owner.Style(cg, T6ClientVisionSets.ModeInfrared) == None && owner.Style(cg, T6ClientVisionSets.ModeTvguided) == None &&
            owner.Style(cg, T6ClientVisionSets.ModeExtraCam) == None && owner.Style(cg, T6ClientVisionSets.ModeFlare) == None &&
            owner.Style(cg, T6ClientVisionSets.ModeNaked) == 0 && owner.Style(cg, T6ClientVisionSets.ModeNight) == 0,
            "each loaded fixed set is VISIONSETLERP_NONE; the naked, server, night and last stand modes stay undefined");
        rig.CheckEqual(loads, 4, "the four fixed sets each load once");

        // Configstrings: "<name> <ms>". An undefined mode loads at once whatever the duration.
        owner.ConfigStringNaked(cg, "default 2000"u8);
        rig.Check(cg.visionNameNaked == "default" && cg.visionNakedLerpStyle == None && cg.visionSetCurrent[0] == 1,
            "configstring 0x424 names the naked set; a mode without a record loads it immediately");
        owner.ConfigStringNaked(cg, "mp_night 2000"u8);
        var lerp = owner.Lerp(cg, T6ClientVisionSets.ModeNaked);
        rig.Check(cg.visionNameNaked == "mp_night" && lerp.Style == Smooth && lerp.TimeStart == 500 && lerp.TimeDuration == 2000 &&
            lerp.LerpFraction == 0f, "a second naked configstring starts a smooth lerp at cg.time over its duration");
        rig.Check(BinaryPrimitives.ReadSingleLittleEndian(owner.From(0)[4..]) == 7f &&
            BinaryPrimitives.ReadSingleLittleEndian(owner.To(0)[4..]) == 8f, "the lerp runs from the current record to the new set");
        owner.ConfigStringNight(cg, "mp_night 0"u8);
        owner.ConfigStringLastStand(cg, "laststand"u8);
        rig.Check(owner.NightName == "mp_night" && owner.Style(cg, T6ClientVisionSets.ModeNight) == None &&
            owner.LastStandName == "laststand" && owner.Style(cg, T6ClientVisionSets.ModeLastStand) == None,
            "configstrings 0x425 and 0xaf2 name and load the night and last stand sets (a missing duration is 0)");
        owner.ConfigStringNight(cg, ""u8);
        rig.Check(owner.NightName == "" && owner.Style(cg, T6ClientVisionSets.ModeNight) == None,
            "an empty configstring clears the name; the failed load leaves the mode as it was");
        rig.Check(owner.ServerCommand(cg, "server_set", 0) && owner.Style(cg, T6ClientVisionSets.ModeServer) == None,
            "the server command loads the server mode (linear when it lerps)");

        // The timed lerp, end to end: halfway through a smooth lerp, then past its end.
        cg.time = 1500;
        owner.Update(cg, new(false, 0f, 0.02f, 0.01f));
        float expected = T6ClientVisionSets.LerpFloat(7f, 8f, 0.5f, Smooth);
        rig.CheckEqual(BinaryPrimitives.ReadSingleLittleEndian(cg.visionSetCurrent.AsSpan(4)), expected, "CG_VisionSetsUpdate advances the naked lerp");
        cg.time = 2501;
        owner.Update(cg, new(false, 0f, 0.02f, 0.01f));
        rig.Check(BinaryPrimitives.ReadSingleLittleEndian(cg.visionSetCurrent.AsSpan(4)) == 8f && cg.visionNakedLerpStyle == None,
            "a finished one-way lerp lands on the target record and returns to VISIONSETLERP_NONE");

        // The flare ratio limiter and the flare record (blended from the naked current record).
        owner.Update(cg, new(false, 1f, 0.02f, 0.01f));
        rig.CheckEqual(owner.FlareRatioLastFrame, 0.02f, "the flare ratio rises by at most cg_visionSetLerpMaxIncreasePerFrame");
        owner.Update(cg, new(true, 1f, 0.02f, 0.01f));
        rig.CheckEqual(owner.FlareRatioLastFrame, 0.02f - 0.01f, "a flare perk targets 0; the ratio falls by at most the decrease limit");
        rig.CheckEqual(T6ClientVisionSets.CalculateFlareRatio(5f, 0.9f, 1f, 1f), 1f, "the flare ratio clamps to 1");
        rig.CheckEqual(T6ClientVisionSets.CalculateFlareRatio(-5f, 0.2f, 1f, 1f), 0f, "the flare ratio clamps to 0");

        // Mode selection (CG_VisionSetApplyToRefdef), in retail's order.
        var idle = new T6ClientVisionSets.ViewInputs(0, true, false, 0f, false, false, false, false, 0, false, false, false);
        owner.SeedFlare("flare", 0f);
        rig.CheckEqual(owner.SelectMode(idle), T6ClientVisionSets.ModeNaked, "an ordinary view shows the naked set");
        rig.CheckEqual(owner.SelectMode(idle with { OtherFlags = 0x800, Infrared = true }), T6ClientVisionSets.ModeServer, "otherFlags 0x800 is the server set, first");
        rig.CheckEqual(owner.SelectMode(idle with { PredictedLerpRatio = 0.1f, Infrared = true }), T6ClientVisionSets.ModeFlare, "a predicted lerp ratio is the flare set");
        rig.CheckEqual(owner.SelectMode(idle with { PredictedLerpRatio = 0.1f, FlareDisableEffects = true }), T6ClientVisionSets.ModeNaked, "flareDisableEffects turns the flare set off");
        rig.CheckEqual(owner.SelectMode(idle with { PredictedLerpRatio = 0.1f, Connected = false }), T6ClientVisionSets.ModeNaked, "the flare set needs an active connection");
        owner.SeedFlare("flare", 0.001f);
        rig.CheckEqual(owner.SelectMode(idle), T6ClientVisionSets.ModeFlare, "a last-frame flare ratio of delta_min keeps the flare set");
        owner.SeedFlare("flare", 0.0009f);
        rig.CheckEqual(owner.SelectMode(idle), T6ClientVisionSets.ModeNaked, "below delta_min the flare set ends");
        rig.CheckEqual(owner.SelectMode(idle with { Infrared = true, ExtraCam = true, Tvguided = true }), T6ClientVisionSets.ModeInfrared, "infrared before the extra camera");
        rig.CheckEqual(owner.SelectMode(idle with { ExtraCam = true, Tvguided = true }), T6ClientVisionSets.ModeExtraCam, "the extra camera before tvguided");
        rig.CheckEqual(owner.SelectMode(idle with { Tvguided = true, NightVision = true }), T6ClientVisionSets.ModeTvguided, "tvguided before night vision");
        rig.CheckEqual(owner.SelectMode(idle with { AirborneKillstreak = true, NightVision = true }), T6ClientVisionSets.ModeTvguided, "an airborne killstreak without a link uses the tvguided set");
        rig.CheckEqual(owner.SelectMode(idle with { AirborneKillstreak = true, LinkFlags = 4, NightVision = true }), T6ClientVisionSets.ModeNight, "a linked airborne killstreak falls through to night vision");
        rig.CheckEqual(owner.SelectMode(idle with { NightVision = true, LastStand = true }), T6ClientVisionSets.ModeNight, "night vision before last stand");
        rig.CheckEqual(owner.SelectMode(idle with { LastStand = true }), T6ClientVisionSets.ModeLastStand, "last stand");
        rig.CheckEqual(owner.SelectMode(idle with { OtherFlags = 0x800, DemoFreeCamera = true }), T6ClientVisionSets.ModeNaked, "the demo free camera always shows the naked set");

        rig.Check(T6ClientVisionSets.InLastStandVision(false, false, false, 7) && T6ClientVisionSets.InLastStandVision(false, false, false, 8) &&
            !T6ClientVisionSets.InLastStandVision(false, false, false, 6) && !T6ClientVisionSets.InLastStandVision(true, false, false, 7) &&
            !T6ClientVisionSets.InLastStandVision(false, true, false, 7) && !T6ClientVisionSets.InLastStandVision(false, false, true, 8),
            "CG_InLastStandVision: pm_type 7 or 8 in first person");
        var goggles = new T6WeaponDef { nightVisionWearTime = 1000, nightVisionWearTimePowerUp = 400, nightVisionRemoveTime = 800, nightVisionRemoveTimePowerDown = 300 };
        rig.Check(T6ClientVisionSets.LookingThroughNightVision(true, false, 0x2a, 600, 0, goggles) &&
            !T6ClientVisionSets.LookingThroughNightVision(true, false, 0x2a, 601, 0x40, goggles) &&
            T6ClientVisionSets.LookingThroughNightVision(true, false, 0x2b, 500, 0, goggles) &&
            !T6ClientVisionSets.LookingThroughNightVision(true, false, 0x2b, 499, 0x40, goggles) &&
            T6ClientVisionSets.LookingThroughNightVision(true, false, 0, 0, 0x40, goggles) &&
            !T6ClientVisionSets.LookingThroughNightVision(true, false, 0, 0, 0, goggles) &&
            !T6ClientVisionSets.LookingThroughNightVision(false, false, 0, 0, 0x40, goggles) &&
            !T6ClientVisionSets.LookingThroughNightVision(true, true, 0, 0, 0x40, goggles),
            "CG_LookingThroughNightVision: the wear / remove timing of the viewmodel weapon, else weapFlags 0x40");

        // The refdef values.
        var refdef = owner.Refdef;
        rig.CheckEqual(owner.ApplyToRefdef(cg, idle with { LastStand = true }), T6ClientVisionSets.ModeLastStand, "the view applies its mode");
        rig.Check(refdef.FilmEnabled && refdef.ReviveEnabled && refdef.Bloom[0] == 9f && refdef.Bloom[3] == 4f && refdef.Film[52] == 5f &&
            refdef.Film[55] == 9f && BinaryPrimitives.ReadSingleLittleEndian(refdef.FilmLut) == 3f && refdef.ReviveEdgeColorTemp == 0.5f &&
            refdef.ReviveEdgeScale[2] == 7f && refdef.ReviveEdgeAmount == 0.75f && refdef.PostEmissiveBrightening == 2f,
            "the record's film, bloom, revive and emissive values reach the refdef");
        rig.Check(refdef.CharPrimaryDiffuseScale == 1.5f && refdef.CharPrimarySpecularScale == 2.5f,
            "a record that uses its primary light tweaks supplies both character light scales");
        owner.ApplyToRefdef(cg, idle);
        rig.Check(refdef.CharPrimaryDiffuseScale == 1f && refdef.CharPrimarySpecularScale == 1f && refdef.Bloom[0] == 8f,
            "without the tweaks both scales are 1");
        var bare = new T6ClientVisionSets(_ => null);
        bare.Refdef.FilmEnabled = bare.Refdef.ReviveEnabled = true; bare.Refdef.PostEmissiveBrightening = 3f; bare.Refdef.Bloom[0] = 6f;
        bare.ApplyToRefdef(new LuiCodCgame(), idle);
        rig.Check(!bare.Refdef.FilmEnabled && !bare.Refdef.ReviveEnabled && bare.Refdef.PostEmissiveBrightening == 0f && bare.Refdef.Bloom[0] == 6f,
            "a mode without a record turns film and revive off and zeroes the emissive term, leaving the rest");

        // CG_VisionSetMyChanges: only with the UI flag; the cache is dropped and each named mode reloads.
        files["vision/default.vision"] = Encoding.Latin1.GetBytes("r_filmEnable 0\nvc_LIB \"40 2 3 4\"\n");
        cg.visionNameNaked = "default";
        int before = loads;
        owner.MyChanges(cg, 0);
        rig.CheckEqual(loads, before, "CG_VisionSetMyChanges does nothing without clientUIActives flag 0x20");
        owner.MyChanges(cg, 0x20);
        rig.Check(BinaryPrimitives.ReadSingleLittleEndian(cg.visionSetCurrent.AsSpan(4)) == 40f && cg.visionSetCurrent[0] == 0 && loads > before,
            "with the flag the cache is emptied and the named sets reload from their files");
        owner.Clear();
        rig.Check(owner.FlareName == "" && owner.Style(cg, T6ClientVisionSets.ModeFlare) == 0 && owner.FlareRatioLastFrame == 0f && !owner.Refdef.FilmEnabled,
            "a level change clears the machine");
    }

    static void Builtins(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        var oldCg = rig.ClientEngine.cgArray;
        var cg = new LuiCodCgame { clientNum = 5, time = 900 };
        rig.ClientEngine.cgArray = cg;
        int bottom = -1;
        try
        {
            rig.Check(GscNatives.IsRegistered(0x007c1c10, false) && GscNatives.IsRegistered(0x007c1cc0, false) &&
                GscNatives.IsRegistered(0x007c1d70, false), "the client runtime registers the three naked vision set functions");
            Call(0x007c1c10, 0, "default");
            rig.Check(cg.visionNakedLerpStyle == T6ClientVisionSets.StyleNone && cg.visionNameNaked == "",
                "visionsetnaked loads an undefined naked mode at once and does not rename cg.visionNameNaked");
            Call(0x007c1c10, 0, "default");
            var lerp = world.VisionSets.Lerp(cg, 0);
            rig.Check(lerp.Style == T6ClientVisionSets.StyleToSmooth && lerp.TimeDuration == 1000 && lerp.TimeStart == 900,
                "visionsetnaked with two parameters lerps over 1000 ms");
            Call(0x007c1c10, 0, "default", 2.5f);
            rig.CheckEqual(world.VisionSets.Lerp(cg, 0).TimeDuration, 2500, "visionsetnaked's third parameter is seconds");
            Call(0x007c1c10, 0, "default", 0.0004f);
            rig.CheckEqual(world.VisionSets.Lerp(cg, 0).TimeDuration, 2500, "a duration that rounds to 0 ms loads immediately and keeps the old lerp record");
            rig.CheckEqual(cg.visionNakedLerpStyle, T6ClientVisionSets.StyleNone, "the immediate load returns the mode to VISIONSETLERP_NONE");
            Call(0x007c1c10, 0);
            rig.CheckEqual(cg.visionNakedLerpStyle, T6ClientVisionSets.StyleNone, "visionsetnaked with one parameter does nothing");
            rig.CheckEqual(Error(() => Call(0x007c1c10, 1, "default")),
                "Trying to get a local client index for a client '1' that is not a local client.", "visionsetnaked checks the local client number");
            Call(0x007c1cc0, 0, "default", "default", 0.25f);
            lerp = world.VisionSets.Lerp(cg, 0);
            rig.Check(lerp.Style == T6ClientVisionSets.StyleCustomValue && lerp.LerpFraction == 0.25f && lerp.TimeStart == 0 && lerp.TimeDuration == 0,
                "visionsetnakedlerp sets a custom-value lerp at the given fraction");
            Call(0x007c1cc0, 0, "default", "default", 7f);
            rig.CheckEqual(world.VisionSets.Lerp(cg, 0).LerpFraction, 1f, "visionsetnakedlerp clamps the fraction to 1");
            Call(0x007c1cc0, 0, "default", "default", -7f);
            rig.CheckEqual(world.VisionSets.Lerp(cg, 0).LerpFraction, 0f, "visionsetnakedlerp clamps the fraction to 0");
            cg.visionNameNaked = "mp_raid_naked";
            var value = Call(0x007c1d70, 0);
            rig.Check(value.type == VarType.VAR_STRING &&
                Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(value.u)).TrimEnd('\0') == "mp_raid_naked",
                "getvisionsetnaked returns cg.visionNameNaked");
            Reset();

            // The cgame's entry points over this client's state.
            var engine = rig.ClientEngine;
            byte[] oldNaked = engine.gameState.Get(0x424).ToArray(), oldNight = engine.gameState.Get(0x425).ToArray();
            try
            {
                engine.gameState.Modified(0x424, "default 750"u8);
                engine.gameState.Modified(0x425, "default 0"u8);
                world.VisionSetConfigString(0x424);
                world.VisionSetConfigString(0x425);
                var naked = world.VisionSets.Lerp(cg, 0);
                rig.Check(cg.visionNameNaked == "default" && naked.Style == T6ClientVisionSets.StyleToSmooth && naked.TimeDuration == 750 &&
                    world.VisionSets.NightName == "default" && world.VisionSets.Style(cg, T6ClientVisionSets.ModeNight) == T6ClientVisionSets.StyleNone,
                    "the cgame reads configstrings 0x424 and 0x425 from the received gamestate");
            }
            finally
            {
                engine.gameState.Modified(0x424, oldNaked);
                engine.gameState.Modified(0x425, oldNight);
            }
            rig.Check(world.VisionSetServerCommand("default", 0) && world.VisionSets.Style(cg, T6ClientVisionSets.ModeServer) == T6ClientVisionSets.StyleNone,
                "the server vision set command loads the server mode");
            world.InitVisionSets();
            rig.Check(world.VisionSets.InfraredName == "infrared" && world.VisionSets.FlareName == "flare", "CG_InitVisionSets through the cgame owner");
            bool trapped = false;
            try { world.UpdateVisionSets(); }
            catch (GscTrapException trap) { trapped = trap.Address == 0x0044dc10; }
            rig.Check(trapped, "CG_VisionSetsUpdate without a snapshot player state is a loud trap");
            cg.snap = new();
            cg.snap.ps.image = new byte[GL.playerState_s.Size];
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            BitConverter.TryWriteBytes(cg.snap.ps.image.AsSpan(GL.playerState_s.visionSetLerpRatio), 1f);
            cg.time = 5000;
            world.UpdateVisionSets();
            rig.CheckEqual(world.VisionSets.FlareRatioLastFrame, 0.02f, "the frame update reads the flare ratio and the limiter dvars (0.02 a frame by default)");
            BinaryPrimitives.WriteUInt32LittleEndian(cg.snap.ps.image.AsSpan(GL.playerState_s.perks), 1u << 0x1a);
            world.UpdateVisionSets();
            rig.CheckEqual(world.VisionSets.FlareRatioLastFrame, 0.02f - 0.01f, "perk bit 0x1a of the snapshot player state turns the flare off (0.01 a frame)");
            int mode = world.ApplyVisionSetToRefdef(false, default);
            rig.Check(mode is T6ClientVisionSets.ModeNaked or T6ClientVisionSets.ModeFlare && world.VisionSets.Refdef.Mode == mode,
                "the view applies the mode of the predicted player state");
            rig.CheckEqual(world.ApplyVisionSetToRefdef(true, default) is T6ClientVisionSets.ModeExtraCam or T6ClientVisionSets.ModeFlare, true,
                "the extra camera view selects the extra camera set unless the flare set is up");
            rig.CheckEqual(world.ApplyVisionSetToRefdef(false, new(true, false, false)) is T6ClientVisionSets.ModeInfrared or T6ClientVisionSets.ModeFlare, true,
                "the infrared predicate selects the infrared set unless the flare set is up");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg;
            T6ClientRespawnSubsystems.ClearLevel(cg);
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        string? Error(Action call)
        {
            instance.gScrVarPub.error_message = null;
            try { call(); }
            catch (GscScriptErrorException) { string? text = instance.gScrVarPub.error_message; Reset(); return text; }
            return null;
        }

        void Reset()
        {
            var vm = instance.gScrVmPub;
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (bottom >= 0 && vm.top > bottom)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
        }

        VariableValue Call(uint address, params object[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottom = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case string text: GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0")); break;
                    case float number: GscVm.Scr_AddFloat(instance, number); break;
                    default: GscVm.Scr_AddInt(instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            GscNatives.Function(address)(instance);
            return vm.inparamcount == 0 ? default : instance.vmValues[vm.top];
        }
    }
}
