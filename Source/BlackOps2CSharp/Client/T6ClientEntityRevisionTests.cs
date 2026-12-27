using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// The write count the received cgame model pass is validated by (T6ClientScriptWorld.CGameModelValidity.cs): what bumps it
// and what does not. The end-to-end proof (a missed writer is a stale pose) is T6_RECEIVEDSCENE_VERIFY=1 on the zm flows.
internal static class T6ClientEntityRevisionTests
{
    [HudSuite("client-entity-revision")]
    static void Announces(T6HudRig rig)
    {
        var revision = new T6ClientScriptWorld.CGameEntityRevision();
        var pool = new T6ClientFakeEntities(revision);

        ulong at = revision.Value;
        int slot = pool.Allocate();
        rig.Check(revision.Value != at, "a fake slot taken is announced");
        var entity = pool.FindEntity(T6ClientFakeEntities.FirstEntity + slot)!;

        // A fresh fake entity is type 0 (a general entity: a type the received model pass owns).
        at = revision.Value;
        entity.Origin = new Vector3(1, 2, 3);
        rig.Check(revision.Value != at, "an origin that changes is announced");
        at = revision.Value;
        entity.Origin = new Vector3(1, 2, 3);
        entity.Angles = Vector3.Zero;
        rig.Check(revision.Value == at, "an origin or angles written with the same bits is not announced");
        entity.Angles = new Vector3(0, 90, 0);
        rig.Check(revision.Value != at, "angles that change are announced");

        at = revision.Value;
        BinaryPrimitives.WriteInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index), 7);
        rig.Check(revision.Value == at, "a raw image write announces nothing by itself");
        entity.Touch();
        rig.Check(revision.Value != at, "Touch announces an image write of an owned type");

        // A light or an effect (type 8, 10) is not an input of the pass.
        BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType), 10);
        at = revision.Value;
        entity.Touch();
        entity.Origin = new Vector3(9, 9, 9);
        rig.Check(revision.Value == at, "a client entity of a type the pass does not own announces nothing");

        // A packet entity (below the fake range) can be the link parent of an owned one: always announced.
        var image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), 5);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 8);
        var packet = new T6ClientScriptWorld.Entity(image, 0, revision);
        at = revision.Value;
        packet.Touch();
        rig.Check(revision.Value != at, "a packet entity write is always announced");

        at = revision.Value;
        pool.Delete(slot);
        rig.Check(revision.Value != at, "a fake slot freed is announced");
        at = revision.Value;
        pool.Delete(slot);
        rig.Check(revision.Value == at, "freeing a free slot is not a change");
    }
}
