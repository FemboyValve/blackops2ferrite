using T6.Content.Loader;
using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// EvaluateExpression008c5c00 / GetExpressionFloat / IsExpressionTrue. Function
// indices in a zone are functions.txt indices, not g_expFunctionNames indices.
// The managed dispatch cache belongs to this admitted zone lifetime; native
// callback pointers are never written into portable authored zone memory.
internal sealed class LegacyUiExpressionOwner
{
    readonly XMemory memory;
    readonly int[] functionMap;
    readonly Dictionary<uint, int> resolved = new();
    readonly Dictionary<uint, (uint Pointer, byte[] Text)> zoneStrings = new();
    readonly object evaluationGate = new();
    readonly List<EvaluationScratch> scratchFrames = new();
    int evaluationDepth;
    bool clearStringsWhenIdle;
    const int MaximumRetainedDepth = 8;
    const int MaximumRetainedAliases = 256;

    sealed class EvaluationScratch
    {
        internal readonly LUI_CoD_OperandStack Stack = new();
        internal readonly List<(uint Address, LUI_CoD_OperandList Alias)> Constants = new();
        readonly List<LUI_CoD_OperandList> aliases = new();

        internal LUI_CoD_OperandList AcquireAlias()
        {
            int index = Constants.Count;
            if (index >= MaximumRetainedAliases) return new(); // bounded retention, unchanged expression capacity
            if (index == aliases.Count) aliases.Add(new());
            return aliases[index];
        }

        internal void Reset()
        {
            Stack.Reset();
            foreach (var constant in Constants)
            {
                Array.Clear(constant.Alias.operands);
                constant.Alias.operandCount = 0;
            }
            Constants.Clear();
            if (Constants.Capacity > MaximumRetainedAliases) Constants.Capacity = MaximumRetainedAliases;
        }
    }

    internal LegacyUiExpressionOwner(XMemory memory, IEnumerable<string> functionTokens)
    {
        this.memory = memory;
        functionMap = functionTokens.Select(name =>
        {
            int found = -1;
            for (int i = 0; i < LuiCod.g_expFunctionNames.Length; ++i)
                if (string.Equals(name, System.Text.Encoding.Latin1.GetString(LuiCod.g_expFunctionNames[i]),
                    StringComparison.OrdinalIgnoreCase)) found = i;
            return found;
        }).ToArray();
        if (functionMap.Length > 1024) throw new ZoneMemoryException("expressions/functions.txt exceeds the native function map");
    }

    // Caller tokenizes the actual RAWFILE with Com_Parse, including comments and
    // quoted tokens, and must require that asset before constructing this owner.
    internal void Clear()
    {
        lock (evaluationGate)
        {
            resolved.Clear();
            // Reentrant host callbacks must not discard an outer evaluation's
            // authored string provenance before its constant write-back.
            if (evaluationDepth == 0) zoneStrings.Clear();
            else clearStringsWhenIdle = true;
        }
    }

    internal static LegacyUiExpressionOwner FromRawFile(XMemory memory, byte[] functionsText)
    {
        if (functionsText is null) throw new ArgumentNullException(nameof(functionsText));
        var tokens = new List<string>();
        var cursor = BgCharPtr.Of(functionsText);
        BgParse.Com_BeginParseSession("expressions/functions.txt"u8.ToArray());
        try
        {
            while (true)
            {
                var token = BgParse.Com_Parse(ref cursor);
                if (token.Token.Length == 0) break;
                tokens.Add(System.Text.Encoding.Latin1.GetString(token.Token));
            }
        }
        finally { BgParse.Com_EndParseSession(); }
        return new(memory, tokens);
    }

    internal bool Evaluate(int localClient, uint item, uint statement, out LUI_CoD_Operand result)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.HudExpression);
        // The monitor serializes this owner's mutable caches and is reentrant:
        // a nested callback gets a different scratch frame until the outer
        // evaluation returns. Depth/constant overflow stays a transient lease.
        lock (evaluationGate)
        {
            int depth = evaluationDepth;
            EvaluationScratch scratch;
            if (depth >= MaximumRetainedDepth) scratch = new();
            else
            {
                if (depth == scratchFrames.Count) scratchFrames.Add(new());
                scratch = scratchFrames[depth];
            }
            evaluationDepth++;
            try
            {
                bool succeeded = EvaluateCore(localClient, item, statement, scratch, out result);
                // Strings own/reference their original bytes independently of
                // scratch. An Operand* result, if a callback exposes one, needs
                // a detached alias graph before pooled slots are cleared.
                if (!result.address.IsNull) result.address = DetachAddress(result.address);
                return succeeded;
            }
            finally
            {
                scratch.Reset();
                evaluationDepth--;
                if (evaluationDepth == 0 && clearStringsWhenIdle)
                {
                    zoneStrings.Clear();
                    clearStringsWhenIdle = false;
                }
            }
        }
    }

    static LuiCodOperandRef DetachAddress(LuiCodOperandRef source)
    {
        var copied = new Dictionary<LUI_CoD_OperandList, LUI_CoD_OperandList>();
        LUI_CoD_OperandList Copy(LUI_CoD_OperandList original)
        {
            if (copied.TryGetValue(original, out var existing)) return existing;
            var result = new LUI_CoD_OperandList();
            copied.Add(original, result);
            result.CopyFrom(original);
            for (int i = 0; i < result.operands.Length; ++i)
            {
                var address = result.operands[i].address;
                if (!address.IsNull) result.operands[i].address = new(Copy(address.List!), address.Index);
            }
            return result;
        }
        return new(Copy(source.List!), source.Index);
    }

    bool EvaluateCore(int localClient, uint item, uint statement, EvaluationScratch scratch, out LUI_CoD_Operand result)
    {
        var stack = scratch.Stack;
        var constants = scratch.Constants;
        uint cursor = memory.U32(statement + L.ExpressionStatement.rpn);
        int count = memory.I32(statement + L.ExpressionStatement.numRpn);
        if (cursor == 0 || count < 1) throw new ZoneMemoryException("legacy expression has no admitted RPN storage");
        for (int entry = 0; entry < count; ++entry, cursor += L.expressionRpn.Size)
        {
            uint type = memory.U32(cursor);
            if (type == 3)
            {
                if (stack.numOperandLists > 1) return Error("stray operands in expression\n", out result);
                if (stack.numOperandLists == 0) return Error("At the end of EvaluateExpression, we have no operands!", out result);
                if (stack.stack[0].operandCount != 1) return Error("Incorrect number of results in expression\n", out result);
                result = stack.stack[0].operands[0];
                return true;
            }
            if (type == 0)
            {
                uint address = cursor + L.expressionRpn.data;
                // Keep one stable managed alias per constant address, so the
                // existing Dvar callbacks can perform genuine Operand write-back.
                LUI_CoD_OperandList? alias = null;
                foreach (var constant in constants)
                    if (constant.Address == address) { alias = constant.Alias; break; }
                if (alias is null)
                {
                    alias = scratch.AcquireAlias();
                    alias.operands[0] = Read(address);
                    constants.Add((address, alias));
                }
                RequireCapacity(stack);
                var top = stack.stack[stack.numOperandLists++];
                top.operands[0] = alias.operands[0]; top.operandCount = 1;
                top.operands[1].dataType = VAL_ADDRESS;
                top.operands[1].address = new(alias, 0);
                continue;
            }
            if (type is not (1 or 2)) throw new ZoneMemoryException($"unknown legacy RPN entry type {type}");
            int index;
            if (type == 1)
            {
                if (!resolved.TryGetValue(cursor, out index))
                {
                    index = memory.I32(cursor + L.expressionRpn.data);
                    if (index >= 24)
                    {
                        int fileIndex = index - 24;
                        if ((uint)fileIndex >= (uint)functionMap.Length || functionMap[fileIndex] < 0)
                            throw new HksTrapException(cursor, $"legacy expression function index {fileIndex} has no authenticated functions.txt mapping");
                        index = functionMap[fileIndex] + 24;
                    }
                    if ((uint)index >= 468) throw new ZoneMemoryException("legacy RPN callback index outside retail table");
                    resolved.Add(cursor, index);
                }
            }
            else
            {
                // A pre-resolved authored entry carries a real t6mp callback VA.
                uint address = memory.U32(cursor + L.expressionRpn.data);
                index = Array.IndexOf(LegacyUiExpressionCallbacks.Addresses, address);
                if (address == 0 || index < 0) throw new HksTrapException(address, "unknown pre-resolved legacy RPN callback");
            }
            RequireCapacity(stack);
            if (index < 24) LegacyUiExpressionOperators.Execute(index, stack);
            else LUI_CoD_Seam_CallExpressionFunction(index, localClient, item, stack);
            foreach (var constant in constants) Write(constant.Address, constant.Alias.operands[0]);
        }
        throw new ZoneMemoryException("legacy RPN storage has no END within its declared numRpn");
    }

    /// <summary>The rpnFunctions indices (24 and above: the functions, not the operators) a statement calls, in RPN
    /// order; -1 for a function index expressions/functions.txt does not map. For censuses: nothing is evaluated.</summary>
    internal IEnumerable<int> FunctionIndices(uint statement)
    {
        uint cursor = memory.U32(statement + L.ExpressionStatement.rpn);
        int count = memory.I32(statement + L.ExpressionStatement.numRpn);
        for (int entry = 0; cursor != 0 && entry < count; ++entry, cursor += L.expressionRpn.Size)
        {
            uint type = memory.U32(cursor);
            if (type == 3) yield break;
            if (type == 2)
            {
                int index = Array.IndexOf(LegacyUiExpressionCallbacks.Addresses, memory.U32(cursor + L.expressionRpn.data));
                if (index >= 24) yield return index;
            }
            else if (type == 1)
            {
                int index = memory.I32(cursor + L.expressionRpn.data);
                if (index < 24) continue;
                int fileIndex = index - 24;
                yield return (uint)fileIndex < (uint)functionMap.Length && functionMap[fileIndex] >= 0 ? functionMap[fileIndex] + 24 : -1;
            }
        }
    }

    internal float Float(int localClient, uint item, uint statement)
    {
        if (!Evaluate(localClient, item, statement, out var op)) return 0f; // native evaluation-error result
        return op.dataType switch
        {
            VAL_INT => op.intVal, VAL_FLOAT => op.floatVal,
            VAL_STRING => (float)HksCrt.strtod(op.@string.Bytes, out _),
            _ => throw new HksTrapException(statement, "legacy float result is not a scalar or string")
        };
    }

    internal bool IsTrue(int localClient, uint item, uint statement)
    {
        if (!Evaluate(localClient, item, statement, out var op)) return false;
        return op.dataType switch
        {
            VAL_INT => op.intVal != 0, VAL_FLOAT => T6.Content.Hks.Hks.hks_ftoi_trunc(op.floatVal) != 0,
            VAL_STRING => atoi(op.@string) != 0,
            _ => throw new HksTrapException(statement, "legacy boolean result is not a scalar or string")
        };
    }

    LUI_CoD_Operand Read(uint address)
    {
        var op = new LUI_CoD_Operand();
        int type = memory.I32(address), word = memory.I32(address + 4);
        // An authored string lives in zone memory, which is not the Lua VM's address space: the operand carries a copy
        // and Write puts the authored pointer back while the callbacks left the text alone.
        if (type == VAL_STRING)
        {
            uint pointer = unchecked((uint)word);
            byte[] text = pointer == 0 ? [] : System.Text.Encoding.Latin1.GetBytes(memory.CString(pointer));
            zoneStrings[address] = (pointer, text);
            op.SetString(pointer == 0 ? LuiCStr.Null : LuiCStr.Copy(text));
        }
        else if (type is VAL_INT or VAL_FLOAT or VAL_DVAR) op.SetInt(type, word);
        else throw new ZoneMemoryException($"unsupported legacy authored operand type {type}");
        return op;
    }

    void Write(uint address, in LUI_CoD_Operand op)
    {
        memory.W32(address, unchecked((uint)op.dataType));
        if (op.dataType == VAL_STRING)
        {
            if (zoneStrings.TryGetValue(address, out var authored) &&
                (authored.Pointer == 0 ? op.@string.IsNull : !op.@string.IsNull && op.@string.Bytes.SequenceEqual(authored.Text)))
            {
                memory.W32(address + 4, authored.Pointer);
                return;
            }
            if (!op.@string.IsVm && !op.@string.IsNull)
                throw new ZoneMemoryException("legacy constant write-back cannot retain a temporary managed string");
            memory.W32(address + 4, op.@string.VmAddress);
        }
        else memory.W32(address + 4, unchecked((uint)op.intVal));
    }

    static bool Error(string message, out LUI_CoD_Operand result)
    {
        Expression_Error(System.Text.Encoding.Latin1.GetBytes(message)); result = default; return false;
    }
    static void RequireCapacity(LUI_CoD_OperandStack stack)
    {
        if ((uint)stack.numOperandLists >= 60) throw new ZoneMemoryException("legacy RPN exceeds the native 60-list stack capacity");
    }
}
