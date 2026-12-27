using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;
using static T6.Content.LuiCod.LuiCodSeam;

namespace T6.Content.LuiCod;

// ============================================================================
// t6mp's profile menu expressions (rpnFunctions 00d621e8, name indices 11..16 of g_expFunctionNames), transcribed
// from the decrypted image. Each reads its controller with Com_LocalClient_GetControllerIndex(localClientNum)
// (00534d70) first, the name operand with GetOperand (004782b0), and ends with the common push (operands[0] = {type,
// value}, operandCount 1, operands[1].dataType VAL_INT, numOperandLists++). On a name operand that is not a string
// they call Expression_Error("Must use a string as the name of a profile value, not a %s\n") (00c28df0) and push a
// result type the body never initialised (a stack slot): a loud trap after the error is printed.
// ============================================================================
internal static partial class LuiCodUiExpr
{
    static LuiCodGamerProfile GamerProfile => LuiCodEngine.Current.GamerProfile;

    // The operand's type name in the error ("Int" 00c55ddc, "Float" 00bd4ff0, "String" 00c54034, else "").
    static ReadOnlySpan<byte> ProfileOperandTypeName(int dataType) => dataType switch
    {
        VAL_INT => "Int"u8,
        VAL_FLOAT => "Float"u8,
        VAL_STRING => "String"u8,
        _ => ""u8,
    };

    static void ProfileNameError(int dataType, uint address)
    {
        Expression_Error("Must use a string as the name of a profile value, not a %s\n"u8, HksPrintfArg.Str(ProfileOperandTypeName(dataType)));
        throw new HksTrapException(address, "profile UIExpression with a non-string name: retail pushes an uninitialised result type");
    }

    // ===== t6mp 008b9a50: GetProfileIntValue (rpnFunctions[12 + 0x18] "ProfileInt"; [11 + 0x18] "ProfileBool" is
    // 008b9b20, a jmp here): INT GamerProfile_GetInt(name, controller) (0054cb60). =====
    static void GetProfileIntValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        GetOperand(stack, out var op, out _, wantAddress: false);
        if (op.dataType != VAL_STRING)
            ProfileNameError(op.dataType, 0x008b9acf);
        lui_t0_expr_push(stack, VAL_INT, GamerProfile.GamerProfile_GetIntByName(op.@string, controller));
    }

    // ===== t6mp 008b9980: GetProfileFloatValue (rpnFunctions[13 + 0x18] "ProfileFloat"): FLOAT
    // GamerProfile_GetFloat(name, controller) (00517960). =====
    static void GetProfileFloatValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        GetOperand(stack, out var op, out _, wantAddress: false);
        if (op.dataType != VAL_STRING)
            ProfileNameError(op.dataType, 0x008b99ff);
        float value = GamerProfile.GamerProfile_GetFloatByName(op.@string, controller);
        lui_t0_expr_push(stack, VAL_FLOAT, BitConverter.SingleToInt32Bits(value));
    }

    // ===== t6mp 008b9760: GetProfileStringValue (rpnFunctions[14 + 0x18] "ProfileString"): STRING
    // GamerProfile_GetString(name, controller) (00628c00), "" (00c18f98) for NULL. =====
    static void GetProfileStringValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        GetOperand(stack, out var op, out _, wantAddress: false);
        if (op.dataType != VAL_STRING)
            ProfileNameError(op.dataType, 0x008b97ed);
        LuiCStr value = GamerProfile.GamerProfile_GetStringByName(op.@string, controller);
        lui_t0_expr_push_string(stack, value.IsNull ? s_empty : value);
    }

    // ===== t6mp 008b9680: GetProfileValueAsString (rpnFunctions[15 + 0x18] "ProfileValueAsString"): STRING
    // GamerProfile_GetVariableAsString(name, controller) (006dc0a0), "" for NULL. =====
    static void GetProfileValueAsString(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        GetOperand(stack, out var op, out _, wantAddress: false);
        if (op.dataType != VAL_STRING)
            ProfileNameError(op.dataType, 0x008b970d);
        LuiCStr value = GamerProfile.GamerProfile_GetVariableAsString(op.@string, controller);
        lui_t0_expr_push_string(stack, value.IsNull ? s_empty : value);
    }

    // ===== t6mp 008b9840: GetProfileArrayStringValue (rpnFunctions[16 + 0x18] "ProfileArrayString"): the top operand
    // list (GetOperandList 004b58f0); a count other than 2 prints Expression_Error("Invalid operand count -
    // profilearraystring expected to find two operands but instead found %i\n") and goes on with the list. A string
    // name and an INT index: STRING GamerProfile_GetArrayString(name, controller, index) (0058bf40), "" for NULL. A
    // non-INT index: Expression_Error("Must use an integer as the second argument (array index) for
    // profilearraystring, not a %s\n"); a non-string name: the name error; both push an uninitialised result type (a
    // loud trap here). =====
    static void GetProfileArrayStringValue(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        int controller = Com_LocalClient_GetControllerIndex(localClientNum);
        var list = new LUI_CoD_OperandList();
        GetOperandList(stack, list);
        if (list.operandCount != 2)
            Expression_Error("Invalid operand count - profilearraystring expected to find two operands but instead found %i\n"u8, list.operandCount);
        var name = list.operands[0];
        var index = list.operands[1];
        if (name.dataType != VAL_STRING)
            ProfileNameError(name.dataType, 0x008b9932);
        if (index.dataType != VAL_INT)
        {
            Expression_Error("Must use an integer as the second argument (array index) for profilearraystring, not a %s\n"u8,
                HksPrintfArg.Str(ProfileOperandTypeName(index.dataType)));
            throw new HksTrapException(0x008b9932, "ProfileArrayString with a non-INT index: retail pushes an uninitialised result type");
        }
        LuiCStr value = GamerProfile.GamerProfile_GetArrayString(name.@string, controller, index.intVal);
        lui_t0_expr_push_string(stack, value.IsNull ? s_empty : value);
    }

    static readonly LUI_CoD_ExpressionFunction s_GetProfileIntValue = GetProfileIntValue;
    static readonly LUI_CoD_ExpressionFunction s_GetProfileFloatValue = GetProfileFloatValue;
    static readonly LUI_CoD_ExpressionFunction s_GetProfileStringValue = GetProfileStringValue;
    static readonly LUI_CoD_ExpressionFunction s_GetProfileValueAsString = GetProfileValueAsString;
    static readonly LUI_CoD_ExpressionFunction s_GetProfileArrayStringValue = GetProfileArrayStringValue;

    /// <summary>The profile entries of rpnFunctions (00d621e8 + index * 4).</summary>
    public static LUI_CoD_ExpressionFunction? LUI_CoD_Profile_ExpressionFunction(int index) => index switch
    {
        11 + 0x18 => s_GetProfileIntValue,          // ProfileBool          00d62274 -> 008b9b20 (jmp 008b9a50)
        12 + 0x18 => s_GetProfileIntValue,          // ProfileInt           00d62278 -> 008b9a50
        13 + 0x18 => s_GetProfileFloatValue,        // ProfileFloat         00d6227c -> 008b9980
        14 + 0x18 => s_GetProfileStringValue,       // ProfileString        00d62280 -> 008b9760
        15 + 0x18 => s_GetProfileValueAsString,     // ProfileValueAsString 00d62284 -> 008b9680
        16 + 0x18 => s_GetProfileArrayStringValue,  // ProfileArrayString   00d62288 -> 008b9840
        _ => LUI_CoD_Unlockables_ExpressionFunction(index),   // LuiCodUnlockables.Bindings.cs
    };
}
