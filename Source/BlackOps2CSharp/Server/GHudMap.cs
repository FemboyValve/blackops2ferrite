using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4: the map / minimap builtins the compass and minimap read -- setmapcenter (configstring 0xd), setminimap (configstring
// 0x423 CS_MINIMAP and level.compassMapUpperLeft / WorldSize), getgametypeenumfromname, setdemointermissionpoint.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The nine floats t6mp keeps at 0x292a4f0..0x292a510 (setmapcenter's truncated centre and the derived bounds
    /// SV_LocateGameData 00548f90 copies into the server's world data: G2's world sectors read them).</summary>
    public readonly float[] mapCenterBounds = new float[9];

    // ===== t6mp 005cafe0: the setmapcenter body (server 0061?) =====
    // The centre truncated to integral floats; configstring 0xd = "%g %g %g" of it; the bounds: centre - 32768 + 100,
    // centre + 32768 - 1 - 100 (x, y) and z with 65536 instead of 32768.
    void SetMapCenter(ReadOnlySpan<float> v)
    {
        float x = Cvtt(v[0]), y = Cvtt(v[1]), z = Cvtt(v[2]);
        mapCenterBounds[0] = x;
        mapCenterBounds[1] = y;
        mapCenterBounds[2] = z;
        SV_SetConfigstring(0xd, $"{G(x)} {G(y)} {G(z)}");
        mapCenterBounds[3] = x - 32768.0f + 100.0f;
        mapCenterBounds[4] = y - 32768.0f + 100.0f;
        mapCenterBounds[5] = z - 65536.0f + 100.0f;
        mapCenterBounds[6] = x + 32768.0f - 1.0f - 100.0f;
        mapCenterBounds[7] = y + 32768.0f - 1.0f - 100.0f;
        mapCenterBounds[8] = z + 65536.0f - 1.0f - 100.0f;
    }

    /// <summary>printf %g of a float promoted to double.</summary>
    static string G(float f) => T6.Content.Gsc.GscFormat.va("%g", (double)f);

    void RegisterHudMap()
    {
        // 008552a0 setmapcenter(origin).
        Fn(0x008552a0, g =>
        {
            Span<float> v = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 0, v);
            g.SetMapCenter(v);
        });

        // 008554d0 setminimap(material, ulx, uly, lrx, lry) (server GScr_SetMinimap): the corner offsets are rotated by the
        // north yaw of configstring 0x422 (atof, degrees * 0.0174532924, sincos): sizeX = sin * dx - cos * dy and
        // sizeY = -(cos * dx) - sin * dy (dx, dy the corner differences). Either size below zero (or unordered) is the
        // script error "lower-right X and Y coordinates must be both south and east of upper-left X and Y coordinates in
        // terms of the northyaw". level.compassMapUpperLeft (+0x2af8) = (ulx, uly), compassMapWorldSize (+0x2b00) = the
        // sizes; configstring 0x423 = "\"<material>\" %f %f %f %f" of ulx, uly, lrx, lry.
        Fn(0x008554d0, g =>
        {
            string material = S(GscVm.Scr_GetString(g.inst, 0));
            float ulx = (float)GscVm.Scr_GetFloat(g.inst, 1);
            float uly = (float)GscVm.Scr_GetFloat(g.inst, 2);
            float lrx = (float)GscVm.Scr_GetFloat(g.inst, 3);
            float lry = (float)GscVm.Scr_GetFloat(g.inst, 4);
            g.SetMinimap(material, ulx, uly, lrx, lry);
        });

        // 00854330 getgametypeenumfromname(name, flag) (server GScr_GetGameTypeEnumFromName): the index of the gametype
        RegisterGametypeMapBuiltins();
    }

    /// <summary>GScr_SetMinimap's state update, shared by the script and the live map bootstrap.</summary>
    internal void SetMinimap(string material, float ulx, float uly, float lrx, float lry)
    {
        string yawText = SV_GetConfigstring(0x422);
        float radians = (float)(CRuntime.Atof(B(yawText)) * 0.0174532923847437);
        double sinCos = Math.Sin(radians), cosCos = Math.Cos(radians);
        float sin = (float)sinCos, cos = (float)cosCos;
        float dx = lrx - ulx, dy = lry - uly;
        float sizeX = sin * dx - cos * dy;
        float sizeY = -(cos * dx) - sin * dy;
        mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapWorldSize)) = sizeX;
        mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapWorldSize + 4)) = sizeY;
        if (0.0f > sizeX || 0.0f > sizeY || float.IsNaN(sizeX) || float.IsNaN(sizeY))
            GscVm.Scr_Error(inst, "lower-right X and Y coordinates must be both south and east of upper-left X and Y coordinates in terms of the northyaw", false);
        mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapUpperLeft)) = ulx;
        mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapUpperLeft + 4)) = uly;
        string f(float v) => ((double)v).ToString("F6", System.Globalization.CultureInfo.InvariantCulture);
        SV_SetConfigstring(0x423, $"\"{material}\" {f(ulx)} {f(uly)} {f(lrx)} {f(lry)}");
    }

    void RegisterGametypeMapBuiltins()
    {

        // 00854330 getgametypeenumfromname(name, flag) (server GScr_GetGameTypeEnumFromName): the index of the gametype
        // (LiveStats_GetGameTypeIndexFromName 0048f3c0: hash of the lowercased name against s_gameTypesTable; the hardcore
        // name is index + 0x20); -1 is the script error "GetGameTypeEnumFromName: Invalid gametype parameter: '%s' supplied
        // to GetGameTypeEnumFromName" (an empty name prints "unknown").
        Fn(0x00854330, g =>
        {
            string name = S(GscVm.Scr_GetString(g.inst, 0));
            GscVm.Scr_GetInt(g.inst, 1);
            int index = LuiCodEngine.Current.Challenges.LiveStats_GetGameTypeIndexFromName_desc(B(name), false);
            if (index != -1)
            {
                GscVm.Scr_AddInt(g.inst, index);
                return;
            }
            GscVm.Scr_Error(g.inst, $"GetGameTypeEnumFromName: Invalid gametype parameter: '{(name.Length == 0 ? "unknown" : name)}' supplied to GetGameTypeEnumFromName", false);
        });

        // 008552c0 setdemointermissionpoint(origin, angles): only while a demo is being recorded (0069dc50: demo recording
        // enabled for an online game, 0063d100: the demo state is 1); the port records no demos, so nothing runs.
        Fn(0x008552c0, g =>
        {
            g.PortOmitted(0x005e4360, "setdemointermissionpoint", "demo recording is not ported (0069dc50 is false without an online game)");
        });
    }
}
