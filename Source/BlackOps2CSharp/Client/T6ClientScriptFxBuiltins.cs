using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal static class T6ClientScriptFxBuiltins
{
    internal static void Register(Func<GscInstance, T6ClientScriptFx> owner)
    {
        GscNatives.Register(0x00628220, (GscBuiltinFunction)(i =>
        {
            Local(i); var fx = owner(i); uint definition = Definition(i, fx);
            int count = (int)GscVm.Scr_GetNumParam(i);
            var frame = Orientation(i, 2, 3, count);
            int begin = (i.host as T6ClientScriptHost)!.Runtime.ClientTime;
            if (count > 5) begin = Milliseconds(i, 5);
            // Arguments 6 / 7 are FX_PlayOrientedEffectWithLightingParams' primaryLightFraction (default 1.0, t6mp
            // 00628223) and lightingOriginOffset (default 0x40, 00628237), read only when defined (00628733 /
            // 00628798). The fraction is clamped: 00628748..0062876f takes 1.0 unless v - 1 < 0 (or unordered), then
            // 00628772..00628789 takes 0 when -v >= 0, so NaN passes through.
            float primaryLightFraction = T6FxRuntime.DefaultPrimaryLightFraction;
            int lightingOriginOffset = T6FxRuntime.DefaultLightingOriginOffset;
            if (count > 6 && GscVm.Scr_GetType(i, 6) != 0) primaryLightFraction = PrimaryLightFraction((float)GscVm.Scr_GetFloat(i, 6));
            if (count > 7 && GscVm.Scr_GetType(i, 7) != 0) lightingOriginOffset = GscVm.Scr_GetInt(i, 7);
            GscVm.Scr_AddInt(i, fx.Play(definition, frame, begin, primaryLightFraction, lightingOriginOffset));
        }));
        GscNatives.Register(0x007cb2d0, (GscBuiltinFunction)(i =>
        {
            Local(i); var fx = owner(i); uint definition = Definition(i, fx);
            // This float is converted to ms by retail007cb35d..384 but the
            // ET_FX allocator007cafb0 never reads the converted local value.
            _ = Milliseconds(i, 3);
            int count = (int)GscVm.Scr_GetNumParam(i);
            int entity = fx.Spawn(definition, Orientation(i, 2, 4, count));
            if (entity < 0) GscVm.Scr_AddUndefined(i); else GscVm.Scr_AddEntity(i, entity);
        }));
        GscNatives.Register(0x0045cbb0, (GscBuiltinFunction)(i =>
        { Local(i); GscVm.Scr_AddInt(i, owner(i).IsPlaying(GscVm.Scr_GetInt(i, 1)) ? 1 : 0); }));
        GscNatives.Register(0x004d74b0, (GscBuiltinFunction)(i =>
        { Local(i); owner(i).Delete(GscVm.Scr_GetInt(i, 1), false); }));
        GscNatives.Register(0x007cb020, (GscBuiltinFunction)(i =>
        {
            Local(i); int handle = GscVm.Scr_GetInt(i, 1);
            bool kill = GscVm.Scr_GetNumParam(i) < 3 || GscVm.Scr_GetInt(i, 2) != 0;
            owner(i).Delete(handle, kill);
        }));
        GscNatives.Register(0x007cb5c0, (GscBuiltinFunction)(i =>
        {
            Local(i); var fx = owner(i); uint definition = Definition(i, fx);
            var entity = GscVm.Scr_GetEntityRef(i, 2);
            if (entity.classnum != 0 || entity.client != 0)
                GscVm.Scr_ParamError(i, 2, "playfxontag requires a cgame entity on local client zero");
            // CScr_PlayFXOnTag (body 0048dff0): an entity without a client DObj is a script error, not a played effect.
            if ((i.host as T6ClientScriptHost)?.Runtime.World is T6ClientScriptWorld world && !world.HasClientDObj(entity.entnum))
            {
                GscVm.Scr_Error(i, "CScr_PlayFX: invalid entity for local client 0, either not in the snapshot for the client or dobj does not exist yet", false);
                return;
            }
            string tag = Encoding.UTF8.GetString(GscVm.Scr_GetString(i, 3)).ToLowerInvariant();
            GscVm.Scr_AddInt(i, fx.PlayOnTag(definition, entity.entnum, tag));
        }));
        GscNatives.Register(0x007c1b40, (GscBuiltinFunction)(i =>
        {
            var fx = owner(i); var entity = GscVm.Scr_GetEntityRef(i, 0);
            int begin = GscVm.Scr_GetNumParam(i) == 2 ? Milliseconds(i, 1)
                : (i.host as T6ClientScriptHost)!.Runtime.ClientTime;
            if (entity.classnum != 0 || entity.client != 0 || !fx.Trigger(entity.entnum, begin))
                GscVm.Scr_ParamError(i, 0, "not an fx entity");
        }));
    }
    /// <summary>playfx's primaryLightFraction clamp (t6mp 00628748..00628789): 1.0 unless value - 1 &lt; 0 (or
    /// unordered), then 0 when -value &gt;= 0. NaN passes through.</summary>
    internal static float PrimaryLightFraction(float value)
    {
        float upper = value - 1f >= 0f ? 1f : value;
        return -value >= 0f ? 0f : upper;
    }
    static void Local(GscInstance i)
    {
        int client = GscVm.Scr_GetInt(i, 0);
        if (client != 0) GscVm.Scr_Error(i, $"Trying to get a local client index for a client '{client}' that is not a local client.", false);
    }
    static uint Definition(GscInstance i, T6ClientScriptFx owner)
    {
        int ordinal = GscVm.Scr_GetInt(i, 1);
        if (ordinal <= 0 || ordinal >= 196) GscVm.Scr_Error(i, $"effect id {ordinal} out of range", false);
        return owner.Definition(ordinal);
    }
    static int Milliseconds(GscInstance i, uint parameter) =>
        unchecked((int)Math.Round((float)((float)GscVm.Scr_GetFloat(i, parameter) * 1000f) + 9.313225746154785e-10d, MidpointRounding.ToEven));
    static Vector3 Vector(GscInstance i, uint parameter)
    { float[] v = new float[3]; GscVm.Scr_GetVector(i, parameter, v); return new(v[0], v[1], v[2]); }
    // Axis convention is source forward/left/up, not camera forward/right/up.
    static Frame Orientation(GscInstance i, uint originParameter, uint forwardParameter, int count)
    {
        Vector3 origin = Vector(i, originParameter);
        if (count <= forwardParameter)
        {
            Span<float> defaultAxis = stackalloc float[9]; Span<float> q = stackalloc float[4];
            GscBuiltinsCommon.AnglesToAxis([270, 0, 0], defaultAxis);
            GscBuiltinsCommon.AxisToQuat(defaultAxis, q);
            return new(origin, new(q[0], q[1], q[2], q[3]));
        }
        Vector3 forward = Vector(i, forwardParameter);
        float length = MathF.Sqrt(forward.X * forward.X + forward.Y * forward.Y + forward.Z * forward.Z);
        if (length == 0) GscVm.Scr_ParamError(i, forwardParameter, "forward direction is zero");
        forward *= 1f / length;
        Span<float> axis = stackalloc float[9];
        if (count <= forwardParameter + 1)
        {
            Span<float> angles = stackalloc float[3];
            GscVmMath.vectoangles([forward.X, forward.Y, forward.Z], angles);
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
        }
        else
        {
            Vector3 up = Vector(i, forwardParameter + 1);
            float upLength = MathF.Sqrt(up.X * up.X + up.Y * up.Y + up.Z * up.Z);
            if (upLength == 0) GscVm.Scr_ParamError(i, forwardParameter + 1, "up direction is zero");
            up *= 1f / upLength;
            float dot = forward.Y * up.Y + up.X * forward.X + forward.Z * up.Z;
            float neg = -dot;
            up = new(forward.X * neg + up.X, forward.Y * neg + up.Y, forward.Z * neg + up.Z);
            float perpendicular = MathF.Sqrt(up.X * up.X + up.Y * up.Y + up.Z * up.Z);
            if (perpendicular == 0) GscVm.Scr_Error(i, "forward and up directions are parallel", false);
            up *= 1f / perpendicular;
            Vector3 left = new(forward.Z * up.Y - forward.Y * up.Z,
                forward.X * up.Z - forward.Z * up.X, forward.Y * up.X - forward.X * up.Y);
            forward.CopyTo(axis); left.CopyTo(axis[3..]); up.CopyTo(axis[6..]);
            // Retail607f10 rounds axis->angles before4d01f0 angles->axis.
            Span<float> angles = stackalloc float[3];
            GscBuiltinsCommon.AxisToAngles(axis, angles);
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
        }
        Span<float> quaternion = stackalloc float[4]; GscBuiltinsCommon.AxisToQuat(axis, quaternion);
        return new(origin, new(quaternion[0], quaternion[1], quaternion[2], quaternion[3]));
    }
}
