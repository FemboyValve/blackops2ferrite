using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The cgame vision set machine (retail cg_visionsets.cpp): eight modes, each with a current / from / to 480-byte
// record and a lerp record, the mode a view shows, and the refdef values of that mode.
//
// t6mp cg layout: visionSetPreLoaded +0x7caf8 and visionSetPreLoadedName +0x7d9f8 (this owner's cache), visionSetFrom
// +0x7dbf8, visionSetTo +0x7eaf8, visionSetCurrent +0x7f9f8, visionSetLerpData +0x808f8 (timeStart, timeDuration,
// lerpFraction, style: 16 bytes a mode), visionNameNaked +0x80978, Night +0x809b8, LastStand +0x809f8, Flare +0x80a38,
// Infrared +0x80a78, Tvguided +0x80ab8, ExtraCam +0x80af8, flareRatioLastFrame +0x80b50.
//
// Mode 0 (naked) keeps its name, current record and lerp style in the cgame (LuiCodCgame.visionNameNaked,
// visionSetCurrent, visionNakedLerpStyle: CG_Respawn's fullscreen reset writes them); everything else lives here.
internal sealed partial class T6ClientVisionSets
{
    // visionSetMode_t.
    internal const int ModeNaked = 0, ModeServer = 1, ModeNight = 2, ModeFlare = 3, ModeInfrared = 4, ModeTvguided = 5,
        ModeExtraCam = 6, ModeLastStand = 7, ModeCount = 8;
    // visionSetLerpStyle_t.
    internal const int StyleUndefined = 0, StyleNone = 1, StyleToLinear = 2, StyleToSmooth = 3, StyleBackForthLinear = 4,
        StyleBackForthSmooth = 5, StyleCustomValue = 6;

    // visionSetLerpData_t.
    internal struct LerpData
    {
        internal int TimeStart, TimeDuration;
        internal float LerpFraction;
        internal int Style;
    }

    // [0] of current is unused (the cgame holds the naked record); [ModeInfrared] is `infrared`.
    readonly byte[][] current = NewRecords(), from = NewRecords(), to = NewRecords();
    readonly LerpData[] lerp = new LerpData[ModeCount];
    internal string NightName { get; private set; } = "";
    internal string LastStandName { get; private set; } = "";
    internal string FlareName { get; private set; } = "";
    internal string TvguidedName { get; private set; } = "";
    internal string ExtraCamName { get; private set; } = "";
    internal float FlareRatioLastFrame { get; private set; }
    internal RefdefVision Refdef { get; } = new();

    static byte[][] NewRecords() => Enumerable.Range(0, ModeCount).Select(_ => new byte[RecordSize]).ToArray();

    internal Span<byte> Current(LuiCodCgame cg, int mode) => mode == ModeNaked ? cg.visionSetCurrent : current[mode];
    internal ReadOnlySpan<byte> From(int mode) => from[mode];
    internal ReadOnlySpan<byte> To(int mode) => to[mode];
    internal int Style(LuiCodCgame cg, int mode) => mode == ModeNaked ? cg.visionNakedLerpStyle : lerp[mode].Style;
    internal LerpData Lerp(LuiCodCgame cg, int mode) => lerp[mode] with { Style = Style(cg, mode) };
    void SetStyle(LuiCodCgame cg, int mode, int style)
    {
        if (mode == ModeNaked) cg.visionNakedLerpStyle = style; else lerp[mode].Style = style;
    }

    // I_strncpyz(dest, src, 0x40).
    static string Name64(string name) => Truncate(name, 63);

    // ===== t6mp 005015f0: CG_InitVisionSets (server 004aefe0) =====
    // The four fixed names; each record that loads puts its mode at VISIONSETLERP_NONE. Order as retail: infrared,
    // then the tvguided and extra-camera names, their two loads, then flare.
    internal void InitVisionSets()
    {
        InfraredName = "infrared";
        if (TryLoad(InfraredName, current[ModeInfrared])) lerp[ModeInfrared].Style = StyleNone;
        TvguidedName = "tvguided_mp";
        ExtraCamName = "camera_spike_mp";
        if (TryLoad(TvguidedName, current[ModeTvguided])) lerp[ModeTvguided].Style = StyleNone;
        if (TryLoad(ExtraCamName, current[ModeExtraCam])) lerp[ModeExtraCam].Style = StyleNone;
        FlareName = "flare";
        if (TryLoad(FlareName, current[ModeFlare])) lerp[ModeFlare].Style = StyleNone;
    }

    // ===== t6mp 00592180: CG_VisionSetStartLerp_To(localClientNum, mode, style, nameTo, duration) (server 004af3f0) =====
    // A duration below 1, or a mode that has no record yet, loads the set straight into the current record. Otherwise
    // the set loads into the `to` record, the current record becomes `from` and the lerp starts at cg.time.
    internal bool StartLerpTo(LuiCodCgame cg, int mode, int style, string nameTo, int duration)
    {
        if ((uint)mode >= ModeCount) throw new ArgumentOutOfRangeException(nameof(mode));
        if (duration < 1 || Style(cg, mode) == StyleUndefined)
        {
            if (!TryLoad(nameTo, Current(cg, mode))) return false;
            SetStyle(cg, mode, StyleNone);
            return true;
        }
        if (!TryLoad(nameTo, to[mode])) return false;
        Current(cg, mode).CopyTo(from[mode]);
        SetStyle(cg, mode, style);
        lerp[mode].TimeDuration = duration;
        lerp[mode].TimeStart = cg.time;
        lerp[mode].LerpFraction = 0f;
        return true;
    }

    // ===== t6mp 0067b1f0: (localClientNum, mode, name): the immediate load CScr_SetInfraredVisionset and the reset paths use =====
    internal bool SetImmediate(LuiCodCgame cg, int mode, string name)
    {
        if (!TryLoad(name, Current(cg, mode))) return false;
        SetStyle(cg, mode, StyleNone);
        return true;
    }

    // ===== t6mp 006bb7e0: CG_VisionSetLerp_To(localClientNum, mode, style, nameTo, nameFrom, lerpFraction) (server 004af4d0) =====
    // Both sets load into locals first; a failure of either changes no mode state. The style written is the constant
    // VISIONSETLERP_CUSTOM_VALUE, the times 0, the fraction clamped to [0, 1] (the retail comparisons, NaN kept).
    internal bool LerpTo(LuiCodCgame cg, int mode, string nameTo, string nameFrom, float lerpFraction)
    {
        if ((uint)mode >= ModeCount) throw new ArgumentOutOfRangeException(nameof(mode));
        Span<byte> first = stackalloc byte[RecordSize], second = stackalloc byte[RecordSize];
        if (!TryLoad(nameTo, first)) return false;
        if (!TryLoad(nameFrom, second)) return false;
        first.CopyTo(to[mode]);
        second.CopyTo(from[mode]);
        SetStyle(cg, mode, StyleCustomValue);
        lerp[mode].TimeDuration = 0;
        lerp[mode].TimeStart = 0;
        lerp[mode].LerpFraction = Clamp01(lerpFraction);
        return true;
    }

    // minss / maxss as retail spells them: (f - 1 >= 0 ? 1 : f), then (-f >= 0 ? 0 : that).
    internal static float Clamp01(float value)
    {
        float upper = value - 1f >= 0f ? 1f : value;
        return -value >= 0f ? 0f : upper;
    }

    // ===== t6mp 00555f10 / 00527b20 / 0045b580: CG_VisionSetConfigString_Naked / _Night / _LastStand =====
    // (server 004af610 / 004af710 / 004af810). Configstrings 0x424, 0x425 and 0xaf2: "<name> <duration ms>", two
    // Com_Parse tokens; the name is kept (64 bytes) and the mode starts a smooth lerp to it.
    internal void ConfigStringNaked(LuiCodCgame cg, ReadOnlySpan<byte> configstring)
    {
        var (name, duration) = ParseConfigString(configstring);
        cg.visionNameNaked = name;
        StartLerpTo(cg, ModeNaked, StyleToSmooth, name, duration);
    }

    internal void ConfigStringNight(LuiCodCgame cg, ReadOnlySpan<byte> configstring)
    {
        var (name, duration) = ParseConfigString(configstring);
        NightName = name;
        StartLerpTo(cg, ModeNight, StyleToSmooth, name, duration);
    }

    internal void ConfigStringLastStand(LuiCodCgame cg, ReadOnlySpan<byte> configstring)
    {
        var (name, duration) = ParseConfigString(configstring);
        LastStandName = name;
        StartLerpTo(cg, ModeLastStand, StyleToSmooth, name, duration);
    }

    static (string Name, int Duration) ParseConfigString(ReadOnlySpan<byte> configstring)
    {
        var text = BgCharPtr.Of([.. configstring, 0]);
        string name = Name64(Encoding.Latin1.GetString(BgParse.Com_Parse(ref text).Token));
        int duration = GscCrt.atoi([.. BgParse.Com_Parse(ref text).Token, 0]);
        return (name, duration);
    }

    // ===== t6mp 007d0950 case 'o' (server source_part18.cpp): the server's vision set command =====
    // CG_VisionSetStartLerp_To(VISIONSETMODE_SERVER, VISIONSETLERP_TO_LINEAR, argv[1], atoi(argv[2])).
    internal bool ServerCommand(LuiCodCgame cg, string name, int duration) =>
        StartLerpTo(cg, ModeServer, StyleToLinear, name, duration);

    // ===== t6mp 0054d4e0: CG_VisionSetMyChanges (server 004af910) =====
    // With clientUIActives[0].flags bit 5 set: the preloaded cache is emptied and every named mode reloads.
    internal void MyChanges(LuiCodCgame cg, int clientUiActiveFlags)
    {
        if ((clientUiActiveFlags >> 5 & 1) == 0) return;
        Array.Clear(names);
        foreach (var record in preloaded) Array.Clear(record);
        if (cg.visionNameNaked.Length != 0) SetImmediate(cg, ModeNaked, cg.visionNameNaked);
        if (NightName.Length != 0) SetImmediate(cg, ModeNight, NightName);
        if (LastStandName.Length != 0) SetImmediate(cg, ModeLastStand, LastStandName);
        if (InfraredName.Length != 0) SetImmediate(cg, ModeInfrared, InfraredName);
        if (TvguidedName.Length != 0) SetImmediate(cg, ModeTvguided, TvguidedName);
        if (ExtraCamName.Length != 0) SetImmediate(cg, ModeExtraCam, ExtraCamName);
    }

    /// <summary>What CG_VisionSetsUpdate reads outside the vision state for the flare mode.</summary>
    /// <param name="HasFlarePerk">cg.snap->ps.perks bit 0x1a, or BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(ps), 0x1a).</param>
    /// <param name="SnapshotLerpRatio">cg.snap->ps.visionSetLerpRatio.</param>
    /// <param name="MaxIncrease">cg_visionSetLerpMaxIncreasePerFrame.</param>
    /// <param name="MaxDecrease">cg_visionSetLerpMaxDecreasePerFrame.</param>
    internal readonly record struct FlareInputs(bool HasFlarePerk, float SnapshotLerpRatio, float MaxIncrease, float MaxDecrease);

    // ===== t6mp 0044dc10: CG_VisionSetsUpdate (server 004af200) =====
    internal void Update(LuiCodCgame cg, in FlareInputs flare)
    {
        // SetDefaultVision (0044dc28, inlined): an empty naked name becomes "default".
        if (cg.visionNameNaked.Length == 0)
        {
            cg.visionNameNaked = "default";
            if (TryLoad(cg.visionNameNaked, cg.visionSetCurrent)) cg.visionNakedLerpStyle = StyleNone;
        }
        for (int mode = 0; mode < ModeCount; ++mode)
        {
            if (mode == ModeFlare)
            {
                float target = flare.HasFlarePerk ? 0f : flare.SnapshotLerpRatio;
                if (lerp[ModeFlare].Style == StyleUndefined)
                {
                    if (TryLoad(FlareName, current[ModeFlare])) lerp[ModeFlare].Style = StyleNone;
                }
                else if (TryLoad(FlareName, to[ModeFlare]))
                {
                    current[ModeFlare].CopyTo(from[ModeFlare], 0);
                    lerp[ModeFlare].Style = StyleCustomValue;
                    lerp[ModeFlare].TimeDuration = 2000;
                    lerp[ModeFlare].TimeStart = cg.time;
                    lerp[ModeFlare].LerpFraction = 0f;
                }
                float ratio = CalculateFlareRatio(target, FlareRatioLastFrame, flare.MaxIncrease, flare.MaxDecrease);
                // The flare record blends from the naked CURRENT record (cg + 0x7f9f8), not from its own `from`.
                LerpFields(ratio, cg.visionSetCurrent, to[ModeFlare], lerp[ModeFlare].Style, current[ModeFlare]);
                FlareRatioLastFrame = ratio;
            }
            else if (Style(cg, mode) == StyleCustomValue)
                LerpFields(lerp[mode].LerpFraction, from[mode], to[mode], StyleCustomValue, Current(cg, mode));
            else
                UpdateVarsLerp(cg, mode, cg.time);
        }
    }

    // ===== CalculateFlareRatio (server 004af0f0; inlined at t6mp 0044dd79) =====
    // The target ratio limited to lastFrame + maxIncrease and lastFrame - maxDecrease, then clamped to [0, 1].
    internal static float CalculateFlareRatio(float target, float lastFrame, float maxIncrease, float maxDecrease)
    {
        float value = target - lastFrame > maxIncrease ? maxIncrease + lastFrame : target;
        if (lastFrame - value > maxDecrease) value = lastFrame - maxDecrease;
        return Clamp01(value);
    }

    // ===== t6mp 007d90f0: UpdateVarsLerp(time, from, to, lerpData, result) (server 004aed90) =====
    internal void UpdateVarsLerp(LuiCodCgame cg, int mode, int time)
    {
        int style = Style(cg, mode);
        if (style is StyleUndefined or StyleNone) return;
        Span<byte> result = Current(cg, mode);
        if (lerp[mode].TimeStart + lerp[mode].TimeDuration < time)
        {
            // The lerp is over: the `to` record for the two one-way styles, the `from` record for the others.
            ((uint)(style - StyleToLinear) > 1 ? from[mode] : to[mode]).CopyTo(result);
            SetStyle(cg, mode, StyleNone);
            return;
        }
        float raw = (float)(time - lerp[mode].TimeStart) / (float)lerp[mode].TimeDuration;
        LerpFields(Clamp01(raw), from[mode], to[mode], style, result);
    }

    // The field loop UpdateVarsLerp and UpdateVarsLerpCustom (t6mp 007d8be0, server 004ae870) share: visionDefFields
    // in table order. A flag (type 0) and a four-byte value (type 4) take `to`, except in the second half of a
    // back-and-forth style, where they take `from`; floats and vectors go through LerpFloat per component.
    internal static void LerpFields(float fraction, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, int style, Span<byte> result)
    {
        bool takeTo = (uint)(style - StyleBackForthLinear) > 1 || fraction < 0.5f;
        foreach (var field in Fields)
        {
            int at = field.Offset;
            switch (field.Type)
            {
                case 0: result[at] = takeTo ? to[at] : from[at]; break;
                case 4: (takeTo ? to : from).Slice(at, 4).CopyTo(result[at..]); break;
                case 5: to.Slice(at, 4).CopyTo(result[at..]); break;
                case 6: result.Slice(at, 4).Clear(); break;
                default:
                    int components = field.Type switch { 1 => 1, 3 => 4, _ => 3 };
                    for (int component = 0; component < components; ++component)
                    {
                        int offset = at + component * 4;
                        BinaryPrimitives.WriteSingleLittleEndian(result[offset..], LerpFloat(
                            BinaryPrimitives.ReadSingleLittleEndian(from[offset..]),
                            BinaryPrimitives.ReadSingleLittleEndian(to[offset..]), fraction, style));
                    }
                    break;
            }
        }
    }

    // ===== t6mp 007d8a10: LerpFloat(from, to, fraction, style) (server 004ae6a0) =====
    // TO_LINEAR and CUSTOM_VALUE: from + (to - from) * fraction. TO_SMOOTH: the same over sinf(fraction * pi * 0.5).
    // Every other style goes there and back: the first half to `to`, the second half back to `from`; BACKFORTH_SMOOTH
    // over the sine. Constants 00bd2234 (0.5), 00bf48ec (pi), 00d30a00 (2); sinf is __libm_sse2_sinf (00a742b4).
    internal static float LerpFloat(float from, float to, float fraction, int style)
    {
        switch (style)
        {
            case StyleToLinear:
            case StyleCustomValue:
                return (to - from) * fraction + from;
            case StyleToSmooth:
                fraction = T6.Content.Lui.Lui.LUI_sse2_sinf(fraction * 3.14159274f * 0.5f);
                return (to - from) * fraction + from;
            case StyleBackForthSmooth:
                fraction = T6.Content.Lui.Lui.LUI_sse2_sinf(fraction * 3.14159274f * 0.5f);
                break;
        }
        if (0.5f > fraction) return (to - from) * fraction * 2f + from;
        return (from - to) * (fraction - 0.5f) * 2f + to;
    }

    /// <summary>What CG_VisionSetApplyToRefdef reads outside the vision state to pick the mode of a view.</summary>
    /// <param name="OtherFlags">cg.predictedPlayerState.otherFlags (bit 0x800: the server's vision set).</param>
    /// <param name="Connected">clientUIActives[0].connectionState >= 10.</param>
    /// <param name="FlareDisableEffects">The flareDisableEffects dvar.</param>
    /// <param name="PredictedLerpRatio">cg.predictedPlayerState.visionSetLerpRatio.</param>
    /// <param name="Infrared">CG_IsInfrared (t6mp 006e2d00).</param>
    /// <param name="ExtraCam">The extra-camera view (CG_CalcViewValues_ExtraCam passes true).</param>
    /// <param name="Tvguided">CG_IsTvguided(localClientNum, false) (t6mp 006b8460).</param>
    /// <param name="AirborneKillstreak">CG_IsAirborneKillstreak (t6mp 00513c00) is not 0.</param>
    /// <param name="LinkFlags">cg.predictedPlayerState.linkFlags.</param>
    /// <param name="NightVision">CG_LookingThroughNightVision (<see cref="LookingThroughNightVision"/>).</param>
    /// <param name="LastStand">CG_InLastStandVision (<see cref="InLastStandVision"/>).</param>
    /// <param name="DemoFreeCamera">t6mp 006e2cc0: demo playback in the free camera.</param>
    internal readonly record struct ViewInputs(uint OtherFlags, bool Connected, bool FlareDisableEffects, float PredictedLerpRatio,
        bool Infrared, bool ExtraCam, bool Tvguided, bool AirborneKillstreak, int LinkFlags, bool NightVision, bool LastStand,
        bool DemoFreeCamera);

    // ===== t6mp 00442dc0: CG_InFlareVision (server 004afae0) =====
    // Connected, flare effects not disabled, and either a nonzero predicted lerp ratio or a last-frame flare ratio
    // of at least delta_min (0.001, 00c5693c).
    internal bool InFlareVision(bool connected, bool flareDisableEffects, float predictedLerpRatio) =>
        connected && !flareDisableEffects && (predictedLerpRatio != 0f || !(0.001f > FlareRatioLastFrame));

    // ===== t6mp 0040f010: CG_InLastStandVision (server 004afaa0) =====
    internal static bool InLastStandVision(bool cgThirdPerson, bool predictedThirdPerson, bool demoThirdPersonCamera, int pmType) =>
        !cgThirdPerson && !predictedThirdPerson && !demoThirdPersonCamera && pmType is 7 or 8;

    // ===== t6mp 0058f1c0: CG_LookingThroughNightVision (server 004afb50) =====
    // The viewmodel weapon's night vision timing in weapon states 0x2a (wearing) and 0x2b (removing), else weapFlags 0x40.
    internal static bool LookingThroughNightVision(bool connected, bool nightVisionDisableEffects, int weaponState, int weaponTime,
        uint weapFlags, T6WeaponDef viewmodelWeapon)
    {
        if (!connected || nightVisionDisableEffects) return false;
        if (weaponState == 0x2a) return viewmodelWeapon.nightVisionWearTime - weaponTime >= viewmodelWeapon.nightVisionWearTimePowerUp;
        if (weaponState == 0x2b) return viewmodelWeapon.nightVisionRemoveTime - weaponTime <= viewmodelWeapon.nightVisionRemoveTimePowerDown;
        return (weapFlags & 0x40) != 0;
    }

    // The mode selection of CG_VisionSetApplyToRefdef (t6mp 00446240 .. 0044633a).
    internal int SelectMode(in ViewInputs view)
    {
        int mode;
        if ((view.OtherFlags & 0x800) != 0) mode = ModeServer;
        else if (InFlareVision(view.Connected, view.FlareDisableEffects, view.PredictedLerpRatio)) mode = ModeFlare;
        else if (view.Infrared) mode = ModeInfrared;
        else if (view.ExtraCam) mode = ModeExtraCam;
        else if (view.Tvguided) mode = ModeTvguided;
        else if (view.AirborneKillstreak && view.LinkFlags == 0) mode = ModeTvguided;
        else if (view.NightVision) mode = ModeNight;
        else mode = view.LastStand ? ModeLastStand : ModeNaked;
        return view.DemoFreeCamera ? ModeNaked : mode;
    }

    // ===== t6mp 00446240: CG_VisionSetApplyToRefdef(localClientNum, extraCam) (server 004afbf0) =====
    // A mode without a record turns the film and the revive effect off and zeroes the emissive brightening, leaving
    // the other refdef values as the last view wrote them. Otherwise the record's film, bloom, revive and character
    // light values are copied (the two character light scales are 1 unless the record uses its tweaks).
    internal int ApplyToRefdef(LuiCodCgame cg, in ViewInputs view)
    {
        int mode = SelectMode(view);
        Refdef.Mode = mode;
        if (Style(cg, mode) == StyleUndefined)
        {
            Refdef.FilmEnabled = false;
            Refdef.ReviveEnabled = false;
            Refdef.PostEmissiveBrightening = 0f;
            return mode;
        }
        ReadOnlySpan<byte> record = Current(cg, mode);
        Refdef.FilmEnabled = record[0] != 0;
        for (int index = 0; index < Refdef.Bloom.Length; ++index) Refdef.Bloom[index] = F(record, 4 + index * 4);
        for (int index = 0; index < Refdef.Film.Length; ++index) Refdef.Film[index] = F(record, 148 + index * 4);
        record.Slice(372, 4).CopyTo(Refdef.FilmLut);
        Refdef.ReviveEnabled = record[376] != 0;
        Refdef.ReviveEdgeColorTemp = F(record, 380);
        Refdef.ReviveEdgeSaturation = F(record, 384);
        for (int index = 0; index < 3; ++index)
        {
            Refdef.ReviveEdgeScale[index] = F(record, 388 + index * 4);
            Refdef.ReviveEdgeContrast[index] = F(record, 400 + index * 4);
            Refdef.ReviveEdgeOffset[index] = F(record, 412 + index * 4);
        }
        Refdef.ReviveEdgeMaskAdjust = F(record, 424);
        Refdef.ReviveEdgeAmount = F(record, 428);
        bool tweaks = record[432] != 0;
        Refdef.CharPrimaryDiffuseScale = tweaks ? F(record, 436) : 1f;
        Refdef.CharPrimarySpecularScale = tweaks ? F(record, 440) : 1f;
        Refdef.PostEmissiveBrightening = F(record, 476);
        return mode;

        static float F(ReadOnlySpan<byte> record, int offset) => BinaryPrimitives.ReadSingleLittleEndian(record[offset..]);
    }

    // refdef.visionset / refdef.postEmissiveBrightening as CG_VisionSetApplyToRefdef leaves them (t6mp cg + 0x4d908 ..).
    //
    // NO RENDERER CONSUMER YET. Every member below is computed 1:1 and observable, and none reaches the screen: the
    // port has no stage that applies the retail film / bloom / revive post effects or the character primary light
    // scale. What each needs:
    //   FilmEnabled, Film (range, shadow / midtone / highlight matrices, gamma, saturation, blend), FilmLut: the
    //     retail film colour pass (R_ film material constants) as a post-process material; the engine's blendable
    //     materials (PostProcessSettings.Blendables) can host it once that material exists.
    //   Bloom (levels in / out, RGB / luma hi / lo): the retail bloom levels pass; PostProcessSettings has only an
    //     intensity and a threshold.
    //   Revive*: the revive edge post effect (r_reviveFX), another post-process material.
    //   CharPrimaryDiffuseScale / CharPrimarySpecularScale: a scale on the primary light of character (hero) models.
    //   PostEmissiveBrightening: the emissive brightening term of the lit model shaders.
    // The record's snd_* fields and r_sunFlareTint are not refdef values: the sound and sun flare owners read the
    // current record themselves.
    internal sealed class RefdefVision
    {
        internal int Mode;
        internal bool FilmEnabled, ReviveEnabled;
        /// <summary>visBloomLevelsRGBYInB / InG / InW / OutB / OutW, visBloomRGBHi / RGBLo, visBloomYHi / YLo (9 vec4).</summary>
        internal readonly float[] Bloom = new float[36];
        /// <summary>visColorRangeS / RangeE, ShadowMatrixR / G / B, MidtoneMatrixR / G / B, HilightMatrixR / G / B,
        /// FinalGamma, FinalSaturation, FinalBlend (14 vec4).</summary>
        internal readonly float[] Film = new float[56];
        /// <summary>filmLut: four bytes copied as they are.</summary>
        internal readonly byte[] FilmLut = new byte[4];
        internal float ReviveEdgeColorTemp, ReviveEdgeSaturation, ReviveEdgeMaskAdjust, ReviveEdgeAmount;
        internal readonly float[] ReviveEdgeScale = new float[3], ReviveEdgeContrast = new float[3], ReviveEdgeOffset = new float[3];
        internal float CharPrimaryDiffuseScale, CharPrimarySpecularScale, PostEmissiveBrightening;

        internal void Clear()
        {
            Mode = 0; FilmEnabled = ReviveEnabled = false;
            Array.Clear(Bloom); Array.Clear(Film); Array.Clear(FilmLut);
            ReviveEdgeColorTemp = ReviveEdgeSaturation = ReviveEdgeMaskAdjust = ReviveEdgeAmount = 0f;
            Array.Clear(ReviveEdgeScale); Array.Clear(ReviveEdgeContrast); Array.Clear(ReviveEdgeOffset);
            CharPrimaryDiffuseScale = CharPrimarySpecularScale = PostEmissiveBrightening = 0f;
        }
    }

    // ---- Seams of the retail differential (Tests/ViewOracle/client_vision_lerp_oracle.py): the suite starts the
    // machine from the client's own cg state instead of reaching it through files and frames. ----
    internal void SeedPreloaded(int slot, string name, ReadOnlySpan<byte> record)
    {
        names[slot] = name;
        record.CopyTo(preloaded[slot]);
    }

    internal void SeedMode(LuiCodCgame cg, int mode, ReadOnlySpan<byte> currentRecord, ReadOnlySpan<byte> fromRecord,
        ReadOnlySpan<byte> toRecord, LerpData data)
    {
        currentRecord.CopyTo(Current(cg, mode));
        fromRecord.CopyTo(from[mode]);
        toRecord.CopyTo(to[mode]);
        lerp[mode] = data;
        SetStyle(cg, mode, data.Style);
    }

    internal void SeedFlare(string name, float ratioLastFrame)
    {
        FlareName = name;
        FlareRatioLastFrame = ratioLastFrame;
    }

    void ClearMachine()
    {
        foreach (var records in new[] { current, from, to })
            foreach (var record in records) Array.Clear(record);
        Array.Clear(lerp);
        NightName = LastStandName = FlareName = TvguidedName = ExtraCamName = "";
        FlareRatioLastFrame = 0f;
        Refdef.Clear();
    }
}

// The cgame's calls into the machine, over the state this client already owns.
internal sealed partial class T6ClientScriptWorld
{
    LuiCodCgame VisionCgame(uint address) => engine.cgArray ??
        throw new GscTrapException(address, "The vision set machine has no cgame owner.");

    // CG_Init (cg_main_mp.cpp: CG_InitVisionSets), once the level's cgame exists.
    internal void InitVisionSets()
    {
        RequireGameplayPhase();
        VisionSets.InitVisionSets();
    }

    // CG_ConfigStringModified cases 0x424 / 0x425 / 0xaf2 (and the same three calls of CG_Init and CG_MapRestart, the
    // first two only outside demo playback).
    internal void VisionSetConfigString(int index)
    {
        RequireGameplayPhase();
        var cg = VisionCgame(0x00555f10);
        ReadOnlySpan<byte> text = engine.gameState.Get(index);
        switch (index)
        {
            case 0x424: VisionSets.ConfigStringNaked(cg, text); break;
            case 0x425: VisionSets.ConfigStringNight(cg, text); break;
            case 0xaf2: VisionSets.ConfigStringLastStand(cg, text); break;
            default: throw new ArgumentOutOfRangeException(nameof(index));
        }
    }

    // Server command 'o' (CG_DeployServerCommand): argv[1] the set, argv[2] the duration in milliseconds.
    internal bool VisionSetServerCommand(string name, int duration)
    {
        RequireGameplayPhase();
        return VisionSets.ServerCommand(VisionCgame(0x007d0950), name, duration);
    }

    // CG_DrawActiveFrame (server 004acdc0, cg_view_mp.cpp:202): CG_VisionSetsUpdate, after IK_UpdateTimeAll and before
    // CG_UpdateViewOffset, on a frame that draws a snapshot.
    internal void UpdateVisionSets()
    {
        RequireGameplayPhase();
        var cg = VisionCgame(0x0044dc10);
        byte[] ps = cg.snap?.ps.image ?? throw new GscTrapException(0x0044dc10,
            "CG_VisionSetsUpdate reads cg.snap->ps (perks, the viewmodel weapon, visionSetLerpRatio): no snapshot player state image");
        bool perk = (BinaryPrimitives.ReadUInt32LittleEndian(ps.AsSpan(GL.playerState_s.perks)) >> 0x1a & 1) != 0 ||
            T6BgWeaponsSpread.WeaponHasPerk(game.WeaponDefs, ViewmodelWeapon(ps), 0x1a);
        var dvars = Dvars.Current;
        VisionSets.Update(cg, new(perk, BitConverter.ToSingle(ps, GL.playerState_s.visionSetLerpRatio),
            Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("cg_visionSetLerpMaxIncreasePerFrame") ??
                throw new GscTrapException(0x0044dc10, "cg_visionSetLerpMaxIncreasePerFrame is not registered")),
            Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("cg_visionSetLerpMaxDecreasePerFrame") ??
                throw new GscTrapException(0x0044dc10, "cg_visionSetLerpMaxDecreasePerFrame is not registered"))));
    }

    /// <summary>The view predicates of CG_VisionSetApplyToRefdef that other cgame owners answer.</summary>
    /// <param name="Infrared">CG_IsInfrared (t6mp 006e2d00).</param>
    /// <param name="Tvguided">CG_IsTvguided(localClientNum, false) (t6mp 006b8460).</param>
    /// <param name="AirborneKillstreak">CG_IsAirborneKillstreak (t6mp 00513c00) is not 0.</param>
    internal readonly record struct VisionViewPredicates(bool Infrared, bool Tvguided, bool AirborneKillstreak);

    // CG_CalcViewValues (extraCam false) / CG_CalcViewValues_ExtraCam (true): CG_VisionSetApplyToRefdef over the
    // predicted player state. Returns the mode; the values are VisionSets.Refdef.
    internal int ApplyVisionSetToRefdef(bool extraCam, in VisionViewPredicates predicates)
    {
        RequireGameplayPhase();
        var cg = VisionCgame(0x00446240);
        if (DemoPlaying) throw new GscTrapException(0x006e2cc0,
            "CG_VisionSetApplyToRefdef during demo playback needs the demo camera mode owner");
        byte[] ps = PredictedPlayerState;
        var dvars = Dvars.Current;
        bool connected = engine.ClientConnectionState >= 10;
        var weapon = game.WeaponDefs.Def(ViewmodelWeapon(ps));
        bool night = T6ClientVisionSets.LookingThroughNightVision(connected,
            Dvars.Dvar_GetBool(dvars.Dvar_FindVar("nightVisionDisableEffects")),
            BitConverter.ToInt32(ps, GL.playerState_s.weaponstate), BitConverter.ToInt32(ps, GL.playerState_s.weaponTime),
            BitConverter.ToUInt32(ps, GL.playerState_s.weapFlags), weapon);
        // CG_InLastStandVision: Demo_IsThirdPersonCamera is false outside demo playback.
        bool lastStand = T6ClientVisionSets.InLastStandVision(cg.bThirdPerson, ps[GL.playerState_s.bThirdPerson] != 0, false,
            BitConverter.ToInt32(ps, GL.playerState_s.pm_type));
        return VisionSets.ApplyToRefdef(cg, new(BitConverter.ToUInt32(ps, GL.playerState_s.otherFlags), connected,
            Dvars.Dvar_GetBool(dvars.Dvar_FindVar("flareDisableEffects")),
            BitConverter.ToSingle(ps, GL.playerState_s.visionSetLerpRatio), predicates.Infrared, extraCam, predicates.Tvguided,
            predicates.AirborneKillstreak, BitConverter.ToInt32(ps, GL.playerState_s.linkFlags), night, lastStand, false));
    }

    // BG_GetViewmodelWeaponIndex (t6mp 00625770) over a playerState image: the offhand weapon in an offhand state
    // (weapFlags 2, states 0x16..0x1d), the melee weapon in states 0x13 / 0x14 unless the held weapon is itself used
    // as a melee weapon, else ps.weapon.
    uint ViewmodelWeapon(byte[] ps)
    {
        int state = BitConverter.ToInt32(ps, GL.playerState_s.weaponstate);
        uint held = BitConverter.ToUInt32(ps, GL.playerState_s.weapon);
        if ((BitConverter.ToUInt32(ps, GL.playerState_s.weapFlags) & 2) != 0 && state > 0x15 && state < 0x1e)
            return BitConverter.ToUInt32(ps, GL.playerState_s.offHandWeapon);
        if (state is 0x13 or 0x14 or 0x15 && !T6BgWeaponsPs.IsUseAsMeleeWeapon(game.WeaponDefs, held) && state != 0x15)
            return BitConverter.ToUInt32(ps, GL.playerState_s.meleeWeapon);
        return held;
    }
}
