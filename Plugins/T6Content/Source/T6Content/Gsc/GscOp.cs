namespace T6.Content.Gsc;

/// <summary>The T6 GSC opcodes (the PDB's enum, BlackOps2 ghidra_types.h OP_End .. OP_DevblockEnd). VM_Execute
/// (t6mp 008f55b0) switches on the raw byte through a 0x7c-entry table (t6mp 008f8fb0): bytes above 0x7b are skipped
/// like a no-op, and some names share a body (OP_JumpBack and OP_Nop are no-ops, OP_ProfileStop pushes undefined like
/// OP_GetUndefined, OP_DevblockBegin jumps like OP_Jump, OP_VoidCodePos pushes a code position like OP_PreScriptCall).</summary>
internal static class GscOp
{
    public const byte OP_End = 0, OP_Return = 1, OP_GetUndefined = 2, OP_GetZero = 3, OP_GetByte = 4, OP_GetNegByte = 5,
        OP_GetUnsignedShort = 6, OP_GetNegUnsignedShort = 7, OP_GetInteger = 8, OP_GetFloat = 9, OP_GetString = 10,
        OP_GetIString = 11, OP_GetVector = 12, OP_GetLevelObject = 13, OP_GetAnimObject = 14, OP_GetSelf = 15,
        OP_GetLevel = 16, OP_GetGame = 17, OP_GetAnim = 18, OP_GetAnimation = 19, OP_GetGameRef = 20, OP_GetFunction = 21,
        OP_CreateLocalVariable = 22, OP_SafeCreateLocalVariables = 23, OP_RemoveLocalVariables = 24,
        OP_EvalLocalVariableCached = 25, OP_EvalArray = 26, OP_EvalLocalArrayRefCached = 27, OP_EvalArrayRef = 28,
        OP_ClearArray = 29, OP_EmptyArray = 30, OP_GetSelfObject = 31, OP_EvalFieldVariable = 32,
        OP_EvalFieldVariableRef = 33, OP_ClearFieldVariable = 34, OP_SafeSetVariableFieldCached = 35,
        OP_SafeSetWaittillVariableFieldCached = 36, OP_ClearParams = 37, OP_CheckClearParams = 38,
        OP_EvalLocalVariableRefCached = 39, OP_SetVariableField = 40, OP_CallBuiltin = 41, OP_CallBuiltinMethod = 42,
        OP_Wait = 43, OP_WaitTillFrameEnd = 44, OP_PreScriptCall = 45, OP_ScriptFunctionCall = 46,
        OP_ScriptFunctionCallPointer = 47, OP_ScriptMethodCall = 48, OP_ScriptMethodCallPointer = 49,
        OP_ScriptThreadCall = 50, OP_ScriptThreadCallPointer = 51, OP_ScriptMethodThreadCall = 52,
        OP_ScriptMethodThreadCallPointer = 53, OP_DecTop = 54, OP_CastFieldObject = 55, OP_CastBool = 56,
        OP_BoolNot = 57, OP_BoolComplement = 58, OP_JumpOnFalse = 59, OP_JumpOnTrue = 60, OP_JumpOnFalseExpr = 61,
        OP_JumpOnTrueExpr = 62, OP_Jump = 63, OP_JumpBack = 64, OP_Inc = 65, OP_Dec = 66, OP_Bit_Or = 67,
        OP_Bit_Xor = 68, OP_Bit_And = 69, OP_Equal = 70, OP_NotEqual = 71, OP_LessThan = 72, OP_GreaterThan = 73,
        OP_LessThanOrEqualTo = 74, OP_GreaterThanOrEqualTo = 75, OP_ShiftLeft = 76, OP_ShiftRight = 77, OP_Plus = 78,
        OP_Minus = 79, OP_Multiply = 80, OP_Divide = 81, OP_Modulus = 82, OP_SizeOf = 83, OP_WaitTillMatch = 84,
        OP_WaitTill = 85, OP_Notify = 86, OP_EndOn = 87, OP_VoidCodePos = 88, OP_Switch = 89, OP_EndSwitch = 90,
        OP_Vector = 91, OP_GetHash = 92, OP_RealWait = 93, OP_VectorConstant = 94, OP_IsDefined = 95,
        OP_VectorScale = 96, OP_AnglesToUp = 97, OP_AnglesToRight = 98, OP_AnglesToForward = 99,
        OP_AngleClamp180 = 100, OP_VectorToAngles = 101, OP_Abs = 102, OP_GetTime = 103, OP_GetDvar = 104,
        OP_GetDvarInt = 105, OP_GetDvarFloat = 106, OP_GetDvarVector = 107, OP_GetDvarColorRed = 108,
        OP_GetDvarColorGreen = 109, OP_GetDvarColorBlue = 110, OP_GetDvarColorAlpha = 111, OP_FirstArrayKey = 112,
        OP_NextArrayKey = 113, OP_ProfileStart = 114, OP_ProfileStop = 115, OP_SafeDecTop = 116, OP_Nop = 117,
        OP_Abort = 118, OP_Object = 119, OP_ThreadObject = 120, OP_EvalLocalVariable = 121,
        OP_EvalLocalVariableRef = 122, OP_DevblockBegin = 123, OP_DevblockEnd = 124, OP_Count = 125;

    /// <summary>The PDB names (the transcript and error reports print them).</summary>
    public static readonly string[] Names =
    [
        "End", "Return", "GetUndefined", "GetZero", "GetByte", "GetNegByte", "GetUnsignedShort", "GetNegUnsignedShort",
        "GetInteger", "GetFloat", "GetString", "GetIString", "GetVector", "GetLevelObject", "GetAnimObject", "GetSelf",
        "GetLevel", "GetGame", "GetAnim", "GetAnimation", "GetGameRef", "GetFunction", "CreateLocalVariable",
        "SafeCreateLocalVariables", "RemoveLocalVariables", "EvalLocalVariableCached", "EvalArray",
        "EvalLocalArrayRefCached", "EvalArrayRef", "ClearArray", "EmptyArray", "GetSelfObject", "EvalFieldVariable",
        "EvalFieldVariableRef", "ClearFieldVariable", "SafeSetVariableFieldCached", "SafeSetWaittillVariableFieldCached",
        "ClearParams", "CheckClearParams", "EvalLocalVariableRefCached", "SetVariableField", "CallBuiltin",
        "CallBuiltinMethod", "Wait", "WaitTillFrameEnd", "PreScriptCall", "ScriptFunctionCall",
        "ScriptFunctionCallPointer", "ScriptMethodCall", "ScriptMethodCallPointer", "ScriptThreadCall",
        "ScriptThreadCallPointer", "ScriptMethodThreadCall", "ScriptMethodThreadCallPointer", "DecTop",
        "CastFieldObject", "CastBool", "BoolNot", "BoolComplement", "JumpOnFalse", "JumpOnTrue", "JumpOnFalseExpr",
        "JumpOnTrueExpr", "Jump", "JumpBack", "Inc", "Dec", "Bit_Or", "Bit_Xor", "Bit_And", "Equal", "NotEqual",
        "LessThan", "GreaterThan", "LessThanOrEqualTo", "GreaterThanOrEqualTo", "ShiftLeft", "ShiftRight", "Plus",
        "Minus", "Multiply", "Divide", "Modulus", "SizeOf", "WaitTillMatch", "WaitTill", "Notify", "EndOn",
        "VoidCodePos", "Switch", "EndSwitch", "Vector", "GetHash", "RealWait", "VectorConstant", "IsDefined",
        "VectorScale", "AnglesToUp", "AnglesToRight", "AnglesToForward", "AngleClamp180", "VectorToAngles", "Abs",
        "GetTime", "GetDvar", "GetDvarInt", "GetDvarFloat", "GetDvarVector", "GetDvarColorRed", "GetDvarColorGreen",
        "GetDvarColorBlue", "GetDvarColorAlpha", "FirstArrayKey", "NextArrayKey", "ProfileStart", "ProfileStop",
        "SafeDecTop", "Nop", "Abort", "Object", "ThreadObject", "EvalLocalVariable", "EvalLocalVariableRef",
        "DevblockBegin", "DevblockEnd",
    ];
}
