using System.Runtime.CompilerServices;
using T6.Content.Loader;

namespace T6.Game;

// ZM client 0101eb50 and server 0101ea58, both 62 floats. The air-move
// consumer explicitly reads the client table (00477de0), even on the server.
// A loaded game's shared bgame owner must therefore outlive individual pmove
// hosts; the server rate array is separate, not a mirror of client script state.
internal sealed class T6EntityAnimRates
{
    internal const int Count = 62;
    static readonly ConditionalWeakTable<XAssetDatabase, T6EntityAnimRates> Owners = new();
    readonly float[] client = new float[Count], server = new float[Count];
    internal T6EntityAnimRates() { client[0] = server[0] = 1; }
    internal static T6EntityAnimRates For(XAssetDatabase database) => Owners.GetValue(database, _ => new());
    internal float Client(int entity) => (uint)entity < Count ? client[entity] : 1;
    internal float Server(int entity) => (uint)entity < Count ? server[entity] : 1;
    internal void SetClient(int entity, float value) { if ((uint)entity < Count) client[entity] = value; }
    internal void SetServer(int entity, float value) { if ((uint)entity < Count) server[entity] = value; }
    // BG_AnimParseAnimScript009388ed/fa and CG_MapRestart's005e7440.
    internal void Reset() { Array.Fill(client, 1); Array.Fill(server, 1); }
}

internal sealed partial class T6ServerGame
{
    internal bool EntityAnimRateDedicated => DvarInt("dedicated") != 0;
}
