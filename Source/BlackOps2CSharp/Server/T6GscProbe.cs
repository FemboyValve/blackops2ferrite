using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// DIAGNOSTIC: reads a script variable by path (the flow harness's `until probe gsc:<path>` / `state gsc:<path>`):
// level.a.b[key].c, a key being an integer or a string. Field names are canonical strings (looked up, never added); array
// keys go through Scr_FindArrayIndex. The value prints as its type and value: an int, a float, a string, an array with its
// size, a struct, an entity with its number. keys:<path> lists an object's or array's children. Nothing is changed.
// ============================================================================
internal static class T6GscProbe
{
    internal static string Read(GscInstance inst, string path, bool keys = false)
    {
        if (!path.StartsWith("level", StringComparison.Ordinal))
            return "(paths start at level)";
        uint objectId = inst.gScrVarPub.levelId;
        string rest = path[5..];
        VariableValue value = new(VAR_POINTER, objectId);
        int i = 0;
        while (i < rest.Length)
        {
            if (value.type != VAR_POINTER)
                return $"(not an object before '{rest[i..]}')";
            objectId = value.u;
            uint child;
            if (rest[i] == '.')
            {
                int end = i + 1;
                while (end < rest.Length && rest[end] != '.' && rest[end] != '[') ++end;
                string field = rest[(i + 1)..end];
                i = end;
                uint canon = Canonical(inst, field);
                if (canon == 0)
                    return $"undefined (no canonical name '{field}')";
                child = GscVariable.FindVariable(inst, objectId, canon);
            }
            else if (rest[i] == '[')
            {
                int end = rest.IndexOf(']', i);
                string key = rest[(i + 1)..end];
                i = end + 1;
                VariableValue index;
                if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                    index = new(VAR_INTEGER, (uint)number);
                else
                {
                    uint s = inst.sl.SL_FindString(Encoding.Latin1.GetBytes(key + "\0"));
                    if (s == 0)
                        return $"undefined (no string '{key}')";
                    index = new(VAR_STRING, s);
                }
                // A string key is looked up by its string id directly: Scr_FindArrayIndex releases the caller's reference to
                // the key string (SL_RemoveRefToString), which this read-only probe never took.
                child = index.type == VAR_STRING ? GscVariable.FindVariable(inst, objectId, index.u)
                    : GscVariable.Scr_FindArrayIndex(inst, objectId, index);
            }
            else
                return $"(bad path at '{rest[i..]}')";
            if (child == 0)
                return "undefined";
            ref ChildVariableValue c = ref inst.gScrVarGlob.childVariableValue[child];
            value = new(c.type & (int)VAR_MASK, c.u);
        }
        return keys ? Keys(inst, value) : Describe(inst, value);
    }

    static uint Canonical(GscInstance inst, string name)
    {
        var table = inst.canonicalStrings;
        if (table == null)
            return 0;
        for (uint k = 1; k < table.gCanonicalStringTableCount; ++k)
            if (string.Equals(table.gCanonicalStringTable[k], name, StringComparison.OrdinalIgnoreCase))
                return k;
        return 0;
    }

    static string Describe(GscInstance inst, VariableValue value) => value.type switch
    {
        VAR_UNDEFINED => "undefined",
        VAR_INTEGER => "int " + value.intValue.ToString(CultureInfo.InvariantCulture),
        VAR_FLOAT => "float " + value.floatValue.ToString("R", CultureInfo.InvariantCulture),
        VAR_STRING or VAR_ISTRING => "string \"" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(value.u)) + "\"",
        VAR_POINTER => DescribeObject(inst, value.u),
        VAR_VECTOR => string.Create(CultureInfo.InvariantCulture, $"vector ({GscVariable.VectorComponent(inst, value.u, 0)}, {GscVariable.VectorComponent(inst, value.u, 1)}, {GscVariable.VectorComponent(inst, value.u, 2)})"),
        _ => var_typename[value.type],
    };

    static string DescribeObject(GscInstance inst, uint id)
    {
        ref ObjectVariableValue obj = ref inst.gScrVarGlob.objectVariableValue[id];
        int type = (int)(obj.w & VAR_MASK);
        return type switch
        {
            VAR_ARRAY => $"array size {obj.u_f_next}",
            VAR_ENTITY => $"entity {obj.u_f_next & 0x3fff} class {obj.w >> 8}",
            _ => var_typename[type],
        };
    }

    static string Keys(GscInstance inst, VariableValue value)
    {
        if (value.type != VAR_POINTER)
            return Describe(inst, value);
        var names = new List<string>();
        var canonical = inst.canonicalStrings;
        bool array = (inst.gScrVarGlob.objectVariableValue[value.u].w & VAR_MASK) == VAR_ARRAY;
        for (uint index = inst.gScrVarGlob.objectVariableChildren[value.u].firstChild; index != 0 && names.Count < 400;
             index = inst.gScrVarGlob.childVariableValue[index].nextSibling)
        {
            uint name = inst.gScrVarGlob.childVariableValue[index].name;
            ref ChildVariableValue c = ref inst.gScrVarGlob.childVariableValue[index];
            string key = array
                ? GscVariable.Scr_GetArrayIndexValue(inst, name) is var k && k.type == VAR_STRING
                    ? "\"" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(k.u)) + "\"" : k.intValue.ToString(CultureInfo.InvariantCulture)
                : canonical != null && name < canonical.gCanonicalStringTableCount ? canonical.gCanonicalStringTable[name] ?? $"canon{name}" : $"name{name}";
            names.Add(key + "=" + Describe(inst, new(c.type & (int)VAR_MASK, c.u)));
        }
        return string.Join(", ", names);
    }
}
