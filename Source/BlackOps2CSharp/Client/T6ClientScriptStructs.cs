using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Client radiant fields belong to instance 1. Sharing the server fieldBuffer
// silently discards the `client` keys and corrupts client createstruct values.
internal sealed class T6ClientScriptStructs(GscInstance instance, XAssetDatabase database)
{
    static byte[] Bytes(string value) => Encoding.Latin1.GetBytes(value);

    // t6mp 008f3910 / 008f3630, called by CScr_PostLoadScripts.
    internal void RegisterRadiantFields()
    {
        if (instance.inst != ScriptInstance.SCRIPTINSTANCE_CLIENT)
            throw new InvalidOperationException("Client radiant fields require script instance 1.");
        const string filename = "radiant/keys.txt";
        uint header = database.FindXAssetHeader(XAssetType.RawFile, filename);
        if (header == 0) throw new GscTrapException(0x008f35f0, $"cannot find '{filename}'");
        var memory = database.Memory;
        int length = memory.I32(header + L.RawFile.len);
        uint source = memory.U32(header + L.RawFile.buffer);
        var text = new BgCharPtr([.. memory.Span(source, length), 0], 0);
        var fields = new List<byte> { 0 };
        instance.gScrVarPub.fieldBuffer = fields.ToArray();
        BgParse.Com_BeginParseSession("Scr_AddFields"u8.ToArray());
        try
        {
            while (true)
            {
                byte[] typeName = BgParse.Com_Parse(ref text).Token.ToArray();
                if (text.IsNull) return;
                if (typeName.AsSpan().SequenceEqual("client"u8))
                    typeName = BgParse.Com_Parse(ref text).Token.ToArray();
                byte type = Encoding.Latin1.GetString(typeName) switch
                {
                    "float" => 6, "int" => 7, "string" => 2, "vector" => 4,
                    _ => throw new GscTrapException(0x008f3630,
                        $"unknown type '{Encoding.Latin1.GetString(typeName)}' in '{filename}'")
                };
                byte[] name = BgParse.Com_Parse(ref text).Token.ToArray();
                if (text.IsNull)
                    throw new GscTrapException(0x008f3630, $"missing field name in '{filename}'");
                for (int n = 0; n < name.Length; ++n) name[n] = (byte)BgParse.CrtToLower(name[n]);
                uint canonical = GscObjCompiler.SL_GetCanonicalString(instance, Encoding.Latin1.GetString(name), false);
                if (GscVariable.Scr_FindField(instance, [.. name, 0], out _) != 0)
                    throw new GscTrapException(0x008f3630, $"duplicate key '{Encoding.Latin1.GetString(name)}' in '{filename}'");
                fields.RemoveAt(fields.Count - 1);
                fields.AddRange(name);
                fields.Add(0);
                fields.Add((byte)canonical);
                fields.Add((byte)(canonical >> 8));
                fields.Add(type);
                fields.Add(0);
                instance.gScrVarPub.fieldBuffer = fields.ToArray();
            }
        }
        finally { BgParse.Com_EndParseSession(); }
    }

    // CScr_LoadStructs (source 0048c4c0), CG_SpawnStruct (0048b930).
    // The node loader is required when the map contains node_pathnode records;
    // a server Path_Node or skipped node is not a cgame node owner.
    internal void Load(IReadOnlyList<byte[]> entityStrings, uint initStructs, uint createStruct,
        Action<IReadOnlyList<KeyValuePair<string, string>>> spawnNode, Action<string> print)
    {
        if (initStructs != 0)
            GscVariable.RemoveRefToObject(instance, GscVm.Scr_ExecThread(instance, initStructs, 0));
        foreach (var entity in ReadEntities(entityStrings))
        {
            var fields = (List<KeyValuePair<string, string>>)entity;   // Parse's own list: the light's pl# rename edits it
            string classname = Value(fields, "classname");
            if (classname.Equals("node_pathnode", StringComparison.OrdinalIgnoreCase))
            {
                spawnNode(fields);
                continue;
            }
            if (classname.Equals("script_origin", StringComparison.OrdinalIgnoreCase))
            {
                string label = Value(fields, "script_label");
                if (label.Equals("random", StringComparison.OrdinalIgnoreCase) || label.Equals("looper", StringComparison.OrdinalIgnoreCase))
                    print($"*** Sound {label} warning : script_origin needs to be replaced with a script_struct\n");
                continue;
            }
            bool spawn = classname.Equals("script_struct", StringComparison.OrdinalIgnoreCase)
                || classname.Equals("script_brushmodel", StringComparison.OrdinalIgnoreCase)
                || classname.Equals("script_model", StringComparison.OrdinalIgnoreCase);
            if (classname.Equals("light", StringComparison.OrdinalIgnoreCase)
                && (CRuntime.Atoi(Bytes(Value(fields, "spawnflags"))) & 0x10) == 0)
            {
                spawn = true;
                for (int n = 0; n < fields.Count; ++n)
                    if (fields[n].Key.Equals("pl#", StringComparison.OrdinalIgnoreCase))
                        fields[n] = new("pl", fields[n].Value);
            }
            if (spawn) Spawn(fields, createStruct);
        }
    }

    internal uint Spawn(IReadOnlyList<KeyValuePair<string, string>> fields, uint createStruct)
    {
        GscVm.Scr_AddExecThread(instance, createStruct, 0);
        uint parent = GscVm.Scr_GetObject(instance, 0);
        foreach (var pair in fields)
        {
            uint field = PushValue(pair.Key, pair.Value);
            if (field == 0) continue;
            uint variable = GscVariable.Scr_GetVariableFieldIndex(instance, parent, field);
            instance.gScrVmPub.inparamcount = 0;
            GscVariable.SetVariableFieldValue(instance, variable, instance.vmValues[instance.gScrVmPub.top]);
            --instance.gScrVmPub.top;
        }
        return parent;
    }

    // CG_SetEntityScriptVariableInternal (0048b840). Numeric conversions use
    // the existing C runtime scanner, including partial %f vector conversion.
    internal uint PushValue(string key, string value)
    {
        uint field = GscVariable.Scr_FindField(instance, [.. Bytes(key), 0], out int type);
        if (field == 0) return 0;
        byte[] bytes = Bytes(value);
        switch (type)
        {
            case 2: GscVm.Scr_AddString(instance, [.. bytes, 0]); break;
            case 4:
                float[] vector = new float[3];
                CRuntime.ScanFloats(bytes, vector, false);
                GscVm.Scr_AddVector(instance, vector);
                break;
            case 6: GscVm.Scr_AddFloat(instance, (float)CRuntime.Atof(bytes)); break;
            case 7: GscVm.Scr_AddInt(instance, CRuntime.Atoi(bytes)); break;
            default: throw new GscTrapException(0x0048b840, $"unsupported radiant field type {type}");
        }
        return field;
    }

    static string Value(IReadOnlyList<KeyValuePair<string, string>> fields, string name)
    {
        foreach (var field in fields)
            if (field.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return field.Value;
        return "";
    }

    // G_ParseSpawnVars: keep source order and duplicate keys. The first match
    // is used for classname; assigning struct fields visits every pair.
    internal static IEnumerable<IReadOnlyList<KeyValuePair<string, string>>> ReadEntities(byte[] entityString)
    {
        var cursor = new BgCharPtr(entityString, 0);
        while (Parse(ref cursor) is { } fields) yield return fields;
    }

    // The base text, then (at its EOF) the addon map entity text: the parse's one-time transition (t6zm G_EntityParseToken
    // 004e0a50). An entity never straddles the boundary (each text ends at a NUL after a closing brace).
    internal static IEnumerable<IReadOnlyList<KeyValuePair<string, string>>> ReadEntities(IReadOnlyList<byte[]> entityStrings)
    {
        foreach (byte[] text in entityStrings)
            foreach (var fields in ReadEntities(text)) yield return fields;
    }

    static List<KeyValuePair<string, string>>? Parse(ref BgCharPtr cursor)
    {
        string? Next(ref BgCharPtr p)
        {
            var result = BgParse.Com_ParseExt(ref p, true);
            return p.IsNull ? null : Encoding.Latin1.GetString(result.Token[..Math.Min(result.Token.Length, 0x3ff)]);
        }
        string? open = Next(ref cursor);
        if (open == null) return null;
        if (open != "{") throw new GscTrapException(0x004afa50, $"G_ParseSpawnVars: found {open} when expecting {{");
        var fields = new List<KeyValuePair<string, string>>();
        int characters = 0;
        while (true)
        {
            string key = Next(ref cursor) ?? throw new GscTrapException(0x004afa50, "G_ParseSpawnVars: EOF without closing brace");
            if (key == "}") return fields;
            string value = Next(ref cursor) ?? throw new GscTrapException(0x004afa50, "G_ParseSpawnVars: EOF without closing brace");
            if (value == "}") throw new GscTrapException(0x004afa50, "G_ParseSpawnVars: closing brace without data");
            if (fields.Count >= 64) throw new GscTrapException(0x004afa50, "G_ParseSpawnVars: MAX_SPAWN_VARS");
            characters += key.Length + value.Length + 2;
            if (characters > 0x800) throw new GscTrapException(0x004afa50, "G_AddSpawnVarToken: MAX_SPAWN_VARS");
            fields.Add(new(key, value));
        }
    }
}
