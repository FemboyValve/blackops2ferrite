using System.Buffers.Binary;
using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The bomb timer (UIElement method 92 of t6mp 00c8dba0, after setupGameTimerZombie): a text element showing the seconds
// left on one of the match state's two bomb timers (archivedState.bombTimer[2], which the server's GSC setbombtimer
// 00853670 writes, "A" / "primary" and "B" / "secondary"). The MP dem / sd HUDs use it for the planted bomb.
// Transcribed from the t6mp disassembly (capstone), both routines whole:
//   004d2e40 setupBombTimer: LUI_ToElement(L, 1) (006aa7c0); the byte +0xb8 = the timer index, the low byte of
//            __ftol2_sse (00a74ee0) of tonumber (00438890) of argument 2 when one is present (L->base + 8 < L->top),
//            else 0; then the layout callback +0xdc = 0098eb40. No render callback. Returns 0.
//   0098eb40 LUIElement_BombTimerLayout: with cgsArray (0113f168), cgArray (0113f18c) and cgArray->nextSnap (+0x28) all
//            non-NULL: timeLeft = the dword at nextSnap + 0x23b08 + 4 * byte +0xb8 (MatchState +0x23b00, +8 =
//            archivedState.bombTimer[0]) - nextSnap->serverTime (+8), a wrapping 32-bit sub. timeLeft <= 0 (signed):
//            "" (00c18f98); else va("%02d" (00c20b20), timeLeft / 1000) (00539660; the signed magic-number division,
//            truncation toward zero). The text (LUI_LUIElement_SetText 00623160). Then, in every case, the default layout
//            (00630bd0) with the callback's own arguments.
// t6zm twins, instruction-identical once absolute addresses are masked (capstone): 00416d20 setup, 0098ba10 layout.
// t6mp tests no index: the byte reaches 0x23b08 + 255 * 4 inside snapshot_s. The port's snapshot carries the 128-byte
// MatchState image only (indices 0..29); a larger index traps at the read (0098eb6d) instead of reading past it.
// ============================================================================
internal static partial class Lui
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupBombTimer = 0x004d2e40;   // entry 92
    public const uint T6_LUIElement_BombTimerLayout = 0x0098eb40;

    const int BombTimerIndex = 0xb8;
    // snapshot_s +0x23b08 - matchState (+0x23b00): MatchState +8, archivedState (+4) .bombTimer[0] (+4).
    const int MatchStateBombTimer = 0x8;

    static int bombTimerNativesRegistered_;

    /// <summary>Registers setupBombTimer and its layout callback at their t6mp addresses. Idempotent.</summary>
    public static void LUI_RegisterBombTimerNatives()
    {
        if (Interlocked.Exchange(ref bombTimerNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupBombTimer, LUI_LuaCall_LUIElement_SetupBombTimer,
            nameof(LUI_LuaCall_LUIElement_SetupBombTimer));
        LUI_RegisterLayoutCallback(T6_LUIElement_BombTimerLayout, LUIElement_BombTimerLayout, nameof(LUIElement_BombTimerLayout));
    }

    // t6mp 004d2e40: setupBombTimer.
    public static int LUI_LuaCall_LUIElement_SetupBombTimer(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint arg = LUI_ArgObj(L, 2);
        SetU8(e, BombTimerIndex, arg != 0 ? unchecked((byte)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg)))) : (byte)0);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_BombTimerLayout);
        return 0;
    }

    // t6mp 0098eb40: LUIElement_BombTimerLayout.
    public static void LUIElement_BombTimerLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                  int realDeltaMs, uint L)
    {
        byte[]? text = LUIX_BombTimerText(LuiCodEngine.Current, U8(element, BombTimerIndex));
        if (text != null)
            LUI_LUIElement_SetText(element, text, L);
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
    }

    /// <summary>0098eb40's text: null when cgsArray, cgArray or cg.nextSnap is NULL (no SetText), else "" or the
    /// "%02d" seconds of bomb timer <paramref name="index"/>.</summary>
    internal static byte[]? LUIX_BombTimerText(LuiCodEngine engine, byte index)
    {
        LuiCodCgs? cgs = engine.cgsArray;
        LuiCodCgame? cg = engine.cgArray;
        if (cgs == null || cg == null || cg.nextSnap == null)
            return null;
        LuiCodSnapshot nextSnap = cg.nextSnap;
        byte[] image = nextSnap.matchState.image
            ?? throw new HksTrapException(0x0098eb6d, "the bomb timer reads nextSnap's MatchState, which the host's snapshot does not carry");
        int at = MatchStateBombTimer + 4 * index;
        if (at + 4 > image.Length)
            throw new HksTrapException(0x0098eb6d,
                $"the bomb timer index {index} reads snapshot +0x{0x23b00 + at:x}, past the {image.Length}-byte MatchState");
        int timeLeft = unchecked(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(at, 4)) - nextSnap.serverTime);
        if (timeLeft <= 0)
            return [];
        return LuiCodSeam.va("%02d"u8, timeLeft / 1000).Bytes.ToArray();
    }
}
