using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

internal static partial class LuiCod
{
    // t6mp 005f3630 (uint) / 00438ad0 (float). Emit on the actual
    // controller root, with integer bit patterns or decoded floating values.
    internal static void CG_ClientFieldCodeCallback(int localClient, int entity,
        ReadOnlySpan<byte> name, bool floating, uint oldValue, uint newValue,
        bool newEntity, bool initialSnapshot, bool wasDemoJump)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClient);
        if (LUI_BeginEvent(CStr(LUI_CoD_GetRootNameForController(controller)), name, LUI_luaVM) == 0) return;
        LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
        LUI_SetTableBool("wasDemoJump"u8, wasDemoJump, LUI_luaVM);
        LUI_SetTableBool("initialSnap"u8, initialSnapshot, LUI_luaVM);
        LUI_SetTableBool("newEnt"u8, newEntity, LUI_luaVM);
        LUI_SetTableInt("entNum"u8, entity, LUI_luaVM);
        if (floating)
        {
            LUI_SetTableNumber("oldValue"u8, BitConverter.UInt32BitsToSingle(oldValue), LUI_luaVM);
            LUI_SetTableNumber("newValue"u8, BitConverter.UInt32BitsToSingle(newValue), LUI_luaVM);
        }
        else
        {
            LUI_SetTableInt("oldValue"u8, unchecked((int)oldValue), LUI_luaVM);
            LUI_SetTableInt("newValue"u8, unchecked((int)newValue), LUI_luaVM);
        }
        LUI_EndEvent(LUI_luaVM);
    }
}
