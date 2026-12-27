using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

// P-14: the LUI bomb timer's layout (Lui/LuiElementBombTimer.cs) against retail. The oracle rows (T6BombTimerOracle.g.cs)
// are t6mp's 0098eb40 (LUIElement_BombTimerLayout) run whole in unicorn by Tests/ViewOracle/bomb_timer_oracle.py, with
// the image's own va 00539660 and CRT _vsnprintf, on random cgArray / cgsArray / nextSnap presence, element index bytes,
// serverTimes and MatchState words. Each row holds the inputs and what retail did: whether it called
// LUI_LUIElement_SetText and with which string. The replay builds the same cgame model and compares the port's text bytes.
// Row: hasCg, hasCgs, hasNextSnap, index, serverTime, 30 words (snapshot +0x23b08 ..), setText, length, 3 text words.
internal static partial class T6BombTimerTests
{
    const int Words = 30;

    [HudSuite("bomb-timer-oracle")]
    static void BombTimerOracle(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        using var scope = engine.Enter();
        var savedCg = engine.cgArray;
        var savedCgs = engine.cgsArray;
        int compared = 0, mismatches = 0, unset = 0, empty = 0, formatted = 0;
        try
        {
            for (int row = 0; row < Oracle.Length / OracleRow; ++row)
            {
                ReadOnlySpan<uint> c = Oracle.AsSpan(row * OracleRow, OracleRow);
                LuiCodSnapshot? next = null;
                if (c[2] != 0)
                {
                    next = new LuiCodSnapshot { serverTime = unchecked((int)c[4]) };
                    var image = new byte[0x80];   // MatchState (GL.MatchState.Size); +8 .. +0x7f are the row's words
                    for (int i = 0; i < Words; ++i)
                        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(8 + 4 * i, 4), c[5 + i]);
                    next.matchState.image = image;
                }
                engine.cgArray = c[0] != 0 ? new LuiCodCgame { nextSnap = next } : null;
                engine.cgsArray = c[1] != 0 ? new LuiCodCgs() : null;

                byte[]? got = T6.Content.Lui.Lui.LUIX_BombTimerText(engine, (byte)c[3]);
                bool expectSet = c[5 + Words] != 0;
                int length = (int)c[6 + Words];
                var expectBytes = new byte[12];
                for (int i = 0; i < 3; ++i)
                    BinaryPrimitives.WriteUInt32LittleEndian(expectBytes.AsSpan(4 * i, 4), c[7 + Words + i]);
                byte[]? expect = expectSet ? expectBytes.AsSpan(0, length).ToArray() : null;
                if (expect == null) ++unset;
                else if (expect.Length == 0) ++empty;
                else ++formatted;
                ++compared;
                bool same = expect == null ? got == null : got != null && got.AsSpan().SequenceEqual(expect);
                if (!same)
                {
                    ++mismatches;
                    if (mismatches <= 20)
                        Console.WriteLine($"row {row} (index {c[3]}, serverTime {unchecked((int)c[4])}): port " +
                            $"{(got == null ? "no SetText" : "\"" + System.Text.Encoding.Latin1.GetString(got) + "\"")}, retail " +
                            $"{(expect == null ? "no SetText" : "\"" + System.Text.Encoding.Latin1.GetString(expect) + "\"")}");
                }
            }
        }
        finally
        {
            engine.cgArray = savedCg;
            engine.cgsArray = savedCgs;
        }
        Console.WriteLine($"bomb-timer-oracle: {compared} rows compared ({unset} without SetText, {empty} empty, " +
            $"{formatted} formatted), {mismatches} mismatches");
        rig.CheckEqual(mismatches, 0, "0098eb40 matches t6mp on every oracle row");
        rig.Check(compared >= 500 && unset > 40 && empty > 100 && formatted > 200,
            "the oracle covers the NULL guards, the expired timer and the formatted seconds");
    }
}
