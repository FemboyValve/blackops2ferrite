using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-state-hash")]
    static void CheckClientStateHash(T6HudRig rig)
    {
        // Mix is order sensitive and deterministic; floats hash as their bits.
        rig.Check(T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, 1), 2) != T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, 2), 1),
            "client hash: the word fold is order sensitive");
        rig.CheckEqual(T6ClientStateHash.Mix(7, 1.5f), T6ClientStateHash.Mix(7, 1.5f), "client hash: the fold is deterministic");
        rig.Check(T6ClientStateHash.Mix(7, 0f) != T6ClientStateHash.Mix(7, -0f), "client hash: floats hash as their bits (-0 differs from 0)");
        var matrix = Matrix4x4.CreateTranslation(1, 2, 3);
        var other = matrix; other.M44 = 2f;
        rig.Check(T6ClientStateHash.Mix(0, in matrix) != T6ClientStateHash.Mix(0, in other), "client hash: every matrix float is hashed");

        // Windows: 600 fed frames close one window; two instances fed the same words agree at every frame, a changed word splits them.
        var a = new T6ClientStateHash();
        var b = new T6ClientStateHash();
        var c = new T6ClientStateHash();
        bool aligned = true, closedEarly = false;
        int closedAt = -1;
        for (int frame = 1; frame <= T6ClientStateHash.WindowFrames + 5; ++frame)
        {
            ulong v = (ulong)frame * 31, f = (ulong)frame * 17, r = (ulong)frame * 13, p = (ulong)frame * 7;
            bool closedA = a.Frame(v, f, r, p, 3, 4);
            b.Frame(v, f, r, p, 3, 4);
            c.Frame(v, f, r, frame == 100 ? p + 1 : p, 3, 4);
            if (closedA)
            {
                closedEarly |= frame != T6ClientStateHash.WindowFrames;
                closedAt = frame;
                string line = a.WindowLine();
                rig.Check(line.Contains("client-window index=0 frames=600 ", StringComparison.Ordinal) &&
                    line.Contains(" effects=3 elements=4 ", StringComparison.Ordinal), "client hash: the window line names the window: " + line);
            }
            aligned &= a.Current() == b.Current();
        }
        rig.CheckEqual(closedAt, T6ClientStateHash.WindowFrames, "client hash: a window closes at 600 frames");
        rig.Check(!closedEarly && a.Windows == 1 && a.Frames == T6ClientStateHash.WindowFrames + 5, "client hash: one window, every frame counted");
        rig.Check(aligned, "client hash: equal inputs give equal fingerprints at every frame");
        rig.Check(a.Current() != c.Current(), "client hash: one changed pose word changes the fingerprint (also after the window closed)");
        rig.CheckEqual(a.Current().Length, 16, "client hash: sixteen hex digits");

        // Seeded presentation streams: same match seed, same sequence; a new seed restarts the stream; streams differ.
        T6SessionRandom.Seed(0x1234abcd);
        var first = new T6SessionRandom.Stream(T6SessionRandom.WeaponPresentation);
        var second = new T6SessionRandom.Stream(T6SessionRandom.WeaponPresentation);
        var audio = new T6SessionRandom.Stream(T6SessionRandom.AudioAlias);
        int[] firstDraws = new int[8], secondDraws = new int[8], audioDraws = new int[8];
        for (int i = 0; i < 8; ++i) { firstDraws[i] = first.Next(0, 100000); secondDraws[i] = second.Next(0, 100000); audioDraws[i] = audio.Next(0, 100000); }
        rig.Check(firstDraws.AsSpan().SequenceEqual(secondDraws), "session random: equal seed and stream give equal sequences");
        rig.Check(!firstDraws.AsSpan().SequenceEqual(audioDraws), "session random: distinct streams differ");
        T6SessionRandom.Seed(0x1234abcd);
        int[] again = new int[8];
        for (int i = 0; i < 8; ++i) again[i] = first.Next(0, 100000);
        rig.Check(again.AsSpan().SequenceEqual(firstDraws), "session random: seeding the match again restarts every stream");
        T6SessionRandom.Seed(0x1234abce);
        rig.Check(first.Next(0, 100000) != firstDraws[0] || first.Next(0, 100000) != firstDraws[1], "session random: another seed gives another sequence");
        T6SessionRandom.ResetForTests();

        // Server fingerprint v2: the cgame holdrand (client-advanced) left it, G_irand's holdrand entered it.
        rig.CheckEqual(T6MatchStateHash.Version, 2, "server fingerprint: version 2");
        var g = rig.Game;
        uint savedCgame = g.holdrand_d631f8, savedIrand = T6.Content.Gsc.GscRandom.State;
        try
        {
            var before = new T6MatchStateHash(); before.Frame(g);
            g.holdrand_d631f8 ^= 0x5a5a5a5a;
            var afterCgame = new T6MatchStateHash(); afterCgame.Frame(g);
            rig.CheckEqual(afterCgame.Current(), before.Current(), "server fingerprint: the cgame holdrand is not hashed");
            T6.Content.Gsc.GscRandom.G_srand(savedIrand ^ 0x3c3c3c3c);
            var afterIrand = new T6MatchStateHash(); afterIrand.Frame(g);
            rig.Check(afterIrand.Current() != before.Current(), "server fingerprint: G_irand's holdrand is hashed");
        }
        finally { g.holdrand_d631f8 = savedCgame; T6.Content.Gsc.GscRandom.G_srand(savedIrand); }
    }
}
