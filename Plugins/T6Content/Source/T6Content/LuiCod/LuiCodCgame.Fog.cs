using System.Numerics;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodCgame
{
    internal readonly T6ClientFog Fog = new();
}

// Game-owned rg.clientFogs lifecycle. The renderer receives owned constants;
// it never reads mutable server memory or reinterprets a script's fog string.
public sealed class T6ClientFog
{
    public readonly record struct Settings(int Start, int Finish, Vector4 Color,
        float FogStart, float Density, float HeightDensity, float BaseHeight,
        Vector4 SunColor, Vector3 SunDirection, float SunStartAngle,
        float SunEndAngle, float MaxDensity);
    public readonly record struct Constants(Vector4 FogColor, Vector4 FogConsts,
        Vector4 FogConsts2, Vector4 SunFogDirection, Vector4 SunFogColor, Vector4 SunFog);
    readonly Settings[] settings = new Settings[5];
    public int Index { get; private set; }
    public Settings GameSettings => settings[1];
    public Settings Current => settings[2];

    // R_SwitchFog0074b760 copies complete GfxFog values before setting times.
    public void Switch(int index, int start, int duration)
    {
        if ((uint)index > 1) throw new ArgumentOutOfRangeException(nameof(index));
        Index = index;
        if (settings[2].Density == 0) { settings[3] = settings[index]; duration = 0; }
        else settings[3] = settings[2];
        settings[4] = settings[index] with
        {
            Start = duration == 0 ? 0 : start,
            Finish = duration == 0 ? 0 : unchecked(start + duration),
        };
    }

    // CG_ParseFog0060f460: CS10 has either a single transition duration or the
    // complete game fog. Missing numeric tokens have Com_Parse/atof's zero.
    public void Parse(ReadOnlySpan<byte> text, int now)
    {
        var data = BgCharPtr.Of(text.ToArray());
        float ReadFloat() => (float)CRuntime.Atof(BgParse.Com_Parse(ref data).Token);
        float start = ReadFloat();
        byte[] second = BgParse.Com_Parse(ref data).Token.ToArray();
        if (second.Length == 0) { Switch(0, now, (int)start); return; }
        float density = (float)CRuntime.Atof(second), height = ReadFloat(), baseline = ReadFloat();
        Vector3 color = new(ReadFloat(), ReadFloat(), ReadFloat());
        int duration = LuiCodSeam.atoi(LuiCStr.Copy(BgParse.Com_Parse(ref data).Token));
        float scale = ReadFloat();
        Vector3 sunColor = new(ReadFloat(), ReadFloat(), ReadFloat());
        Vector3 sunDirection = new(ReadFloat(), ReadFloat(), ReadFloat());
        float sunStart = ReadFloat(), sunEnd = ReadFloat(), opacity = ReadFloat();
        settings[1] = new(0, 0, new(color, scale), start, density, height, baseline,
            new(sunColor, opacity), sunDirection, sunStart, sunEnd, density * 100);
        Switch(1, now, duration);
    }

    // R_UpdateFrameFog's ordinary scripted/default fog domain. Authored world
    // volume selection is a separate owner and cannot silently reuse this path.
    public Settings Update(int sceneTime, int worldFogFlags = 0)
    {
        if (worldFogFlags != 0)
            throw new HksTrapException(0x0088b5d0, "Authored world fog requires its captured volume selection owner");
        Settings target = settings[4], previous = settings[3];
        if (sceneTime >= target.Finish)
        {
            settings[2] = target;
            return PublishFrame();
        }
        float fraction = (float)unchecked(sceneTime - target.Start) / Math.Max(1, unchecked(target.Finish - target.Start));
        if (fraction > 1) fraction = 1;
        float Lerp(float a, float b) => (b - a) * fraction + a;
        Vector3 direction = new(Lerp(previous.SunDirection.X, target.SunDirection.X),
            Lerp(previous.SunDirection.Y, target.SunDirection.Y), Lerp(previous.SunDirection.Z, target.SunDirection.Z));
        float length = MathF.Sqrt(direction.Y * direction.Y + direction.X * direction.X + direction.Z * direction.Z);
        if (0 <= -length) length = 1;
        direction *= 1 / length;
        Vector4 Blend(Vector4 a, Vector4 b) => new(Lerp(a.X,b.X), Lerp(a.Y,b.Y), Lerp(a.Z,b.Z), Lerp(a.W,b.W));
        // Source blends scalar/color fields without overwriting the current
        // record's start/finish integers on the partial-transition branch.
        settings[2] = new(settings[2].Start, settings[2].Finish,
            Blend(previous.Color,target.Color), Lerp(previous.FogStart,target.FogStart),
            Lerp(previous.Density,target.Density), Lerp(previous.HeightDensity,target.HeightDensity),
            Lerp(previous.BaseHeight,target.BaseHeight), Blend(previous.SunColor,target.SunColor), direction,
            Lerp(previous.SunStartAngle,target.SunStartAngle), Lerp(previous.SunEndAngle,target.SunEndAngle),
            Lerp(previous.MaxDensity,target.MaxDensity));
        return PublishFrame();
    }

    Settings PublishFrame()
    {
        Settings s = settings[2];
        float scale = s.Color.W;
        settings[2] = s with
        {
            Color = new(scale * s.Color.X, scale * s.Color.Y, scale * s.Color.Z, s.SunColor.W),
            SunColor = new(scale * s.SunColor.X, s.SunColor.Y * scale, s.SunColor.Z * scale, s.SunColor.W),
        };
        return Index == 0 ? default : settings[2];
    }

    // R_GetFogSettings0074b670 returns game settings, rather than the currently
    // blended frame. Division by zero preserves the source IEEE result.
    public float[] GetSettings()
    {
        Settings s = settings[1];
        return [s.FogStart, 1 / s.Density, s.BaseHeight, 1 / s.HeightDensity,
            s.Color.X,s.Color.Y,s.Color.Z,s.Color.W,s.SunColor.X,s.SunColor.Y,s.SunColor.Z,
            s.SunDirection.X,s.SunDirection.Y,s.SunDirection.Z,s.SunStartAngle,s.SunEndAngle,s.SunColor.W];
    }

    // R_SetFrameFog source scalar order; caller supplies the actual view origin.
    public Constants FrameConstants(int sceneTime, Vector3 viewOrigin, int worldFogFlags = 0)
        => BuildFrameConstants(Update(sceneTime,worldFogFlags),viewOrigin);

    public static Constants BuildFrameConstants(Settings s, Vector3 viewOrigin)
    {
        float angleScale = BitConverter.UInt32BitsToSingle(0x3c8efa35);
        float c0 = MathF.Cos(s.SunStartAngle * angleScale), c1 = MathF.Cos(s.SunEndAngle * angleScale);
        float reciprocal = c0 - c1 != 0 ? 1 / (c0 - c1) : BitConverter.UInt32BitsToSingle(0x4b189680);
        Vector4 sun = new(Negative(c1 * reciprocal), reciprocal, 0, 0);
        Vector4 fog = default, fog2 = default;
        if (s.Density != 0)
        {
            float maximum = s.MaxDensity;
            if (s.Density * 100 < maximum) maximum = s.Density * 100;
            if (maximum < s.Density) maximum = s.Density;
            float log2 = (float)Math.Log(2.0);
            float term = MathF.Log(s.Density / maximum) - s.HeightDensity * (viewOrigin.Z - s.BaseHeight) * log2;
            float height = term >= 0 ? term + 1 : MathF.Exp(term);
            maximum = Negative(maximum);
            if (s.HeightDensity > 0) maximum *= log2;
            fog = new(term, maximum, s.FogStart * s.Density, Negative(s.HeightDensity * log2));
            fog2 = new(height,0,0,0);
        }
        return new(s.Color,fog,fog2,new(s.SunDirection,0),s.SunColor,sun);
    }
    static float Negative(float value) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(value) ^ 0x80000000u);
}

internal sealed partial class LuiCodCgameHudState
{
    void CG_ParseFog(int localClientNum)
    {
        if (localClientNum != 0) throw new HksTrapException(0x0060f460,"Fog requires the actual local cgame owner");
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x0113f18c,"CG_ParseFog has no cgame");
        cg.Fog.Parse(engine_.gameState.Get(10),cg.time);
    }
}

