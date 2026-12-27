using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientGenericFilterTests
{
    // The generic filter passes (T6ClientGenericFilter.cs): the five script methods over cg's pass arrays, the
    // refdef copy of CG_UpdateGenericFilter, CG_ClearGenericFilter and the draw list of RB_GenericFilterFX.
    [HudSuite("client-generic-filter")]
    static void Filter(T6HudRig rig)
    {
        const uint Material = 0x00c0ffee;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, name => name == "filter_test" ? Material : 0);
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        var cg = new LuiCodCgame { clientNum = 5 };
        rig.ClientEngine.cgArray = cg;
        rig.ClientEngine.clientUIActiveFlags = 1;
        int bottomOfCall = -1;
        const string MaterialUsage = "USAGE: ent set_filter_pass_material( <filterindex 0-3>, <passindex 0-15>, <materialindex 0-63>, <targetindex 0-4>, <sampler0index 0-4>, <sampler0index 0-4> )\n";
        try
        {
            var filter = world.GenericFilter;
            // ---- set_filter_pass_material ----
            Method(0x007c6e20, 5, 7, "filter_test");
            rig.CheckEqual(runtime.Materials[7], Material, "map_material registered the test material at index 7");
            cg.genericFilterPassTarget[2 * 4 + 1] = 3; cg.genericFilterPassSampler0[2 * 4 + 1] = 4; cg.genericFilterPassSampler1[2 * 4 + 1] = 5;
            Method(0x007c6ed0, 5, 2, 1, 7);
            rig.Check(cg.genericFilterPassMaterial[2 * 4 + 1] == Material && cg.genericFilterPassTarget[2 * 4 + 1] == 0 &&
                cg.genericFilterPassSampler0[2 * 4 + 1] == 0 && cg.genericFilterPassSampler1[2 * 4 + 1] == 0,
                "set_filter_pass_material stores the mapped material and zeroes the pass's target and samplers");
            rig.CheckEqual(Error(() => Method(0x007c6ed0, 5, 2, 1, 8)), MaterialUsage[..^1] + " - no material at that index\n",
                "set_filter_pass_material of an unmapped index");
            rig.CheckEqual(Error(() => Method(0x007c6ed0, 5, 8, 0, 7)), MaterialUsage, "set_filter_pass_material: filter 8");
            rig.CheckEqual(Error(() => Method(0x007c6ed0, 5, 0, 4, 7)), MaterialUsage, "set_filter_pass_material: pass 4");
            rig.CheckEqual(Error(() => Method(0x007c6ed0, 5, 0, 0, 64)), MaterialUsage, "set_filter_pass_material: material 64");
            Method(0x007c6ed0, 9, 0, 0, 7);
            rig.CheckEqual(cg.genericFilterPassMaterial[0], Material, "an entity other than the local client's is accepted on a client");
            rig.CheckEqual(Error(() => GscNatives.Method(0x007c6ed0)(instance, new scr_entref_t(5, 1, 0))), "not an entity",
                "a non-entity object is the not-an-entity error");

            // ---- set_filter_pass_enabled ----
            Method(0x007c6fe0, 5, 2, 1, 1);
            rig.Check(cg.genericFilterPassEnabled[2 * 4 + 1], "set_filter_pass_enabled(2, 1, true)");
            Method(0x007c6fe0, 5, 2, 1, 0);
            rig.Check(!cg.genericFilterPassEnabled[2 * 4 + 1], "set_filter_pass_enabled(2, 1, false)");
            rig.CheckEqual(Error(() => Method(0x007c6fe0, 5, -1, 0, 1)),
                "USAGE: ent set_filter_pass_enabled( <filterindex 0-3>, <passindex 0-16>, <enabled true/false> )\n", "set_filter_pass_enabled: filter -1");

            // ---- set_filter_pass_quads ----
            Method(0x007c70b0, 5, 7, 3, 400);
            rig.CheckEqual(filter.PassQuads[7 * 4 + 3], 400, "set_filter_pass_quads accepts 400");
            rig.CheckEqual(Error(() => Method(0x007c70b0, 5, 7, 3, 401)),
                "USAGE: ent set_filter_pass_quads( <filterindex 0-3>, <passindex 0-15>, <passquads 0-400> )\n", "set_filter_pass_quads: 401");

            // ---- set_filter_pass_constant ----
            Method(0x007c7190, 5, 2, 0, 15, 0.375f);
            rig.CheckEqual(cg.genericFilterPassParam[(2 * 4 + 0) * 16 + 15], 0.375f, "set_filter_pass_constant(2, 0, 15, 0.375)");
            Method(0x007c7190, 5, 2, 0, 4, 9);
            rig.CheckEqual(cg.genericFilterPassParam[(2 * 4 + 0) * 16 + 4], 9f, "set_filter_pass_constant takes an integer as a float");
            rig.CheckEqual(Error(() => Method(0x007c7190, 5, 2, 0, 16, 1f)),
                "USAGE: ent set_filter_pass_constant( <filterindex 0-3>, <passindex 0-16>, <constantindex 0-16>, <value> )\n", "set_filter_pass_constant: constant 16");

            // ---- set_filter_bit_flag ----
            Method(0x007c7290, 5, 3, 0, 1); Method(0x007c7290, 5, 3, 2, 1); Method(0x007c7290, 5, 3, 5, 1); Method(0x007c7290, 5, 3, 31, 1);
            rig.CheckEqual(filter.BitFlag[3], unchecked((int)0x80000025), "set_filter_bit_flag sets 1 << bit");
            Method(0x007c7290, 5, 3, 2, 0);
            rig.CheckEqual(filter.BitFlag[3], unchecked((int)0x80000020), "clearing bit 2 ANDs with 0xfffffffe << 2: bits 0 and 1 go with it (t6mp 007c735b)");
            rig.CheckEqual(Error(() => Method(0x007c7290, 5, 3, 32, 1)),
                "USAGE: ent set_filter_pass_constant( <filterindex 0-7>, <bitindex 0-31>, <setOrClear 0-1> )\n", "set_filter_bit_flag: bit 32");

            // ---- CG_UpdateGenericFilter and RB_GenericFilterFX's draw list ----
            Method(0x007c6ed0, 5, 2, 0, 7);
            Method(0x007c6fe0, 5, 2, 0, 1);
            Method(0x007c70b0, 5, 2, 0, 12);
            cg.genericFilterPassEnabled[0] = false;       // filter 0 pass 0 has a material and is disabled
            Method(0x007c6fe0, 5, 4, 0, 1);               // filter 4 pass 0 is enabled without a material
            filter.Update(cg, 0.625f);
            rig.CheckEqual(cg.genericFilterPassParam[(4 * 4 + 0) * 16 + 2], 0.625f, "the frame writes fWeaponPosFrac to constant 2 of filter 4 pass 0");
            var draws = filter.Draws().ToArray();
            rig.Check(draws.Length == 1 && draws[0].Filter == 2 && draws[0].Material == Material && draws[0].Quads == 12 &&
                draws[0].Constants[4] == 9f && draws[0].Constants[15] == 0.375f && draws[0].BitFlag == 0,
                "RB_GenericFilterFX draws pass 0 of the enabled filters that have a material, with the pass's 16 constants, quads and the filter's bit flag");

            // ---- T6GenericFilterParameters & T6ClientGenericFilterPass screen consumer contract ----
            var collected = T6ClientGenericFilterPass.CollectDraws(filter);
            rig.Check(collected.Count == 1 && collected[0].Filter == 2 && collected[0].Material == Material &&
                collected[0].Const0 == Vector4.Zero && collected[0].Const1 == new Vector4(9f, 0f, 0f, 0f) &&
                collected[0].Const2 == Vector4.Zero && collected[0].Const3 == new Vector4(0f, 0f, 0f, 0.375f) &&
                collected[0].Quads == 12 && collected[0].BitFlag == 0 && collected[0].Sw4Const == 9f &&
                collected[0].Meta == new Vector4(2f, 12f, 0f, 9f),
                "T6GenericFilterParameters packs 0xa9..0xac constants, quads, bitFlag and SW4 0xb2 constant");

            // Non-finite constants are sanitized to 0 so MaterialParameterCollections never rejects a script frame.
            var nanDraw = new T6ClientGenericFilter.Draw(1, Material, [float.NaN, float.PositiveInfinity, 2f, -3f, float.NegativeInfinity, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 4f], 0, 0x5);
            var packedNan = T6GenericFilterParameters.Pack(nanDraw);
            rig.Check(packedNan.Const0 == new Vector4(0f, 0f, 2f, -3f) && packedNan.Const1 == Vector4.Zero &&
                packedNan.Const3 == new Vector4(0f, 0f, 0f, 4f) && packedNan.Sw4Const == 0f,
                "T6GenericFilterParameters sanitizes non-finite constants before publishing");

            var matDesc0 = T6ClientGenericFilterPass.MaterialDescription(0);
            var matDesc1 = T6ClientGenericFilterPass.MaterialDescription(1);
            rig.Check(matDesc0.Domain == MaterialDomain.PostProcess &&
                matDesc0.BlendableLocation == BlendableLocation.SceneColorAfterTonemapping &&
                matDesc0.BlendablePriority > T6ClientFxaaPass.BlendablePriority &&
                matDesc0.BlendablePriority < T6AdditionalPostFxPass.BlendablePriority &&
                matDesc1.BlendablePriority == matDesc0.BlendablePriority + 1 &&
                matDesc0.Parameters.Count == 5 &&
                matDesc0.Parameters.All(p => p.Collection == T6GenericFilterParameters.Collection),
                "T6ClientGenericFilterPass chains SceneColorAfterTonemapping materials between FXAA and additional post-FX");

            rig.Check(filter.Refdef.BitFlag[3] == unchecked((int)0x80000020) && filter.Refdef.PassMaterial[0] == 0 && filter.Refdef.PassEnabled[4 * 4],
                "the refdef takes every bit flag and enabled byte; a disabled pass's material is not copied");
            Method(0x007c6fe0, 5, 2, 0, 0);
            Method(0x007c7190, 5, 2, 0, 4, 1f);
            filter.Update(cg, 0f);
            rig.Check(!filter.Draws().Any() && T6ClientGenericFilterPass.CollectDraws(filter).Count == 0 &&
                filter.Refdef.PassParam[(2 * 4) * 16 + 4] == 9f && filter.Refdef.PassMaterial[2 * 4] == Material,
                "a disabled pass is not drawn and keeps the refdef values of its last enabled frame");

            // ---- CG_ClearGenericFilter ----
            filter.Clear(cg);
            rig.Check(!cg.genericFilterPassEnabled.Any(e => e) && cg.genericFilterPassMaterial.All(m => m == 0) &&
                cg.genericFilterPassParam.All(v => v == 0f) && filter.PassQuads.All(q => q == 0) && filter.BitFlag[3] == unchecked((int)0x80000020),
                "CG_ClearGenericFilter clears every pass (enabled, material, quads, constants) and leaves the bit flags");
        }
        finally
        {
            Reset();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Method(uint address, int entity, params object[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottomOfCall = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case string text: GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(text + "\0")); break;
                    case float number: GscVm.Scr_AddFloat(instance, number); break;
                    default: GscVm.Scr_AddInt(instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            GscNatives.Method(address)(instance, new scr_entref_t((ushort)entity, 0, 0));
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
}
