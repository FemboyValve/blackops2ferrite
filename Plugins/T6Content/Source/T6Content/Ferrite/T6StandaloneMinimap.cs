using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Content.FerriteUi;

// The standalone play session does not execute the map's GSC main. Supply only the verified _compass.gsc
// setupminimap contract from its actual map call and authored minimap_corner entities. A real server owns these
// configstrings itself; unsupported script versions/calls are reported, never assigned guessed bounds.
internal static class T6StandaloneMinimap
{
    internal const uint SetupSourceCrc = 0xb7eee60c;
    internal const int AspectDvarHash = 0x33cf364a;

    // Retail maps/mp/_load.gsc (source CRC 5ed07ac1), main at 0xf88:
    // 0x10ec..0x110c checks getdvar(#33cf364a) == "", then
    // setdvar("scr_RequiredMapAspectratio", "1"). Standalone load precedes
    // the server's map main, so reproduce that initialization in its owned dvars.
    // A nonempty "0" deliberately disables expansion; it is not a missing value.
    internal static float ResolveAspect(Dvars dvars)
    {
        if (Dvars.Dvar_GetVariantString(dvars.Dvar_FindMalleableVar(AspectDvarHash)).Length == 0)
            dvars.Dvar_SetFromStringByName("scr_RequiredMapAspectratio"u8, "1"u8);
        return Dvars.Dvar_GetFloat(dvars.Dvar_FindMalleableVar(AspectDvarHash));
    }

    internal static bool TryCreate(XAssetDatabase db, string map, float aspect, out string northText,
        out string config, out string reason)
    {
        northText = "0";
        config = "";
        reason = "";
        try
        {
            GscObj Script(string name)
            {
                var matches = db.AssetsOfType(XAssetType.ScriptParseTree).Where(e => e.Name == name).ToArray();
                if (matches.Length != 1)
                    throw new InvalidDataException($"script '{name}' requires one loaded asset; found {matches.Length}");
                var asset = matches[0];
                uint buffer = db.Memory.U32(asset.Header + L.ScriptParseTree.buffer);
                return GscObj.Parse(db.Memory.Span(buffer, db.Memory.I32(asset.Header + L.ScriptParseTree.len)).ToArray());
            }
            GscObj setup = Script("maps/mp/_compass.gsc");
            if (setup.Header.SourceCrc != SetupSourceCrc)
                throw new InvalidDataException("unsupported _compass.gsc setupminimap version");
            string material = ReadMaterial(Script($"maps/mp/{map}.gsc"));
            if (!db.AssetsOfType(XAssetType.Material).Any(e => e.Name == material))
                throw new InvalidDataException($"script minimap material '{material}' is not loaded");
            var mapEnts = db.AssetsOfType(XAssetType.MapEnts).Single(e => e.Name == $"maps/mp/{map}.d3dbsp");
            var entities = T6WorldEntities.Parse(db.Memory.CString(db.Memory.U32(mapEnts.Header + L.MapEnts.entityString)));
            northText = entities[0].GetValueOrDefault("northyaw", "0");
            if (string.IsNullOrWhiteSpace(northText))
                northText = "0";
            float yaw = float.Parse(northText, CultureInfo.InvariantCulture);
            var corners = entities.Where(e => e.GetValueOrDefault("targetname") == "minimap_corner").ToArray();
            if (corners.Length != 2)
                throw new InvalidDataException("setupminimap requires exactly two minimap_corner entities");
            static Vector2 Origin(IReadOnlyDictionary<string, string> entity)
            {
                string[] parts = entity["origin"].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3)
                    throw new InvalidDataException("minimap_corner origin is not a three-component vector");
                return new(float.Parse(parts[0], CultureInfo.InvariantCulture), float.Parse(parts[1], CultureInfo.InvariantCulture));
            }
            (Vector2 ul, Vector2 lr) = Bounds(Origin(corners[0]), Origin(corners[1]), yaw, aspect);
            static string F(float value) => value.ToString("F6", CultureInfo.InvariantCulture); // GScr_SetMinimap %f
            config = $"\"{material}\" {F(ul.X)} {F(ul.Y)} {F(lr.X)} {F(lr.Y)}";
            return true;
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or OverflowException)
        {
            northText = "0";
            config = "";
            reason = error.Message;
            return false;
        }
    }

    internal static string ReadMaterial(GscObj obj)
    {
        // The supported map main calls setupminimap("material") directly. Decode that literal through the GSC
        // string-fixup table rather than trusting a naming convention or scanning bytecode for incidental text.
        if (obj.Header.CsegOffset > obj.Buffer.Length || obj.Header.CsegSize > obj.Buffer.Length - obj.Header.CsegOffset ||
            obj.Header.StringTableFixupOffset > obj.Buffer.Length)
            throw new InvalidDataException("minimap script code or fixup table is outside the object");
        var main = obj.Exports.Single(e => e.Name == "main");
        if (main.Address < obj.Header.CsegOffset || main.Address >= obj.Header.CsegOffset + obj.Header.CsegSize)
            throw new InvalidDataException("minimap main export is outside the code segment");
        uint end = obj.Exports.Where(e => e.Address > main.Address).Select(e => e.Address)
            .DefaultIfEmpty(obj.Header.CsegOffset + obj.Header.CsegSize).Min();
        var imports = obj.Imports.Where(i => i.Name == "setupminimap" && i.Namespace == "maps/mp/_compass" &&
            i.Kind == GscImportKind.FunctionCall && i.ParamCount == 1).ToArray();
        uint site = imports.SelectMany(i => i.Addresses).Where(a => a >= main.Address && a < end).Single();
        byte[] b = obj.Buffer;
        if (site < 5 || site >= b.Length || b[site - 5] != GscOp.OP_PreScriptCall || b[site - 4] != GscOp.OP_GetString ||
            b[site] != GscOp.OP_ScriptFunctionCall)
            throw new InvalidDataException("setupminimap call does not have a direct material literal");
        int p = checked((int)obj.Header.StringTableFixupOffset);
        for (int i = 0; i < obj.Header.StringTableFixupCount; ++i)
        {
            if (p < 0 || p > b.Length - 4)
                throw new InvalidDataException("minimap string fixup header is outside the script");
            ushort textOffset = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(p, 2));
            int count = b[p + 2];
            byte type = b[p + 3];
            p += 4;
            if (count > (b.Length - p) / 4)
                throw new InvalidDataException("minimap string fixup sites are outside the script");
            for (int j = 0; j < count; ++j, p += 4)
            {
                if (type == 0 && BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p, 4)) == site - 2)
                {
                    if (textOffset >= b.Length)
                        throw new InvalidDataException("minimap material string is outside the script");
                    int terminator = Array.IndexOf(b, (byte)0, textOffset);
                    if (terminator <= textOffset)
                        throw new InvalidDataException("empty or unterminated minimap material");
                    return Encoding.Latin1.GetString(b, textOffset, terminator - textOffset);
                }
            }
        }
        throw new InvalidDataException("setupminimap material has no string fixup");
    }

    internal static (Vector2 UpperLeft, Vector2 LowerRight) Bounds(Vector2 corner0, Vector2 corner1, float yaw, float aspect)
    {
        if (!float.IsFinite(corner0.X) || !float.IsFinite(corner0.Y) || !float.IsFinite(corner1.X) ||
            !float.IsFinite(corner1.Y) || !float.IsFinite(yaw) || !float.IsFinite(aspect) || aspect < 0)
            throw new InvalidDataException("nonfinite or invalid minimap geometry");
        // GScr_Sin/Cos (0083dd30/0083dd60) keep the product wide until their float result, unlike CG_NorthDirectionChanged.
        double angle = (double)yaw * GscBuiltinsCommon.DEG2RAD;
        if (Math.Abs(angle) >= 9223372036854775808.0)
            throw new InvalidDataException("minimap north is outside the script trigonometry range");
        var north = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
        var west = new Vector2(-north.Y, north.X);
        Vector2 diff = corner1 - corner0, ul, lr;
        float northDiff = Vector2.Dot(diff, north);
        if (Vector2.Dot(diff, west) > 0)
        {
            if (northDiff > 0) { ul = corner1; lr = corner0; }
            else { Vector2 side = north * northDiff; ul = corner1 - side; lr = corner0 + side; }
        }
        else
        {
            if (northDiff > 0) { Vector2 side = north * northDiff; ul = corner0 + side; lr = corner1 - side; }
            else { ul = corner0; lr = corner1; }
        }
        float northPortion = Vector2.Dot(ul - lr, north), westPortion = Vector2.Dot(ul - lr, west);
        if (!float.IsFinite(northPortion) || !float.IsFinite(westPortion) || northPortion <= 0 || westPortion <= 0)
            throw new InvalidDataException("degenerate minimap rectangle");
        if (aspect > 0)
        {
            float ratio = westPortion / northPortion;
            Vector2 add = ratio < aspect
                ? west * (westPortion * (aspect / ratio - 1) * 0.5f)
                : north * (northPortion * (ratio / aspect - 1) * 0.5f);
            ul += add;
            lr -= add;
        }
        float finalNorth = Vector2.Dot(ul - lr, north), finalWest = Vector2.Dot(ul - lr, west);
        if (!float.IsFinite(ul.X) || !float.IsFinite(ul.Y) || !float.IsFinite(lr.X) || !float.IsFinite(lr.Y) ||
            !float.IsFinite(finalNorth) || !float.IsFinite(finalWest) || finalNorth <= 0 || finalWest <= 0)
            throw new InvalidDataException("minimap rectangle overflowed");
        return (ul, lr);
    }
}
