using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("weapon-client-events")]
    static void CheckWeaponClientEvents(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        rig.Game.G_SetupWeaponDef();
        var defs = rig.Game.WeaponDefs;
        uint weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");
        var receiver = new T6ClientWeaponEvents(defs, 0);
        var fires = new List<T6ClientWeaponEvents.Fire>();
        receiver.Fired += (fire, _) => fires.Add(fire);
        var ps = new T6PlayerState { ClientNum = 0, WeaponData = weapon, OtherFlags = 4 };
        receiver.Prediction(ps);
        ps.PredictableEvents[0] = 0x20; ps.PredictableEventParms[0] = 7;
        ps.PredictableEventSequence = 1; ps.CommandTime = 100;
        receiver.Prediction(ps); receiver.Prediction(ps);
        rig.Check(fires.Count == 1 && fires[0].Parm == 7 && fires[0].Time == 100,
            "prediction dispatches new fire once despite mutable state and repeated presentation");
        ps.PredictableEvents[0] = 0x21;
        receiver.Prediction(ps);
        rig.Check(fires.Count == 2 && fires[1].Event == 0x21,
            "source prediction correction re-dispatches changed prior ring event");
        ps.PredictableEventParms[0] = 99; receiver.Prediction(ps);
        rig.Check(fires.Count == 2, "source prediction correction compares event identity, not changed parm alone");
        rig.Check(receiver.PendingFlags(0) == 52, "source right last shot retains flash4 brass32 last16");
        receiver.CompleteWeaponDraw(0);
        rig.Check(receiver.PendingFlags(0) == 0, "source weapon draw clears only transient mask7c");

        receiver.Reset(); fires.Clear();
        ps.PredictableEventSequence = 255; receiver.Prediction(ps);
        ps.PredictableEventSequence = 0; ps.PredictableEvents[3] = 0x20;
        receiver.Prediction(ps);
        rig.Check(fires.Count == 1 && fires[0].Sequence == -1,
            "source predictable wrap255 to0 addresses ring slot3 without replaying four shots");
        rig.Check(T6ClientWeaponEvents.SetFlags(0x80000080, true, true, true) == 0x800000d8,
            "source left flash8 brass64 last16 preserve unrelated centity flags");
        rig.Check(T6ClientWeaponEvents.SetFlags(0x58, false, false, false) == 0x4c,
            "source subsequent right bolt-action shot clears last flag while preserving left pending bits");

        ServerSnapshot Packet(int time, int sequence, byte ev, int generation = 1, int unpredictable = 0)
        {
            byte[] image = new byte[GL.entityState_s.Size];
            void I32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), value);
            I32(GL.entityState_s.number, 1);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 1);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eventSequence), (short)sequence);
            image[GL.entityState_s.events + ((sequence - 1) & 3)] = ev;
            I32(GL.entityState_s.eventParms + ((sequence - 1) & 3) * 4, time);
            I32(GL.entityState_s.weapon, unchecked((int)weapon));
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            { writer.Write(1); writer.Write(1); writer.Write(1); writer.Write(generation); writer.Write(image.Length); writer.Write(image); }
            byte[] player = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteInt16LittleEndian(player.AsSpan(GL.playerState_s.unpredictableEventSequence), (short)unpredictable);
            BinaryPrimitives.WriteInt32LittleEndian(player.AsSpan(GL.playerState_s.unpredictableEvents), 0x20);
            BinaryPrimitives.WriteInt32LittleEndian(player.AsSpan(GL.playerState_s.unpredictableEventParms), 123);
            return new() { ServerTime = time, PlayerState = player, MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [MovementEntityStateExtension] = stream.ToArray() } };
        }
        receiver.Reset(); fires.Clear();
        var transport = new LoopbackSnapshotTransport();
        var delivery = new T6ClientDelivery(new T6UserCmdBuilder(), 0, () => defs)
        { AcceptSnapshot = snapshot => { receiver.Snapshot(snapshot, ps); return ps; } };
        transport.SendSnapshot(0, Packet(100, 3, 0x20));
        transport.SendSnapshot(0, Packet(150, 4, 0x20));
        transport.SendSnapshot(0, Packet(200, 5, 0x21));
        delivery.Deliver(transport);
        rig.Check(fires.Count == 2 && fires[0].Time == 150 && fires[1].Time == 200 && fires[0].Parm == 150,
            "real delivery drains queued snapshot shots in order and seeds first visible player history");
        rig.Check(fires.All(f => f.Source == T6ClientWeaponEvents.Lane.Entity && f.Generation == 1),
            "remote nonfake fire ownership retains snapshot entity generation");
        rig.Check(receiver.PendingFlags(1) == 52, "remote CG_WeaponFireSingle path submits flash and shell flags");
        receiver.Snapshot(Packet(200, 5, 0x21), ps);
        rig.Check(fires.Count == 2, "equal-time identical event sequence does not duplicate remote shot");
        receiver.Snapshot(Packet(250, 5, 0x21, generation: 2), ps);
        rig.Check(fires.Count == 2 && receiver.PendingFlags(1) == 0,
            "reused entity lifetime clears prior pending flags and seeds event history");
        receiver.Snapshot(Packet(300, 6, 0x20, generation: 2, unpredictable: 1), ps);
        rig.Check(fires.Count == 4 && fires[2].Source == T6ClientWeaponEvents.Lane.Unpredictable && fires[2].Parm == 123 &&
            fires[3].Generation == 2, "server unpredictable and remote fire lanes remain independent");

        var selection = new EffectSelectionDefs(defs, weapon);
        uint attached = weapon | (1u << 8) | (2u << 14);
        rig.Check(T6WeaponEffectSelection.Flash(selection, attached, true) == 111 &&
            T6WeaponEffectSelection.Flash(selection, attached, false) == 222,
            "effect overrides use first eligible unique independently for view and world");
        selection.Base.effectOverrides = 0;
        rig.Check(T6WeaponEffectSelection.Flash(selection, attached, true) == defs.Def(weapon).viewFlashEffect,
            "baseline override bit gates otherwise eligible attachment");
        selection.Base.effectOverrides = 3; selection.First.viewFlashEffect = 0;
        rig.Check(T6WeaponEffectSelection.Flash(selection, attached, true) == 0,
            "selected NULL authored override suppresses flash instead of falling back");

        selection.First.viewFlashEffect = 111;
        selection.Definition.vViewFlashOffset = new(1, -2, 3);
        selection.Definition.vWorldFlashOffset = new(-4, 5, -6);
        var publication = new T6ClientWeaponEvents(selection, 0);
        var published = new List<T6ClientWeaponEvents.Fire>();
        publication.Fired += (fire, _) => published.Add(fire);
        ps.WeaponData = attached; ps.PredictableEventSequence = 0;
        publication.Prediction(ps);
        ps.PredictableEvents[0] = 0x20; ps.PredictableEventParms[0] = 0; ps.PredictableEventSequence = 1;
        publication.Prediction(ps);
        rig.Check(published.Count == 1 && published[0].ViewFlash == 111 && published[0].WorldFlash == 222,
            "production fire payload carries independently selected attachment view and world flash identities");
        selection.Definition.vViewFlashOffset = new(100, 200, 300);
        selection.Definition.vWorldFlashOffset = new(400, 500, 600);
        selection.First.viewFlashEffect = 0;
        rig.Check(published[0].ViewFlashOffset == new Vector3(1, -2, 3) &&
            published[0].WorldFlashOffset == new Vector3(-4, 5, -6) && published[0].ViewFlash == 111,
            "published offsets and effect identity survive definition and attachment mutation");
        ps.PredictableEvents[1] = 0x20; ps.PredictableEventParms[1] = 0; ps.PredictableEventSequence = 2;
        publication.Prediction(ps);
        rig.Check(published.Count == 2 && published[1].ViewFlash == 0 && published[1].WorldFlash == 222,
            "production payload preserves selected NULL suppression without replacing the other model lane");
    }

    sealed class EffectSelectionDefs(IT6WeaponDefs inner, uint weapon) : IT6WeaponDefs
    {
        readonly T6WeaponVariantDef variant = new() { WeapDef = new()
            { viewFlashEffect = inner.Def(weapon).viewFlashEffect, worldFlashEffect = inner.Def(weapon).worldFlashEffect } };
        internal T6WeaponDef Definition => variant.WeapDef!;
        internal readonly T6WeaponAttachmentUnique Base = new() { effectOverrides = 3 };
        internal readonly T6WeaponAttachmentUnique First = new() { effectOverrides = 1, viewFlashEffect = 111 };
        readonly T6WeaponAttachmentUnique second = new() { effectOverrides = 3, viewFlashEffect = 333, worldFlashEffect = 222 };
        public T6WeaponVariantDef? VariantOrNull(uint w) => variant;
        public T6WeaponAttachment? AttachmentOrNull(uint w, uint field) => new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint w, int index) => index switch { 0 => Base, 1 => First, 2 => second, _ => null };
        public T6WeaponAttachment DefaultAttachment => inner.DefaultAttachment;
        public int SharedAmmoCap(int index) => inner.SharedAmmoCap(index);
        public bool HasGunModel(uint w, int index) => inner.HasGunModel(w, index);
        public string? XAnimName(uint w, int slot) => inner.XAnimName(w, slot);
        public IT6AttachmentTable AttachmentTable => inner.AttachmentTable;
        public int LastParsedWeaponIndex => inner.LastParsedWeaponIndex;
        public int PlayerAnimTypeSniper => inner.PlayerAnimTypeSniper;
        public int PlayerAnimTypeSniperRearclip => inner.PlayerAnimTypeSniperRearclip;
    }
}
