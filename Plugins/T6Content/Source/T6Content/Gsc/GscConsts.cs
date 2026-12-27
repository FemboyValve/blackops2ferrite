namespace T6.Content.Gsc;

// ============================================================================
// scr_const (t6mp 024e5588): the script strings the game code compares against (notify names, bone tags, entity
// classes, means of death ...), interned once at boot by GScr_LoadConsts (t6mp 00565f30, server 00636d40). The table of
// steps is generated from t6mp (GscConsts.g.cs, Tools/generate_gsc_consts.py).
// ============================================================================

internal sealed class GscScrConst
{
    /// <summary>scr_const_t, one script string value per member (GscConsts.LoadOrder names them).</summary>
    public readonly ushort[] values = new ushort[GscConsts.Count];

    /// <summary>The value of a member by its scr_const_t name (e.g. "spawn", "aim_bone").</summary>
    public ushort this[string member] => values[GscConsts.MemberIndex(member)];
}

internal static partial class GscConsts
{
    static Dictionary<string, int>? s_members;

    /// <summary>The scr_const_t member index of a name; throws for an unknown name.</summary>
    public static int MemberIndex(string member)
    {
        s_members ??= BuildMembers();
        return s_members.TryGetValue(member, out int index) ? index
            : throw new KeyNotFoundException($"scr_const_t has no member '{member}'");
    }

    static Dictionary<string, int> BuildMembers()
    {
        var members = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (member, name, _) in LoadOrder)
            members.TryAdd(name, member);
        return members;
    }

    // ===== t6mp 00565f30: GScr_LoadConsts (server 00636d40) =====
    // Each step: scr_const.<member> = SL_GetString(text, 1) (t6mp 00479b40 -> 00501a60: SL_GetStringOfSize(text, 1,
    // strlen + 1, 6)), in retail order. Retail then tail-jumps to the next boot step (TailCall), which belongs to its
    // own owner, not to the constants.
    public static void GScr_LoadConsts(GscStringList sl, GscScrConst scr_const)
    {
        foreach (var (member, _, text) in LoadOrder)
        {
            byte[] bytes = new byte[text.Length + 1];
            System.Text.Encoding.Latin1.GetBytes(text, bytes);
            scr_const.values[member] = (ushort)sl.SL_GetStringOfSize(bytes, 1, (uint)bytes.Length, 6);
        }
    }
}
