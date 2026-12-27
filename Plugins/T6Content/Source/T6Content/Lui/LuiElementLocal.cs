using System.Runtime.CompilerServices;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// lui_pc/lui_element_local.h: the inline stack-access idioms every t6mp UIElement method repeats, written once
// (shared by lui_element*.cpp, lui_anim.cpp, lui_layout.cpp in the reference; LUI part 2 uses them too). Each names
// the t6mp shape it stands for; none is a retail function of its own unless the comment gives an address.
// ============================================================================

internal static partial class Lui
{
    /// <summary>L-&gt;base.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint L_stackBase(uint L) => M.U32(L + HL.lua_State.@base);

    /// <summary>Argument i (1-based) as the methods read it: <c>base + (i - 1) &lt; top</c>, else absent (0). Retail
    /// never tests the type before tonumber.</summary>
    public static uint LUI_ArgObj(uint L, int i)
    {
        uint o = (uint)(L_stackBase(L) + (i - 1) * HL.HksObject.Size);
        return o < L_top(L) ? o : 0;
    }

    /// <summary>tonumber (00438890) of argument i, 0 when absent.</summary>
    public static float LUI_ArgNumber(uint L, int i)
    {
        uint o = LUI_ArgObj(L, i);
        return o != 0 ? hks_tonumber_obj(L, getobj(o)) : 0.0f;
    }

    /// <summary>The inline toboolean on an object: not nil and not (boolean false). 0 = absent = false.</summary>
    public static bool LUI_ObjTruthy(uint o)
    {
        if (o == 0)
            return false;
        var m = M;
        uint tag = m.U32(o) & 0xf;
        return tag != HKS_TNIL && (tag != HKS_TBOOLEAN || m.U32(o + 4) != 0);
    }

    /// <summary>t6mp 00434d30: lua_isnumber on an object (number, or a string that hks_str2number 00697ce0
    /// accepts).</summary>
    public static bool LUI_ObjIsNumber(uint o)
    {
        var m = M;
        uint tag = m.U32(o) & 0xf;
        if (tag == HKS_TNUMBER)
            return true;
        if (tag != HKS_TSTRING)
            return false;
        uint str = m.U32(o + 4);
        return hks_str2number(m.Bytes(str + HL.HksString.data, (int)hks_strlen(str)), out _);
    }

    /// <summary>The inline pointer read of an argument: full userdata -&gt; payload (+0x10), light userdata -&gt; the
    /// pointer, anything else -&gt; 0.</summary>
    public static uint LUI_ObjPointer(uint o)
    {
        var m = M;
        uint tag = m.U32(o) & 0xf;
        if (tag == HKS_TUSERDATA)
            return m.U32(o + 4) + (uint)HL.HksUserData.Size;
        if (tag == HKS_TLIGHTUSERDATA)
            return m.U32(o + 4);
        return 0;
    }

    /// <summary>The inline number push: tag 3, value, top++.</summary>
    public static void LUI_PushNumber(uint L, float f) => L_push(L, HksObject.Number(f));

    /// <summary>The inline boolean push: tag 1, value != 0, top++.</summary>
    public static void LUI_PushBoolean(uint L, bool b) => L_push(L, HksObject.Bool(b));

    /// <summary>The inline "gettable and replace the key": after pushing a key at top-1, t6mp calls hks_gettable
    /// (006191f0) on the table value it read BEFORE the push and stores the result over the key; top is
    /// unchanged.</summary>
    public static void LUI_GetTableReplaceKey(uint L, HksObject t)
    {
        uint key = L_top(L) - 8;
        var k = getobj(key);
        HksObject r = hks_gettable(L, t.t, t.v, k.t, k.v);
        setobj(L_top(L) - 8, r);
    }

    /// <summary>Push a C string, or nil for NULL (the inline strlen + 005e1450 sequence).</summary>
    public static void LUI_PushStringOrNil(uint L, ReadOnlySpan<byte> s)
    {
        if (IsNull(s))
        {
            L_push(L, HksObject.Nil);
            return;
        }
        hks_pushlstring(L, s);
    }

    /// <summary>
    /// t6mp 00702ca0: gettable with an object key (desc). Raw lookup by key type on a table, the __index path
    /// (00574e30) when that is nil, 00478b80 for non-tables. Same body as hks_lib_string.cpp's file-local copy.
    /// </summary>
    public static HksObject LUI_GetTableObjKey(uint L, uint t, uint tv, HksObject key)
    {
        if ((t & 0xf) == HKS_TTABLE)
        {
            uint tbl = tv;
            HksObject r;
            if ((key.t & 0xf) == HKS_TSTRING)
                r = hksH_getstr(tbl, key.t, key.v);
            else if ((key.t & 0xf) == HKS_TNUMBER)
                r = hksH_getnum(tbl, key.n);
            else
            {
                uint n = hksH_get_node(tbl, key);
                r = n == 0 ? default : getobj(n + HL.HksNode.val);
            }
            if ((r.t & 0xf) == 0)
                return hks_gettable_obj_table(L, t, tbl, key, 0, 0x20);
            return r;
        }
        return hks_gettable_obj_event(L, t, tv, key, 0, 0x20);
    }

    /// <summary>Element or its animation target: <c>current ? current : element</c> (the setters that write into the
    /// running animation's target state, e.g. setRGB 0096c080 / setLeftRight 0096cc80). The element starts with an
    /// animation state's layout, so HL.LUIAnimationState offsets apply to both.</summary>
    public static uint LUI_SetterTarget(uint e)
    {
        uint current = M.U32(e + HL.LUIElement.currentAnimationState);
        return current != 0 ? current : e;
    }

    /// <summary>Argument i present and lua_isnumber (00434d30) -- the guard of the setters that fall back to a
    /// default (lui_element_methods.cpp LUI_ArgIsNumber).</summary>
    public static bool LUI_ArgIsNumber(uint L, int i)
    {
        uint o = LUI_ArgObj(L, i);
        return o != 0 && LUI_ObjIsNumber(o);
    }
}
