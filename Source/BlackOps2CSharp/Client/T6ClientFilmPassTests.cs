using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientFilmPassTests
{
    // The film pass (T6ClientFilmPass.cs, T6ClientPostEffects.cs): the retail differential of the colour correction
    // constants and the LUT volume machine (Tests/ViewOracle/client_film_pass_oracle.py, the unchanged client routines
    // in unicorn), RB_CreateVisionLut's constants, the loaded map's LUT material against the transcribed programs and
    // the two script builtins. T6_POST_HLSL_DUMP names a directory to write the two material sources to.
    [HudSuite("client-film-pass")]
    static void Film(T6HudRig rig)
    {
        Oracle(rig);
        LutConstants(rig);
        MapLut(rig);
        Builtins(rig);
        if (Environment.GetEnvironmentVariable("T6_POST_HLSL_DUMP") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "create_lut2dv.hlsl"), T6ClientPostEffects.CreateLutHlsl);
            File.WriteAllText(Path.Combine(directory, "bloom_apply.hlsl"), T6ClientPostEffects.BloomApplyHlsl);
        }
    }

    static float F(JsonElement bits) => BitConverter.UInt32BitsToSingle(bits.GetUInt32());
    static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    static void Oracle(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null && fixture == null; directory = Path.GetDirectoryName(directory))
            foreach (string relative in new[] { "Tests/ViewOracle/Data/client_film_pass.json",
                "projects/BlackOps2CSharp/Tests/ViewOracle/Data/client_film_pass.json" })
            {
                string candidate = Path.Combine(directory, relative);
                if (File.Exists(candidate)) { fixture = candidate; break; }
            }
        rig.Check(fixture != null, "the client film pass fixture (Tests/ViewOracle/Data/client_film_pass.json) is present");
        if (fixture == null) return;
        using var document = JsonDocument.Parse(File.ReadAllBytes(fixture));
        var root = document.RootElement;
        rig.Check(root.GetProperty("hooks").GetArrayLength() == 0 && root.GetProperty("patches").GetArrayLength() == 0,
            "the fixture ran the unchanged client routines");

        // RB_SetVisionSetColorCorrection.
        int bad = 0, count = 0, matrix = 0;
        float[] film = new float[56], constants = new float[T6ClientFilmPass.ColorCorrectionFloats];
        uint[] identity = [Bits(1), 0, 0, 0, 0, Bits(1), 0, 0, 0, 0, Bits(1), 0];
        foreach (var row in root.GetProperty("colorCorrection").EnumerateArray())
        {
            for (int index = 0; index < film.Length; ++index) film[index] = F(row[0][index]);
            T6ClientFilmPass.ColorCorrectionConstants(film, constants);
            bool same = true;
            for (int index = 0; index < constants.Length; ++index) same &= Bits(constants[index]) == row[1][index].GetUInt32();
            if (!same) ++bad;
            for (int index = 0; index < identity.Length; ++index) if (row[2][index].GetUInt32() != identity[index]) { ++matrix; break; }
            ++count;
        }
        rig.Check(bad == 0 && count >= 600,
            $"RB_SetVisionSetColorCorrection (t6mp 00766cf0): the 14 code constants 0x6b .. 0x78 match the client bit for bit in {count} films ({bad} differ)");
        rig.Check(matrix == 0, "with useColorControl off the client's colour matrix (0x22 .. 0x24) is the identity the LUT material is given");

        // R_SetFilmInfo: the LUT volume machine.
        int frames = 0, badFrames = 0, worlds = 0;
        string? first = null;
        foreach (var run in root.GetProperty("lut").EnumerateArray())
        {
            var volumes = run.GetProperty("volumes").EnumerateArray()
                .Select(v => new T6ClientFilmPass.LutVolume(v[0].GetUInt32(), F(v[1]), v[2].GetInt32())).ToArray();
            var planes = run.GetProperty("planes").EnumerateArray()
                .Select(p => new Vector4(F(p[0]), F(p[1]), F(p[2]), F(p[3]))).ToArray();
            var world = new T6ClientFilmPass.LutVolumes(volumes, planes);
            var pass = new T6ClientFilmPass();
            pass.InitModifierVolumes();
            int frame = 0;
            foreach (var row in run.GetProperty("frames").EnumerateArray())
            {
                pass.LutBankMask = row[3].GetUInt16(); pass.LutScriptIndex = row[4].GetInt16();
                pass.SetFilmInfo(world, new(F(row[0][0]), F(row[0][1]), F(row[0][2])), row[1].GetInt32(), row[2].GetInt32() != 0);
                bool same = pass.NewLutVolumeId == row[5].GetInt16() && pass.OldLutVolumeId == row[6].GetInt16() &&
                    pass.LutA == row[8].GetUInt16() && pass.LutB == row[9].GetUInt16() &&
                    Bits(pass.LutBlendA) == row[10][0].GetUInt32() && Bits(pass.LutBlendB) == row[10][1].GetUInt32() &&
                    pass.ViewLutScriptIndex == row[11].GetInt16();
                for (int index = 0; index < 32; ++index) same &= Bits(pass.LutBlendWeights[index]) == row[7][index].GetUInt32();
                if (!same) { ++badFrames; first ??= $"world {worlds} frame {frame}"; }
                ++frames; ++frame;
            }
            ++worlds;
        }
        rig.Check(badFrames == 0 && frames >= 4000,
            $"R_SetFilmInfo (t6mp 0072aaf0) with R_TestLutVolumes (0072aa30): volume ids, the 32 weights, LUT A / B and their blend match the client bit for bit over {frames} frames in {worlds} worlds ({badFrames} differ{(first is null ? "" : ", first " + first)})");
    }

    static void LutConstants(T6HudRig rig)
    {
        var pass = new T6ClientFilmPass();
        rig.Check(Throws(() => pass.SetFilmInfo(T6ClientFilmPass.LutVolumes.None, Vector3.Zero, 16, false)),
            "R_SetFilmInfo on a refdef R_InitModifierVolumes did not initialize is refused");
        pass.InitModifierVolumes();
        rig.Check(pass.LutBankMask == 1 && pass.LutScriptIndex == -1 && pass.NewLutVolumeId == -1 && pass.OldLutVolumeId == -1 &&
            pass.LutBlendWeights[0] == 1f && !pass.LutBlendWeights.AsSpan(1).ContainsAnyExcept(0f),
            "R_InitModifierVolumes: bank mask 1, no script index, no volume, the whole weight on LUT 0");
        pass.SetFilmInfo(T6ClientFilmPass.LutVolumes.None, Vector3.Zero, 16, false);
        var one = pass.VisionLutConstants(1);
        rig.Check(one.BlendWeights == new Vector4(0.5f, 0.5f, 0, 0) && one.Coordinates == new Vector4(1, 0, 0, 0) && !one.FinalBlendOverride,
            "a world without volumes and one LUT: A and B are both LUT 0 at half weight each, rows at 0, row scale 1");
        // Four LUTs (a 128-row image): the script index selects one LUT for both, clamped to the last.
        pass.LutScriptIndex = 2;
        pass.SetFilmInfo(T6ClientFilmPass.LutVolumes.None, Vector3.Zero, 16, false);
        var scripted = pass.VisionLutConstants(4);
        rig.Check(scripted.Coordinates == new Vector4(0.25f, 0.5f, 0.5f, 0) && scripted.LutA == 2 && scripted.LutB == 2,
            "setlutscriptindex 3 selects LUT 2 of four for A and B: rows at 2/4");
        pass.LutScriptIndex = 9;
        pass.SetFilmInfo(T6ClientFilmPass.LutVolumes.None, Vector3.Zero, 16, false);
        rig.Check(pass.VisionLutConstants(4).Coordinates == new Vector4(0.25f, 0.75f, 0.75f, 0), "a script index past the last LUT is clamped to it");
        // vc_LUT.
        int clamped = -1;
        var forced = pass.VisionLutConstants(4, -2, value => clamped = value);
        rig.Check(forced.LutA == 1 && forced.LutB == 1 && forced.FinalBlendOverride && clamped == -1,
            "vc_LUT -2 selects LUT 1 and forces the final blend to (0, 0, 0, 1)");
        forced = pass.VisionLutConstants(4, 7, value => clamped = value);
        rig.Check(forced.LutA == 3 && forced.LutB == 3 && !forced.FinalBlendOverride && clamped == 4,
            "vc_LUT above the LUT count is set to the count and the selection is clamped to the last LUT");

        // The identity film (a default vision): ranges 0..1, identity matrices, gamma 1, Rec. 709 saturation weights.
        float[] film = [0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0,
            1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 0.25f, 0.5f, 0.25f, 1, 1, 1, 1, 0];
        float[] constants = new float[T6ClientFilmPass.ColorCorrectionFloats];
        T6ClientFilmPass.ColorCorrectionConstants(film, constants);
        rig.Check(Bits(constants[0]) == 0xc5800000 && Bits(constants[4]) == 0x3f800000 && Bits(constants[1]) == 0x45800000 &&
            Bits(constants[5]) == 0x3f800000 && Bits(constants[6]) == 0xc57ff000 && constants[48] == 0.25f && constants[49] == 0.5f && constants[51] == 1f,
            "equal range ends are opened by 2^-12: 1 / -2^-12 and its bias, exact bits");
    }

    static void MapLut(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var assets = rig.ClientEngine.Assets ?? throw new InvalidOperationException("The rig has no UI asset owner.");
        uint world = database.AssetsOfType(XAssetType.GfxWorld).First().Header;
        var lut = T6ClientPostEffects.ResolveLut(database, assets, world);
        Console.WriteLine($"film pass LUT: material {lut.Material}, image {lut.Image} {lut.Width}x{lut.Height}, sampler 0x{lut.SamplerState:x2}");
        rig.Check(lut.Width == 1024 && lut.LutCount >= 1 && lut.Rgba.Length == lut.Width * lut.Height * 4,
            $"the map's LUT material runs the transcribed hdr_create_lut2dv program over a 1024 x 32n image ({lut.Image}, {lut.LutCount} LUTs)");
        var volumes = T6ClientFilmPass.LutVolumes.Capture(database.Memory, world);
        bool planesInRange = volumes.Volumes.All(v => (v.Control >> 16) + (v.Control >> 8 & 0xff) + 1 <= volumes.Planes.Count);
        rig.Check(planesInRange, $"the map's {volumes.Volumes.Count} LUT volumes address planes inside its {volumes.Planes.Count} volume planes");
        rig.Check(volumes.Volumes.All(v => (v.LutIndex & 0x1f) < lut.LutCount || v.LutIndex == -1) || volumes.Volumes.Count == 0,
            "every LUT volume names a LUT of the image");
        var apply = database.Find(XAssetType.Material, "bloom_apply");
        rig.Check(apply != null, "bloom_apply is loaded");
        if (apply != null)
        {
            byte[]? program = assets.MaterialAt(apply.Header).PixelShaderProgram(2, 0);
            rig.Check(program != null && Convert.ToHexString(SHA256.HashData(program)) == T6ClientPostEffects.BloomApplyPixelSha256,
                "bloom_apply's technique 2 pixel program is the transcribed hdr_bloom_apply program");
        }
        // The identity LUT image is the neutral cube the display program addresses: entry (r, g, b) of LUT 0 sits at
        // column b * 32 + r, row g, and stores its own coordinate.
        var identity = database.Find(XAssetType.Material, "create_lut2dv");
        if (identity != null && assets.MaterialAt(identity.Header).Textures is [var texture] &&
            assets.DecodeImage(texture.ImageName) is { Width: 1024 } image)
        {
            int worst = 0;
            for (int b = 0; b < 32; ++b)
                for (int g = 0; g < 32; ++g)
                    for (int r = 0; r < 32; ++r)
                    {
                        int at = (g * 1024 + b * 32 + r) * 4;
                        worst = Math.Max(worst, Math.Abs(image.Rgba[at] - Expected(r)));
                        worst = Math.Max(worst, Math.Abs(image.Rgba[at + 1] - Expected(g)));
                        worst = Math.Max(worst, Math.Abs(image.Rgba[at + 2] - Expected(b)));
                    }
            Console.WriteLine($"film pass identity LUT {texture.ImageName}: worst channel distance from n * 255 / 31 is {worst}");
            rig.Check(worst <= 1, $"identity_lut's entry (r, g, b) at column b * 32 + r, row g stores (r, g, b) / 31 (worst channel error {worst} / 255)");
            static int Expected(int n) => (int)MathF.Round(n * 255f / 31f);
        }
    }

    static void Builtins(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 5 };
        rig.ClientEngine.clientUIActiveFlags = 1;
        int bottomOfCall = -1;
        try
        {
            var film = world.FilmPass;
            film.InitModifierVolumes();
            Fn(0x007cdb90, 0, 3);
            rig.CheckEqual((int)film.LutScriptIndex, 2, "setlutscriptindex(0, 3) stores index - 1");
            Fn(0x007cdb90, 0, 0);
            rig.CheckEqual((int)film.LutScriptIndex, -1, "setlutscriptindex(0, 0) turns the override off");
            Fn(0x007cdb90, 0, 0x18001);
            rig.CheckEqual((int)film.LutScriptIndex, unchecked((short)0x8000), "setlutscriptindex keeps the low 16 bits of the index before the decrement");
            Fn(0x007cdb40, 0, 0xfe);
            rig.CheckEqual((int)film.LutBankMask, 6, "setlutvolumeactivebank(0, mask) stores mask & 7");
            rig.CheckEqual(Error(() => Fn(0x007cdb40, 1, 1)), "Trying to get a local client index for a client '1' that is not a local client.",
                "a local client number other than 0 is the CScr_GetLocalClientNum error");
            rig.CheckEqual((int)film.LutBankMask, 6, "the failed call stores nothing");
        }
        finally
        {
            Reset();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Fn(uint address, params int[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottomOfCall = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index) GscVm.Scr_AddInt(instance, arguments[index]);
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            GscNatives.Function(address)(instance);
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
            while (bottomOfCall >= 0 && vm.top > bottomOfCall)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
        }
    }

    static bool Throws(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return true; }
        return false;
    }
}
