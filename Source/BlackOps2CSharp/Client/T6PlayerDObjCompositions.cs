using T6.Content.Loader;

namespace T6.Game;

// Com_GetClientDObj of the player, corpse and item entities (eType 1 / 2 / 3), without a renderer.
//
// Retail: CG_ProcessEntity's CG_Player / CG_Corpse / CG_Item preprocess (CG_UpdatePlayerDObj, t6mp server map 0046b550)
// makes the entity's DObj with BG_UpdatePlayerDObj (00830ea0) from bgs.clientinfo[clientNum]: ci->model, the held and
// stowed weapon models (bgs->AttachWeapon / AttachStowedWeapon) and the six ci->attachModelNames / attachTagNames that
// CG_SetNextSnap (0049a8d0, the attachTagIndex loop after the model copy) takes from each clientState_s.
//
// This port's client receives that composition from the server instead: the presentation wire
// (T6ServerGame.PlayerPresentationExtension, GPlayerPresentation.cs) carries the server's DObj of each entity (its
// models, DObjCreate's modelParents bytes and ignore-collision bits). The live client's T6RemotePlayerPresentation
// mounts those models as skeletal components and answers Com_GetClientDObj from them (HasDObj / DObjModels: the
// entity's current incarnation holds a DObj when its received composition has a model). This class is that
// composition with the same reader and the same admission rules, without the components, so a host with no renderer
// (the headless flow harness) answers Com_GetClientDObj for these entities as the live client does.
//
// Admission rules (T6RemotePlayerPresentation.SnapshotCore):
//  * one decode per admitted snapshot (by server time); a format this build does not read leaves every entity as it was;
//  * an entity whose model records name a table this client does not hold yet is skipped whole for that snapshot (it
//    keeps its last composition, and stays admitted);
//  * a new incarnation (generation = gentity useCount) replaces the slot;
//  * a missile (eType 4) is listed but its composition is CG_Missile's own (projectileModel / retrieval pair), not the
//    server's: this class holds no models for it;
//  * a slot the snapshot does not list leaves.
//
// PORT-OMITTED (pre-existing divergence of the port's player presentation, not of this host): the client-side
// composition (CG_SetNextSnap's attachModelNames / attachTagNames copy, CG_UpdatePlayerDObj 0046b550,
// BG_UpdatePlayerDObj 00830ea0 with the cgame's AttachWeapon / AttachStowedWeapon) is not ported; both the live
// presentation and this class take the server's DObj composition.
internal sealed class T6PlayerDObjCompositions
{
    internal sealed record Composition(int Generation, int EntityType, string[] Models, byte[] Parents, bool[] IgnoreCollision,
        uint[] HidePartBits);

    readonly T6PresentationWireReader wire = new();
    readonly Dictionary<int, Composition> entities = [];
    readonly HashSet<int> seen = [];
    int snapshotTime = int.MinValue;
    bool unsupportedReported;
    readonly Action<string> log;

    internal T6PlayerDObjCompositions(Action<string> log) => this.log = log ?? throw new ArgumentNullException(nameof(log));

    internal int Count => entities.Count;

    // Compare mode (T6_PLAYER_POSES=compare, Docs/T6ClientAnimation.md): each derived record that also carries the server's poses
    // is animated by this client's own sampler and the two are compared bone by bone (T6DerivedPlayerPoses.Comparison).
    T6DerivedPlayerPoses? derived;
    internal void EnableDerivedPoses(XAssetDatabase database, T6PlayerPoseSampler sampler) => derived = new(database, sampler, log);
    internal T6DerivedPlayerPoses.Comparison? Comparison => derived?.Compared;

    internal Composition? Find(int entity) => entities.GetValueOrDefault(entity);

    /// <summary>Admits one snapshot's presentation record (each server time once, in order).</summary>
    internal void Snapshot(ServerSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.ServerTime == snapshotTime ||
            !snapshot.Extensions.TryGetValue(T6ServerGame.PlayerPresentationExtension, out byte[]? data)) return;
        snapshotTime = snapshot.ServerTime;
        using var input = new BinaryReader(new MemoryStream(data, writable: false));
        if (!wire.ReadPreamble(input))
        {
            if (!unsupportedReported) log("T6 player DObj compositions: unsupported presentation format; the compositions are not updated.");
            unsupportedReported = true;
            return;
        }
        int count = input.ReadInt32();
        if (count is < 0 or > T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("Invalid player count.");
        seen.Clear();
        derived?.Begin();
        for (int i = 0; i < count; ++i)
        {
            int slot = input.ReadInt32(), generation = input.ReadInt32();
            for (int n = 0; n < 10; ++n) _ = input.ReadSingle();   // origin, rotation, trajectory delta
            _ = input.ReadUInt32();                                // eFlags
            int entityType = input.ReadInt32();
            if (entityType is < 1 or > 4) throw new InvalidDataException("Invalid presentation entity type.");
            uint[] hidePartBits = new uint[5];
            for (int w = 0; w < 5; ++w) hidePartBits[w] = input.ReadUInt32();
            int modelCount = input.ReadInt32();
            if (slot is < 0 or >= T6GameMemory.MAX_GENTITIES || !seen.Add(slot) || modelCount is < 0 or > 32)
                throw new InvalidDataException("Invalid player slot or model count.");
            bool modelsKnown = wire.ReadModels(input, modelCount);
            if (modelsKnown && derived is not null && entityType != 4 && modelCount != 0)
                derived.Resolve(slot, generation, wire, modelCount, snapshot.ServerTime);
            if (!modelsKnown && entityType != 4) continue;
            if (entityType == 4) { entities[slot] = new(generation, entityType, [], [], [], hidePartBits); continue; }
            var names = new string[modelCount];
            var parents = new byte[modelCount];
            var ignore = new bool[modelCount];
            for (int m = 0; m < modelCount; ++m)
            {
                var record = wire.At(m);
                names[m] = record.Name; parents[m] = record.Parent; ignore[m] = record.IgnoreCollision;
            }
            entities[slot] = new(generation, entityType, names, parents, ignore, hidePartBits);
        }
        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Trailing player snapshot bytes.");
        derived?.Release();
        foreach (int slot in entities.Keys.Where(slot => !seen.Contains(slot)).ToArray()) entities.Remove(slot);
    }

    /// <summary>Com_GetClientDObj of a player, corpse or item: its current incarnation's received composition has a model
    /// (T6RemotePlayerPresentation.HasDObj's non-missile arm). A missile is not answered here.</summary>
    internal bool HasDObj(int entity, int generation, bool predicted) =>
        entities.TryGetValue(entity, out var composition) && composition.EntityType != 4 &&
        (predicted || composition.Generation == generation) && composition.Models.Length != 0;

    /// <summary>DObj.models of that DObj in DObj order (T6RemotePlayerPresentation.DObjModels); null without one.</summary>
    internal uint[]? DObjModels(int entity, int generation, bool predicted, XAssetDatabase database)
    {
        if (!HasDObj(entity, generation, predicted)) return null;
        return entities[entity].Models.Select(model => database.Find(XAssetType.XModel, model)?.Header
            ?? throw new InvalidDataException($"Presented model '{model}' has no XModel asset.")).ToArray();
    }

    /// <summary>That DObj's composition (the models, DObjCreate's modelParents bytes, the ignore-collision mask) for
    /// DObjCalcBounds; null without one.</summary>
    internal T6ClientDObjDispatch.Composition? Composed(int entity, int generation, bool predicted, XAssetDatabase database)
    {
        if (DObjModels(entity, generation, predicted, database) is not { } models) return null;
        var composition = entities[entity];
        uint ignore = 0;
        for (int m = 0; m < composition.IgnoreCollision.Length; ++m)
            if (composition.IgnoreCollision[m]) ignore |= 1u << m;
        return new(models, (byte[])composition.Parents.Clone(), ignore);
    }
}
