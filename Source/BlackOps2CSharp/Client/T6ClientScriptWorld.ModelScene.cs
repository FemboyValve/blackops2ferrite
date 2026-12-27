using System.Buffers.Binary;
using System.Text;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    // Admission is exclusively from retained cgame images and received
    // configstrings. Destructibles are selected by their own history owner.
    internal IReadOnlyList<T6ClientModelScene.Description> CaptureReceivedModels(
        Func<int, IReadOnlyList<T6ClientModelScene.Model>> clientAttachments,
        Func<int, bool> forceFriendlyModel,
        Func<int, (System.Numerics.Vector3 Origin, System.Numerics.Vector3 Angles)> evaluatedPose)
    {
        RequireGameplayPhase();
        ArgumentNullException.ThrowIfNull(clientAttachments);
        ArgumentNullException.ThrowIfNull(forceFriendlyModel);
        ArgumentNullException.ThrowIfNull(evaluatedPose);
        var result = new List<T6ClientModelScene.Description>();
        // The packet entities, then the client script movers that hold a DObj (T6ClientScriptEntityModels.cs).
        foreach (var (number, entity) in entities.Concat(ClientModelEntities()))
        {
            byte[] image = entity.Image;
            int type = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
            if (!OwnsReceivedModel(type)) continue;
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
            if (!PublishesReceivedModel(number, type, image, flags)) continue;
            if (type is ActorEntityType or ActorCorpseEntityType)
            {
                // CG_Actor / CG_ActorCorpse draw the DObj CG_UpdateActorDObj made (T6ClientActors.cs); none, no model.
                uint actorFlags2 = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
                var actorModels = FindActorDObj(number)?.Models ?? [];
                uint[] actorParts = PartBits(image);
                bool actorVisible = (flags & 0x20) == 0 && !(DemoPlaying && (actorFlags2 & 0x20000) != 0) && ActorDrawn(number, image);
                var actorPose = evaluatedPose(number);
                result.Add(new(number, entity.Generation, type, actorModels, actorParts, actorPose.Origin, actorPose.Angles, actorVisible));
                continue;
            }
            bool vehicleType = type is 12 or 13 or 14 or 15;
            int index = vehicleType
                ? BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.un3))
                : BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.index));
            if ((type == 6 || vehicleType) && !forceFriendlyModel(number))
            {
                int enemy = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.enemyModel));
                int faction = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction));
                var (viewer, team) = CGameModelViewer();
                index = SelectModel(index, enemy, faction & 15, faction >> 4, viewer, team);
            }
            var models = modelListScratch;
            models.Clear();
            if (type == T6ClientTurret.EntityType) AddTurretModels(image, models);   // CG_Turret (T6ClientTurretScene.cs)
            // A client script entity's DObj made from a model list (SwitchZombieBoxWeapon, T6ClientZBarriers.cs).
            else if (number >= T6ClientFakeEntities.FirstEntity && ComposedClientEntityModels(number) is { } composed) models.AddRange(composed);
            else if (index > 0 && index < 512) models.Add(new(ReceivedModel(index)));
            if (models.Count != 0 && type == 6)
                for (int slot = 0; slot < 4; ++slot)
                {
                    int attached = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(
                        GL.entityState_s.lerp + GL.LerpEntityState.u + 8 + slot * 2));
                    if (attached == 0) break; // Retail stops at first empty slot.
                    int tagIndex = image[GL.entityState_s.partBits - 0x50 + slot];
                    string tag = Encoding.Latin1.GetString(engine.gameState.Get(0xa41 + tagIndex));
                    models.Add(new(ReceivedModel(attached), tag.Length == 0 ? null : tag));
                }
            else if (models.Count != 0 && vehicleType)
                for (int slot = 0; slot < 2; ++slot)
                {
                    int attached = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.un2 + 6 + slot * 2));
                    if (attached <= 0 || attached >= 512) break;
                    int tagIndex = image[GL.entityState_s.un2 + 10 + slot];
                    string tag = Encoding.Latin1.GetString(engine.gameState.Get(0xa41 + tagIndex));
                    models.Add(new(ReceivedModel(attached), tag.Length == 0 ? null : tag));
                }
            if (models.Count != 0 && type != T6ClientTurret.EntityType) models.AddRange(clientAttachments(number));
            uint[] parts = PartBits(image);
            uint flags2 = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
            bool visible = (flags & 0x20) == 0 && !(DemoPlaying && (flags2 & 0x20000) != 0);
            // A client script entity is posed by its own mover update; a packet entity by its trajectory pair.
            var pose = number >= T6ClientFakeEntities.FirstEntity ? (entity.Origin, entity.Angles) : evaluatedPose(number);
            result.Add(new(number, entity.Generation, type, models.ToArray(), parts, pose.Origin, pose.Angles, visible));
        }
        return result;
    }

    /// <summary>Whether the received model pass describes (and so poses) an entity of an owned type: the actors always;
    /// otherwise not a packet destructible instance (an actual destructible owns that composition; client-only
    /// destructibles publish their ddef-&gt;model through ComposedModels) and not a brush mover.</summary>
    bool PublishesReceivedModel(int number, int type, byte[] image, uint flags)
    {
        if (type is ActorEntityType or ActorCorpseEntityType) return true;
        if (type != T6ClientTurret.EntityType && (flags & 0x20000) != 0)
            return number >= T6ClientFakeEntities.FirstEntity && ComposedClientEntityModels(number) is not null;
        // CG_ScriptMover (reference 00435b80): a brush mover (solid 0xffffff) is drawn as a brush model; its index is the
        // brush, not a game model, and it asks for no DObj.
        return !(type == 6 && BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.solid)) == 0xffffff);
    }

    static bool PublishesReceivedModel(int type, byte[] image, uint flags)
    {
        if (type is ActorEntityType or ActorCorpseEntityType) return true;
        if (type != T6ClientTurret.EntityType && (flags & 0x20000) != 0) return false; // Actual destructible instance owns this composition.
        // CG_ScriptMover (reference 00435b80): a brush mover (solid 0xffffff) is drawn as a brush model; its index is the
        // brush, not a game model, and it asks for no DObj.
        return !(type == 6 && BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.solid)) == 0xffffff);
    }

    /// <summary>
    /// The pose the received model pass publishes for a packet entity that links to no parent, without running the pass:
    /// that pose is the entity's own trajectory pair at cg.time (EvaluatedCGameModelPose; the pass's link step changes only
    /// an entity with a parent in the snapshot), so reading it needs no animation, composition or other entity. Null for an
    /// entity the pass does not describe or one that links to a parent (its pose is the parent's DObj tag, which only the
    /// pass evaluates). The value is published to the pose resolver as the pass would publish it.
    /// </summary>
    internal T6ClientCompletedEntityPoses.Pose? EvaluateUnlinkedReceivedPose(int number, int generation)
    {
        if (number >= T6ClientFakeEntities.FirstEntity || !entities.TryGetValue(number, out var entity) || entity.Generation != generation)
            return null;
        byte[] image = entity.Image;
        int type = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
        if (!OwnsReceivedModel(type) ||
            !PublishesReceivedModel(type, image, BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags))))
            return null;
        int parent = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
        if (parent >= 0 && parent != 0x3ff && entities.ContainsKey(parent)) return null;
        AdmitCGameModelMotion();
        if (!cgameModelMotion.ContainsKey(number)) return null;
        var (origin, angles) = EvaluatedCGameModelPose(number);
        CompletedEntityPoses.Publish(number, generation, type, origin, angles, ClientTime);
        return new(origin, angles);
    }

    // The list one entity's models are gathered in; the description keeps an array copy of it.
    readonly List<T6ClientModelScene.Model> modelListScratch = [];

    // entityState_s.partBits: the five hidden-part words.
    static uint[] PartBits(byte[] image)
    {
        var words = new uint[5];
        for (int word = 0; word < words.Length; ++word)
            words[word] = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.partBits + word * 4));
        return words;
    }

    // The XModel header of each game model index, resolved once per configstring table state: the model pass and the
    // zbarrier / script mover owners ask for the same few dozen indices hundreds of times a frame.
    readonly uint[] receivedModelHeaders = new uint[512];
    ulong receivedModelRevision = ulong.MaxValue;

    uint ReceivedModel(int index)
    {
        if ((uint)index >= 512) throw new InvalidDataException("Received cgame model index exceeds its 512-entry table.");
        ulong revision = engine.gameState.Revision;
        if (revision != receivedModelRevision) { Array.Clear(receivedModelHeaders); receivedModelRevision = revision; }
        if (receivedModelHeaders[index] is var known and not 0) return known;
        string name = Encoding.Latin1.GetString(engine.gameState.Get(0x436 + index));
        if (name.Length == 0) throw new InvalidDataException($"Received cgame model {index} has no configstring.");
        return receivedModelHeaders[index] = game.Database.Find(XAssetType.XModel, name)?.Header ??
            throw new InvalidDataException($"Received cgame model '{name}' is unavailable.");
    }

    // CG_WhatModelShouldLocalPlayerSee0043b930, after caller chooses the
    // local/predicted viewer team according to otherFlags/killcam.
    internal static int SelectModel(int friendly, int enemy, int entityTeam, int owner, int viewer, int viewerTeam) =>
        enemy != 0 && owner != viewer && (entityTeam == 0 || viewerTeam != entityTeam) ? enemy : friendly;
}
