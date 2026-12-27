using System.Text;

namespace T6.Content.Hks;

// Diagnostics only (no retail counterpart): a dump of the innermost Lua frames of a stripped script: the function's hash, its constants (field names, strings, numbers) and the live registers
// (type + short value). Used where a nil reaches C (LUI_LuaCall_LUIElement_SetText) to name the table field / variable that was nil.
internal static partial class Hks
{
    static string DescribeObject(uint t, uint v)
    {
        switch (t & 0xf)
        {
            case HKS_TNIL: return "nil";
            case HKS_TBOOLEAN: return v != 0 ? "true" : "false";
            case HKS_TNUMBER: return BitConverter.UInt32BitsToSingle(v).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            case HKS_TSTRING:
            {
                var bytes = hks_strbytes(v);
                int n = Math.Min(bytes.Length, 28);
                return "\"" + Encoding.Latin1.GetString(bytes[..n]) + (bytes.Length > n ? "..." : "") + "\"";
            }
            case HKS_TTABLE: return $"table@{v:x}";
            case HKS_TIFUNCTION: return "lua-fn";
            case HKS_TCFUNCTION: return "c-fn";
            case HKS_TUSERDATA: return "userdata";
            case HKS_TLIGHTUSERDATA: return "lightud";
            default: return "t" + (t & 0xf);
        }
    }

    /// <summary>The innermost <paramref name="frames"/> Lua frames: "#level hash=H ups=N params=P K[...] R[...]".</summary>
    public static string LuaFrameDump(uint L, int frames)
    {
        var text = new StringBuilder();
        var m = M;
        uint mark = CStackMark();
        try
        {
            uint ar = CStackAlloc((uint)HL.hks_Debug.Size);
            int shown = 0;
            for (int level = 0; level < 16 && shown < frames && hks_lua_getstack(L, level, ar) != 0; ++level)
            {
                if (m.I32(ar + HL.hks_Debug.i_tailcall) != 0)
                    continue;
                int ci = m.I32(ar + HL.hks_Debug.i_ci);
                uint frameBase = hks_ci_base(L, ci);
                if ((m.U32(frameBase - 8) & 0xf) != HKS_TIFUNCTION)
                    continue;
                uint closure = m.U32(frameBase - 4);
                uint proto = m.U32(closure + HL.HksLClosure.p);
                int sizek = (int)m.U32(proto + HL.HksProto.sizek);
                uint k = m.U32(proto + HL.HksProto.k);
                int maxStack = m.U16(proto + HL.HksProto.maxstacksize);
                text.Append($"[#{level} hash={m.U32(proto + HL.HksProto.hash)} ups={m.U16(proto + HL.HksProto.nups)} params={m.U8(proto + HL.HksProto.numparams)} K(");
                for (int i = 0; i < Math.Min(sizek, 40); ++i)
                    text.Append(i == 0 ? "" : ",").Append(DescribeObject(m.U32(k + (uint)i * 8), m.U32(k + (uint)i * 8 + 4)));
                text.Append(") R(");
                for (int r = 0; r < Math.Min(maxStack, 16); ++r)
                {
                    uint slot = frameBase + (uint)r * 8;
                    text.Append(r == 0 ? "" : ",").Append(DescribeObject(m.U32(slot), m.U32(slot + 4)));
                }
                text.Append(")] ");
                ++shown;
            }
        }
        catch (Exception error)
        {
            text.Append("(frame dump failed: " + error.Message + ")");
        }
        finally
        {
            CStackRelease(mark);
        }
        return text.ToString();
    }
}
