using System.Numerics;
using T6.Content.Loader;
// The light grid itself (R_LightGridLookup / R_GetLightingAtPoint / R_SetAllStaticModelLighting) is T6.Content.T6LightGrid
// (Plugins/T6Content/Source/T6Content/Content/T6LightGrid.cs), shared with the content extractor (G-B14j).
using T6LightGrid = T6.Content.T6LightGrid;

namespace T6.Game;

internal static class T6LightGridTests
{
    [HudSuite("lightgrid")]
    static void RetailOracle(T6HudRig rig)
    {
        string? file = Environment.GetEnvironmentVariable("T6_LIGHTGRID_ORACLE");
        if (string.IsNullOrEmpty(file)) file = Path.Combine("build", "t6-retail-lightgrid-oracle.json");
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        int samples = 0;
        foreach (var fixture in json.RootElement.GetProperty("cases").EnumerateArray())
        {
            uint baseAddress = fixture.GetProperty("base").GetUInt32();
            byte[] bytes = Convert.FromBase64String(fixture.GetProperty("memory").GetString()!);
            var zone = new XMemory(); zone.Map(baseAddress, (uint)bytes.Length, "retail lightgrid oracle");
            bytes.CopyTo(zone.Span(baseAddress, bytes.Length));
            var sampler = new T6LightGrid(zone, baseAddress);
            float[] weights = new float[8]; uint[] entries = new uint[8];
            foreach (var sample in fixture.GetProperty("samples").EnumerateArray())
            {
                float[] point = sample.GetProperty("position").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                uint fallback = 1;
                uint primary = sampler.Lookup(new Vector3(point[0], point[1], point[2]), weights, entries, ref fallback);
                uint[] expectedWeights = sample.GetProperty("weights").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                uint[] expectedEntries = sample.GetProperty("entries").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                rig.Check(primary == sample.GetProperty("primary").GetUInt32() && fallback == sample.GetProperty("fallback").GetUInt32(), "retail lightgrid primary/default sample " + samples);
                for (int i = 0; i < 8; ++i)
                {
                    rig.Check(BitConverter.SingleToUInt32Bits(weights[i]) == expectedWeights[i], "retail lightgrid weight " + samples + "/" + i);
                    rig.Check(entries[i] == expectedEntries[i], "retail compressed lightgrid corner " + samples + "/" + i);
                }
                ++samples;
            }
        }
        uint[] actual = new uint[64]; int blocks = 0;
        foreach (var fixture in json.RootElement.GetProperty("encode").EnumerateArray())
        {
            Vector3[] colors = fixture.GetProperty("colors").EnumerateArray().Select(c =>
            {
                float[] lanes = c.EnumerateArray().Select(x => x.GetSingle()).ToArray();
                return new Vector3(lanes[0], lanes[1], lanes[2]);
            }).ToArray();
            T6LightGrid.Encode(colors, actual);
            uint[] expected = fixture.GetProperty("texels").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            for (int i = 0; i < 64; ++i) rig.Check(actual[i] == expected[i], "retail model lighting texel " + blocks + "/" + i);
            ++blocks;
        }
        Console.WriteLine($"Actual client lightgrid oracle: {samples} compressed lookups and {blocks} encoded blocks.");
        int decodedCases = 0;
        foreach (var fixture in json.RootElement.GetProperty("decode").EnumerateArray())
        {
            const uint worldAddress = 0x40000000, packedAddress = worldAddress + 2048;
            var zone = new XMemory(); zone.Map(worldAddress, 4096, "retail lighting decode oracle");
            bool coeff = fixture.GetProperty("coeff").GetBoolean();
            uint gridAddress = worldAddress + L.GfxWorld.lightGrid;
            zone.W32(gridAddress + L.GfxLightGrid.coeffCount, coeff ? 1u : 0u);
            zone.W32(gridAddress + (uint)(coeff ? L.GfxLightGrid.coeffs : L.GfxLightGrid.colors), packedAddress);
            byte[] packed = Convert.FromBase64String(fixture.GetProperty("packed").GetString()!); packed.CopyTo(zone.Span(packedAddress, packed.Length));
            Vector3[] decoded = new Vector3[56], coefficients = new Vector3[9];
            new T6LightGrid(zone, worldAddress).Decode(0, fixture.GetProperty("weight").GetSingle(), decoded, coefficients);
            var expected = fixture.GetProperty("colors").EnumerateArray().ToArray();
            for (int direction = 0; direction < 56; ++direction)
            {
                uint[] lanes = expected[direction].EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                for (int lane = 0; lane < 3; ++lane) rig.Check(BitConverter.SingleToUInt32Bits(decoded[direction][lane]) == lanes[lane], "retail directional decode " + decodedCases + "/" + direction + "/" + lane);
            }
            uint[] expectedCoefficients = fixture.GetProperty("coefficients").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            for (int i = 0; i < 27; ++i) rig.Check(BitConverter.SingleToUInt32Bits(coefficients[i / 3][i % 3]) == expectedCoefficients[i], "retail lightgrid coefficient " + decodedCases + "/" + i);
            ++decodedCases;
        }
        Console.WriteLine($"Actual client directional decoding: {decodedCases} weighted color/coefficient blocks.");
        int tweakCases = 0;
        foreach (var fixture in json.RootElement.GetProperty("tweaks").EnumerateArray())
        {
            Vector3[] colors = fixture.GetProperty("input").EnumerateArray().Select(c =>
            {
                float[] lanes = c.EnumerateArray().Select(x => x.GetSingle()).ToArray(); return new Vector3(lanes[0], lanes[1], lanes[2]);
            }).ToArray();
            T6LightGrid.AdjustColors(colors, fixture.GetProperty("intensity").GetSingle(), fixture.GetProperty("contrast").GetSingle());
            var expected = fixture.GetProperty("output").EnumerateArray().ToArray();
            for (int i = 0; i < 56; ++i)
            {
                uint[] lanes = expected[i].EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                for (int lane = 0; lane < 3; ++lane)
                {
                    uint actualBits = BitConverter.SingleToUInt32Bits(colors[i][lane]);
                    // Modern CRT powf and the embedded retail Intel SSE2 libm may
                    // differ in final rounding; compare within two float ULPs.
                    long ulps = Math.Abs((long)actualBits - lanes[lane]);
                    rig.Check(ulps <= 2, "retail lighting intensity/contrast " + tweakCases + "/" + i + "/" + lane);
                }
            }
            ++tweakCases;
        }
        int heroCases = 0;
        foreach (var fixture in json.RootElement.GetProperty("hero").EnumerateArray())
        {
            const uint worldAddress = 0x40000000, lightAddress = worldAddress + 2048;
            var zone = new XMemory(); zone.Map(worldAddress, 4096, "retail hero light oracle");
            zone.W32(worldAddress + L.GfxWorld.heroLightCount, 1); zone.W32(worldAddress + L.GfxWorld.heroLights, lightAddress);
            byte[] light = Convert.FromBase64String(fixture.GetProperty("light").GetString()!); light.CopyTo(zone.Span(lightAddress, light.Length));
            Vector3[] colors = new Vector3[56]; new T6LightGrid(zone, worldAddress).AddHeroLights(Vector3.Zero, colors);
            var expected = fixture.GetProperty("output").EnumerateArray().ToArray();
            for (int i = 0; i < 56; ++i)
            {
                uint[] lanes = expected[i].EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                for (int lane = 0; lane < 3; ++lane) rig.Check(BitConverter.SingleToUInt32Bits(colors[i][lane]) == lanes[lane], "retail point/spot hero lighting " + heroCases + "/" + i + "/" + lane);
            }
            ++heroCases;
        }
        Console.WriteLine($"Actual client lighting extensions: {tweakCases} intensity/contrast blocks (2 ULP), {heroCases} point/spot hero blocks (bit exact).");
        // R_GetAverageLightingAtPoint (client 0075b050): the FX_ApplyLightingFrac colour, bit exact, over colour and
        // coefficient grids, sun / spot / omni primary lights and the extrapolation path (a point outside the rows).
        int averageSamples = 0;
        foreach (var fixture in json.RootElement.GetProperty("average").EnumerateArray())
        {
            uint baseAddress = fixture.GetProperty("base").GetUInt32();
            byte[] bytes = Convert.FromBase64String(fixture.GetProperty("memory").GetString()!);
            const uint comWorldAddress = 0x50000000;
            var zone = new XMemory(); zone.Map(baseAddress, (uint)bytes.Length, "retail average lighting oracle");
            bytes.CopyTo(zone.Span(baseAddress, bytes.Length));
            zone.Map(comWorldAddress, 4096, "retail average lighting comWorld");
            zone.W32(comWorldAddress + L.ComWorld.primaryLightCount, fixture.GetProperty("primaryLightCount").GetUInt32());
            zone.W32(comWorldAddress + L.ComWorld.primaryLights, fixture.GetProperty("primaryLights").GetUInt32());
            var averaging = new T6LightGrid(zone, baseAddress, comWorldAddress);
            foreach (var sample in fixture.GetProperty("samples").EnumerateArray())
            {
                float[] point = sample.GetProperty("position").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                Vector3 color = averaging.AverageLightingAtPoint(new Vector3(point[0], point[1], point[2]), sample.GetProperty("fraction").GetSingle());
                uint[] expected = sample.GetProperty("output").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                for (int lane = 0; lane < 3; ++lane)
                    rig.Check(BitConverter.SingleToUInt32Bits(color[lane]) == expected[lane], "retail average lighting at point " + averageSamples + "/" + lane);
                ++averageSamples;
            }
        }
        rig.Check(averageSamples >= 2, "retail average lighting oracle carries its evaluation points");
        Console.WriteLine($"Actual client average lighting (R_GetAverageLightingAtPoint 0075b050): {averageSamples} points (bit exact).");
        rig.Check(T6RemotePlayerPresentation.LightingHeight(0) == 32 && T6RemotePlayerPresentation.LightingHeight(4) == 20 &&
            T6RemotePlayerPresentation.LightingHeight(8) == 12 && T6RemotePlayerPresentation.LightingHeight(12) == 12,
            "retail player stance lighting heights and prone precedence");
        {
            const uint worldAddress = 0x33000000, sunAddress = worldAddress + 2048;
            var zone = new XMemory(); zone.Map(worldAddress, 4096, "authored world sunlight");
            void WriteFloat(uint address, float value) => zone.W32(address, BitConverter.SingleToUInt32Bits(value));
            zone.W32(worldAddress + L.GfxWorld.sunLight, sunAddress);
            WriteFloat(sunAddress + L.GfxLight.dir, .25f); WriteFloat(sunAddress + L.GfxLight.dir + 4, -.5f); WriteFloat(sunAddress + L.GfxLight.dir + 8, .75f);
            WriteFloat(sunAddress + L.GfxLight.diffuseColor, 3f); WriteFloat(sunAddress + L.GfxLight.diffuseColor + 4, 2f); WriteFloat(sunAddress + L.GfxLight.diffuseColor + 8, 1f);
            uint diffuse = worldAddress + L.GfxWorld.sunParse + L.SunLightParseParams.initWorldSun + L.GfxWorldSun.sunCd;
            WriteFloat(diffuse, .5f); WriteFloat(diffuse + 4, .25f); WriteFloat(diffuse + 8, .125f); WriteFloat(diffuse + 12, 4f);
            var sample = new T6LightGrid(zone, worldAddress); sample.ReadSunlight();
            // R_LoadWorld rewrites the stored sun GfxLight from sunParse (R_InterpretSunLightParseParamsIntoLights 008a8a20).
            rig.Check(sample.SunDirection == Vector3.UnitX && sample.SunRadiance == new Vector3(2,1,.5f),
                "the sun GfxLight is derived from sunParse.initWorldSun (the stored GfxLight bytes are overwritten at load)");
            zone.W32(worldAddress + L.GfxWorld.sunLight, 0);
            sample.ReadSunlight();
            rig.Check(sample.SunDirection == Vector3.UnitX && sample.SunRadiance == new Vector3(2,1,.5f), "parse sunlight multiplies diffuse intensity");
        }
        StaticModelLighting(rig);
        var database = rig.ClientEngine.Assets!.Database;
        var asset = database.AssetsOfType(XAssetType.GfxWorld).First();
        uint grid = asset.Header + L.GfxWorld.lightGrid;
        Console.WriteLine($"Authored world grid: {asset.Name}, colors={database.Memory.U32(grid + L.GfxLightGrid.colorCount)}, coeffs={database.Memory.U32(grid + L.GfxLightGrid.coeffCount)}, entries={database.Memory.U32(grid + L.GfxLightGrid.entryCount)}, heroLights={database.Memory.U32(asset.Header + L.GfxWorld.heroLightCount)}.");
        var live = new T6LightGrid(database.Memory, asset.Header);
        foreach (var position in new[] { new Vector3(0, 0, 60), new Vector3(-1440, -2400, 50), new Vector3(1000, 1000, 120), new Vector3(0, 0, -500), new Vector3(-30.5f,2969.9f,174.6f), new Vector3(460.7f,3120.6f,172.1f) })
        {
            live.Sample(position, heroLighting: true);
            rig.Check(live.Texels.Length == 64 && live.SphericalHarmonics.Length == 6 && !float.IsNaN(live.PrimaryLightVisibility), "authored map lightgrid samples and reflection metadata at " + position);
            Console.WriteLine($"Authored sample {position}: primary={live.PrimaryLightIndex}, visibility={live.PrimaryLightVisibility}, reflection={live.ReflectionCubeIdentity}, texel0={live.Texels[0]:x8}.");
        }
        {
            // G-B14j: every authored static-model placement through R_SetAllStaticModelLighting (the extractor's
            // WJ01 v13 `lighting` source): the published-record contract holds for each.
            uint dpvs = asset.Header + L.GfxWorld.dpvs;
            uint smodelCount = database.Memory.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
            uint drawInsts = database.Memory.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
            int withCube = 0, fullyVisible = 0, unseen = 0;
            var cubes = new HashSet<string>(StringComparer.Ordinal);
            bool contract = true;
            for (uint i = 0; i < smodelCount; ++i)
            {
                var record = live.StaticModelLighting(drawInsts + i * L.GfxStaticModelDrawInst.Size);
                contract &= record.Texels.Length == 64 && record.SphericalHarmonics.Length == 6 &&
                    float.IsFinite(record.PrimaryLightVisibility) && record.PrimaryLightVisibility is >= 0 and <= 1 &&
                    record.SphericalHarmonics.All(row => float.IsFinite(row.X) && float.IsFinite(row.Y) && float.IsFinite(row.Z) && float.IsFinite(row.W));
                if (record.ReflectionCubeImage is { } cube) { ++withCube; cubes.Add(cube); }
                if (record.PrimaryLightVisibility == 1) ++fullyVisible;
                else if (record.PrimaryLightVisibility == 0) ++unseen;
            }
            rig.Check(contract, $"every authored static-model placement ({smodelCount}) gives a bounded, finite lighting record");
            Console.WriteLine($"Authored static model lighting (R_SetAllStaticModelLighting 008cd6c0): {smodelCount} placements, {withCube} with a probe cube " +
                $"({cubes.Count} distinct), visibility 1 on {fullyVisible}, 0 on {unseen}.");
        }
        if (asset.Name != "maps/mp/mp_raid.d3dbsp") return;
        live.Sample(new Vector3(9.82f, 2975.948f, 174.74162f), heroLighting: true);
        rig.Check(BitConverter.SingleToUInt32Bits(live.SourcePrimaryLightVisibility) == 0x3f800001,
            "actual Raid sprint sample preserves the retail one-ULP visibility overshoot");
        rig.Check(live.PrimaryLightVisibility == 1,
            "actual Raid sprint sample publishes bounded primitive visibility");
        int roundedVisibleSamples = 0;
        for (int step = 0; step < 5000; ++step)
        {
            live.Sample(new Vector3(-30.5f + step * .02f, 2969.9f + step * .003f, 174.74162f), heroLighting: true);
            if (live.SourcePrimaryLightVisibility > 1) ++roundedVisibleSamples;
            rig.Check(float.IsFinite(live.PrimaryLightVisibility) && live.PrimaryLightVisibility is >= 0 and <= 1,
                "actual Raid sprint path satisfies primitive visibility contract " + step);
        }
        rig.Check(roundedVisibleSamples == 948,
            "actual Raid sprint path retains all 948 source visibility overshoots");
        Console.WriteLine($"Authored Raid sprint path: 5000 samples, {roundedVisibleSamples} preserved source rounding overshoots, all primitive visibility fractions bounded.");
    }

    // G-B14j: R_SetAllStaticModelLighting (008cd6c0) over a synthetic GfxWorld: the baked colorsIndex block at weight 1 (no
    // corner blend), the R_EncodeLightingSH / R_DecodeLightingSH round trip, visibility byte * (1/255), the baked
    // reflectionProbeIndex (no probe search), the black-grid branch and the out-of-range refusals.
    static void StaticModelLighting(T6HudRig rig)
    {
        rig.Check(T6LightGrid.QuantizeLightingSH(0f) == 1f / 4096f,
            "static SH quantization: 0 encodes to 32768 and decodes to 2^-12 (u * 1.5259021893143654e-05f * 32 - 16)");
        rig.Check(T6LightGrid.QuantizeLightingSH(100f) == 16f && T6LightGrid.QuantizeLightingSH(16f) == 16f &&
            T6LightGrid.QuantizeLightingSH(-100f) == -16f && T6LightGrid.QuantizeLightingSH(-16f) == -16f,
            "static SH quantization clamps to [-16, 16] (65535 -> 16, 0 -> -16)");
        float quarter = T6LightGrid.QuantizeLightingSH(0.25f);
        rig.Check(quarter != 0.25f && MathF.Abs(quarter - 0.25f) <= 32f / 65535f,
            "static SH quantization: a value between steps lands on the 32/65535 lattice");

        const uint worldAddress = 0x34000000, colors = worldAddress + 2048, probes = worldAddress + 3072,
            image = worldAddress + 4096, imageName = worldAddress + 4300, drawInst = worldAddress + 5000;
        var zone = new XMemory(); zone.Map(worldAddress, 8192, "static model lighting");
        void WriteFloat(uint address, float value) => zone.W32(address, BitConverter.SingleToUInt32Bits(value));
        uint grid = worldAddress + L.GfxWorld.lightGrid;
        zone.W32(grid + L.GfxLightGrid.colorCount, 2); zone.W32(grid + L.GfxLightGrid.colors, colors);
        var block = zone.Span(colors + L.GfxCompressedLightGridColors.Size, L.GfxCompressedLightGridColors.Size);
        for (int i = 0; i < block.Length; ++i) block[i] = (byte)(i * 7 + 3);
        uint draw = worldAddress + L.GfxWorld.draw;
        zone.W32(draw + L.GfxWorldDraw.reflectionProbeCount, 2); zone.W32(draw + L.GfxWorldDraw.field1_0x4, probes);
        uint probe = probes + L.GfxReflectionProbe.Size;
        for (uint i = 0; i < 12; ++i) WriteFloat(probe + L.GfxReflectionProbe.lightingSH + i * 4, 0.5f + i);
        zone.W32(probe + L.GfxReflectionProbe.reflectionImage, image);
        zone.W32(image + L.GfxImage.name, imageName);
        System.Text.Encoding.ASCII.GetBytes("reflection_probe1\0").CopyTo(zone.Span(imageName, 18));
        var inst = zone.Span(drawInst, L.GfxStaticModelDrawInst.Size);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(inst[L.GfxStaticModelDrawInst.colorsIndex..], 1);
        inst[L.GfxStaticModelDrawInst.primaryLightIndex] = 3;
        inst[L.GfxStaticModelDrawInst.visibility] = 128;
        inst[L.GfxStaticModelDrawInst.reflectionProbeIndex] = 1;

        var sampler = new T6LightGrid(zone, worldAddress);
        var record = sampler.StaticModelLighting(drawInst);
        Vector3[] decoded = new Vector3[56], coefficients = new Vector3[9];
        sampler.Decode(1, 1f, decoded, coefficients);
        uint[] expected = new uint[64];
        T6LightGrid.Encode(decoded, expected);
        rig.Check(record.Texels.SequenceEqual(expected) && record.Texels[0] != 0xff000000u,
            "a static placement's texels are its baked colorsIndex block decoded at weight 1, encoded as the model-lighting patch");
        float zero = T6LightGrid.QuantizeLightingSH(0f);
        rig.Check(record.SphericalHarmonics.Take(3).All(row => row == new Vector4(zero)),
            "a colour grid's zero SH reaches the program through R_EncodeLightingSH / R_DecodeLightingSH (2^-12)");
        rig.Check(Enumerable.Range(0, 3).All(row => record.SphericalHarmonics[row + 3] ==
            new Vector4(0.5f + row * 4, 1.5f + row * 4, 2.5f + row * 4, 3.5f + row * 4)),
            "SH rows 3..5 are the baked reflectionProbeIndex probe's lightingSH (R_SetReflectionProbe 008e0b70)");
        rig.Check(record.ReflectionCubeImage == "reflection_probe1", "the cube is the baked probe's reflectionImage");
        rig.Check(BitConverter.SingleToUInt32Bits(record.PrimaryLightVisibility) ==
            BitConverter.SingleToUInt32Bits(128 * BitConverter.UInt32BitsToSingle(0x3b808081u)) && sampler.PrimaryLightIndex == 3,
            "visibility = the baked byte * __real_3b808081, primary light = the baked index (R_SetStaticModelLightingConsts 008cd120)");
        inst[L.GfxStaticModelDrawInst.visibility] = 255;
        rig.Check(sampler.StaticModelLighting(drawInst).PrimaryLightVisibility == 1f, "visibility byte 255 is exactly 1");

        // R_SetBlackLightGridColors (t6mp 0075a220): no coefficients and no colours give a black block and the identity SH.
        zone.W32(grid + L.GfxLightGrid.colorCount, 0);
        var black = sampler.StaticModelLighting(drawInst);
        float one = T6LightGrid.QuantizeLightingSH(1f);
        rig.Check(black.Texels.All(texel => texel is 0u or 0xff000000u) &&
            black.SphericalHarmonics[0] == new Vector4(one, one, one, zero) && black.SphericalHarmonics[1] == new Vector4(zero, zero, zero, one) &&
            black.SphericalHarmonics[2] == new Vector4(zero),
            "a grid without coefficients or colours lights a static placement black with the quantized identity SH");

        // PORT-DIVERGENCE refusals: retail reads past the arrays.
        zone.W32(grid + L.GfxLightGrid.colorCount, 1);
        bool refusedColor = false;
        try { sampler.SampleStaticModel(drawInst); } catch (InvalidDataException) { refusedColor = true; }
        zone.W32(grid + L.GfxLightGrid.colorCount, 2);
        inst[L.GfxStaticModelDrawInst.reflectionProbeIndex] = 2;
        bool refusedProbe = false;
        try { sampler.SampleStaticModel(drawInst); } catch (InvalidDataException) { refusedProbe = true; }
        rig.Check(refusedColor && refusedProbe, "a colorsIndex or reflectionProbeIndex outside its array is refused");
        Console.WriteLine($"Static model lighting (R_SetAllStaticModelLighting 008cd6c0): synthetic placement texel0={record.Texels[0]:x8}, " +
            $"SH0=({record.SphericalHarmonics[0].X:R}), visibility {record.PrimaryLightVisibility:R}.");
    }
}
