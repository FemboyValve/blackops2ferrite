using System.Numerics;
using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-noncode-move")]
    static void ZombiesActorNonCodeMoveRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        using var document = T6ActorNonCodeMoveOracle.Read();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), path = actor + 0x540;
        static Vector3 Vector(JsonElement bits)
        {
            float[] values = bits.EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32())).ToArray();
            return new(values[0], values[1], values[2]);
        }
        try
        {
            int index = 0;
            foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                byte[] input = Convert.FromHexString(item.GetProperty("inputHex").GetString()!);
                Vector3 previous = Vector(item.GetProperty("previousBits")), current = Vector(item.GetProperty("currentBits"));
                input.CopyTo(game.mem.Bytes(path, 0x414));
                game.Path_PrepareLookahead_NonCodeMove(path, previous, current);
                byte[] expectedPrefix = Convert.FromHexString(item.GetProperty("prefixHex").GetString()!);
                byte[] actualPrefix = game.mem.Bytes(path, 0x414).ToArray();
                string differences = string.Join(",", Enumerable.Range(0, 0x414 / 4)
                    .Where(i => BitConverter.ToUInt32(actualPrefix, i * 4) != BitConverter.ToUInt32(expectedPrefix, i * 4))
                    .Select(i => $"{i * 4:x}:{BitConverter.ToUInt32(actualPrefix, i * 4):x8}/{BitConverter.ToUInt32(expectedPrefix, i * 4):x8}"));
                rig.Check(actualPrefix.AsSpan().SequenceEqual(expectedPrefix),
                    $"original NonCodeMove preparation record {index} differences {differences}");
                if (item.GetProperty("negotiated").GetBoolean())
                {
                    rig.CheckEqual(item.GetProperty("traceSeamCalls").GetInt32(), 0, "whole negotiated original executes without trace seam");
                    input.CopyTo(game.mem.Bytes(path, 0x414));
                    game.Path_UpdateLookahead_NonCodeMove(path, previous, current);
                    rig.Check(game.mem.Bytes(path, 0x414).SequenceEqual(Convert.FromHexString(item.GetProperty("outputHex").GetString()!)),
                        $"whole original negotiated NonCodeMove record {index}");
                }
                ++index;
            }
        }
        finally
        {
            game.mem.Clear(actor, ActorSize);
            game.G_InitActors();
        }
    }
}
