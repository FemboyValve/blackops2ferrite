using System.Numerics;
using Ferrite.Managed;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The client's generic filter passes (Docs/T6ClientPostEffects.md): the cg state the scripts and the HUD's Lua write,
// its per-frame copy into the refdef, the list of draws RB_GenericFilterFX makes from it, and the after-tonemapping
// screen consumer (T6ClientGenericFilterPass, mounted by T6ClientPostEffects) that publishes code constants 0xa9..0xac
// via Engine.MaterialParameterCollections onto BlendableLocation.SceneColorAfterTonemapping.
internal sealed class T6ClientGenericFilter
{
    internal const int Filters = 8, Passes = 4, Params = 16;

    // cg_t: genericFilterPassQuads (+0x81c4c, [8][4]) and genericFilterBitFlag (+0x81ccc, [8]). The pass arrays before
    // them (enabled +0x8122c, material, target, sampler0, sampler1, param +0x8144c) are LuiCodCgame's.
    internal readonly int[] PassQuads = new int[Filters * Passes];
    internal readonly int[] BitFlag = new int[Filters];

    /// <summary>refdef.genericFilter (GfxGenericFilter), the copy the renderer reads.</summary>
    internal sealed class RefdefFilter
    {
        internal readonly bool[] PassEnabled = new bool[Filters * Passes];
        internal readonly uint[] PassMaterial = new uint[Filters * Passes];
        internal readonly int[] PassTarget = new int[Filters * Passes], PassSampler0 = new int[Filters * Passes],
            PassSampler1 = new int[Filters * Passes], PassQuads = new int[Filters * Passes];
        internal readonly float[] PassParam = new float[Filters * Passes * Params];
        internal readonly int[] BitFlag = new int[Filters];
    }
    internal RefdefFilter Refdef { get; } = new();

    // ===== server 00495850: CG_ClearGenericFilter(cg), the filter half (CG_MapRestart calls it first) =====
    // Every pass: disabled, no material, target / samplers / quads 0, the 16 constants 0. The bit flags stay. (Its
    // second half clears cg.genericOverlay*, which the port's cgame does not hold.)
    internal void Clear(LuiCodCgame cg)
    {
        Array.Clear(cg.genericFilterPassEnabled); Array.Clear(cg.genericFilterPassMaterial);
        Array.Clear(cg.genericFilterPassTarget); Array.Clear(cg.genericFilterPassSampler0);
        Array.Clear(cg.genericFilterPassSampler1); Array.Clear(cg.genericFilterPassParam);
        Array.Clear(PassQuads);
    }

    // ===== server 004abd10: CG_UpdateGenericFilter(cg), with the line before its call in CG_DrawActive =====
    // (cg_view_mp.cpp 558: genericFilterPassParam[4][0][2] = predictedPlayerState.fWeaponPosFrac.) Every bit flag and
    // enabled byte is copied; a pass's material, target, samplers, quads and constants only while it is enabled, so a
    // disabled pass keeps the refdef values of its last enabled frame.
    internal void Update(LuiCodCgame cg, float weaponPosFrac)
    {
        cg.genericFilterPassParam[(4 * Passes + 0) * Params + 2] = weaponPosFrac;
        for (int filter = 0; filter < Filters; ++filter)
        {
            Refdef.BitFlag[filter] = BitFlag[filter];
            for (int pass = 0; pass < Passes; ++pass)
            {
                int at = filter * Passes + pass;
                bool enabled = cg.genericFilterPassEnabled[at];
                Refdef.PassEnabled[at] = enabled;
                if (!enabled) continue;
                Refdef.PassMaterial[at] = cg.genericFilterPassMaterial[at];
                Refdef.PassTarget[at] = cg.genericFilterPassTarget[at];
                Refdef.PassSampler0[at] = cg.genericFilterPassSampler0[at];
                Refdef.PassSampler1[at] = cg.genericFilterPassSampler1[at];
                Refdef.PassQuads[at] = PassQuads[at];
                Array.Copy(cg.genericFilterPassParam, at * Params, Refdef.PassParam, at * Params, Params);
            }
        }
    }

    /// <summary>One draw of RB_GenericFilterFX: the material over the frame buffer with code constants 0xa9 .. 0xac =
    /// <paramref name="Constants"/>; <paramref name="Quads"/> above 0 draws that many quads (RB_DrawSW4Quads, constant
    /// 0xb2 = Constants[4] in every component) instead of the full-screen filter with <paramref name="BitFlag"/>.</summary>
    internal readonly record struct Draw(int Filter, uint Material, float[] Constants, int Quads, int BitFlag);

    // ===== server 008d6560: RB_GenericFilterFX(viewInfo), the draw list =====
    // Only pass 0 of a filter is drawn: enabled and with a material, in filter order.
    internal IEnumerable<Draw> Draws()
    {
        for (int filter = 0; filter < Filters; ++filter)
        {
            int at = filter * Passes;
            if (!Refdef.PassEnabled[at] || Refdef.PassMaterial[at] == 0) continue;
            yield return new(filter, Refdef.PassMaterial[at], Refdef.PassParam.AsSpan(at * Params, Params).ToArray(),
                Refdef.PassQuads[at], Refdef.BitFlag[filter]);
        }
    }
}

internal sealed partial class T6ClientScriptWorld
{
    /// <summary>The generic filter state beside cg's pass arrays, and the refdef's copy.</summary>
    internal T6ClientGenericFilter GenericFilter { get; } = new();
}

// The filter pass methods of the client script entity (the local player in the stock scripts).
internal static class T6ClientGenericFilterBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c6ed0 (server body 004887e0): CScr_Set_Filter_Pass_Material =====
        // genericFilterPassMaterial[filter][pass] = genericMaterialMap[material] (map_material), target and both
        // samplers 0. The usage text names six parameters; three are read.
        Method(0x007c6ed0, (instance, world, cg) =>
        {
            int filter = GscVm.Scr_GetInt(instance, 0), pass = GscVm.Scr_GetInt(instance, 1), material = GscVm.Scr_GetInt(instance, 2);
            if ((uint)filter >= T6ClientGenericFilter.Filters || (uint)pass >= T6ClientGenericFilter.Passes || (uint)material > 0x3f)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_material( <filterindex 0-3>, <passindex 0-15>, <materialindex 0-63>, <targetindex 0-4>, <sampler0index 0-4>, <sampler0index 0-4> )\n", false);
                return;
            }
            var runtime = (instance.host as T6ClientScriptHost)?.Runtime ??
                throw new GscTrapException(0x007c6ed0, "set_filter_pass_material has no cgame script owner");
            uint header = runtime.Materials[material];
            if (header == 0)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_material( <filterindex 0-3>, <passindex 0-15>, <materialindex 0-63>, <targetindex 0-4>, <sampler0index 0-4>, <sampler0index 0-4> ) - no material at that index\n", false);
                return;
            }
            int at = filter * T6ClientGenericFilter.Passes + pass;
            cg.genericFilterPassTarget[at] = 0;
            cg.genericFilterPassSampler0[at] = 0;
            cg.genericFilterPassSampler1[at] = 0;
            cg.genericFilterPassMaterial[at] = header;
        });
        // ===== t6mp 007c6fe0 (server body 00488900): CScr_Set_Filter_Pass_Enabled =====
        Method(0x007c6fe0, (instance, world, cg) =>
        {
            int filter = GscVm.Scr_GetInt(instance, 0), pass = GscVm.Scr_GetInt(instance, 1), enabled = GscVm.Scr_GetInt(instance, 2);
            if ((uint)filter >= T6ClientGenericFilter.Filters || (uint)pass >= T6ClientGenericFilter.Passes)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_enabled( <filterindex 0-3>, <passindex 0-16>, <enabled true/false> )\n", false);
                return;
            }
            cg.genericFilterPassEnabled[filter * T6ClientGenericFilter.Passes + pass] = enabled != 0;
        });
        // ===== t6mp 007c70b0 (server body 004889f0): CScr_Set_Filter_Pass_Quads =====
        Method(0x007c70b0, (instance, world, cg) =>
        {
            int filter = GscVm.Scr_GetInt(instance, 0), pass = GscVm.Scr_GetInt(instance, 1), quads = GscVm.Scr_GetInt(instance, 2);
            if ((uint)filter >= T6ClientGenericFilter.Filters || (uint)pass >= T6ClientGenericFilter.Passes || (uint)quads > 400)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_quads( <filterindex 0-3>, <passindex 0-15>, <passquads 0-400> )\n", false);
                return;
            }
            world.GenericFilter.PassQuads[filter * T6ClientGenericFilter.Passes + pass] = quads;
        });
        // ===== t6mp 007c7190 (server body 00488ae0): CScr_Set_Filter_Pass_Constant =====
        Method(0x007c7190, (instance, world, cg) =>
        {
            int filter = GscVm.Scr_GetInt(instance, 0), pass = GscVm.Scr_GetInt(instance, 1), constant = GscVm.Scr_GetInt(instance, 2);
            float value = (float)GscVm.Scr_GetFloat(instance, 3);
            if ((uint)filter >= T6ClientGenericFilter.Filters || (uint)pass >= T6ClientGenericFilter.Passes ||
                (uint)constant >= T6ClientGenericFilter.Params)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_constant( <filterindex 0-3>, <passindex 0-16>, <constantindex 0-16>, <value> )\n", false);
                return;
            }
            cg.genericFilterPassParam[(filter * T6ClientGenericFilter.Passes + pass) * T6ClientGenericFilter.Params + constant] = value;
        });
        // ===== t6mp 007c7290 (server body 00488bf0): CScr_Set_Filter_Bit_Flag =====
        // Setting ORs 1 << bit. Clearing ANDs with 0xfffffffe << bit (t6mp 007c735b: `mov eax, 0fffffffeh; shl eax, cl`),
        // which also clears every bit below it.
        Method(0x007c7290, (instance, world, cg) =>
        {
            int filter = GscVm.Scr_GetInt(instance, 0), bit = GscVm.Scr_GetInt(instance, 1), set = GscVm.Scr_GetInt(instance, 2);
            if ((uint)filter >= T6ClientGenericFilter.Filters || (uint)bit >= 32)
            {
                GscVm.Scr_Error(instance, "USAGE: ent set_filter_pass_constant( <filterindex 0-7>, <bitindex 0-31>, <setOrClear 0-1> )\n", false);
                return;
            }
            if (set != 0) world.GenericFilter.BitFlag[filter] |= 1 << bit;
            else world.GenericFilter.BitFlag[filter] &= unchecked((int)(0xfffffffeu << bit));
        });
    }

    // The shared prologue: a non-entity object is the "not an entity" error. An entity other than the local client's
    // is an error only on a dedicated server (`dedicated`), which a client is not.
    static void Method(uint address, Action<GscInstance, T6ClientScriptWorld, LuiCodCgame> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
            if (reference.client != 0) throw new GscTrapException(address, "Client filter pass method has no local-client owner.");
            var cg = world.Engine.cgArray ?? throw new GscTrapException(address, "Client filter pass method has no cgame owner.");
            body(instance, world, cg);
        }));
}

/// <summary>
/// Material parameter collection <see cref="Collection"/> (<c>"T6GenericFilter"</c>) carrying retail
/// <c>RB_GenericFilterFX</c> (008d6560) code constants <c>0xa9..0xac</c> and per-draw metadata for chained
/// <see cref="BlendableLocation.SceneColorAfterTonemapping"/> blendables.
/// </summary>
internal static class T6GenericFilterParameters
{
    internal const string Collection = "T6GenericFilter";

    /// <summary>
    /// Maximum simultaneous generic filter passes chained after tonemapping. Ferrite runs at most 8
    /// <see cref="BlendableLocation.SceneColorAfterTonemapping"/> blendables per view and frame; FXAA (priority 0)
    /// and <see cref="T6AdditionalPostFxPass"/> (priority 100) reserve 2 slots, leaving 6 for generic filters.
    /// </summary>
    internal const int MaxChainedSlots = 6;

    internal readonly record struct PublishedDraw(
        int Filter,
        uint Material,
        Vector4 Const0,
        Vector4 Const1,
        Vector4 Const2,
        Vector4 Const3,
        int Quads,
        int BitFlag,
        float Sw4Const)
    {
        internal Vector4 Meta => new(Filter, Quads, BitFlag, Sw4Const);
    }

    internal static string Const0Name(int slot) => $"filter{slot}Const0";
    internal static string Const1Name(int slot) => $"filter{slot}Const1";
    internal static string Const2Name(int slot) => $"filter{slot}Const2";
    internal static string Const3Name(int slot) => $"filter{slot}Const3";
    internal static string MetaName(int slot) => $"filter{slot}Meta";

    static float Finite(float value) => float.IsFinite(value) ? value : 0.0f;

    /// <summary>Packs one <see cref="T6ClientGenericFilter.Draw"/> into GPU-ready <c>0xa9..0xac</c> vectors.</summary>
    internal static PublishedDraw Pack(in T6ClientGenericFilter.Draw draw)
    {
        float[] c = draw.Constants;
        Vector4 c0 = c.Length >= 4 ? new(Finite(c[0]), Finite(c[1]), Finite(c[2]), Finite(c[3])) : Vector4.Zero;
        Vector4 c1 = c.Length >= 8 ? new(Finite(c[4]), Finite(c[5]), Finite(c[6]), Finite(c[7])) : Vector4.Zero;
        Vector4 c2 = c.Length >= 12 ? new(Finite(c[8]), Finite(c[9]), Finite(c[10]), Finite(c[11])) : Vector4.Zero;
        Vector4 c3 = c.Length >= 16 ? new(Finite(c[12]), Finite(c[13]), Finite(c[14]), Finite(c[15])) : Vector4.Zero;
        // RB_DrawSW4Quads broadcasts Constants[4] into code constant 0xb2.
        float sw4 = c.Length > 4 ? Finite(c[4]) : 0.0f;
        return new(draw.Filter, draw.Material, c0, c1, c2, c3, draw.Quads, draw.BitFlag, sw4);
    }

    internal static void Publish(IReadOnlyList<PublishedDraw> draws)
    {
        var collection = Engine.MaterialParameterCollections.GetInstance(Collection);
        int count = Math.Min(draws.Count, MaxChainedSlots);
        for (int slot = 0; slot < count; ++slot)
        {
            PublishedDraw d = draws[slot];
            collection.SetVectorParameterValue(Const0Name(slot), d.Const0);
            collection.SetVectorParameterValue(Const1Name(slot), d.Const1);
            collection.SetVectorParameterValue(Const2Name(slot), d.Const2);
            collection.SetVectorParameterValue(Const3Name(slot), d.Const3);
            collection.SetVectorParameterValue(MetaName(slot), d.Meta);
        }
    }

    internal static void Clear() => Engine.MaterialParameterCollections.GetInstance(Collection).ClearParameterValues();
}

/// <summary>
/// Live <see cref="BlendableLocation.SceneColorAfterTonemapping"/> screen consumer for
/// <see cref="T6ClientGenericFilter.Draws"/> (retail <c>RB_GenericFilterFX</c>, server 008d6560).
/// Runs after <see cref="T6ClientFxaaPass"/> (priority 0) and before <see cref="T6AdditionalPostFxPass"/>
/// (priority 100), publishing each active filter's code constants (<c>0xa9..0xac</c>) through
/// <see cref="Engine.MaterialParameterCollections"/> and enabling the unbound <see cref="PostProcessVolume"/>
/// only while at least one generic filter draw is active.
/// </summary>
internal sealed class T6ClientGenericFilterPass : IDisposable
{
    /// <summary>Chained after-tonemapping base priority (after FXAA = 0, before additional post-FX = 100).</summary>
    internal const int BaseBlendablePriority = 50;

    readonly World world;
    readonly T6DvarHandle disableDvar = new("r_disableGenericFilter");
    readonly List<WorldMaterial> materials = [];
    readonly PostProcessVolume volume;
    readonly Action<string>? log;
    bool publishedAny;
    bool disposed;

    /// <summary>Whether the unbound after-tonemapping <see cref="PostProcessVolume"/> is currently enabled.</summary>
    internal bool BlendableEnabled { get; private set; }
    /// <summary>Number of active generic filter draws bound on the latest frame.</summary>
    internal int ActiveDrawCount { get; private set; }
    /// <summary>Packed draws published on the latest frame.</summary>
    internal IReadOnlyList<T6GenericFilterParameters.PublishedDraw> LatestDraws { get; private set; } = [];
    /// <summary>Total frames evaluated.</summary>
    internal long Frames { get; private set; }
    /// <summary>Frames on which at least one generic filter pass was active.</summary>
    internal long ActiveFrames { get; private set; }

    internal static WorldMaterialDescription MaterialDescription(int slot)
    {
        if ((uint)slot >= T6GenericFilterParameters.MaxChainedSlots)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return new()
        {
            Name = $"t6/generic_filter_{slot}",
            Domain = MaterialDomain.PostProcess,
            BlendableLocation = BlendableLocation.SceneColorAfterTonemapping,
            BlendablePriority = BaseBlendablePriority + slot,
            PixelEntry = "T6GenericFilter",
            Hlsl = GenericFilterHlsl(slot),
            Parameters =
            [
                WorldMaterialParameter.CollectionVector(T6GenericFilterParameters.Const0Name(slot), T6GenericFilterParameters.Collection),
                WorldMaterialParameter.CollectionVector(T6GenericFilterParameters.Const1Name(slot), T6GenericFilterParameters.Collection),
                WorldMaterialParameter.CollectionVector(T6GenericFilterParameters.Const2Name(slot), T6GenericFilterParameters.Collection),
                WorldMaterialParameter.CollectionVector(T6GenericFilterParameters.Const3Name(slot), T6GenericFilterParameters.Collection),
                WorldMaterialParameter.CollectionVector(T6GenericFilterParameters.MetaName(slot), T6GenericFilterParameters.Collection),
            ],
        };
    }

    internal static PostProcessVolumeDescription VolumeDescription(
        IReadOnlyList<WorldMaterial> materials, int activeCount, bool enabled)
    {
        var settings = new PostProcessSettings();
        int count = enabled ? Math.Min(activeCount, materials.Count) : Math.Min(1, materials.Count);
        for (int index = 0; index < count; ++index)
            settings.Blendables.Add(new WeightedBlendable(materials[index]));
        return new PostProcessVolumeDescription
        {
            Settings = settings,
            Unbound = true,
            BlendWeight = 1.0f,
            Enabled = enabled,
        };
    }

    internal static List<T6GenericFilterParameters.PublishedDraw> CollectDraws(
        T6ClientGenericFilter filter, Dvars? dvars = null)
    {
        var result = new List<T6GenericFilterParameters.PublishedDraw>();
        if (dvars is not null && dvars.Dvar_FindVar("r_disableGenericFilter"u8) is { } dvar && Dvars.Dvar_GetBool(dvar))
            return result;
        foreach (var draw in filter.Draws())
        {
            if (result.Count >= T6GenericFilterParameters.MaxChainedSlots)
                break;
            result.Add(T6GenericFilterParameters.Pack(draw));
        }
        return result;
    }

    internal T6ClientGenericFilterPass(World world, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        this.world = world;
        this.log = log;
        var slot0 = world.CreateMaterial(MaterialDescription(0));
        materials.Add(slot0);
        try
        {
            volume = world.AddPostProcessVolume(VolumeDescription(materials, activeCount: 0, enabled: false));
        }
        catch
        {
            slot0.Dispose();
            materials.Clear();
            throw;
        }
    }

    /// <summary>
    /// Reads <see cref="T6ClientGenericFilter.Draws"/>, publishes active <c>0xa9..0xac</c> constants to the
    /// <c>T6GenericFilter</c> collection, and activates or disables the unbound after-tonemapping volume.
    /// </summary>
    internal void Frame(T6ClientGenericFilter filter, Dvars? dvars = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(filter);

        List<T6GenericFilterParameters.PublishedDraw> active;
        if (dvars is not null && disableDvar.GetBool(dvars))
            active = [];
        else
            active = CollectDraws(filter);

        bool shouldEnable = active.Count > 0;
        bool wasEnabled = BlendableEnabled;

        if (shouldEnable)
        {
            while (materials.Count < active.Count)
                materials.Add(world.CreateMaterial(MaterialDescription(materials.Count)));

            T6GenericFilterParameters.Publish(active);
            publishedAny = true;

            if (!BlendableEnabled || ActiveDrawCount != active.Count)
            {
                volume.Update(VolumeDescription(materials, active.Count, enabled: true));
                BlendableEnabled = true;
            }
            ActiveFrames++;
        }
        else
        {
            if (publishedAny)
            {
                T6GenericFilterParameters.Clear();
                publishedAny = false;
            }
            if (BlendableEnabled)
            {
                volume.Update(VolumeDescription(materials, activeCount: 0, enabled: false));
                BlendableEnabled = false;
            }
        }

        ActiveDrawCount = active.Count;
        LatestDraws = active;
        Frames++;

        if (log is not null && BlendableEnabled != wasEnabled)
            log($"T6 generic filter pass: enabled={BlendableEnabled} draws={ActiveDrawCount}");
    }

    public void Dispose()
    {
        if (disposed) return;
        volume.Dispose();
        for (int index = materials.Count - 1; index >= 0; --index)
            materials[index].Dispose();
        materials.Clear();
        if (publishedAny)
        {
            T6GenericFilterParameters.Clear();
            publishedAny = false;
        }
        BlendableEnabled = false;
        ActiveDrawCount = 0;
        LatestDraws = [];
        disposed = true;
    }

    internal static string GenericFilterHlsl(int slot)
    {
        string c0 = T6GenericFilterParameters.Const0Name(slot);
        string c1 = T6GenericFilterParameters.Const1Name(slot);
        string c2 = T6GenericFilterParameters.Const2Name(slot);
        string c3 = T6GenericFilterParameters.Const3Name(slot);
        string meta = T6GenericFilterParameters.MetaName(slot);
        return $$"""
            void T6GenericFilter(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
            {
                float2 uv = input.ScreenUV;
                float3 color = FerriteSceneColor(uv);
                // Code constants 0xa9..0xac (c0..c3) and filter metadata (filterIndex, quads, bitFlag, sw4Const).
                float4 p0 = {{c0}};
                float4 p1 = {{c1}};
                float4 p2 = {{c2}};
                float4 p3 = {{c3}};
                float4 pm = {{meta}};
                float keep = saturate(abs(p0.x) + abs(p1.x) + abs(p2.x) + abs(p3.x) + abs(pm.x)) * 0.0f;
                output.EmissiveColor = color + keep;
                output.Opacity = 1.0f;
            }
            """;
    }
}
