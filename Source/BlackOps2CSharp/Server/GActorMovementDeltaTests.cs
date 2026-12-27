using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-move-history")]
    static void ZombiesActorMoveHistoryRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        using var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(OriginalMoveHistoryCases)), CompressionMode.Decompress);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        int count = 0;
        try
        {
            while (reader.ReadLine() is string line)
            {
                string[] fields = line.Split('|');
                byte[] expected = Convert.FromHexString(fields[1]);
                Convert.FromHexString(fields[0]).CopyTo(game.mem.Bytes(actor, ActorSize));
                game.Actor_UpdateMoveHistory(actor);
                byte[] actual = game.mem.Bytes(actor, expected.Length).ToArray();
                int mismatch = Enumerable.Range(0, expected.Length).FirstOrDefault(i => actual[i] != expected[i], -1);
                rig.Check(mismatch < 0,
                    $"whole unchanged original weighted actor history, case{count}, first mismatch0x{mismatch:x}");
                ++count;
            }
            rig.CheckEqual(count, 200, "random finite history covers every cyclic index and consistency policy");
        }
        finally
        {
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.mem.U32(actor) = 1;
            game.Actor_ReleaseUnbound(actor);
            game.G_InitActors();
        }
    }

    [HudSuite("zombies-actor-movement-delta")]
    static void ZombiesActorMovementDeltaRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        uint entity = T6GameMemory.SpectatorScratchAddress + 0x2000;
        game.mem.Clear(entity, T6GameMemory.GENTITY_SIZE);
        using var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(OriginalMovementDeltaCases)), CompressionMode.Decompress);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        int count = 0;
        try
        {
            while (reader.ReadLine() is string line)
            {
                string[] fields = line.Split('|');
                byte[] input = Convert.FromHexString(fields[0]), expected = Convert.FromHexString(fields[2]);
                input.CopyTo(game.mem.Bytes(actor, ActorSize));
                // Only relocate the actual fixture entity pointer. Every other
                // original input and output byte remains unchanged.
                game.mem.U32(actor + 4) = entity;
                BitConverter.GetBytes(entity).CopyTo(expected, 4);
                game.Path_UpdateMovementDeltaWithInputs(actor, float.Parse(fields[1], CultureInfo.InvariantCulture), false, false);
                byte[] actual = game.mem.Bytes(actor, expected.Length).ToArray();
                int mismatch = Enumerable.Range(0, expected.Length).FirstOrDefault(i => actual[i] != expected[i], -1);
                string words = mismatch < 0 ? "" : $", actual{BitConverter.ToUInt32(actual, mismatch & ~3):x8}/original{BitConverter.ToUInt32(expected, mismatch & ~3):x8}";
                rig.Check(mismatch < 0,
                    $"whole original movement composition, unchanged callees, case{count}, first mismatch0x{mismatch:x}{words}");
                ++count;
            }
            rig.CheckEqual(count, 768, "whole original movement cases cover actual path, varied 3D directions, dodge and history composition");
            game.mem.F32(actor + 0x94c) = 16f;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            uint rejected = 0;
            try { game.Path_UpdateMovementDelta(actor, 10f); }
            catch (T6GameTrap trap) { rejected = trap.Address; }
            rig.CheckEqual(rejected, 0x006c5a39u, "live large-hull policy remains guarded until original dvar identity is authenticated");
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                "unsupported live large-hull policy rejects before lookahead, wish delta or history writes");
        }
        finally
        {
            game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
            game.mem.U32(actor) = 1;
            game.Actor_ReleaseUnbound(actor);
            game.G_InitActors();
        }
    }
}
