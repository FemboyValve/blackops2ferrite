using System.Globalization;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// DIAGNOSTIC: a listing of a linked GSC function (the flow harness's T6_FLOW_GSC_DUMP). It walks the function's code as
// VM_Execute (GscVm.Execute.cs) reads the operands -- the alignments, the string ids the linker wrote, the builtin
// handler addresses, the script call targets -- and prints one instruction a line with the strings, builtin names
// and call targets resolved. Nothing of the game reads it: it shows what the authored scripts do.
// ============================================================================
internal static class T6GscListing
{
    static Dictionary<uint, string>? builtinNames_;

    static string BuiltinName(uint handler)
    {
        if (builtinNames_ == null)
        {
            builtinNames_ = [];
            foreach (var table in new[] { GscBuiltins.functions, GscBuiltins.common_functions, GscBuiltins.player_methods,
                         GscBuiltins.scriptent_methods, GscBuiltins.scriptvehicle_methods, GscBuiltins.hudelem_methods,
                         GscBuiltins.helicopter_methods, GscBuiltins.actor_methods, GscBuiltins.common_methods,
                         GscBuiltins.builtin_methods, GscBuiltins.client_functions, GscBuiltins.client_project_functions,
                         GscBuiltins.client_methods, GscBuiltins.client_project_methods })
                foreach (var def in table)
                    builtinNames_.TryAdd(def.ActionFunc, def.ActionString);
        }
        return builtinNames_.TryGetValue(handler, out string? name) ? name : $"builtin_{handler:x8}";
    }

    /// <summary>The object and the exported function's [start, end) code range, or null when the instance has not linked it.</summary>
    static (uint Start, uint End)? FunctionRange(GscInstance inst, XMemory memory, string file, string function)
    {
        for (int index = 0; index < inst.gObjFileInfoCount; ++index)
        {
            uint obj = inst.gObjFileInfo[index].activeVersion;
            if (obj == 0)
                continue;
            string name = memory.CString(obj + memory.U16(obj + (uint)GSC_OBJ.name));
            if (!string.Equals(name, file, StringComparison.OrdinalIgnoreCase))
                continue;
            uint exports = obj + memory.U32(obj + (uint)GSC_OBJ.exports_offset);
            int count = memory.U16(obj + (uint)GSC_OBJ.exports_count);
            uint start = 0, end = uint.MaxValue;
            bool found = false;
            var addresses = new List<uint>();
            for (int e = 0; e < count; ++e)
            {
                uint entry = exports + (uint)(e * GSC_OBJ.EXPORT_SIZE);
                uint address = memory.U32(entry + (uint)GSC_OBJ.export_address);
                addresses.Add(address);
                if (string.Equals(memory.CString(obj + memory.U16(entry + (uint)GSC_OBJ.export_name)), function, StringComparison.OrdinalIgnoreCase))
                {
                    start = address;
                    found = true;
                }
            }
            if (!found)
                return null;
            foreach (uint address in addresses)
                if (address > start && address < end)
                    end = address;
            if (end == uint.MaxValue)
                end = start + 0x4000;
            return (obj + start, obj + end);
        }
        return null;
    }

    /// <summary>The export names of the linked file, empty when the instance has not linked it.</summary>
    static List<string> ExportNames(GscInstance inst, XMemory memory, string file)
    {
        var names = new List<string>();
        for (int index = 0; index < inst.gObjFileInfoCount; ++index)
        {
            uint obj = inst.gObjFileInfo[index].activeVersion;
            if (obj == 0 || !string.Equals(memory.CString(obj + memory.U16(obj + (uint)GSC_OBJ.name)), file, StringComparison.OrdinalIgnoreCase))
                continue;
            uint exports = obj + memory.U32(obj + (uint)GSC_OBJ.exports_offset);
            for (int e = 0; e < memory.U16(obj + (uint)GSC_OBJ.exports_count); ++e)
                names.Add(memory.CString(obj + memory.U16(exports + (uint)(e * GSC_OBJ.EXPORT_SIZE) + (uint)GSC_OBJ.export_name)));
        }
        return names;
    }

    internal static IEnumerable<string> List(GscInstance inst, XAssetDatabase database, string file, string function)
    {
        // The linked code (strings, builtins and call targets fixed up) is the instance's script memory.
        var m = inst.scriptMemory?.Memory ?? database.Memory;
        // "*": the file's export names in table order, one a line (the functions a listing can ask for).
        if (function == "*")
        {
            foreach (string export in ExportNames(inst, m, file))
                yield return "  " + export;
            yield break;
        }
        if (FunctionRange(inst, m, file, function) is not { } range)
        {
            yield return $"{file}::{function}: not linked";
            yield break;
        }
        string Str(uint id) => id == 0 ? "\"\"" : "\"" + Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(id)) + "\"";
        // Variable and field names are canonical strings (gCanonicalStringTable, SL_GetCanonicalString at link time).
        var canonical = inst.canonicalStrings;
        string Canon(uint id) => canonical != null && id < canonical.gCanonicalStringTableCount ? canonical.gCanonicalStringTable[id] ?? $"canon{id}" : $"canon{id}";
        string Where(uint pos) => T6ClientScriptBuiltinCensusTests.DescribeCodePos(inst, database, pos);
        uint pos = range.Start;
        int guard = 0;
        while (pos < range.End && guard++ < 20000)
        {
            uint at = pos;
            byte op = m.U8(pos++);
            string name = op < GscOp.Names.Length ? GscOp.Names[op] : $"op{op}";
            string operand = "";
            switch (op)
            {
                case GscOp.OP_GetByte: operand = m.U8(pos++).ToString(CultureInfo.InvariantCulture); break;
                case GscOp.OP_GetNegByte: operand = "-" + m.U8(pos++).ToString(CultureInfo.InvariantCulture); break;
                case GscOp.OP_GetUnsignedShort: pos = A2(pos); operand = m.U16(pos).ToString(CultureInfo.InvariantCulture); pos += 2; break;
                case GscOp.OP_GetNegUnsignedShort: pos = A2(pos); operand = "-" + m.U16(pos).ToString(CultureInfo.InvariantCulture); pos += 2; break;
                case GscOp.OP_GetInteger: pos = A4(pos); operand = m.I32(pos).ToString(CultureInfo.InvariantCulture); pos += 4; break;
                case GscOp.OP_GetFloat: pos = A4(pos); operand = m.F32(pos).ToString("R", CultureInfo.InvariantCulture); pos += 4; break;
                case GscOp.OP_GetString:
                case GscOp.OP_GetIString:
                    pos = A2(pos); operand = Str(m.U16(pos)); pos += 2; break;
                case GscOp.OP_EvalFieldVariable:
                case GscOp.OP_EvalFieldVariableRef:
                case GscOp.OP_ClearFieldVariable:
                case GscOp.OP_EvalLocalVariable:
                case GscOp.OP_EvalLocalVariableRef:
                case GscOp.OP_ThreadObject:
                    pos = A2(pos); operand = Canon(m.U16(pos)); pos += 2; break;
                case GscOp.OP_GetVector:
                    pos = A4(pos);
                    operand = string.Create(CultureInfo.InvariantCulture, $"({m.F32(pos)}, {m.F32(pos + 4)}, {m.F32(pos + 8)})");
                    pos += 12; break;
                case GscOp.OP_GetAnimation:
                case GscOp.OP_GetHash:
                case GscOp.OP_ProfileStart:
                    pos = A4(pos); operand = $"0x{m.U32(pos):x8}"; pos += 4; break;
                case GscOp.OP_GetFunction:
                    pos = A4(pos); operand = "&" + Where(m.U32(pos)); pos += 4; break;
                case GscOp.OP_CreateLocalVariable:
                case GscOp.OP_SafeCreateLocalVariables:
                {
                    int count = m.U8(pos++);
                    var names = new List<string>();
                    for (int i = 0; i < count; ++i) { pos = A2(pos); names.Add(Canon(m.U16(pos))); pos += 2; }
                    operand = string.Join(' ', names);
                    break;
                }
                case GscOp.OP_RemoveLocalVariables:
                case GscOp.OP_EvalLocalVariableCached:
                case GscOp.OP_EvalLocalArrayRefCached:
                case GscOp.OP_SafeSetVariableFieldCached:
                case GscOp.OP_SafeSetWaittillVariableFieldCached:
                case GscOp.OP_EvalLocalVariableRefCached:
                case GscOp.OP_VectorConstant:
                case GscOp.OP_ScriptFunctionCallPointer:
                case GscOp.OP_ScriptMethodCallPointer:
                case GscOp.OP_ScriptThreadCallPointer:
                case GscOp.OP_ScriptMethodThreadCallPointer:
                    operand = m.U8(pos++).ToString(CultureInfo.InvariantCulture); break;
                case GscOp.OP_CallBuiltin:
                case GscOp.OP_CallBuiltinMethod:
                {
                    int argc = m.U8(pos++);
                    pos = A4(pos);
                    operand = $"{BuiltinName(m.U32(pos))} ({argc})";
                    pos += 4;
                    break;
                }
                case GscOp.OP_ScriptFunctionCall:
                case GscOp.OP_ScriptMethodCall:
                case GscOp.OP_ScriptThreadCall:
                case GscOp.OP_ScriptMethodThreadCall:
                {
                    int argc = m.U8(pos);
                    pos = A4(pos + 1);
                    operand = $"{Where(m.U32(pos))} ({argc})";
                    pos += 4;
                    break;
                }
                case GscOp.OP_JumpOnFalse:
                case GscOp.OP_JumpOnTrue:
                case GscOp.OP_JumpOnFalseExpr:
                case GscOp.OP_JumpOnTrueExpr:
                case GscOp.OP_Jump:
                case GscOp.OP_DevblockBegin:
                {
                    pos = A2(pos);
                    short offset = (short)m.U16(pos);
                    pos += 2;
                    operand = $"-> +0x{(uint)(pos + offset) - range.Start:x}";
                    break;
                }
                case GscOp.OP_Switch:
                {
                    pos = A4(pos);
                    uint table = (uint)(m.I32(pos) + (int)pos + 7) & ~3u;
                    operand = $"table +0x{table - range.Start:x}";
                    pos += 4;
                    break;
                }
                case GscOp.OP_EndSwitch:
                {
                    pos = A4(pos);
                    int count = m.I32(pos);
                    var cases = new List<string>();
                    uint entry = (pos + 7) & ~3u;
                    for (int i = 0; i < count; ++i)
                    {
                        uint key = m.U32(entry + (uint)(i * 8));
                        int offset = m.I32(entry + (uint)(i * 8) + 4);
                        cases.Add($"{key:x}=>+0x{(uint)(entry + (uint)(i * 8) + 8 + offset) - range.Start:x}");
                    }
                    operand = $"{count} cases " + string.Join(' ', cases);
                    pos = entry + (uint)(count * 8);
                    break;
                }
                case GscOp.OP_Object:
                    pos = A4(pos); operand = $"class {m.U32(pos)}"; pos = (pos + 7) & ~3u; operand += $" ent {m.I32(pos)}"; pos += 4; break;
            }
            yield return $"  +0x{at - range.Start:x4} {name} {operand}";
            if (op == GscOp.OP_End && pos >= range.End)
                break;
        }
    }

    static uint A2(uint pos) => (pos + 1) & ~1u;
    static uint A4(uint pos) => (pos + 3) & ~3u;
}
