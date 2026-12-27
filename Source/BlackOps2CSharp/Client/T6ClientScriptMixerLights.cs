using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Mixer lights: a script light with two parameter channels ("left" 0, "right" 1) that the cgame cross-fades and
// drives with hardcoded behaviours. gLightMixerPool (_mixerLight_t, 0x19c each) is allocated by allocatemixerlights
// (reference CScr_AllocateMixerLights 0047a9c0); makemixerlight gives a light entity the next mixer (the entity's
// lerp.u.primaryLight.mixerIndex is the 1-based pool index) and records the level notify that activates it.
// CG_RunMixerLights (t6mp 00574360, t6zm 006382c0) runs once per frame from CG_DrawActiveFrame after the predicted
// player entity: the mixer behaviour (robot), each unpaused channel's light behaviour (dominant = the channel at mixPos
// while no cross-fade runs), then an active cross-fade writes the blended colour / intensity / radius / fov into the
// light entity and flips mixPos when it ends, and last CG_HandleSpinnerLights (rotate time, spinner models).
//
// Every light behaviour of cg_hardcodedLightBehaviors (t6mp 00d46134, t6zm 00d3bfe4), the robot mixer behaviour and
// CG_HandleSpinnerLights are ported from the shipped binaries (the "reference" addresses are E:/GitHub/BlackOps2's and
// do not map to them); each t6zm routine is instruction-identical to its t6mp twin (build/t6-G-B6c-20261011/twin.log).
// Their random numbers are the cgame's flrand / irand over the client seed (ClientRandomSeed). Bit-exact with the t6mp
// routines over T6ClientMixerLightOracle (unicorn, Tests/ViewOracle/client_mixer_light_oracle.py; `client-mixer-lights`).
// The light state they leave is what CG_PrimaryLight reads next frame, so it reaches T6PrimaryLightPublication.
// PORT-OMITTED: SpotLightViewMatrix (t6mp 00472920) of a spinner light's slot, as in CG_PrimaryLight.
// ============================================================================
internal static class T6ClientScriptMixerLightBuiltins
{
    internal static readonly string[] BehaviorNames =
    [
        "lightbehavior_firecaster", "lightbehavior_fire_flicker", "lightbehavior_electrical_flicker",
        "lightbehavior_flicker_then_stop", "lightbehavior_generic_double_strobe", "lightbehavior_generic_strobe",
        "lightbehavior_light_off", "lightbehavior_light_solid", "lightbehavior_television",
        "lightbehavior_generic_flickering", "lightbehavior_generic_pulsing", "lightbehavior_explode_then_ficker"
    ];
    internal const int LightSolid = 7;   // cg_hardcodedLightBehaviors[7] is NULL

    internal static void Register()
    {
        // ===== t6mp 007bef60: CScr_AllocateMixerLights =====
        GscNatives.Register(0x007bef60, (GscBuiltinFunction)(instance =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007bef60).AllocateMixerLights(instance, GscVm.Scr_GetInt(instance, 0))));
        // ===== t6mp 007bf030: CScr_IsMixerLightBehaviorHardCoded =====
        GscNatives.Register(0x007bf030, (GscBuiltinFunction)(instance =>
        {
            uint name = GscVm.Scr_GetConstString(instance, 0);
            GscVm.Scr_AddInt(instance, BehaviorNames.Any(member => instance.scr_const![member] == name) ? 1 : 0);
        }));
        // ===== t6mp 007bf080: CScr_IsMixerBehaviorHardCoded =====
        GscNatives.Register(0x007bf080, (GscBuiltinFunction)(instance =>
            GscVm.Scr_AddInt(instance, GscVm.Scr_GetConstString(instance, 0) == instance.scr_const!["mixerbehavior_robot"] ? 1 : 0)));
        // ===== t6mp 007c3e60: CScr_MakeLightSlave =====
        // The loop looks for a mixer whose light is NULL and has this primary light index, reading the index
        // through that NULL: every mixer has its light, so it assigns nothing.
        GscNatives.Register(0x007c3e60, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c3e60);
            if (T6ClientScriptLightBuiltins.LightEntity(instance, world, reference, 0x007c3e60, null) is null) return;
            GscVm.Scr_GetInt(instance, 0);
        }));
        // ===== t6mp 007c7d90: CScr_MakeMixerLight =====
        GscNatives.Register(0x007c7d90, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c7d90);
            if (T6ClientScriptLightBuiltins.LightEntity(instance, world, reference, 0x007c7d90, null) is not { } entity) return;
            if (!T6ClientScriptLightBuiltins.IsLight(entity.Image)) { GscVm.Scr_Error(instance, NotALight(entity), false); return; }
            world.MakeMixerLight(reference.entnum, entity, GscVm.Scr_GetConstString(instance, 0));
        }));
        // ===== t6mp 007c7eb0: CScr_ActivateMixer =====
        Mixer(0x007c7eb0, (instance, world, mixer) => mixer.Activate(world.ClientTime));
        // ===== t6mp 007c84e0: CScr_SetMixerLightBehavior =====
        Mixer(0x007c84e0, (instance, world, mixer) =>
        {
            int side = Side(instance);
            uint name = GscVm.Scr_GetConstString(instance, 1);
            for (int index = 0; index < BehaviorNames.Length; ++index)
            {
                if (name != instance.scr_const![BehaviorNames[index]]) continue;
                mixer.Channels[side].Logic = index == LightSolid ? -1 : index;
                mixer.Channels[side].State = 0;
                return;
            }
            GscVm.Scr_Error(instance, $"Light behavior '{Text(instance, name)}' unknown.", false);
        });
        // ===== t6mp 007c8770: CScr_SetMixerBehavior =====
        Mixer(0x007c8770, (instance, world, mixer) =>
        {
            if (GscVm.Scr_GetConstString(instance, 0) == instance.scr_const!["mixerbehavior_robot"]) mixer.RobotLogic = true;
        });
        // ===== t6mp 007c8660: CScr_SetMixerExploderId =====
        Mixer(0x007c8660, (instance, world, mixer) => mixer.ExploderId = GscVm.Scr_GetInt(instance, 0));
        // ===== t6mp 007c88c0: CScr_SetMixerLightParam =====
        Mixer(0x007c88c0, (instance, world, mixer) =>
        {
            int side = Side(instance);
            uint index = unchecked((uint)GscVm.Scr_GetInt(instance, 1));
            if (index >= 0x11) { GscVm.Scr_Error(instance, "Please ensure light logic param number specified is in range 0 - 16\n", false); return; }
            if (Param(instance, 2, "Light logic parameter specified is of an invalid type.") is { } value)
                mixer.Channels[side].Params[index] = value;
        });
        // ===== t6mp 007c8ab0: CScr_SetMixerParam =====
        // Index 4 is one past p[4]: the word holding the mixer behaviour's state.
        Mixer(0x007c8ab0, (instance, world, mixer) =>
        {
            uint index = unchecked((uint)GscVm.Scr_GetInt(instance, 0));
            if (index >= 5) { GscVm.Scr_Error(instance, "Please ensure light logic param number specified is in range 0 - 4\n", false); return; }
            if (Param(instance, 1, "Mixer logic parameter specified is of an invalid type.") is { } value) mixer.P[index] = value;
        });
        // ===== t6mp 007c8c90 / 007c8dc0: CScr_SetMixerL2RRampSpeed / CScr_SetMixerR2LRampSpeed =====
        Mixer(0x007c8c90, (instance, world, mixer) => mixer.LtrRampTime = NotNegative((float)GscVm.Scr_GetFloat(instance, 0)));
        Mixer(0x007c8dc0, (instance, world, mixer) => mixer.RtlRampTime = NotNegative((float)GscVm.Scr_GetFloat(instance, 0)));
        // ===== t6mp 007c8ef0: CScr_SetMixerLightRotateTime =====
        Mixer(0x007c8ef0, (instance, world, mixer) => mixer.RotateTime = (float)GscVm.Scr_GetFloat(instance, 0));
        // ===== t6mp 007c9000: CScr_SetMixerLightIntensity =====
        Mixer(0x007c9000, (instance, world, mixer) =>
        { int side = Side(instance); mixer.Channels[side].Intensity = NotNegative((float)GscVm.Scr_GetFloat(instance, 1)); });
        // ===== t6mp 007c9150: CScr_SetMixerLightColor ===== (the exponent in color[3] stays)
        Mixer(0x007c9150, (instance, world, mixer) =>
        {
            int side = Side(instance);
            Span<float> color = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 1, color);
            color.CopyTo(mixer.Channels[side].Color);
        });
        // ===== t6mp 007c92b0: CScr_SetMixerLightExponent ===== clamped to 0..100, kept as a float in color[3]
        Mixer(0x007c92b0, (instance, world, mixer) =>
        { int side = Side(instance); mixer.Channels[side].Color[3] = Math.Clamp(GscVm.Scr_GetInt(instance, 1), 0, 100); });
        // ===== t6mp 007c93f0: CScr_SetMixerLightRadius =====
        Mixer(0x007c93f0, (instance, world, mixer) =>
        {
            int side = Side(instance);
            float radius = (float)GscVm.Scr_GetFloat(instance, 1);
            mixer.Channels[side].Radius = -radius >= 0f ? 0f : radius;
        });
        // ===== t6mp 007c9540: CScr_SetMixerLightFovRange =====
        // The fovs are kept in degrees (CG_RunMixerLights takes the cosines); no bound against the compiled light.
        Mixer(0x007c9540, (instance, world, mixer) =>
        {
            int side = Side(instance);
            var channel = mixer.Channels[side];
            float outer = (float)GscVm.Scr_GetFloat(instance, 1), inner;
            if (instance.gScrVmPub.outparamcount == 3)
            {
                inner = (float)GscVm.Scr_GetFloat(instance, 2);
                if (inner < -0.001f || outer + 0.001f <= inner)
                    GscVm.Scr_ParamError(instance, 2, "inner fov must be in the range of 0 to outer fov");
            }
            else inner = channel.FovInner - (outer + 0.001f) < 0f ? channel.FovInner : outer + 0.001f;
            channel.FovOuter = outer; channel.FovInner = inner;
        });
        // ===== t6mp 007c8280: CScr_SetMixerSpinModels =====
        Mixer(0x007c8280, (instance, world, mixer) =>
        {
            var parent = GscVm.Scr_GetEntityRef(instance, 0);
            mixer.SpinOnModel = ModelIndex(instance, world, 1, "Spin");
            mixer.SpinParent = parent.entnum;
            mixer.SpinOffModel = ModelIndex(instance, world, 2, "Spin");
            if (instance.gScrVmPub.outparamcount < 4) { GscVm.Scr_Error(instance, "parameter 4 does not exist", false); return; }
            if (GscVm.Scr_GetType(instance, 3) == 0) return;
            mixer.SpinFx = GscVm.Scr_GetInt(instance, 3);
            mixer.SpinTag = Text(instance, GscVm.Scr_GetConstLowercaseString(instance, 4));
        });
        // ===== t6mp 007c8030: CScr_SetMixerLightModels =====
        // The parent entity shows the on model while the light's intensity is at least 0.3, else the off model.
        Mixer(0x007c8030, (instance, world, mixer) =>
        {
            var parent = GscVm.Scr_GetEntityRef(instance, 0);
            mixer.OnModel = ModelIndex(instance, world, 1, "Light");
            mixer.ModelParent = parent.entnum;
            mixer.OffModel = ModelIndex(instance, world, 2, "Light");
            float intensity = BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(world.RequireEntity(mixer.Light).Image)[4..]);
            world.SetEntityModelIndex(mixer.ModelParent, !(intensity < T6ClientScriptWorld.MixerLight.Threshold) ? mixer.OnModel : mixer.OffModel);
        });
    }

    static float NotNegative(float value) => value < 0f ? 0f : value;
    static string Text(GscInstance instance, uint id) =>
        Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(id)).TrimEnd('\0');
    static string NotALight(T6ClientScriptWorld.Entity entity) => FormattableString.Invariant(
        $"MakeMixerLight can only be called on ents that have been turned into lights using the 'makelight' command.  Failed light is at ({entity.Origin.X:0.00}, {entity.Origin.Y:0.00}, {entity.Origin.Z:0.00})\n");

    // CG_IsLightAndHasMixer (reference 00489870) after the entity prologue.
    static void Mixer(uint address, Action<GscInstance, T6ClientScriptWorld, T6ClientScriptWorld.MixerLight> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            if (T6ClientScriptLightBuiltins.LightEntity(instance, world, reference, address, null) is not { } entity) return;
            if (!T6ClientScriptLightBuiltins.IsLight(entity.Image)) { GscVm.Scr_Error(instance, NotALight(entity), false); return; }
            int index = BinaryPrimitives.ReadInt32LittleEndian(T6ClientScriptLightBuiltins.LightState(entity.Image)[0x14..]);
            if (index == 0)
            {
                GscVm.Scr_Error(instance, "Attempt to call light mixer function on a light that doesn't have a mixer associated with it.", false);
                return;
            }
            body(instance, world, world.Mixer(index, address));
        }));

    // ===== CG_GetMixerLightSide (reference 00489b00) over parameter 0 =====
    // An integer: 1 when positive, else 0. A string: 0 for "left", else 1. Anything else 0.
    static int Side(GscInstance instance)
    {
        if (instance.gScrVmPub.outparamcount == 0) GscVm.Scr_Error(instance, "parameter 1 does not exist", false);
        int type = GscVm.Scr_GetType(instance, 0);
        if (type == 7) return GscVm.Scr_GetInt(instance, 0) > 0 ? 1 : 0;
        if (type != 2) return 0;
        return GscVm.Scr_GetConstString(instance, 0) != instance.scr_const!["left"] ? 1 : 0;
    }

    // A behaviour parameter: undefined is the "unset" float 0xff7fffff, a string its script string, a float, an int.
    static uint? Param(GscInstance instance, uint index, string invalid)
    {
        switch (GscVm.Scr_GetType(instance, index))
        {
            case 0: return T6ClientScriptWorld.MixerLight.Unset;
            case 2: return GscVm.Scr_GetConstString(instance, index);
            case 6: return BitConverter.SingleToUInt32Bits((float)GscVm.Scr_GetFloat(instance, index));
            case 7: return unchecked((uint)GscVm.Scr_GetInt(instance, index));
            default: GscVm.Scr_Error(instance, invalid, false); return null;
        }
    }

    // "" is 0, "*N" is N, else CG_GetModelIndex (004a0290): the received model of that name, a terminal script error
    // when there is none.
    static short ModelIndex(GscInstance instance, T6ClientScriptWorld world, uint index, string kind)
    {
        string name = Text(instance, GscVm.Scr_GetConstString(instance, index));
        if (name.Length == 0) return 0;
        if (name[0] == '*') return unchecked((short)T6.Content.LuiCod.LuiCodSeam.atoi(T6.Content.LuiCod.LuiCStr.Copy(Encoding.Latin1.GetBytes(name[1..]))));
        int model = world.ReceivedModelIndex(name);
        if (model < 0) GscVm.Scr_Error(instance, $"{kind} model '{name}' not precached\n", true);
        return unchecked((short)model);
    }
}

internal sealed partial class T6ClientScriptWorld
{
    // _lightParams_t (0x90): bPaused +0, color +4, intensity +0x14, radius +0x18, fovInner +0x1c, fovOuter +0x20,
    // pLightLogic +0x24, params +0x28 (0x60 bytes: p[0..23]; the television keeps two colours in p[16..22]),
    // state +0x88, nextState +0x8a, pMixer +0x8c.
    internal sealed class MixerChannel
    {
        internal bool Paused;
        internal readonly float[] Color = new float[4];   // rgb and the exponent
        internal float Intensity, Radius, FovInner, FovOuter;
        internal int Logic = -1;                          // index into cg_hardcodedLightBehaviors, -1 none
        internal readonly uint[] Params = new uint[24];   // lightLogicParams_t: int / float / script string bits
        internal short State, NextState;
        internal float F(int index) => BitConverter.UInt32BitsToSingle(Params[index]);
        internal void F(int index, float value) => Params[index] = BitConverter.SingleToUInt32Bits(value);
        internal int I(int index) => unchecked((int)Params[index]);
        internal void I(int index, int value) => Params[index] = unchecked((uint)value);
        internal bool IsUnset(int index) => Params[index] == MixerLight.Unset;
    }

    internal sealed class MixerLight
    {
        internal const uint Unset = 0xff7fffff;           // -FLT_MAX: a parameter the script left undefined
        internal const float Threshold = 0.3f;            // 3e99999a: the light counts as on above it
        internal int Light = -1;                          // pLight[0], the light entity
        internal uint Event;                              // gLightMixerEvents[i]
        internal readonly MixerChannel[] Channels = [new(), new()];
        internal float LtrRampTime, RtlRampTime, RotateTime;
        internal int NextRotateEndTime;                   // +0x144
        internal bool Active, RobotLogic, HasExploder;
        internal int StartCrossfadeTime, ExploderId;
        internal byte MixPos;
        internal readonly uint[] P = new uint[5];         // p[4] +0x148 and the word of `state` +0x158
        internal short State { get => unchecked((short)P[4]); set => P[4] = (P[4] & 0xffff0000u) | (ushort)value; }
        internal short OnModel, OffModel;                 // lightModels.onModelIndex / offModelIndex
        internal int ModelParent = -1;                    // lightModels.pParentEnt
        // spinnerModels (_lightModel_t +0x15c): state, on / off model, tagName, fxDef (the effect id), pParentEnt, the
        // client model entity it made (modelEntity[0]) and that entity's bolted effect (fxId[0]).
        internal short SpinState, SpinOnModel, SpinOffModel;
        internal int SpinParent = -1, SpinFx, SpinModelEntity = -1, SpinFxId;
        internal string? SpinTag;
        internal void Activate(int time) { if (!Active) { Active = true; StartCrossfadeTime = time; } }
    }

    MixerLight[]? mixerPool;
    int mixerCount;
    internal int MixerLightCount => mixerCount;

    internal MixerLight Mixer(int oneBased, uint address) =>
        mixerPool != null && (uint)(oneBased - 1) < (uint)mixerCount ? mixerPool[oneBased - 1]
            : throw new GscTrapException(address, $"Light mixer index {oneBased} is outside the mixer pool ({mixerCount})");

    // The random seed the cgame's flrand / irand step (t6mp 006d2690 / 0056b250 over 00d631f8, t6zm 005f8470 / 00498910
    // over 00d590d8): G_InitGame seeds it (t6mp 004a0ac0); the server game's own flrand / irand use the other seed
    // (t6mp 00d51934, t6zm 00d47834).
    ref uint ClientRandomSeed => ref game.holdrand_d631f8;

    // ===== CScr_AllocateMixerLights =====
    // gNumLightMixers = 0, the level notify listener registered, the pool allocated on the first call only and
    // zeroed for `count` mixers on every call (a later, larger count would overrun retail's hunk).
    internal void AllocateMixerLights(GscInstance instance, int count)
    {
        RequireGameplayPhase();
        mixerCount = 0;
        instance.gScrVmPub.notifyListeners[0] ??= (owner, name) => MixerLightNotify(instance, owner, name);
        if (count < 0) throw new GscTrapException(0x007bef60, $"allocatemixerlights({count})");
        if (mixerPool == null) mixerPool = new MixerLight[count];
        else if (count > mixerPool.Length)
            throw new GscTrapException(0x007bef60, $"allocatemixerlights({count}) after a pool of {mixerPool.Length}: retail clears past its allocation");
        for (int index = 0; index < count; ++index) mixerPool[index] = new();
    }

    // ===== CG_MixerLightNotifyListener (reference 0047a950) =====
    // A level notify (not the empty name) activates every inactive mixer made for that name.
    void MixerLightNotify(GscInstance instance, uint owner, uint name)
    {
        if (mixerPool == null || owner != instance.gScrVarPub.levelId || name == instance.scr_const!["_"]) return;
        int time = engine.cgArray?.time ?? 0;
        for (int index = 0; index < mixerCount; ++index)
            if (mixerPool[index].Event == name) mixerPool[index].Activate(time);
    }

    // ===== CScr_MakeMixerLight =====
    internal void MakeMixerLight(int number, Entity entity, uint notify)
    {
        if (mixerPool == null || mixerCount >= mixerPool.Length)
            throw new GscTrapException(0x007c7d90, $"makemixerlight: mixer {mixerCount} is past the pool allocatemixerlights made ({mixerPool?.Length ?? 0})");
        var mixer = mixerPool[mixerCount];
        mixer.Event = notify;
        ++mixerCount;
        BinaryPrimitives.WriteInt32LittleEndian(T6ClientScriptLightBuiltins.LightState(entity.Image)[0x14..], mixerCount);
        entity.Touch();
        mixer.Light = number;
    }

    // CG_FreeMixerLights (reference 0047ac10).
    partial void ClearMixerLights()
    {
        mixerPool = null; mixerCount = 0;
        game.clientInst.gScrVmPub.notifyListeners[0] = null;
    }

    // CG_GetModelIndex (004a0290): the index of the received model named `name` (case-insensitive), -1 without one.
    internal int ReceivedModelIndex(string name)
    {
        for (int index = 0; index < 0x200; ++index)
        {
            string model = Encoding.Latin1.GetString(engine.gameState.Get(0x436 + index));
            if (model.Length != 0 && model.Equals(name, StringComparison.OrdinalIgnoreCase)) return index;
        }
        return -1;
    }

    // centity.nextState.index of the entity a mixer shows its on / off model on.
    internal void SetEntityModelIndex(int number, short model)
    {
        var entity = RequireEntity(number);
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), model);
        entity.Touch();
    }

    Entity MixerLightEntity(MixerLight mixer)
    {
        var entity = FakeEntities.FindEntity(mixer.Light);
        if (entity == null) entities.TryGetValue(mixer.Light, out entity);
        return entity != null && T6ClientScriptLightBuiltins.IsLight(entity.Image) ? entity
            : throw new GscTrapException(0x00574360, $"The light entity {mixer.Light} of a light mixer was freed (retail writes into the freed centity)");
    }

    // The retail clamp of an elapsed fraction (comiss / jae, then the negated value against 0): 1 from 1 up, 0 for 0 and
    // below, the value itself between them; a NaN passes through.
    static float MixerFraction(float fraction)
    {
        float t = fraction - 1f >= 0f ? 1f : fraction;
        return -fraction >= 0f ? 0f : t;
    }

    // (cg.time - start) / duration, each converted to float first (cvtdq2ps).
    static float MixerElapsed(int time, int start, int duration) => ((float)time - (float)start) / (float)duration;

    // ===== CG_RunMixerLights (reference 0047b2a0; t6mp 00574360, t6zm 006382c0, instruction-identical) =====
    public void RunMixerLights(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (mixerPool == null || mixerCount == 0 || snapshot == null) return;
        int time = ClientTime;
        for (int index = 0; index < mixerCount; ++index)
        {
            var mixer = mixerPool[index];
            // pMixerLogic: cg_hardcodedMixerBehaviors[0] (robot) or none.
            if (mixer.RobotLogic) RobotMixerBehavior(mixer, time);
            for (int side = 0; side < 2; ++side)
            {
                var channel = mixer.Channels[side];
                if (!channel.Paused && channel.Logic >= 0)
                    RunLightBehavior(runtime, mixer, channel, time, side == mixer.MixPos && !mixer.Active);
            }
            if (mixer.Active)
            {
                byte position = mixer.MixPos;
                float ramp = position == 0 ? mixer.LtrRampTime : mixer.RtlRampTime;
                float fraction = 1f;
                int milliseconds = T6GrenadeMath.Cvttss2si(ramp * 1000f);
                if (milliseconds == 0) mixer.Active = false;
                else
                {
                    float progress = MixerElapsed(time, mixer.StartCrossfadeTime, milliseconds);
                    fraction = progress - 1f >= 0f ? 1f : progress;
                    // 00574486: comiss -progress, 0; jb (an unordered compare too) -> the end test, else 0.
                    if (!(-progress >= 0f)) { if (fraction == 1f) mixer.Active = false; }
                    else fraction = 0f;
                }
                if (position != 0) fraction = 1f - fraction;
                MixerChannel left = mixer.Channels[0], right = mixer.Channels[1];
                float Blend(float from, float to) => (to - from) * fraction + from;
                float fovInner = Blend(left.FovInner, right.FovInner), fovOuter = Blend(left.FovOuter, right.FovOuter);
                float radius = Blend(left.Radius, right.Radius), intensity = Blend(left.Intensity, right.Intensity);
                MixerThresholdSwitch(runtime, mixer, mixer.Channels[position].Intensity, intensity);
                var lightEntity = MixerLightEntity(mixer);
                var u = T6ClientScriptLightBuiltins.LightState(lightEntity.Image);
                // Retail packs the blended exponent as the fourth colour channel (* 255, clamped) and does not
                // restore the byte: any blended exponent of 1 or more leaves 255 in the light.
                T6ClientScriptLightBuiltins.PackRgba(Blend(left.Color[0], right.Color[0]), Blend(left.Color[1], right.Color[1]),
                    Blend(left.Color[2], right.Color[2]), Blend(left.Color[3], right.Color[3]), u);
                BitConverter.TryWriteBytes(u[4..], !(intensity >= 0f) ? 0f : intensity);
                BitConverter.TryWriteBytes(u[8..], radius);
                BitConverter.TryWriteBytes(u[0x10..], SpawnLibm.cosf(fovInner * GscBuiltinsCommon.DEG2RAD * 0.5f));
                BitConverter.TryWriteBytes(u[0xc..], SpawnLibm.cosf(fovOuter * GscBuiltinsCommon.DEG2RAD * 0.5f));
                lightEntity.Touch();
                if (!mixer.Active) mixer.MixPos = (byte)(mixer.MixPos == 0 ? 1 : 0);
            }
            HandleSpinnerLights(runtime, mixer, time);
        }
    }

    // CG_TurnOnMixerExploder / CG_TurnOffMixerExploder (t6mp 00664450 / 00544d80, t6zm 005844c0 / 00451300): the
    // light-loop exploder callbacks of clientscripts/mp/_fx with |exploderID|, once per change.
    void TurnMixerExploder(T6ClientScriptRuntime runtime, MixerLight mixer, bool on)
    {
        if (mixer.ExploderId == 0 || mixer.HasExploder == on) return;
        mixer.HasExploder = on;
        int id = mixer.ExploderId;
        GscVm.Scr_AddInt(runtime.Instance, (id ^ id >> 31) - (id >> 31));
        runtime.ExecuteCallback(on ? "playLightLoopExploder" : "stopLightLoopExploder", 1);
    }

    // ===== CG_HandleMixerIntensityThresholdChanges (reference 0047ad40), also inlined in CG_RunMixerLights =====
    // Off when the old intensity is above the threshold and the new one is not; on when the old one is not and the new
    // one is above (ordered compares: a NaN switches nothing). The light-model parent shows the off / on model.
    void MixerThresholdSwitch(T6ClientScriptRuntime runtime, MixerLight mixer, float oldIntensity, float newIntensity)
    {
        short model;
        if (oldIntensity > MixerLight.Threshold && MixerLight.Threshold >= newIntensity)
        {
            TurnMixerExploder(runtime, mixer, false);
            model = mixer.OffModel;
        }
        else if (MixerLight.Threshold >= oldIntensity && newIntensity > MixerLight.Threshold)
        {
            TurnMixerExploder(runtime, mixer, true);
            model = mixer.OnModel;
        }
        else return;
        if (mixer.ModelParent >= 0 && model != 0) SetEntityModelIndex(mixer.ModelParent, model);
    }

    // The dominant channel's write of the light's intensity word (nextState.lerp.u + 4).
    void WriteMixerLightIntensity(MixerLight mixer, float intensity)
    {
        var light = MixerLightEntity(mixer);
        BitConverter.TryWriteBytes(T6ClientScriptLightBuiltins.LightState(light.Image)[4..], intensity);
        light.Touch();
    }

    // ===== CG_SetMixerLightIntensity (t6mp 00706360, t6zm 00445fc0; reference 0047ada0) =====
    // Below 0 (or NaN) is 0. A dominant channel first crosses the on / off threshold, then writes the light's intensity.
    void SetMixerLightIntensity(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, float intensity, bool dominant)
    {
        if (!(intensity >= 0f)) intensity = 0f;
        if (dominant)
        {
            MixerThresholdSwitch(runtime, mixer, channel.Intensity, intensity);
            WriteMixerLightIntensity(mixer, intensity);
        }
        channel.Intensity = intensity;
    }

    // CG_PlaySound(localClientNum, &light->pose.origin, 0, false, 1.0, SL_ConvertToString(alias)) of a behaviour's
    // p[9] sound alias: a one-shot on the world sound entity at the light.
    void PlayMixerLightSound(T6ClientScriptRuntime runtime, MixerLight mixer, uint alias)
    {
        uint hash = T6SndEmitterCommands.HashName(runtime.Instance.sl.SL_ConvertToString(alias).ToArray());
        if (hash != 0) AudioContext.PlayOneShot(new(0, 0x3fe, hash, MixerLightEntity(mixer).Origin, 0, 1));
    }

    // cg_hardcodedLightBehaviors (t6mp 00d46134, t6zm 00d3bfe4), each (mixer, lightParams, cg, dominant). Index 7
    // (light_solid) is NULL: CScr_SetMixerLightBehavior stores no logic for it.
    internal void RunLightBehavior(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        switch (channel.Logic)
        {
            case 0: RandomFlicker(runtime, FlickerKind.Firecaster, mixer, channel, time, dominant); return;         // t6mp 00498a00, t6zm 0067e0f0
            case 1: RandomFlicker(runtime, FlickerKind.FireFlicker, mixer, channel, time, dominant); return;        // t6mp 00598560 -> 005bc8c0, t6zm 006fe910 -> 005c0ec0
            case 2: RandomFlicker(runtime, FlickerKind.ElectricalFlicker, mixer, channel, time, dominant); return;  // t6mp 0050aba0, t6zm 00703670
            case 3: FlickerThenStop(runtime, mixer, channel, time, dominant); return;                               // t6mp 0052bb50, t6zm 0060bed0
            case 4: Strobe(runtime, mixer, channel, time, dominant, 0.05f); return;                                 // t6mp 00512580, t6zm 0054a0e0
            case 5: Strobe(runtime, mixer, channel, time, dominant, 0.1f); return;                                  // t6mp 00587bd0, t6zm 006a06e0
            case 6: LightOff(runtime, mixer, channel, dominant); return;                                            // t6mp 00570c20, t6zm 00599bb0
            case 8: Television(runtime, mixer, channel, time, dominant); return;                                    // t6mp 004d7050, t6zm 006bc5a0
            case 9: GenericFlickering(runtime, mixer, channel, time, dominant); return;                             // t6mp 004f6350, t6zm 00473a90
            case 10: GenericPulsing(runtime, mixer, channel, time, dominant); return;                               // t6mp 005d8fd0, t6zm 006d3a00
            case 11: ExplodeThenFlicker(runtime, mixer, channel, time, dominant); return;                           // t6mp 00419180, t6zm 006736b0
            default: throw new GscTrapException(0x00574360, $"Light behaviour index {channel.Logic} has no cg_hardcodedLightBehaviors entry");
        }
    }

    // ===== light_off_light_behavior (t6mp 00570c20; reference 00479c50) =====
    // The channel goes dark (a dominant one crosses the threshold and darkens the light), its colour becomes black with
    // the light's exponent, the dominant light takes that colour (exponent byte restored), and the logic removes itself.
    void LightOff(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, bool dominant)
    {
        if (dominant)
        {
            MixerThresholdSwitch(runtime, mixer, channel.Intensity, 0f);
            WriteMixerLightIntensity(mixer, 0f);
        }
        channel.Intensity = 0f;
        var u = T6ClientScriptLightBuiltins.LightState(MixerLightEntity(mixer).Image);
        byte exponent = u[3];
        channel.Color[0] = channel.Color[1] = channel.Color[2] = 0f;
        channel.Color[3] = exponent;
        if (dominant)
        {
            T6ClientScriptLightBuiltins.PackRgba(0f, 0f, 0f, exponent, u);
            u[3] = exponent;
        }
        channel.Logic = -1;
    }

    // ===== The random-intensity flickers: firecaster (t6mp 00498a00), fire_flicker (t6mp 005bc8c0 through the 00598560
    //       thunk), electrical_flicker (t6mp 0050aba0) =====
    // An unset p[9] (the sound alias string) becomes 0. State 0 starts from the channel intensity (p[15]); firecaster
    // keeps it as its base (p[11]), the flickers default p[0] / p[1] (the duration range: electrical 0.02 / 0.1 s, fire
// 0.1 / 0.2 s; ordered ascending) and p[2] /
    // p[3] (the target range). States 0 and 2 then roll the target p[12] (firecaster: flrand(0.63 * p[11], 1.2 * p[11])),
    // the start time p[14] = cg.time and the duration p[13] = (int)(flrand(range) * 1000) (firecaster: 2 .. 5 s), at least
    // 1, state 3. State 3 sets the intensity to p[15] + (p[12] - p[15]) * t, t the clamped elapsed fraction; at t == 1 the
    // state is 2, p[15] the intensity, and a nonzero p[9] plays that alias at the light.
    enum FlickerKind { Firecaster, FireFlicker, ElectricalFlicker }

    void RandomFlicker(T6ClientScriptRuntime runtime, FlickerKind kind, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        if (channel.IsUnset(9)) channel.Params[9] = 0;
        switch (channel.State)
        {
            case 0:
                if (kind == FlickerKind.Firecaster)
                    channel.F(11, channel.Intensity);
                else
                {
                    bool electrical = kind == FlickerKind.ElectricalFlicker;
                    if (channel.IsUnset(0)) channel.Params[0] = electrical ? 0x3ca3d70au : 0x3dcccccdu;   // 0.02 / 0.1
                    if (channel.IsUnset(1)) channel.Params[1] = electrical ? 0x3dcccccdu : 0x3e4ccccdu;   // 0.1 / 0.2
                    if (channel.F(0) > channel.F(1)) (channel.Params[0], channel.Params[1]) = (channel.Params[1], channel.Params[0]);
                    if (channel.IsUnset(2)) channel.Params[2] = electrical ? 0x3e800000u : 0x3f000000u;   // 0.25 / 0.5
                    if (channel.IsUnset(3)) channel.F(3, 1.0f);
                }
                channel.F(15, channel.Intensity);
                goto case 2;
            case 2:
            {
                ref uint seed = ref ClientRandomSeed;
                double duration;
                if (kind == FlickerKind.Firecaster)
                {
                    float baseIntensity = channel.F(11);
                    channel.F(12, (float)T6GrenadeMath.FlrandX87(ref seed, baseIntensity * BitConverter.UInt32BitsToSingle(0x3f2147ae),
                        baseIntensity * BitConverter.UInt32BitsToSingle(0x3f99999a)));
                    channel.I(14, time);
                    duration = T6GrenadeMath.FlrandX87(ref seed, 2.0f, 5.0f) * 1000.0;
                }
                else
                {
                    channel.F(12, (float)T6GrenadeMath.FlrandX87(ref seed, channel.F(2), channel.F(3)));
                    channel.I(14, time);
                    duration = T6GrenadeMath.FlrandX87(ref seed, channel.F(0), channel.F(1)) * 1000.0;
                }
                int ms = T6PmoveMath.Ftol(duration);                   // __ftol2_sse (t6mp 00a74ee0): cvttsd2si
                channel.I(13, ms == 0 ? 1 : ms);
                channel.State = 3;
                goto case 3;
            }
            case 3:
            {
                float t = MixerFraction(MixerElapsed(time, channel.I(14), channel.I(13)));
                SetMixerLightIntensity(runtime, mixer, channel, (channel.F(12) - channel.F(15)) * t + channel.F(15), dominant);
                if (t != 1.0f) return;
                channel.State = 2;
                channel.F(15, channel.Intensity);
                if (channel.Params[9] != 0) PlayMixerLightSound(runtime, mixer, channel.Params[9]);
                return;
            }
        }
    }

    // ===== flicker_then_stop_light_behavior (t6mp 0052bb50, t6zm 0060bed0) =====
    // fire_flicker for p[6] seconds (default 2) from the first frame the channel is dominant, then dark and no logic.
    // State 0 defaults p[6] and clears the stop time p[11]; a dominant channel without a stop time takes
    // (int)(p[6] * 1000 + cg.time); once cg.time reaches a nonzero stop time the intensity is set to 0.
    void FlickerThenStop(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        if (channel.State == 0)
        {
            if (channel.IsUnset(6)) channel.F(6, 2.0f);
            channel.I(11, 0);
        }
        else
        {
            if (dominant && channel.I(11) == 0)
                channel.I(11, T6GrenadeMath.Cvttss2si(channel.F(6) * 1000f + (float)time));
            if (channel.I(11) != 0 && time >= channel.I(11))
            {
                SetMixerLightIntensity(runtime, mixer, channel, 0f, dominant);
                channel.Logic = -1;
                return;
            }
        }
        RandomFlicker(runtime, FlickerKind.FireFlicker, mixer, channel, time, dominant);
    }

    // ===== generic_strobe_light_behavior (t6mp 00587bd0) / generic_double_strobe_light_behavior (t6mp 00512580) =====
    // p[0] the dark time (default 0.1 s), p[1] the lit time (default 0.1 s; 0.05 s for the double strobe), p[11] an
    // optional start delay; p[14] keeps the lit intensity and p[15] the next switch time.
    void Strobe(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant, float litDefault)
    {
        switch (channel.State)
        {
            case 0:
                if (channel.IsUnset(0)) channel.F(0, 0.1f);
                if (channel.IsUnset(1)) channel.F(1, litDefault);
                channel.F(14, channel.Intensity);
                if (!channel.IsUnset(11))
                {
                    channel.I(15, time - T6GrenadeMath.Cvttss2si(channel.F(11) * -1000f));
                    channel.State = 1;
                    return;
                }
                goto case 2;
            case 2:
                channel.I(15, T6GrenadeMath.Cvttss2si(channel.F(0) * 1000f + (float)time));
                if (dominant)
                {
                    MixerThresholdSwitch(runtime, mixer, channel.Intensity, 0f);
                    WriteMixerLightIntensity(mixer, 0f);
                }
                channel.Intensity = 0f;
                channel.State = 3; channel.NextState = 4;
                return;
            case 1:
                if (channel.I(15) < time) channel.State = 2;
                return;
            case 3:
                if (channel.I(15) <= time) channel.State = channel.NextState;
                return;
            case 4:
                channel.I(15, T6GrenadeMath.Cvttss2si(channel.F(1) * 1000f + (float)time));
                SetMixerLightIntensity(runtime, mixer, channel, channel.F(14), dominant);
                channel.State = 3; channel.NextState = 2;
                return;
        }
    }

    // ===== television_light_behavior (t6mp 004d7050, t6zm 006bc5a0) =====
    // Intensity: state 0 keeps the channel intensity as the base p[0]; states 0 / 2 roll a target p[1] = flrand(0.7 *
    // base, 1.2 * base), keep the start intensity p[4] and time p[2], and a duration p[3] = (int)(flrand(0.3, 1.2) * 1000)
    // ms (at least 1); state 3 sets p[4] + (p[1] - p[4]) * t and is 2 again at t == 1.
    // Colour, by nextState: 0 / 4 keep the channel colour in p[16..19], roll each target channel p[20..22] =
    // flrand(0.5, 1.0), the start time p[5] and a duration p[6] = (int)(flrand(0.3, 1.2) * 1000) ms (0 is not raised:
    // the fraction is then +-inf or NaN), nextState 5; 5 blends the colour, its fourth channel the light's exponent;
    // the dominant light takes it (Byte4PackRgba, exponent byte restored); at t == 1 nextState is 4.
    void Television(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        ref uint seed = ref ClientRandomSeed;
        switch (channel.State)
        {
            case 0:
                channel.F(0, channel.Intensity);
                goto case 2;
            case 2:
            {
                float baseIntensity = channel.F(0);
                channel.F(1, (float)T6GrenadeMath.FlrandX87(ref seed, baseIntensity * BitConverter.UInt32BitsToSingle(0x3f333333),
                    baseIntensity * BitConverter.UInt32BitsToSingle(0x3f99999a)));
                channel.F(4, channel.Intensity);
                channel.I(2, time);
                int ms = T6PmoveMath.Ftol(T6GrenadeMath.FlrandX87(ref seed, 0.3f, 1.2f) * 1000.0);
                channel.I(3, ms);
                if (ms == 0) channel.I(3, 1);
                channel.State = 3;
                goto case 3;
            }
            case 3:
            {
                float start = channel.F(4);
                float t = MixerFraction(MixerElapsed(time, channel.I(2), channel.I(3)));
                SetMixerLightIntensity(runtime, mixer, channel, (channel.F(1) - start) * t + start, dominant);
                if (t == 1f) channel.State = 2;
                break;
            }
        }
        if (channel.NextState is 0 or 4)
        {
            for (int k = 0; k < 4; ++k) channel.F(16 + k, channel.Color[k]);
            for (int k = 0; k < 3; ++k) channel.F(20 + k, (float)T6GrenadeMath.FlrandX87(ref seed, 0.5f, 1.0f));
            channel.I(5, time);
            channel.I(6, T6PmoveMath.Ftol(T6GrenadeMath.FlrandX87(ref seed, 0.3f, 1.2f) * 1000.0));
            channel.NextState = 5;
        }
        else if (channel.NextState != 5) return;
        float fraction = MixerFraction(MixerElapsed(time, channel.I(5), channel.I(6)));
        var u = T6ClientScriptLightBuiltins.LightState(MixerLightEntity(mixer).Image);
        byte exponent = u[3];
        for (int k = 0; k < 3; ++k) channel.Color[k] = (channel.F(20 + k) - channel.F(16 + k)) * fraction + channel.F(16 + k);
        channel.Color[3] = exponent;
        if (dominant)
        {
            T6ClientScriptLightBuiltins.PackRgba(channel.Color[0], channel.Color[1], channel.Color[2], channel.Color[3], u);
            u[3] = exponent;
        }
        if (fraction == 1f) channel.NextState = 4;
    }

    // ===== generic_flickering_light_behavior (t6mp 004f6350, t6zm 00473a90) =====
    // Bursts: p[14] = irand(p[4], p[5]) flickers (defaults 1 / 10), each a flrand(p[2], p[3]) intensity (defaults 0 /
    // 0.3) while the intensity is above half the base p[15] (else the base), held flrand(p[0], p[1]) s (defaults 0.05 /
    // 0.1); after the burst the base again for flrand(p[11], p[12]) s (defaults 0.2 / 1.5). p[13] is the next switch
    // time; a nonzero p[9] (unset is 0) plays that alias at the light when a burst starts.
    void GenericFlickering(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        ref uint seed = ref ClientRandomSeed;
        if (channel.IsUnset(9)) channel.Params[9] = 0;
        switch (channel.State)
        {
            case 0:
                if (channel.IsUnset(11)) channel.F(11, 0.2f);
                if (channel.IsUnset(12)) channel.F(12, 1.5f);
                if (channel.IsUnset(0)) channel.F(0, 0.05f);
                if (channel.IsUnset(1)) channel.F(1, 0.1f);
                if (channel.IsUnset(2)) channel.F(2, 0f);
                if (channel.IsUnset(3)) channel.F(3, 0.3f);
                if (channel.IsUnset(4)) channel.F(4, 1f);
                if (channel.IsUnset(5)) channel.F(5, 10f);
                channel.F(15, channel.Intensity);
                goto case 2;
            case 2:
                channel.I(14, T6GrenadeMath.Irand(ref seed, T6GrenadeMath.Cvttss2si(channel.F(4)), T6GrenadeMath.Cvttss2si(channel.F(5))));
                channel.NextState = 3;
                if (channel.Params[9] != 0) PlayMixerLightSound(runtime, mixer, channel.Params[9]);
                goto case 3;
            case 3:
            {
                float value = channel.Intensity > channel.F(15) * 0.5f
                    ? (float)T6GrenadeMath.FlrandX87(ref seed, channel.F(2), channel.F(3)) : channel.F(15);
                SetMixerLightIntensity(runtime, mixer, channel, value, dominant);
                channel.I(14, channel.I(14) - 1);
                channel.I(13, time - T6PmoveMath.Ftol(T6GrenadeMath.FlrandX87(ref seed, channel.F(0), channel.F(1)) * -1000.0));
                channel.State = 4;
                goto case 4;
            }
            case 4:
                if (time > channel.I(13))
                    channel.State = channel.NextState == 3 && channel.I(14) == 0 ? (short)5 : channel.NextState;
                return;
            case 5:
                SetMixerLightIntensity(runtime, mixer, channel, channel.F(15), dominant);
                channel.I(13, time - T6PmoveMath.Ftol(T6GrenadeMath.FlrandX87(ref seed, channel.F(11), channel.F(12)) * -1000.0));
                channel.State = 4; channel.NextState = 2;
                return;
        }
    }

    // t6mp 0065c010 (t6zm 0054c0e0): *value = from + (to - from) * t, t the clamped fraction of (time - start) / duration;
    // returns t.
    static float MixerLerp(int time, int start, int duration, float from, float to, out float value)
    {
        float t = MixerFraction(MixerElapsed(time, start, duration));
        value = (to - from) * t + from;
        return t;
    }

    // ===== generic_pulsing_light_behavior (t6mp 005d8fd0, t6zm 006d3a00) =====
    // From the base p[12] (the channel intensity at state 0) down to 0 over p[4] s (default 0.3), hold p[0] s (default
    // 0.25), up again over p[5] s (default 0.3), then hold p[3] s when it is above 0 (default 0); p[11] an optional
    // start delay; p[13] / p[14] the switch / start times. State 8 (p[1], default 0.75) is not reached by the routine.
    void GenericPulsing(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        float value;
        switch (channel.State)
        {
            case 0:
                channel.F(12, channel.Intensity);
                if (channel.IsUnset(0)) channel.F(0, 0.25f);
                if (channel.IsUnset(1)) channel.F(1, 0.75f);
                if (channel.IsUnset(4)) channel.F(4, 0.3f);
                if (channel.IsUnset(5)) channel.F(5, 0.3f);
                if (channel.IsUnset(3)) channel.F(3, 0f);
                if (!channel.IsUnset(11))
                {
                    channel.State = 1;
                    channel.I(14, time - T6GrenadeMath.Cvttss2si(channel.F(11) * -1000f));
                    return;
                }
                goto case 2;
            case 1:
                if (time > channel.I(14)) channel.State = 2;
                return;
            case 2:
                channel.I(14, time);
                channel.State = 3;
                goto case 3;
            case 3:
            {
                float t = MixerLerp(time, channel.I(14), T6GrenadeMath.Cvttss2si(channel.F(4) * 1000f), channel.F(12), 0f, out value);
                SetMixerLightIntensity(runtime, mixer, channel, value, dominant);
                if (t == 1f) channel.State = 9;
                return;
            }
            case 4:
                channel.I(14, time);
                channel.State = 5;
                goto case 5;
            case 5:
            {
                float t = MixerLerp(time, channel.I(14), T6GrenadeMath.Cvttss2si(channel.F(5) * 1000f), 0f, channel.F(12), out value);
                SetMixerLightIntensity(runtime, mixer, channel, value, dominant);
                if (t == 1f) channel.State = channel.F(3) > 0f ? (short)6 : (short)2;
                return;
            }
            case 6:
                channel.I(13, T6GrenadeMath.Cvttss2si(channel.F(3) * 1000f + (float)time));
                channel.State = 7; channel.NextState = 2;
                return;
            case 7:
                if (time > channel.I(13)) channel.State = channel.NextState;
                return;
            case 8:
                channel.I(13, T6GrenadeMath.Cvttss2si(channel.F(1) * 1000f + (float)time));
                channel.State = 7; channel.NextState = 2;
                return;
            case 9:
                channel.I(13, T6GrenadeMath.Cvttss2si(channel.F(0) * 1000f + (float)time));
                channel.State = 7; channel.NextState = 4;
                return;
        }
    }

    // ===== explode_then_flicker_light_behavior (t6mp 00419180, t6zm 006736b0) =====
    // The flash p[8] (default 0.8) at once; from the first dominant frame it holds p[6] s (default 2), then falls to
    // p[2] (default 0.5) over p[7] s (default 1) and hands the channel to fire_flicker (state 0, the same parameters).
    void ExplodeThenFlicker(T6ClientScriptRuntime runtime, MixerLight mixer, MixerChannel channel, int time, bool dominant)
    {
        switch (channel.State)
        {
            case 0:
                if (channel.IsUnset(8)) channel.F(8, 0.8f);
                if (channel.IsUnset(7)) channel.F(7, 1f);
                if (channel.IsUnset(6)) channel.F(6, 2f);
                if (channel.IsUnset(2)) channel.F(2, 0.5f);
                SetMixerLightIntensity(runtime, mixer, channel, channel.F(8), dominant);
                channel.State = 3;
                goto case 3;
            case 3:
                if (!dominant) return;
                channel.I(14, T6GrenadeMath.Cvttss2si(channel.F(6) * 1000f + (float)time));
                channel.State = 4;
                return;
            case 4:
                if (time > channel.I(14)) channel.State = 5;
                return;
            case 5:
                channel.I(13, time);
                channel.I(14, T6GrenadeMath.Cvttss2si(channel.F(7) * 1000f));
                channel.State = 6;
                goto case 6;
            case 6:
            {
                float t = MixerFraction(MixerElapsed(time, channel.I(13), channel.I(14)));
                float flash = channel.F(8);
                SetMixerLightIntensity(runtime, mixer, channel, (channel.F(2) - flash) * t + flash, dominant);
                if (t == 1f) channel.State = 7;
                return;
            }
            case 7:
                channel.State = 0;
                channel.Logic = 1;   // pLightLogic = fire_flicker (t6mp 00598560)
                return;
        }
    }

    // ===== robot_mixer_behavior (t6mp 0055a510, t6zm 00636010; cg_hardcodedMixerBehaviors[0]) =====
    // Cross-fades the mixer at random: state 0 picks the next time p[2] = cg.time + (int)(flrand(p[0], p[1]) * 1000)
    // (the x87 product of the -1000 constant, subtracted), state 2; once cg.time is past it the mixer is activated (if
    // inactive, from cgArray->time) and the state is 0 again. p[0] / p[1] are read as floats whatever the script stored.
    internal void RobotMixerBehavior(MixerLight mixer, int time)
    {
        switch (mixer.State)
        {
            case 0:
            {
                double delay = T6GrenadeMath.FlrandX87(ref ClientRandomSeed, BitConverter.UInt32BitsToSingle(mixer.P[0]),
                    BitConverter.UInt32BitsToSingle(mixer.P[1])) * -1000.0;
                mixer.P[2] = unchecked((uint)(time - T6PmoveMath.Ftol(delay)));
                mixer.State = 2;
                return;
            }
            case 2:
                if (time <= unchecked((int)mixer.P[2])) return;
                mixer.Activate(engine.cgArray?.time ?? time);
                mixer.State = 0;
                return;
        }
    }

    // ===== CG_HandleSpinnerLights (t6mp 0054fbf0, t6zm 006ddce0; reference 0047af20) =====
    // Rotate time (a nonzero setmixerlightrotatetime, NaN included): once cg.time is past nextRotateEndTime the light
    // entity is turned one full yaw (+360 from its pose angles) over rotateTime s through CScriptMover_Rotate (t6mp
    // 007c4ca0, accel / decel 0), and nextRotateEndTime = cg.time + (int)(rotateTime * 1000). Every frame the light's
    // refdef slot then takes -forward of the light's angle trajectory at cg.time (trBase for a stationary type) as its
    // direction, whatever the compiled rotation limit (CG_PrimaryLight ran earlier this frame).
    // Spinner models (setmixerspinmodels): a state machine on the light's intensity against 0.3 that swaps a client model
    // entity on the spin parent between the on model (with its bolted effect) and the off model, and keeps the on model
    // facing the light's yaw + 180.
    internal void HandleSpinnerLights(T6ClientScriptRuntime runtime, MixerLight mixer, int time)
    {
        if (!(mixer.RotateTime == 0f))
        {
            var light = MixerLightEntity(mixer);
            if (time > mixer.NextRotateEndTime)
            {
                float rotateTime = mixer.RotateTime;
                mixer.NextRotateEndTime = time - T6GrenadeMath.Cvttss2si(rotateTime * -1000f);
                Vector3 target = new(light.Angles.X, light.Angles.Y + 360f, light.Angles.Z);
                MoverRotate(light, FindClientCent(mixer.Light), target, rotateTime, 0f, 0f);
            }
            SpinnerLightDirection(light);
        }
        if (mixer.SpinOnModel == 0) return;
        float intensity = BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(MixerLightEntity(mixer).Image)[4..]);
        switch (mixer.SpinState)
        {
            case 0:
                mixer.SpinState = intensity >= MixerLight.Threshold ? (short)1 : (short)3;
                return;
            case 1:
                DeleteLightModels(runtime, mixer);
                CreateLightModelsAndFX(mixer, mixer.SpinOnModel, mixer.SpinFx, mixer.SpinTag);
                mixer.SpinState = 2;
                goto case 2;
            case 2:
            {
                intensity = BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(MixerLightEntity(mixer).Image)[4..]);
                if (MixerLight.Threshold > intensity) { mixer.SpinState = 3; return; }
                if (mixer.SpinModelEntity < 0) return;
                var model = SpinnerModelEntity(mixer);
                // t6mp 005ead90 (t6zm 0050e370): a stationary angle trajectory at the angles, and the pose angles.
                Vector3 angles = new(model.Angles.X, MixerLightEntity(mixer).Angles.Y + 180f, model.Angles.Z);
                var image = model.Image.AsSpan();
                int apos = GL.entityState_s.lerp + GL.LerpEntityState.apos;
                image.Slice(apos, GL.trajectory_t.Size).Clear();
                WriteVector(image, apos + GL.trajectory_t.trBase, angles);
                model.Angles = angles;
                model.Touch();
                return;
            }
            case 3:
                DeleteLightModels(runtime, mixer);
                CreateLightModelsAndFX(mixer, mixer.SpinOffModel, 0, null);
                mixer.SpinState = 4;
                goto case 4;
            case 4:
                intensity = BitConverter.ToSingle(T6ClientScriptLightBuiltins.LightState(MixerLightEntity(mixer).Image)[4..]);
                if (intensity >= MixerLight.Threshold) mixer.SpinState = 1;
                return;
        }
    }

    // cg.refdef.primaryLights[nextState.index].dir = -forward(angles): AngleVectors (t6mp 0056bdc0) of the angle
    // trajectory at cg.time. PORT-OMITTED with it, as in CG_PrimaryLight: SpotLightViewMatrix (t6mp 00472920; the engine
    // builds its own shadow view from the published direction). A slot no script light wrote yet still holds the
    // compiled light (R_InitPrimaryLights).
    void SpinnerLightDirection(Entity light)
    {
        var cg = engine.cgArray ?? throw new GscTrapException(0x0054fbf0, "CG_HandleSpinnerLights has no cgame owner.");
        var dvars = engine.Dvars ?? throw new GscTrapException(0x0054fbf0, "CG_HandleSpinnerLights has no client dvar owner.");
        var apos = Trajectory(light.Image, GL.LerpEntityState.apos);
        Vector3 angles = apos.Type is 0 or 1 or 14 or 10 ? apos.Base
            : T6MissilePresentation.Evaluate(apos, cg.time, name => dvars.GetFloat(dvars.FindVar(Encoding.Latin1.GetBytes(name))));
        Span<float> euler = stackalloc float[3] { angles.X, angles.Y, angles.Z }, forward = stackalloc float[3];
        GscVmMath.AngleVectors(euler, forward, default, default);
        Vector3 dir = new(-forward[0], -forward[1], -forward[2]);
        int index = T6ClientScriptLightBuiltins.LightIndex(light.Image);
        if (!scriptPrimaryLights.TryGetValue(index, out var slot))
        {
            var compiled = ComPrimaryLight(index, 0x0054fbf0);
            slot = new(compiled.Color, null, null, compiled.Radius, compiled.CosHalfFovOuter, compiled.CosHalfFovInner, compiled.Exponent);
        }
        scriptPrimaryLights[index] = slot with { Dir = dir };
    }

    Entity SpinnerModelEntity(MixerLight mixer) => FakeEntities.FindEntity(mixer.SpinModelEntity) ??
        throw new GscTrapException(0x0054fbf0, $"The spinner model entity {mixer.SpinModelEntity} of a light mixer was freed (retail writes into the freed centity)");

    // ===== CG_DeleteLightModels (t6mp 005083f0, t6zm 005d4f00) =====
    // The model entity: flag 0x800 cleared (t6zm only when its 004bfb00(0) holds; the entity is freed either way),
    // CScr_FreeFields and Scr_FreeEntityNum while the client entity class has its array, bit 1 of the second flag word
    // (CG_TransitionSnapshot frees the slot); fxId and modelEntity cleared. Its bolted effect is not stopped.
    void DeleteLightModels(T6ClientScriptRuntime runtime, MixerLight mixer)
    {
        if (mixer.SpinModelEntity < 0) return;
        int number = mixer.SpinModelEntity;
        var model = SpinnerModelEntity(mixer);
        var cent = RequireClientCent(number);
        cent.Flags &= ~0x800u;
        var instance = runtime.Instance;
        if (instance.gScrClassMap[0].entArrayId != 0)
        {
            ReleaseClientEntityStrings(number, model);
            GscVariable.Scr_FreeEntityNum(instance, number, 0);
        }
        cent.Flags1 |= 1;
        mixer.SpinFxId = 0;
        mixer.SpinModelEntity = -1;
    }

    // ===== CG_CreateLightModelsAndFX (t6mp 006854e0, t6zm 0044e9f0) =====
    // Nothing for model 0 or before the client is active (connectionState 9). CG_Spawn, the parent's pose, a script
    // mover (CG_InitScriptMover) with the valid flag, the model index and its DObj (CG_ScriptMover_GetDObj); with an
    // effect and a tag, CG_PlayBoltedEffect on that tag.
    void CreateLightModelsAndFX(MixerLight mixer, short modelIndex, int effect, string? tag)
    {
        if (modelIndex == 0 || engine.ClientConnectionState < 9) return;
        var entity = SpawnClientEntity();
        int number = Number(entity);
        var parent = RequireEntity(mixer.SpinParent);
        entity.Origin = parent.Origin;
        entity.Angles = parent.Angles;
        InitClientScriptMover(entity);
        var cent = RequireClientCent(number);
        cent.Flags |= 2;
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), modelIndex);
        entity.Touch();
        UpdateClientEntityDObj(number, entity, cent);
        mixer.SpinModelEntity = number;
        if (effect != 0 && tag != null)
            mixer.SpinFxId = ScriptFx.PlayOnTag(ScriptFx.Definition(effect), number, tag);
    }
}
