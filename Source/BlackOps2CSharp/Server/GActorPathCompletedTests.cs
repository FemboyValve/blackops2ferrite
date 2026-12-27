using System.Security.Cryptography;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-path-completed")]
    static void ZombiesActorPathCompletedRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), path = actor + 0x540;
        try
        {
            foreach (var c in T6ActorPathCompletedOracle.Cases)
            {
                for (uint i = 0; i < 0x414; ++i)
                    game.mem.U8(path + i) = unchecked((byte)(i * 17 + 3));
                game.mem.I16(path + 0x380) = c.InitialCount;
                game.mem.I16(path + 0x384) = c.InitialNext;
                game.Path_RemoveCompletedPathPoints(path, c.Index);
                rig.CheckEqual(game.mem.I16(path + 0x380), c.ResultCount,
                    "whole original completed-point WORD path count");
                rig.CheckEqual(game.mem.I16(path + 0x384), c.ResultNext,
                    "whole original completed-point sentinel and wrapped lookahead count");
                rig.CheckEqual(Convert.ToHexString(SHA256.HashData(game.mem.Bytes(path, 0x414))), c.WholePathHash,
                    "whole original completed-point record retains points, negotiation and all other bytes");
            }
        }
        finally
        {
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
