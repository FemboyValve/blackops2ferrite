using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The effect builtins: playfx, playfxontag, playloopedfx, spawnfx, triggerfx, fxblocksight (Scr_PlayFX family, g_scr_main_mp) and the
// fog builtins setexpfog / setvolfog (Scr_SetFog). Server side an effect is an event temp entity (playfx, playfxontag) or a
// scripted ET_FX / ET_LOOP_FX entity (spawnfx, playloopedfx, triggerfx) carrying the effect id loadfx returned and an orientation;
// the client creates the effect (CG_EntityEvent / CG_Entity, Docs/T6SoundFxPort.md). Every handler is transcribed from t6mp (the
// address is in its banner); the vector arithmetic is the retail SSE single-precision order.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The configstring of the first effect name (loadfx: CS_EFFECTS; Scr_FxParamError 0085085a adds 0x636 to the effect id).</summary>
    const int CS_EFFECTS = 0x636;

    /// <summary>The effect-on-tag pairs' configstrings ("%03d%s" of effect id and tag, playfxontag 00850d0a: base 0x6fa, 0x100 slots).</summary>
    const int CS_FX_TAG_PAIRS = 0x6fa, MaxFxTagPairs = 0x100;

    /// <summary>playfxontag accepts effect ids 1 .. 0xc3 (00850c35: cmp 0xc4).</summary>
    const int MaxEffectIdExclusive = 0xc4;

    /// <summary>The pitch of an effect without a direction: straight up (270 degrees; 00850917 / 0085065a, constant 00c3c344).</summary>
    const float FxDefaultPitch = 270.0f;

    /// <summary>The slots of level.fxVisibilityEnts (0236a43c .. 0236a53c): fxblocksight's {entity, size} pairs (8 bytes each).</summary>
    const int FxSightBlockerSlots = 32;

    /// <summary>The server command text of the fog configstring (CS_FOG, Scr_SetFog 005149cb: configstring 10).</summary>
    const int CS_FOG = 0xa;

    /// <summary>The fog string's arguments are all floats: 18 in total (Scr_SetFog's stack frame).</summary>
    const int FogArgumentCount = 18;

    /// <summary>spawntimedfx's defaults and entity constants: a 10 second life (00848516: edi = 0xa), the entity handler whose think clears the
    /// start flag (entityHandlers[0xb], think 0066f7c0), and the eFlags it raises (0x20 at 00848669, 0x4000 at 008486e1, 0x10 at 008486fa).</summary>
    const int TimedFxDefaultSeconds = 10;
    const byte TimedFxHandler = 0xb;
    const uint TimedFxEFlagsA = 0x20, TimedFxEFlagsB = 0x4000, TimedFxStarting = 0x10;

    /// <summary>The slow-motion configstring (CS_SLOWMOTION: SetSlowMotion 00855437 pushes 0xe) and the longest lead-in the dedicated host takes
    /// before the dilation starts (0x96 = 150 ms, 0085546e).</summary>
    const int CS_SLOWMOTION = 0xe, SlowMotionMaxLeadMilliseconds = 0x96;

    /// <summary>The fog string's "opaque distance" is only honoured when the third value is at least this (00514a51: comiss 00c6bca8 = 1.0).</summary>
    const float FogOpaqueMinimum = 1.0f;

    void RegisterFxBuiltins()
    {
        // ZM00850a50: preserve the native float promotion and %g configstring7.
        Fn(0x00851f30, g => g.SV_SetConfigstring(7,
            T6Printf.Format("%g", (double)(float)GscVm.Scr_GetFloat(g.inst, 0))));
        Fn(0x008508d0, g => g.GScr_PlayFx());
        Fn(0x00850c20, g => g.GScr_PlayFxOnTag());
        Fn(0x00850d50, g => g.GScr_PlayLoopedFx());
        Fn(0x00850fc0, g => g.GScr_SpawnFx());
        Fn(0x00851240, g => g.GScr_TriggerFx());
        Fn(0x008512d0, g => g.GScr_FxBlockSight());
        Fn(0x008519f0, g => g.GScr_SetExpFog());
        Fn(0x00851bb0, g => g.GScr_SetVolFog());
        Fn(0x008484f0, g => g.GScr_SpawnTimedFx());
        Fn(0x00855380, g => g.GScr_SetSlowMotion());
        Fn(0x00854cb0, g => g.GScr_GetFogSettings());
    }

    // ===== t6mp 00850850: Scr_FxParamError(effectId, paramIndex, message) =====
    // The parameter error "<message> (effect = <effect name>)\n"; the name is the effect's configstring (an effect id of 0 never loaded:
    // "not successfully loaded").
    void Scr_FxParamError(int effectId, uint paramIndex, string message)
    {
        string name = effectId != 0 ? SV_GetConfigstring(CS_EFFECTS + effectId) : "not successfully loaded";
        GscVm.Scr_ParamError(inst, paramIndex, T6Printf.Format("%s (effect = %s)\n", message, name));
    }

    // ===== the inline direction normalise of the FX builtins (e.g. playfx 008509ac..008509c9) =====
    // len = sqrtf((x*x + y*y) + z*z); the divisor is len when -len < 0 (or NaN), else 1.0; every component is multiplied by 1.0f / divisor.
    // Returns whether the length is exactly zero (ucomiss len, 0 equal), which every caller reports as a parameter error.
    static bool FxNormalize(Span<float> v)
    {
        float len = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        float divisor = -len < 0.0f || float.IsNaN(len) ? len : 1.0f;
        float scale = 1.0f / divisor;
        v[0] *= scale;
        v[1] *= scale;
        v[2] *= scale;
        return len == 0.0f;
    }

    // ===== t6mp 00850650: the angles of an effect from its direction vectors =====
    // vectorCount 1: vectoangles of the forward axis[0..2]; 2: the up axis[6..8] is made perpendicular to the forward (up -= (fwd . up) * fwd),
    // renormalised ("forward and up vectors are the same direction or exact opposite directions" when its length is exactly 0), the left axis[3..5]
    // is the cross product, and AxisToAngles of the axis gives the angles; any other count points the effect straight up (270, 0, 0).
    void FxAnglesFromAxis(int vectorCount, Span<float> axis, Span<float> angles)
    {
        switch (vectorCount)
        {
            case 1:
                GscVmMath.vectoangles(axis[..3], angles);
                return;
            case 2:
            {
                float dot = axis[1] * axis[7] + axis[6] * axis[0] + axis[2] * axis[8];
                float neg = -dot;
                axis[6] = axis[0] * neg + axis[6];
                axis[7] = axis[1] * neg + axis[7];
                axis[8] = axis[2] * neg + axis[8];
                if (FxNormalize(axis.Slice(6, 3)))
                    GscVm.Scr_Error(inst, "forward and up vectors are the same direction or exact opposite directions", false);
                axis[3] = axis[2] * axis[7] - axis[1] * axis[8];
                axis[4] = axis[0] * axis[8] - axis[2] * axis[6];
                axis[5] = axis[1] * axis[6] - axis[0] * axis[7];
                GscBuiltinsCommon.AxisToAngles(axis, angles);
                return;
            }
            default:
                angles[0] = FxDefaultPitch;
                angles[1] = 0.0f;
                angles[2] = 0.0f;
                return;
        }
    }

    // The entity's angles slot: s.apos.trBase (+0x3c).
    uint FxAnglesAddress(uint ent) => ent + GE.s_apos + (uint)GL.trajectory_t.trBase;

    void WriteFxAngles(uint ent, ReadOnlySpan<float> angles)
    {
        for (uint i = 0; i < 3; ++i)
            mem.F32(FxAnglesAddress(ent) + i * 4) = angles[(int)i];
    }

    // ===== t6mp 008508d0: playfx(effectId, origin [, forward [, up]]) =====
    // An EV_PLAY_FX temp entity at the origin (s.eventParm = the low byte of the effect id). Two parameters: the effect points up; three: the
    // angles of the forward vector (a zero forward is the effect parameter error on parameter 2); four: the up vector (normalised: a zero one
    // is the effect parameter error on parameter 3) is projected perpendicular to the forward and the angles come from the axis.
    void GScr_PlayFx()
    {
        uint count = GscVm.Scr_GetNumParam(inst);
        int effectId = GscVm.Scr_GetInt(inst, 0);
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        uint temp = G_TempEntity(origin, T6Event.EV_PLAY_FX);
        mem.I32(temp + GL.entityState_s.eventParm) = (byte)effectId;
        Span<float> axis = stackalloc float[9];
        Span<float> angles = stackalloc float[3];
        if (count == 2)
        {
            FxAnglesFromAxis(0, axis, angles);
            WriteFxAngles(temp, angles);
            return;
        }
        GscVm.Scr_GetVector(inst, 2, axis[..3]);
        if (FxNormalize(axis[..3]))
            Scr_FxParamError(effectId, 2, "playFx called with (0 0 0) forward direction");
        if (count == 3)
        {
            FxAnglesFromAxis(1, axis, angles);
            WriteFxAngles(temp, angles);
            return;
        }
        GscVm.Scr_GetVector(inst, 3, axis.Slice(6, 3));
        if (FxNormalize(axis.Slice(6, 3)))
            Scr_FxParamError(effectId, 3, "playFx called with (0 0 0) up direction");
        FxAnglesFromAxis(2, axis, angles);
        WriteFxAngles(temp, angles);
    }

    // ===== t6mp 00850c20: playfxontag(effectId, entity, tag) =====
    // The effect id must be 1 .. 0xc3 ("effect id %i is invalid\n"), the entity must have a model ("cannot play fx on entity with no model", parameter
    // 1), the tag a name without '"' ("cannot use \" characters in tag names\n", parameter 2) that exists on the model (tag_origin always does).
    // The event EV_PLAY_FX_ON_TAG goes on the entity with the configstring index of the pair "%03d%s" (effect id, tag) as its parameter.
    void GScr_PlayFxOnTag()
    {
        int effectId = GscVm.Scr_GetInt(inst, 0);
        if (effectId <= 0 || effectId >= MaxEffectIdExclusive)
            GscVm.Scr_ParamError(inst, 0, T6Printf.Format("effect id %i is invalid\n", effectId));
        uint ent = Scr_GetEntity(1);
        if (mem.U16(ent + GE.model) == 0)
            GscVm.Scr_ParamError(inst, 1, "cannot play fx on entity with no model");
        ushort tag = (ushort)GscVm.Scr_GetConstLowercaseString(inst, 2);
        string tagName = S(sl.SL_ConvertToString(tag));
        if (tagName.Contains('"'))
            GscVm.Scr_ParamError(inst, 2, "cannot use \" characters in tag names\n");
        if (tag != scr_const["tag_origin"])
            CheckEntityTag(ent, tag, 2);
        int pair = G_FindConfigstringIndex(T6Printf.Format("%03d%s", effectId, tagName), CS_FX_TAG_PAIRS, MaxFxTagPairs, true, null);
        G_AddEvent(ent, T6Event.EV_PLAY_FX_ON_TAG, pair);
    }

    // ===== t6mp 00850d50: playloopedfx(effectId, repeatSeconds, origin, cullDistance [, forward [, up]]) =====
    // Four to six parameters give the cull distance (parameter 3), a forward (4) and an up (5) vector, each normalised (a zero one is the effect
    // parameter error on its own parameter); the repeat (seconds * 1000, rounded to the nearest integer) must be positive ("playLoopedFx called with
    // repeat < 0.001 seconds", parameter 1). A new broadcast ET_LOOP_FX entity at the origin carries the effect id (s.un1), the angles, the cull
    // distance and the period (lerp.u.loopFx), is linked and returned.
    void GScr_PlayLoopedFx()
    {
        int effectId = GscVm.Scr_GetInt(inst, 0);
        uint parameters = GscVm.Scr_GetNumParam(inst);
        float cullDistance = 0.0f;
        int vectorCount = 0;
        Span<float> axis = stackalloc float[9];
        if (parameters == 6)
        {
            GscVm.Scr_GetVector(inst, 5, axis.Slice(6, 3));
            if (FxNormalize(axis.Slice(6, 3)))
                Scr_FxParamError(effectId, 5, "playLoopedFx called with (0 0 0) up direction");
            vectorCount = 1;
        }
        if (parameters is 5 or 6)
        {
            GscVm.Scr_GetVector(inst, 4, axis[..3]);
            if (FxNormalize(axis[..3]))
                Scr_FxParamError(effectId, 4, "playLoopedFx called with (0 0 0) forward direction");
            ++vectorCount;
        }
        if (parameters is >= 4 and <= 6)
            cullDistance = (float)GscVm.Scr_GetFloat(inst, 3);
        float[] origin = new float[3];
        GscVm.Scr_GetVector(inst, 2, origin);
        float seconds1000 = (float)(GscVm.Scr_GetFloat(inst, 1) * PlayerScriptBits.MillisecondsPerSecond);
        int period = (int)Math.Round(seconds1000 + FloatToIntRoundingBias, MidpointRounding.ToEven);
        if (period <= 0)
            Scr_FxParamError(effectId, 1, "playLoopedFx called with repeat < 0.001 seconds");
        uint ent = G_Spawn();
        mem.U8(ent + GE.r_svFlags) |= T6SvFlags.Broadcast;
        mem.U16(ent + GE.s_eType) = T6EntityType.LoopFx;
        mem.U8(ent + GL.entityState_s.un1) = (byte)effectId;
        G_SetOrigin(ent, origin);
        Span<float> angles = stackalloc float[3];
        FxAnglesFromAxis(vectorCount, axis, angles);
        WriteFxAngles(ent, angles);
        uint loopFx = ent + GE.s_lerp + (uint)GL.LerpEntityState.u;
        mem.F32(loopFx) = cullDistance;
        mem.I32(loopFx + 4) = period;
        SV_LinkEntity(ent);
        Scr_AddEntity(ent);
    }

    // ===== t6mp 00850fc0: spawnfx(effectId, origin [, forward [, up]]) =====
    // Three or four parameters give a forward (parameter 2) and an up (3) vector, normalised, a zero one the effect parameter error. A new broadcast
    // ET_FX entity (s.un1 = the effect id) at the origin truncated to whole units (retail's float-origin switch 0042e800 is constant false), the
    // angles from the vectors, linked and returned. triggerfx later starts it.
    void GScr_SpawnFx()
    {
        int effectId = GscVm.Scr_GetInt(inst, 0);
        uint parameters = GscVm.Scr_GetNumParam(inst);
        int vectorCount = 0;
        Span<float> axis = stackalloc float[9];
        if (parameters == 4)
        {
            GscVm.Scr_GetVector(inst, 3, axis.Slice(6, 3));
            if (FxNormalize(axis.Slice(6, 3)))
                Scr_FxParamError(effectId, 3, "spawnFx called with (0 0 0) up direction");
            vectorCount = 1;
        }
        if (parameters is 3 or 4)
        {
            GscVm.Scr_GetVector(inst, 2, axis[..3]);
            if (FxNormalize(axis[..3]))
                Scr_FxParamError(effectId, 2, "spawnFx called with (0 0 0) forward direction");
            ++vectorCount;
        }
        float[] origin = new float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        uint ent = G_Spawn();
        mem.U8(ent + GE.r_svFlags) |= T6SvFlags.Broadcast;
        mem.U16(ent + GE.s_eType) = T6EntityType.Fx;
        mem.U8(ent + GL.entityState_s.un1) = (byte)effectId;
        for (int i = 0; i < 3; ++i)
            origin[i] = T6PmoveMath.Cvttss2si(origin[i]);
        G_SetOrigin(ent, origin);
        Span<float> angles = stackalloc float[3];
        FxAnglesFromAxis(vectorCount, axis, angles);
        WriteFxAngles(ent, angles);
        SV_LinkEntity(ent);
        Scr_AddEntity(ent);
    }

    // ===== t6mp 00851240: triggerfx(fxEntity [, delaySeconds]) =====
    // The entity must be an ET_FX one ("entity wasn't created with 'newFx'"). Its s.time2 becomes the delay in milliseconds (seconds * 1000
    // rounded to the nearest integer) when given, else level.time: the client starts the effect when it reads the new time.
    void GScr_TriggerFx()
    {
        uint ent = Scr_GetEntity(0);
        if (mem.U16(ent + GE.s_eType) != T6EntityType.Fx)
            GscVm.Scr_ParamError(inst, 0, "entity wasn't created with 'newFx'");
        if (GscVm.Scr_GetNumParam(inst) == 2)
        {
            float seconds1000 = (float)(GscVm.Scr_GetFloat(inst, 1) * PlayerScriptBits.MillisecondsPerSecond);
            mem.I32(ent + GL.entityState_s.time2) = (int)Math.Round(seconds1000 + FloatToIntRoundingBias, MidpointRounding.ToEven);
        }
        else
        {
            mem.I32(ent + GL.entityState_s.time2) = level_time;
        }
    }

    // ===== t6mp 008512d0 / 0042a390: fxblocksight(entity, size) =====
    // The entity must be ET_GENERAL ("FXSightBlock: entity must be ET_GENERAL type"). level.fxVisibilityEnts (32 {entity, size} pairs) takes it: the
    // slot that already holds the entity, else the first empty one (none free: nothing is recorded).
    void GScr_FxBlockSight()
    {
        uint ent = Scr_GetEntity(0);
        if (mem.U16(ent + GE.s_eType) != T6EntityType.General)
            GscVm.Scr_ParamError(inst, 0, "FXSightBlock: entity must be ET_GENERAL type");
        float size = (float)GscVm.Scr_GetFloat(inst, 1);
        uint table = T6GameMemory.Level(GL.level_locals_t.fxVisibilityEnts);
        uint freeSlot = 0;
        for (uint slot = table; slot < table + FxSightBlockerSlots * 8; slot += 8)
        {
            uint held = mem.U32(slot);
            if (held == 0 && freeSlot == 0)
                freeSlot = slot;
            if (held == ent)
            {
                mem.F32(slot + 4) = size;
                return;
            }
        }
        if (freeSlot != 0)
        {
            mem.U32(freeSlot) = ent;
            mem.F32(freeSlot + 4) = size;
        }
    }

    // ===== t6mp 00851830: Scr_SetFog(name, 18 floats) =====
    // The near distance (argument 0) and the transition time (argument 7) must be >= 0 ("%s: near distance must be >= 0", "%s: transition time must be
    // >= 0 seconds"); the fog string "%g x7, %.0f (the time in milliseconds), %g x10" goes to G_SetFog (005149c0).
    void Scr_SetFog(string name, ReadOnlySpan<float> a)
    {
        if (0.0f > a[0])
            GscVm.Scr_Error(inst, T6Printf.Format("%s: near distance must be >= 0", name), false);
        if (0.0f > a[7])
            GscVm.Scr_Error(inst, T6Printf.Format("%s: transition time must be >= 0 seconds", name), false);
        float transitionMilliseconds = a[7] * PlayerScriptBits.MillisecondsPerSecond;
        G_SetFog(T6Printf.Format("%g %g %g %g %g %g %g %.0f %g %g %g %g %g %g %g %g %g %g",
            a[0], a[1], a[2], a[3], a[4], a[5], a[6], transitionMilliseconds, a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15], a[16], a[17]));
    }

    // ===== t6mp 005149c0: G_SetFog(fogstring) (server 0058c8c0) =====
    // Configstring CS_FOG takes the string; level.fFogOpaqueDist(Sqrd) are FLT_MAX until the string parses completely (16 conversions of
    // "%f %f %f %f %f %f %i %f %f %f %f %f %f %f %f %f") with its third value >= 1: the opaque distance is then (second - first) + first and its square.
    void G_SetFog(string fogString)
    {
        SV_SetConfigstring(CS_FOG, fogString);
        LevelF32(GL.level_locals_t.fFogOpaqueDist) = float.MaxValue;
        LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = float.MaxValue;
        int converted = T6Scanf.FogString(fogString, out float first, out float second, out float third);
        if (converted == 0x10 && FogOpaqueMinimum <= third)
        {
            float distance = (second - first) + first;
            LevelF32(GL.level_locals_t.fFogOpaqueDist) = distance;
            LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = distance * distance;
        }
    }

    ref float LevelF32(int offset) => ref mem.F32(T6GameMemory.Level(offset));

    // ===== t6mp 008519f0: setexpfog(startDist, halfwayDist, red, green, blue, transitionSeconds) =====
    // startDist >= 0 and halfwayDist > 0 (script errors "setExpFog: startDist must be greater or equal to 0", "setExpFog: halfwayDist must be greater than
    // 0"). The read-only fog dvars take the colour (alpha 1), the start and the halfway distance; the fog string is (start, 1 / halfway, 0, 0, r, g, b,
    // time, 1, .5, .5, .5, 1, 0, 0, 0, 0, 1).
    void GScr_SetExpFog()
    {
        float start = (float)GscVm.Scr_GetFloat(inst, 0);
        if (0.0f > start)
            GscVm.Scr_Error(inst, "setExpFog: startDist must be greater or equal to 0", false);
        float halfway = (float)GscVm.Scr_GetFloat(inst, 1);
        if (!(0.0f < halfway) && !float.IsNaN(halfway))
            GscVm.Scr_Error(inst, "setExpFog: halfwayDist must be greater than 0", false);
        float red = (float)GscVm.Scr_GetFloat(inst, 2), green = (float)GscVm.Scr_GetFloat(inst, 3), blue = (float)GscVm.Scr_GetFloat(inst, 4);
        float time = (float)GscVm.Scr_GetFloat(inst, 5);
        Dvar_SetColorFromSource(Dvar("g_fogColorReadOnly"), red, green, blue, 1.0f, DvarSetSource.Internal);
        Dvars.Dvar_SetFloatFromSource(Dvar("g_fogStartDistReadOnly"), start, DvarSetSource.Internal);
        Dvars.Dvar_SetFloatFromSource(Dvar("g_fogHalfDistReadOnly"), halfway, DvarSetSource.Internal);
        Scr_SetFog("setExpFog",
        [
            start, 1.0f / halfway, 0.0f, 0.0f, red, green, blue, time, 1.0f, 0.5f, 0.5f, 0.5f, 1.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f,
        ]);
    }

    // ===== t6mp 004ebee0: Dvar_SetColorFromSource(dvar, r, g, b, a, source) =====
    // A COLOR dvar takes each channel clamped to 0..1 and scaled to a byte (c * 255 + 2^-30 rounded to the nearest integer, x87 fistp); any other type
    // gets the text "%g %g %g %g" (only a STRING dvar can hold it, as Dvar_SetVecFromSource does).
    void Dvar_SetColorFromSource(Dvar? dvar, float r, float g, float b, float a, DvarSetSource source)
    {
        if (dvar == null || dvar.Name.Length == 0)
            return;
        DvarValue value = new();
        if (dvar.Type == DvarType.Color)
        {
            const float ColorByteScale = 255.0f;
            static uint Channel(float c)
            {
                if (c - 1.0f >= 0.0f)
                    c = 1.0f;
                if (!(-c < 0.0f))
                    c = 0.0f;
                float scaled = c * ColorByteScale;
                return (byte)Math.Round((double)scaled + FloatToIntRoundingBias, MidpointRounding.ToEven);
            }
            value.W0 = Channel(r) | Channel(g) << 8 | Channel(b) << 16 | Channel(a) << 24;
        }
        else
        {
            if (dvar.Type != DvarType.String)
                throw new T6.Content.Hks.HksTrapException(0x004ebee0, $"Dvar_SetColorFromSource on {dvar.Type} dvar {dvar.NameText}");
            value = DvarValue.OfString(System.Text.Encoding.Latin1.GetBytes(T6Printf.Format("%g %g %g %g", (double)r, (double)g, (double)b, (double)a)));
        }
        Dvars.Dvar_SetVariant(dvar, value, source);
    }

    // ===== t6mp 00851bb0: setvolfog(...) =====
    // Eight parameters (startDist, halfwayDist, halfwayHeight, baseHeight, red, green, blue, transition time) or 18 (the colour scale, the sun fog colour,
    // direction and angles, and the time among them); any other count is the usage error. The distance and height are range checked (the start with
    // setExpFog's own message, halfwayDist > 0, halfwayHeight >= 0). The fog string is (start, 1 / halfwayDist, 1 / halfwayHeight when it is >= 1 else
    // 0, baseHeight, r, g, b, time, colourScale, ...): with eight parameters the colour is divided by its largest component (which becomes the
    // colour scale) and the sun fog values take their defaults (.5 .5 .5, 1, 0 0 0, 0, 1).
    void GScr_SetVolFog()
    {
        uint parameters = GscVm.Scr_GetNumParam(inst);
        if (parameters != 8 && parameters != 18)
            GscVm.Scr_Error(inst,
                "Incorrect number of parameters\nUSAGE: setVolFog(<startDist>, <halfwayDist>, <halfwayHeight>, <baseHeight>, <red>, <green>, <blue>, <transition time>)\n" +
                "OR:    SetVolFog(<startDist>, <halfwayDist>, <halfwayHeight>, <baseHeight>, <red>, <green>, <blue>, <fogColorScale>, <sunFogRed>, <sunFogGreen>, <sunFogBlue>, <sunFogDirX>, <sunFogDirY>, <sunFogDirZ>, <sunFogStartAng>, <sunFogEndAng>, <transition time>)\n",
                false);
        // The defaults of arguments 9..17 (frame slots F+0x30 .. F+0x10 in retail's order): .5 .5 .5, 1, 0 0 0 0, 1.
        Span<float> a = stackalloc float[FogArgumentCount];
        a[9] = 0.5f; a[10] = 0.5f; a[11] = 0.5f; a[12] = 1.0f; a[13] = 0.0f; a[14] = 0.0f; a[15] = 0.0f; a[16] = 0.0f; a[17] = 1.0f;
        float start = (float)GscVm.Scr_GetFloat(inst, 0);
        if (0.0f > start)
            GscVm.Scr_Error(inst, "setExpFog: startDist must be greater or equal to 0", false);
        float halfwayDist = (float)GscVm.Scr_GetFloat(inst, 1);
        if (!(0.0f < halfwayDist) && !float.IsNaN(halfwayDist))
            GscVm.Scr_Error(inst, "setVolFog: halfwayDist must be greater than 0", false);
        float halfwayHeight = (float)GscVm.Scr_GetFloat(inst, 2);
        if (0.0f > halfwayHeight)
            GscVm.Scr_Error(inst, "setVolFog: halfwayHeight must be greater or equal to 0", false);
        float baseHeight = (float)GscVm.Scr_GetFloat(inst, 3);
        a[0] = start;
        a[1] = 1.0f / halfwayDist;
        a[2] = halfwayHeight >= 1.0f ? 1.0f / halfwayHeight : 0.0f;
        a[3] = baseHeight;
        a[4] = (float)GscVm.Scr_GetFloat(inst, 4);
        a[5] = (float)GscVm.Scr_GetFloat(inst, 5);
        a[6] = (float)GscVm.Scr_GetFloat(inst, 6);
        if (parameters == 18)
        {
            a[8] = (float)GscVm.Scr_GetFloat(inst, 7);
            for (uint i = 8; i <= 15; ++i)
                a[(int)i + 1] = (float)GscVm.Scr_GetFloat(inst, i);
            a[7] = (float)GscVm.Scr_GetFloat(inst, 16);
            a[17] = (float)GscVm.Scr_GetFloat(inst, 17);
        }
        else
        {
            // The largest component: green when it exceeds red, else red; then blue when it is larger still (00851dc4..00851de1).
            float largest = a[5] > a[4] ? a[5] : a[4];
            if (a[6] > largest)
                largest = a[6];
            float scale = 1.0f / largest;
            a[4] = scale * a[4];
            a[5] = scale * a[5];
            a[6] = scale * a[6];
            a[8] = largest;
            a[7] = (float)GscVm.Scr_GetFloat(inst, 7);
        }
        Scr_SetFog("setVolFog", a);
    }
}

internal sealed partial class T6ServerGame
{
    // ===== t6mp 008484f0: spawntimedfx(weaponName, origin [, direction [, seconds]]) =====
    // The weapon name must resolve to a weapon (parameter error 0: for "none" the message `Weapon name "%s" is not valid.` + newline, else `Unknown weapon
    // name "%s": script may need to call PreCacheItem("%s") during level init.` + newline). A new entity (s.weapon = the weapon, direction normalised,
    // default straight up, life
    // 10 seconds) raises EV_TIMED_FX with the direction's DirToByte, its origin truncated to whole units; its start time is level.time, its end time
    // level.time + seconds * 1000, handler 0xb (its think clears the start flag next frame); linked and returned.
    void GScr_SpawnTimedFx()
    {
        Span<float> direction = [0.0f, 0.0f, 1.0f];
        int seconds = TimedFxDefaultSeconds;
        string name = ParamString(0);
        float[] origin = new float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        uint parameters = GscVm.Scr_GetNumParam(inst);
        if (parameters > 2)
            GscVm.Scr_GetVector(inst, 2, direction);
        if (parameters > 3)
            seconds = GscVm.Scr_GetInt(inst, 3);
        uint weapon = G_GetWeaponForFullName(name);
        if ((weapon & 0xff) == 0)
        {
            if (string.Equals("none", name, StringComparison.OrdinalIgnoreCase))
                GscVm.Scr_ParamError(inst, 0, T6Printf.Format("Weapon name \"%s\" is not valid.\n", name));
            else
                GscVm.Scr_ParamError(inst, 0, T6Printf.Format("Unknown weapon name \"%s\": script may need to call PreCacheItem(\"%s\") during level init.\n", name, name));
        }
        uint ent = G_Spawn();
        G_SetOrigin(ent, origin);
        mem.U32(ent + GL.entityState_s.weapon) = weapon;
        float len = MathF.Sqrt(direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2]);
        float scale = 1.0f / (-len < 0.0f || float.IsNaN(len) ? len : 1.0f);
        direction[0] *= scale;
        direction[1] *= scale;
        direction[2] *= scale;
        mem.U32(ent + GE.s_eFlags) |= TimedFxEFlagsA;
        mem.U16(ent + GE.s_eType) = T6EntityType.General;
        mem.U8(ent + GE.r_svFlags) = T6SvFlags.Broadcast;
        G_AddEvent(ent, T6Event.EV_TIMED_FX, DirToByte(new Vector3(direction[0], direction[1], direction[2])));
        float[] trBase = new float[3];
        for (uint i = 0; i < 3; ++i)
            trBase[i] = T6PmoveMath.Cvttss2si(mem.F32(ent + GE.s_pos + (uint)GL.trajectory_t.trBase + i * 4));
        G_SetOrigin(ent, trBase);
        mem.U32(ent + GE.s_eFlags) |= TimedFxEFlagsB;
        mem.I32(ent + GE.s_lerp + (uint)GL.LerpEntityState.u) = level_time;
        mem.I32(ent + GL.entityState_s.time2) = unchecked(seconds * 1000) + level_time;
        mem.U32(ent + GE.s_eFlags) |= TimedFxStarting;
        mem.U8(ent + GE.handler) = TimedFxHandler;
        mem.I32(ent + GE.nextthink) = level_time + 1;
        SV_LinkEntity(ent);
        Scr_AddEntity(ent);
    }

    // ===== t6mp 0066f7c0: entityHandlers[0xb].think: the timed effect's start flag goes =====
    void TimedFx_Think(uint ent) => mem.U32(ent + GE.s_eFlags) &= ~TimedFxStarting;

    // ===== t6mp 00855380: setslowmotion(startScale [, endScale [, seconds]]) =====
    // At least one parameter ("SetSlowMotion requires at least 1 parameter."). The end scale defaults to 1 and the lerp time to 1000 ms (seconds * 1000,
    // x87 product truncated). The configstring CS_SLOWMOTION is "<level.time> <ms> <start> <end>". A dedicated host (dvar dedicated) also applies it
    // to its own clock (Com_SetSlowMotion: the lead-in is min(ms, 150) when the dilation slows time down, else none) and forces every client's next
    // snapshot; a listen server's own client reads the configstring.
    void GScr_SetSlowMotion()
    {
        if (GscVm.Scr_GetNumParam(inst) < 1)
            GscVm.Scr_Error(inst, "SetSlowMotion requires at least 1 parameter.", false);
        float endScale = 1.0f;
        int milliseconds = 1000;
        float startScale = (float)GscVm.Scr_GetFloat(inst, 0);
        if (GscVm.Scr_GetNumParam(inst) >= 2)
            endScale = (float)GscVm.Scr_GetFloat(inst, 1);
        if (GscVm.Scr_GetNumParam(inst) >= 3)
            milliseconds = T6PmoveMath.Ftol(GscVm.Scr_GetFloat(inst, 2) * PlayerScriptBits.MillisecondsPerSecond);
        SV_SetConfigstring(CS_SLOWMOTION, T6Printf.Format("%i %i %g %g", level_time, milliseconds, (double)startScale, (double)endScale));
        if (DvarInt("dedicated") == 0)
            return;
        int lead = startScale > endScale ? Math.Min(milliseconds, SlowMotionMaxLeadMilliseconds) : 0;
        PortOmitted(0x004146b0, "Com_SetSlowMotion", $"the dedicated host's clock dilation ({startScale} -> {endScale} over {milliseconds - lead} ms, lead-in {lead} ms) is not ported");
        for (int i = 0; i < level_maxclients; ++i)
            svs_clients[i].nextSnapshotTime = svs_time - 1;
    }

    // ===== t6mp 00854cb0: getfogsettings() =====
    // R_GetFogSettings returns settings[1], not the frame's blended settings[2].
    // A listen client supplies its actual draw-side owner; a server without that
    // owner cannot substitute mutable server fog or manufactured values.
    internal Func<float[]>? RendererFogSettings;
    void GScr_GetFogSettings()
    {
        var get = RendererFogSettings ?? throw Trap(0x0074b670,
            "getfogsettings(): no captured draw-side fog owner");
        float[] values = get();
        if (values.Length != 17) throw new InvalidDataException("Invalid draw-side fog settings image");
        GscVm.Scr_MakeArray(inst);
        foreach (float value in values)
        {
            GscVm.Scr_AddFloat(inst, value);
            GscVm.Scr_AddArray(inst);
        }
    }
}


/// <summary>The CRT's sscanf for the one format G_SetFog scans: %f and %i conversions separated by blanks (the VS2010 CRT: no "inf" / "nan" words).</summary>
internal static class T6Scanf
{
    /// <summary>sscanf(text, "%f %f %f %f %f %f %i %f %f %f %f %f %f %f %f %f", ...): the number of conversions that succeeded; the first three floats.</summary>
    public static int FogString(string text, out float first, out float second, out float third)
    {
        ReadOnlySpan<char> kinds = "ffffffiffffffff" + "f";
        float[] values = new float[3];
        int position = 0, converted = 0;
        for (int i = 0; i < kinds.Length; ++i)
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                ++position;
            if (position >= text.Length)
                break;
            bool ok = kinds[i] == 'f' ? ScanFloat(text, ref position, out double v) : ScanInteger(text, ref position, out v);
            if (!ok)
                break;
            if (converted < 3)
                values[converted] = (float)v;
            ++converted;
        }
        first = values[0];
        second = values[1];
        third = values[2];
        return converted;
    }

    // [+-] digits [. digits] [e|E [+-] digits], at least one mantissa digit.
    static bool ScanFloat(string text, ref int position, out double value)
    {
        int start = position, p = position;
        if (p < text.Length && (text[p] == '+' || text[p] == '-'))
            ++p;
        int digits = 0;
        while (p < text.Length && char.IsAsciiDigit(text[p])) { ++p; ++digits; }
        if (p < text.Length && text[p] == '.')
        {
            ++p;
            while (p < text.Length && char.IsAsciiDigit(text[p])) { ++p; ++digits; }
        }
        if (digits == 0)
        {
            value = 0;
            return false;
        }
        int mantissaEnd = p;
        if (p < text.Length && (text[p] == 'e' || text[p] == 'E'))
        {
            int q = p + 1;
            if (q < text.Length && (text[q] == '+' || text[q] == '-'))
                ++q;
            int exponentDigits = 0;
            while (q < text.Length && char.IsAsciiDigit(text[q])) { ++q; ++exponentDigits; }
            p = exponentDigits > 0 ? q : mantissaEnd;
        }
        position = p;
        value = double.Parse(text.AsSpan(start, p - start), System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    // [+-] then 0x / 0X hex digits, a leading 0 octal digits, else decimal digits (the %i rules).
    static bool ScanInteger(string text, ref int position, out double value)
    {
        int p = position;
        bool negative = false;
        if (p < text.Length && (text[p] == '+' || text[p] == '-'))
            negative = text[p++] == '-';
        int radix = 10;
        if (p < text.Length && text[p] == '0')
        {
            if (p + 1 < text.Length && (text[p + 1] == 'x' || text[p + 1] == 'X') && p + 2 < text.Length && char.IsAsciiHexDigit(text[p + 2]))
            {
                radix = 16;
                p += 2;
            }
            else
            {
                radix = 8;
            }
        }
        long acc = 0;
        int digits = 0;
        while (p < text.Length)
        {
            int d = text[p] is >= '0' and <= '9' ? text[p] - '0' : text[p] is >= 'a' and <= 'f' ? text[p] - 'a' + 10 : text[p] is >= 'A' and <= 'F' ? text[p] - 'A' + 10 : 99;
            if (d >= radix)
                break;
            acc = unchecked(acc * radix + d);
            ++p;
            ++digits;
        }
        if (digits == 0)
        {
            value = 0;
            return false;
        }
        position = p;
        value = negative ? -acc : acc;
        return true;
    }
}
