using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

internal static partial class LuiCodFunctions
{
    // ===========================================================================================================
    // t6mp 0096f1a0: LUI_CoD_LuaCall_GetNumTextLines (Engine.GetNumTextLines; errorpopup.lua, the scrollable text
    // containers): text = tolstring(arg 1) (006a15c0) or NULL; font = arg 2's userdata payload (tag 7: +0x10) or light
    // userdata pointer (tag 2), else NULL; height = tonumber(arg 3), maxWidth = tonumber(arg 4) (00438890; 0 when
    // absent); push number LUI_GetNumTextLines_desc(Com_LocalClients_GetPrimary() (006b40f0), text, font, height,
    // maxWidth) (006d1fd0). Returns 1.
    // ===========================================================================================================
    [LuiCodFunction(0x0096f1a0)]
    public static int LUI_CoD_LuaCall_GetNumTextLines(uint L)
    {
        LuiCStr text = lui_t0_tostring(L, 1);
        uint fontArg = lui_t0_arg(L, 2);
        uint font = 0;
        if (fontArg != 0)
        {
            HksObject f = getobj(fontArg);
            if ((f.t & 0xf) == HKS_TUSERDATA)
                font = f.v + 0x10;
            else if ((f.t & 0xf) == HKS_TLIGHTUSERDATA)
                font = f.v;
        }
        float height = lui_t0_tonumber(L, 3);
        float maxWidth = lui_t0_tonumber(L, 4);
        if (text.IsNull)
            throw new HksTrapException(0x006d2018, "LUI_GetNumTextLines with a NULL text (retail reads through it)");
        int lines = Lui.Lui.LUI_GetNumTextLines_desc(LuiCodSeam.Com_LocalClients_GetPrimary(), text.Bytes, font, height, maxWidth);
        lui_t0_pushnumber(L, lines);
        return 1;
    }
}
