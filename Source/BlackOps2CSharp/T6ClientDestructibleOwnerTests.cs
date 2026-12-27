using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // This fixture validates ownership/history and calls to presentation. It
    // does not substitute its recording consumer for a live rendering owner.
    sealed class DestructibleConsumerProbe : IT6ClientDestructiblePresentation
    {
        internal int Publications, Damages, Removes, Detaches;
        internal uint[] Parts = [];
        public void Publish(int entity, int generation, uint model, ReadOnlySpan<uint> parts, Vector3 origin, Vector3 angles)
        { ++Publications; Parts = parts.ToArray(); }
        public void DetachMarks(int entity, int generation) => ++Detaches;
        public void UpdateMarkVisibility(int entity, int generation, ReadOnlySpan<uint> before, ReadOnlySpan<uint> after) { }
        public void Damage(T6ClientDestructibles.Instance instance, int piece, int oldHealth, int newHealth,
            Vector3 point, Vector3 direction, int mod, int eventCode) => ++Damages;
        public void Remove(int entity, int generation) => ++Removes;
        public void SetVisible(int entity, int generation, bool visible) { }
    }

    [HudSuite("destructible-client-owner")]
    static void ClientDestructibleOwner(T6HudRig rig)
    {
        var memory = new XMemory(); memory.Map(0x1000, 0x4000, "authored destructible ownership fixture");
        const uint definition = 0x1100, piece = 0x1200, model = 0x2000, names = 0x2100;
        memory.W32(definition + L.DestructibleDef.model, model);
        memory.W32(definition + L.DestructibleDef.pristineModel, model);
        memory.W32(definition + L.DestructibleDef.numPieces, 1);
        memory.W32(definition + L.DestructibleDef.pieces, piece);
        memory.W32(piece + L.DestructiblePiece.health, 100);
        memory.W32(piece + L.DestructiblePiece.hideBones, 0xc0000000);
        memory.Span(model + L.XModel.numBones, 1)[0] = 2;
        memory.W32(model + 8, names);
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(names, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(names + 2, 2), 2);
        for (int stage = 0; stage < 5; ++stage)
        {
            uint at = piece + (uint)(stage * L.DestructibleStage.Size);
            BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(at, 2), stage == 0 ? (ushort)1 : (ushort)2);
            BinaryPrimitives.WriteSingleLittleEndian(memory.Span(at + L.DestructibleStage.breakHealth, 4), 1 - stage * .2f);
        }
        var consumer = new DestructibleConsumerProbe();
        var effects = new T6FxRuntime(T6FxGraph.Capture(memory), () => 0, (frame, _) => frame.Origin);
        using var owner = new T6ClientDestructibles(memory, _ => "fixture", _ => definition, consumer, effects);
        var entity = DestructibleEntityImage(41, 6); entity[GL.entityState_s.un1] = 1;
        owner.Snapshot(DestructibleOwnerSnapshot(100, 1, entity), 100, false);
        rig.Check(owner.TryGet(41, out var first) && first!.Generation == 1 && owner.Health(first, 0) == 100,
            "client allocates its own authored piece health with snapshot generation");
        uint address = first!.Address;
        rig.Check(owner.Memory.U32(address + 4) != 0 && owner.Memory.I32(address + 0x1c + 12) == 100,
            "actual client piece allocation and initial state history exist");
        var hit = DestructibleEntityImage(73, 16);
        BinaryPrimitives.WriteInt16LittleEndian(hit.AsSpan(GL.entityState_s.otherEntityNum), 41);
        BinaryPrimitives.WriteUInt32LittleEndian(hit.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u), 2);
        owner.Hit(hit, 0x45, 150, false);
        rig.Check(owner.Health(first, 0) == 79 && consumer.Damages == 1 && consumer.Detaches == 1,
            "real hit state changes health and requests authored damage/pristine replacement");
        rig.Check(consumer.Parts[0] == 0x80000000 && owner.Memory.I32(address + 0x1c + 16 + 12) == 150,
            "damaged show bone changes part visibility and hit adds actual history");
        int publications = consumer.Publications;
        owner.Rewind(100);
        rig.Check(owner.Health(first, 0) == 79 && consumer.Publications == publications,
            "strictly equal history time does not publish a fabricated reset");
        owner.Rewind(149);
        rig.Check(owner.Health(first, 0) == 100 && consumer.Parts[0] == 0x40000000,
            "rewind restores pristine health and actual base-model part visibility");
        owner.Hit(hit, 0x46, 160, true);
        rig.Check(owner.Memory.I32(address + 0x1c + 32 + 12) == 0,
            "killcam replay cannot write live history");
        owner.Snapshot(DestructibleOwnerSnapshot(170, 2, entity), 170, false);
        rig.Check(owner.TryGet(41, out var reused) && reused!.Generation == 2 && owner.Health(reused, 0) == 100 &&
            owner.Memory.I32(reused.Address + 0x1c + 16 + 12) == 0,
            "generation reuse releases the old owner and does not inherit its damage history");
        owner.Clear();
        rig.Check(owner.Instances.Count == 0 && consumer.Removes >= 2, "map shutdown retires all actual instance consumers");
        rig.Check(T6ClientDestructibles.EventHealth(70000, 0, new float[5]) == 70000,
            "event health retains native int precision rather than rewind short truncation");

        // Authored PhysConstraint -> Ferrite ConstraintDescription mapping for attached destructible debris.
        const uint entry = 0x3000;
        var tagTransform = Matrix4x4.CreateTranslation(new Vector3(100, 200, 300));
        memory.W32(entry + L.PhysConstraint.type, 7); // Launch -> handled by LaunchHit, not a joint constraint
        rig.Check(T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, tagTransform) is null,
            "launch constraint (type 7) stays on LaunchHit path");

        memory.W32(entry + L.PhysConstraint.type, 1); // Point
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.offset, 4), 2f);
        var pointDesc = T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, tagTransform);
        rig.Check(pointDesc is { Kind: ConstraintKind.Point } && pointDesc.ReferenceFrame.Position == new Vector3(102, 200, 300),
            "point constraint maps world and local anchor frames");

        memory.W32(entry + L.PhysConstraint.type, 3); // Hinge
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.dir + 8, 4), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.minAngle, 4), -45f);
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.maxAngle, 4), 90f);
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.damp, 4), 0.5f);
        var hingeDesc = T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, tagTransform);
        rig.Check(hingeDesc is { Kind: ConstraintKind.Hinge, Tuning.Limits: { Enabled: true, Min: -45f, Max: 90f }, Tuning.Friction: 0.5f },
            "hinge constraint maps limits and damping friction");

        memory.W32(entry + L.PhysConstraint.type, 2); // Distance
        BinaryPrimitives.WriteSingleLittleEndian(memory.Span(entry + L.PhysConstraint.distance, 4), 24f);
        var distDesc = T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, tagTransform);
        rig.Check(distDesc is { Kind: ConstraintKind.Distance, Tuning.Limits: { Enabled: true, Min: 0f, Max: 24f } },
            "distance constraint maps length limit");

        memory.W32(entry + L.PhysConstraint.type, 4); // Joint / ConeTwist
        var coneDesc = T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, tagTransform);
        rig.Check(coneDesc is { Kind: ConstraintKind.ConeTwist, Tuning.Limits: { Enabled: true, SwingNormalDegrees: 90f } },
            "joint constraint maps to ConeTwist with swing limits");

        var rotatedTag = Matrix4x4.CreateFromYawPitchRoll(0.7f, -0.4f, 1.1f) * Matrix4x4.CreateTranslation(new Vector3(10, -20, 30));
        memory.W32(entry + L.PhysConstraint.type, 3); // Hinge on rotated tag
        var rotatedHinge = T6ClientDestructibleDebrisStages.TryBuildConstraint(memory, entry, rotatedTag);
        bool rotatedFramesAligned = false;
        if (rotatedHinge is not null)
        {
            Vector3 attachedWorldX = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitX, rotatedHinge.AttachedFrame.Rotation), rotatedTag);
            Vector3 attachedWorldY = Vector3.TransformNormal(Vector3.Transform(Vector3.UnitY, rotatedHinge.AttachedFrame.Rotation), rotatedTag);
            Vector3 refX = Vector3.Transform(Vector3.UnitX, rotatedHinge.ReferenceFrame.Rotation);
            Vector3 refY = Vector3.Transform(Vector3.UnitY, rotatedHinge.ReferenceFrame.Rotation);
            rotatedFramesAligned = Vector3.Distance(attachedWorldX, refX) < 1e-4f && Vector3.Distance(attachedWorldY, refY) < 1e-4f;
        }
        rig.Check(rotatedFramesAligned, "rotated tag hinge frames align +X and +Y zero-angle reference in world space");

        var floatPreset = new T6DestructiblePhysicsCapture.Preset("barrel", 0, 1f, 0.2f, 0.5f, 1f, 1f, 0f, 0f,
            CanFloat: 1, GravityScale: 1f, Vector3.Zero, new(-8, -8, -12), new(8, 8, 12), "phy_metal_large");
        var props = new T6DestructiblePhysicsCapture.BodyProperties(new(-10, -10, -10), new(10, 10, 10), Vector3.Zero, Vector3.One);
        rig.Check(T6ClientDebrisBodies.TryBuildFluidSettings(floatPreset, props, out var barrelFluid) &&
            barrelFluid.HalfExtents == new Vector3(8, 8, 12) && barrelFluid.Buoyancy > 1f,
            "floating PhysPreset maps buoyancy box to Ferrite FluidSettings");
        var contact = new T6ClientDebrisBodies.ImpactContact(1, 1, 2, new(10, 0, 0), Vector3.UnitZ, 120f, 75f, WorldBodyLayer.NonMovingWorld, "phy_metal_large");
        rig.Check(T6ClientDebrisBodies.TrySelectImpactSoundAlias(contact, Vector3.Zero, true, 50f, 800f, out string impactAlias) &&
            impactAlias == "phy_metal_large",
            "World.Contacts debris impact selects PhysPreset sound alias within cutoff");
    }

    static byte[] DestructibleEntityImage(int entity, int type)
    {
        var image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), entity);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)type);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), 0x20000);
        return image;
    }
    static ServerSnapshot DestructibleOwnerSnapshot(int time, int generation, params byte[][] images)
    {
        using var stream = new MemoryStream(); using var output = new BinaryWriter(stream);
        output.Write(1); output.Write(images.Length);
        foreach (var image in images)
        {
            output.Write(BinaryPrimitives.ReadInt32LittleEndian(image)); output.Write(generation);
            output.Write(image.Length); output.Write(image);
        }
        return new ServerSnapshot
        {
            ServerTime = time, PlayerState = [], ClientStates = [], MatchState = [],
            Extensions = new Dictionary<string, byte[]> { [MovementEntityStateExtension] = stream.ToArray() }
        };
    }
}
