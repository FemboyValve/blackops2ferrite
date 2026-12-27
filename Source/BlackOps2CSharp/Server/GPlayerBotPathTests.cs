using System.Numerics;

namespace T6.Game;

internal static class GPlayerBotPathTests
{
    [HudSuite("botpath")]
    static void Path(T6HudRig rig)
    {
        // Expected bits are captured by unchanged client00900fb0, not generated
        // from this kernel. See Tests/LaneHOracle/bot_path_client_oracle.py.
        (float X, float Z, bool Flying, int Negotiation, int Length, uint XBits, uint LengthBits)[] cases =
        [
            (10, 0, false, 0, 4, 1092616287, 1119092724),
            (110, 0, false, 0, 3, 1121714188, 1119092724),
            (110, 0, true, 0, 4, 1117257731, 1103101940),
            (110, 34, true, 0, 3, 1121714188, 1119092724),
            (210, 0, false, 2, 4, 0, 1120403456),
        ];
        byte[] path = new byte[0x414];
        foreach (var c in cases)
        {
            Array.Clear(path);
            for (int i = 0; i < 4; ++i)
            {
                T6BotPath.V(path, i * 28, new(300 - i * 100, 0, 34));
                T6BotPath.F(path, i * 28 + 12, 1);
                T6BotPath.F(path, i * 28 + 20, 100);
            }
            T6BotPath.S(path, T6BotPath.Length, 4);
            T6BotPath.S(path, T6BotPath.Negotiation, c.Negotiation);
            T6BotPath.I(path, T6BotPath.Flags, c.Flying ? 0x10000 : 0);
            T6BotPath.V(path, T6BotPath.Direction, new(1, 0, 1));
            T6BotPath.V(path, T6BotPath.CurrentPoint, new(0, 0, 34));
            T6BotPath.F(path, T6BotPath.CurrentLength, 100);
            T6BotPath.Trim(path, new(c.X, 0, c.Z));
            rig.Check(T6BotPath.S(path, T6BotPath.Length) == c.Length, $"native trim retained length {c}");
            rig.Check(unchecked((uint)T6BotPath.I(path, T6BotPath.CurrentPoint)) == c.XBits, $"native trim current x bits {c}");
            rig.Check(T6BotPath.I(path, T6BotPath.CurrentPoint + 4) == 0 && T6BotPath.I(path, T6BotPath.CurrentPoint + 8) == 1107820544,
                $"native trim preserves authored elevation {c}");
            rig.Check(unchecked((uint)T6BotPath.I(path, T6BotPath.CurrentLength)) == c.LengthBits, $"native trim current segment length bits {c}");
        }
        Array.Clear(path);
        Vector3[] positions = [new(200, 200, 34), new(200, 0, 34), new(100, 0, 34), new(0, 0, 34)];
        for (int i = 0; i < 4; ++i) T6BotPath.V(path, i * 28, positions[i]);
        T6BotPath.F(path, 12, 0); T6BotPath.F(path, 16, 1); T6BotPath.F(path, 20, 200);
        for (int i = 1; i < 3; ++i) { T6BotPath.F(path, i * 28 + 12, 1); T6BotPath.F(path, i * 28 + 20, 100); }
        T6BotPath.S(path, T6BotPath.Length, 4);
        T6BotPath.V(path, T6BotPath.CurrentPoint, positions[3]);
        T6BotPath.F(path, T6BotPath.CurrentLength, 100);
        T6BotPath.F(path, T6BotPath.Amount, 32768);
        var look = T6BotPath.Calculate(path, new(10, 20, 0));
        rig.Check(BitConverter.SingleToUInt32Bits(look.Position.X) == 1128792064 && BitConverter.SingleToUInt32Bits(look.Position.Y) == 1125607704 &&
            BitConverter.SingleToUInt32Bits(look.Position.Z) == 1107820544, "actual client area-lookahead position bits around a corner");
        rig.Check(look.Next == 0 && BitConverter.SingleToUInt32Bits(look.Remaining) == 1111645087 && !look.Completed,
            "actual client area-lookahead segment and remaining distance");

        // Exercise the real bot caller's final/negotiation branch. Unlike the
        // pure Path_UpdateLookaheadAmount kernel, this caller clears old XY.
        T6ServerGame game = rig.Game;
        using var isolate = rig.Isolate();
        rig.ConnectPlayer(0, 1);
        const uint record = 0x7ff61000;
        game.mem.MapGlobal(record, 0x510, "bot source lookahead caller fixture");
        uint entity = T6GameMemory.Ent(0), client = game.mem.U32(entity + GE.client);
        game.mem.U32(record) = entity;
        game.mem.U32(client + GL.playerState_s.pm_flags) &= ~0xcu;
        Span<byte> livePath = game.mem.Bytes(record + 0xb8, 0x414);
        T6BotPath.S(livePath, T6BotPath.Length, 1);
        T6BotPath.S(livePath, T6BotPath.Negotiation, 0);
        T6BotPath.V(livePath, T6BotPath.CurrentPoint, new(100, 200, 30));
        T6BotPath.V(livePath, T6BotPath.LookPosition, new(91, 92, 93));
        game.TestBotUpdateLookahead(record);
        rig.Check(T6BotPath.V(livePath, T6BotPath.LookPosition) == new Vector3(0, 0, 93),
            "source bot caller clears old lookahead XY while retaining Z");
        rig.Check(T6BotPath.S(livePath, T6BotPath.Next) == 0 && (T6BotPath.I(livePath, T6BotPath.Flags) & 0x41) == 0x41,
            "source final-point caller delegates without a prediction trace");
        Func<uint, float[]>? saved = game.PlayerBodyViewOriginHook;
        int bodyCalls = 0;
        try
        {
            game.PlayerBodyViewOriginHook = ps =>
            {
                rig.Check(ps == client, "negotiation body-view receives the source player-state owner");
                ++bodyCalls;
                return [11, 22, 33];
            };
            Vector3 foot = new(game.mem.F32(entity + GE.r_currentOrigin), game.mem.F32(entity + GE.r_currentOrigin + 4), game.mem.F32(entity + GE.r_currentOrigin + 8));
            rig.Check(game.TestBotNavigationFacingOrigin(entity, client, 0) == foot && bodyCalls == 0,
                "ordinary navigation faces from entity origin");
            rig.Check(game.TestBotNavigationFacingOrigin(entity, client, 0x800000) == new Vector3(11, 22, 33) && bodyCalls == 1,
                "negotiation800000 uses the real body-view producer, not the ordinary eye producer");
        }
        finally { game.PlayerBodyViewOriginHook = saved; }
    }
}
