using System.Text.Json;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6LegacyUiExpressionOwnerTests
{
    [HudSuite("legacy-ui-numeric-callbacks")]
    static void NumericCallbacks(T6HudRig rig)
    {
        string? directory = Directory.GetCurrentDirectory();
        string? fixture = null;
        while (directory is not null)
        {
            string path = Path.Combine(directory, "projects", "BlackOps2CSharp", "Tests", "ViewOracle", "Data", "client_legacy_expression_extrema.json");
            if (File.Exists(path)) { fixture = path; break; }
            directory = Directory.GetParent(directory)?.FullName;
        }
        if (fixture is null) throw new FileNotFoundException("unchanged paired client min/max fixture required");
        using var document = JsonDocument.Parse(File.ReadAllText(fixture));
        rig.CheckEqual(document.RootElement.GetProperty("hooks").GetArrayLength(), 0, "numeric callback fixture has no hooks");
        rig.CheckEqual(document.RootElement.GetProperty("patches").GetArrayLength(), 0, "numeric callback fixture has no patches");
        foreach (var row in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            int index = row.GetProperty("index").GetInt32();
            var stack = new LUI_CoD_OperandStack { numOperandLists = 1 };
            foreach (var input in row.GetProperty("inputs").EnumerateArray())
            {
                var list = stack.stack[0];
                list.operands[list.operandCount++].SetInt(input[0].GetInt32(), unchecked((int)input[1].GetUInt32()));
            }
            LuiCodSeam.LUI_CoD_Seam_CallExpressionFunction(index, 0, 0, stack);
            rig.CheckEqual(stack.numOperandLists, 1, "min/max returns one operand list");
            rig.CheckEqual(stack.stack[0].operandCount, 1, "min/max returns one operand");
            rig.CheckEqual(stack.stack[0].operands[0].dataType, row.GetProperty("result")[0].GetInt32(), "min/max paired result type");
            rig.CheckEqual(unchecked((uint)stack.stack[0].operands[0].intVal), row.GetProperty("result")[1].GetUInt32(),
                "min/max paired exact word including signed zeros and NaN payloads");
        }
        var time = new LUI_CoD_OperandStack();
        LuiCodSeam.LUI_CoD_Seam_CallExpressionFunction(29, 0, 0, time);
        rig.CheckEqual(time.stack[0].operands[0].dataType, 0, "milliseconds is a native integer result");
        rig.CheckEqual(time.stack[0].operands[0].intVal, T6.Content.Lui.Lui.Sys_Milliseconds(), "milliseconds uses the mounted host clock");
        var undefined = new LUI_CoD_OperandStack { numOperandLists = 1 };
        undefined.stack[0].operandCount = 1;
        undefined.stack[0].operands[0].SetString(LuiCStr.Copy("3"u8));
        bool trapped = false;
        try { LuiCodSeam.LUI_CoD_Seam_CallExpressionFunction(27, 0, 0, undefined); }
        catch (HksTrapException) { trapped = true; }
        rig.Check(trapped, "undefined retail first-string accumulator has no fabricated numeric result");
    }

    [HudSuite("legacy-ui-expression-owner")]
    static void Expressions(T6HudRig rig)
    {
        string? directory = Directory.GetCurrentDirectory();
        string fixture = "";
        while (directory is not null)
        {
            string path = Path.Combine(directory, "projects", "BlackOps2CSharp", "Tests", "ViewOracle", "Data", "client_legacy_expression_operators.json");
            if (File.Exists(path)) { fixture = path; break; }
            directory = Directory.GetParent(directory)?.FullName;
        }
        if (fixture.Length == 0) throw new FileNotFoundException("unchanged retail client expression fixture is required");
        using var document = JsonDocument.Parse(File.ReadAllText(fixture));
        rig.CheckEqual(document.RootElement.GetProperty("hooks").GetArrayLength(), 0, "retail operator fixture has no hooks");
        rig.CheckEqual(document.RootElement.GetProperty("patches").GetArrayLength(), 0, "retail operator fixture has no patches");
        foreach (var row in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            int opcode = row.GetProperty("opcode").GetInt32();
            var stack = new LUI_CoD_OperandStack();
            foreach (var input in row.GetProperty("inputs").EnumerateArray())
            {
                var op = new LUI_CoD_Operand(); op.SetInt(input[0].GetInt32(), unchecked((int)input[1].GetUInt32()));
                LegacyUiExpressionOperators.Push(stack, op);
            }
            if (row.TryGetProperty("fault", out _))
            {
                bool trapped = false;
                try { LegacyUiExpressionOperators.Execute(opcode, stack); } catch (HksTrapException) { trapped = true; }
                rig.Check(trapped, $"opcode {opcode} preserves native processor fault");
                continue;
            }
            LegacyUiExpressionOperators.Execute(opcode, stack);
            var result = row.GetProperty("result");
            rig.CheckEqual(stack.numOperandLists, 1, $"opcode {opcode} produces one operand list");
            rig.CheckEqual(stack.stack[0].operands[0].dataType, result[0].GetInt32(), $"opcode {opcode} retail result type");
            uint actual = unchecked((uint)stack.stack[0].operands[0].intVal), expected = result[1].GetUInt32();
            // SSE NaN payload/sign selection is an acceptance boundary; ordinary
            // numeric words, infinities and signed zeros must remain exact.
            bool bothNaN = result[0].GetInt32() == 1 &&
                float.IsNaN(BitConverter.UInt32BitsToSingle(actual)) && float.IsNaN(BitConverter.UInt32BitsToSingle(expected));
            rig.Check(actual == expected || bothNaN, $"opcode {opcode} unchanged client result word: inputs={row.GetProperty("inputs").GetRawText()}, actual={actual:x8}, expected={expected:x8}");
        }
        var memory = new XMemory(); memory.Map(0x1000, 0x1000, "expression RPN fixture");
        memory.W32(0x1000 + L.ExpressionStatement.numRpn, 4);
        memory.W32(0x1000 + L.ExpressionStatement.rpn, 0x1100);
        memory.W32(0x1104, 0); memory.W32(0x1108, 7);
        memory.W32(0x1110, 0); memory.W32(0x1114, 5);
        memory.W32(0x1118, 1); memory.W32(0x111c, 5); memory.W32(0x1124, 3);
        var owner = new LegacyUiExpressionOwner(memory, Array.Empty<string>());
        rig.CheckEqual(owner.Float(0, 0, 0x1000), 12f, "authored RPN constants and lazy operator dispatch");
        rig.Check(owner.IsTrue(0, 0, 0x1000), "scalar boolean expression result");
        memory.W32(0x111c, 24);
        owner.Clear();
        bool missingMap = false;
        try { owner.Float(0, 0, 0x1000); } catch (HksTrapException) { missingMap = true; }
        rig.Check(missingMap, "missing authored function mapping cannot become callback zero");
        // COMMA preserves argument order and never collapses a multiargument
        // function call into a single scalar.
        var arguments = new LUI_CoD_OperandStack();
        var first = new LUI_CoD_Operand(); first.SetInt(0, 7);
        var second = new LUI_CoD_Operand(); second.SetInt(0, 5);
        LegacyUiExpressionOperators.Push(arguments, first); LegacyUiExpressionOperators.Push(arguments, second);
        LegacyUiExpressionOperators.Execute(18, arguments);
        rig.CheckEqual(arguments.stack[0].operandCount, 2, "COMMA retains two function arguments");
        rig.CheckEqual(arguments.stack[0].operands[0].intVal, 7, "COMMA keeps left argument first");
        rig.CheckEqual(arguments.stack[0].operands[1].intVal, 5, "COMMA keeps right argument second");
    }
}
