using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// The link of a client script entity to a parent: the cLinkInfo_s (cent->linkInfo) CScrCmd_LinkTo (t6mp 007c6cb0, body
// 00488570) builds through CG_UpdateFakeEntityLink (00416960) / CG_GenerateLinkInfo (00416620), CScrCmd_Unlink
// (007c6db0, body 00488660) frees, CG_ProcessFakeEntity drops once the parent left (CG_UpdateFakeEntityLink 004169c0),
// and CG_LinkTransformForEntity (00416280) applies to a script mover before its trajectories are evaluated.
internal sealed partial class T6ClientScriptWorld
{
    // cLinkInfo_s: axis[4] +0, linkEnt +0x30, linkTag +0x34 (a script string; none is -1). The two bits at +0x44 are
    // cleared when it is allocated and nothing a client script entity reaches sets them.
    internal sealed class ClientLink
    {
        internal readonly float[] Axis = new float[12];
        internal int LinkEnt = 0x3ff;
        internal string? Tag;
    }

    internal sealed partial class ClientCent
    {
        internal ClientLink? Link;          // cent->linkInfo
    }

    // Bit 2 of the centity flag word at +0x378: the snapshot holds the entity, or the client script entity is in use.
    bool CentityValid(int number) => number >= T6ClientFakeEntities.FirstEntity
        ? FakeEntities.FindEntity(number) != null && (RequireClientCent(number).Flags & 2) != 0
        : FindPacketEntity(number) != null;

    void PrintWarning(string text) => game.clientInst.host?.Com_PrintMessage(0x19, "^3" + text, 2);

    // ===== CScrCmd_LinkTo (t6mp 007c6cb0, body 00488570): (parent [, tag [, origin offset [, angle offset]]]) =====
    // The two offsets are only type checked. The tag is read for 2 to 4 parameters; "tag_origin" is refused with a print.
    internal void LinkTo(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007c6cb0, "linkto has no local-client owner.");
        var parent = GscVm.Scr_GetEntityRef(instance, 0);
        uint count = instance.gScrVmPub.outparamcount;
        string? tag = null;
        if (count is 2 or 3 or 4)
        {
            Span<float> offset = stackalloc float[3];
            if (count == 4) GscVm.Scr_GetVector(instance, 3, offset);
            if (count >= 3) GscVm.Scr_GetVector(instance, 2, offset);
            uint name = GscVm.Scr_GetConstString(instance, 1);
            if (name == instance.scr_const!["tag_origin"])
                instance.host!.Com_PrintMessage(0x15, "LinkTo: Should not be called using 'tag_origin'.  Set the origin to the parent entities origin and don't use any tag at all.\n", 0);
            else if (name != 0)
                tag = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(name)).TrimEnd('\0');
        }
        if (reference.entnum < T6ClientFakeEntities.FirstEntity)
        {
            GscVm.Scr_Error(instance, "LinkTo: Only works on fake entities\n", false);
            return;
        }
        UpdateFakeEntityLink(reference.entnum, parent.entnum, tag);
    }

    // ===== CScrCmd_Unlink (t6mp 007c6db0, body 00488660) =====
    internal void Unlink(GscInstance instance, scr_entref_t reference)
    {
        RequireGameplayPhase();
        if (reference.client != 0) throw new GscTrapException(0x007c6db0, "unlink has no local-client owner.");
        if (reference.entnum < T6ClientFakeEntities.FirstEntity)
        {
            GscVm.Scr_Error(instance, "Unlink: Only works on fake entities\n", false);
            return;
        }
        if (FindClientCent(reference.entnum) is { } cent) cent.Link = null;
    }

    // ===== CG_UpdateFakeEntityLink (00416960): parent 0x3ff unlinks =====
    void UpdateFakeEntityLink(int number, int parent, string? tag)
    {
        var entity = FakeEntities.FindEntity(number) ?? throw new GscTrapException(0x00416960,
            $"linkto on client entity {number}, which is not in use (retail links the free centity).");
        var cent = RequireClientCent(number);
        if (parent == 0x3ff) { cent.Link = null; return; }
        GenerateLinkInfo(number, entity, cent, parent, tag);
    }

    // ===== CG_GenerateLinkInfo (00416620) =====
    // The link matrix is the entity's (nextState.lerp.apos.trBase, pos.trBase) in the parent's space, taken once: a
    // second link to the same parent keeps the first matrix and tag (only an actor, type 0x10, takes the new tag).
    void GenerateLinkInfo(int number, Entity entity, ClientCent cent, int parent, string? tag)
    {
        var link = cent.Link ??= new();
        if (link.LinkEnt == parent)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType)) == 0x10) link.Tag = tag;
            return;
        }
        link.LinkEnt = parent;
        link.Tag = tag;
        Span<float> own = stackalloc float[12], other = stackalloc float[12], inverse = stackalloc float[12];
        if (link.Tag != null)
        {
            EntityAxis(Vector(entity.Image, AposTrajectory + GL.trajectory_t.trBase), Vector(entity.Image, PosTrajectory + GL.trajectory_t.trBase), own);
            if (!TagMatrix(parent, link.Tag, other))
                throw new GscTrapException(0x00416620, $"linkto tag '{link.Tag}' of entity {parent}, which the snapshot does not hold: retail inverts an unwritten stack matrix.");
            InverseOrthogonal43(other, inverse);
            T6MissilePresentation.Multiply43(own, inverse, link.Axis);
            return;
        }
        if (!CentityValid(parent))
        {
            PrintWarning("Trying to link to an entity that was not included in latest snapshot.\n");
            Identity43(link.Axis);
            return;
        }
        EntityAxis(Vector(entity.Image, AposTrajectory + GL.trajectory_t.trBase), Vector(entity.Image, PosTrajectory + GL.trajectory_t.trBase), own);
        var pose = CentPose(parent);
        EntityAxis(pose.Angles, pose.Origin, other);
        InverseOrthogonal43(other, inverse);
        T6MissilePresentation.Multiply43(own, inverse, link.Axis);
    }

    // AnglesToAxis into rows 0..2, the origin into row 3.
    static void EntityAxis(Vector3 angles, Vector3 origin, Span<float> axis)
    {
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        axis[9] = origin.X; axis[10] = origin.Y; axis[11] = origin.Z;
    }

    static void Identity43(Span<float> axis)
    {
        axis.Clear();
        axis[0] = axis[4] = axis[8] = 1f;
    }

    // ===== MatrixInverseOrthogonal43 (006f6d30) =====
    static void InverseOrthogonal43(ReadOnlySpan<float> source, Span<float> destination)
    {
        destination[0] = source[0]; destination[1] = source[3]; destination[2] = source[6];
        destination[3] = source[1]; destination[4] = source[4]; destination[5] = source[7];
        destination[6] = source[2]; destination[7] = source[5]; destination[8] = source[8];
        float x = -source[9], y = -source[10], z = -source[11];
        destination[9] = destination[3] * y + destination[0] * x + destination[6] * z;
        destination[10] = destination[4] * y + x * destination[1] + destination[7] * z;
        destination[11] = destination[2] * x + y * destination[5] + destination[8] * z;
    }

    // ===== CG_GetTagMatrix (00416050): false when the snapshot does not hold the entity (retail writes nothing) =====
    // No DObj, or a DObj without the tag (with a warning), is the identity at the world origin.
    bool TagMatrix(int number, string tag, Span<float> matrix)
    {
        if (!CentityValid(number))
        {
            PrintWarning("An actor is linking to an entity that was not included in latest snapshot.\n");
            return false;
        }
        Identity43(matrix);
        if (!HasClientDObj(number)) return true;
        // The port's owner of the local client's DObj is the predicted entity (as HasClientDObj asks it).
        bool predicted = number == ClientNum && FakeEntities.FindEntity(number) == null;
        int generation = predicted ? 0 : RequireEntity(number).Generation;
        if (!DObjs.TryTag(new(number, generation, predicted, tag, ClientTime), out var pose))
        {
            PrintWarning($"tag: '{tag}' not found for centity number: {number}\n");
            return true;
        }
        matrix[0] = pose.Forward.X; matrix[1] = pose.Forward.Y; matrix[2] = pose.Forward.Z;
        matrix[3] = pose.Right.X; matrix[4] = pose.Right.Y; matrix[5] = pose.Right.Z;
        matrix[6] = pose.Up.X; matrix[7] = pose.Up.Y; matrix[8] = pose.Up.Z;
        matrix[9] = pose.Origin.X; matrix[10] = pose.Origin.Y; matrix[11] = pose.Origin.Z;
        return true;
    }

    // ===== CG_UpdateFakeEntityLink (004169c0), first in CG_ProcessFakeEntity: a link whose parent left is freed =====
    partial void UpdateClientEntityLink(int number, Entity entity, ClientCent cent)
    {
        if (cent.Link is { LinkEnt: not 0x3ff } link && !CentityValid(link.LinkEnt)) cent.Link = null;
    }

    // ===== CG_EntGetLinkToParent (00416a40) for a client script entity: the parent, -1 without one =====
    int ClientLinkParent(int number)
    {
        if (FindClientCent(number) is not { Link: { LinkEnt: not 0x3ff } link }) return -1;
        if (CentityValid(link.LinkEnt)) return link.LinkEnt;
        int type = BinaryPrimitives.ReadInt16LittleEndian(FakeEntities.FindEntity(number)!.Image.AsSpan(GL.entityState_s.eType));
        PrintWarning($"Entity #{number} of type {type}: parent ent #{link.LinkEnt} not in snapshot.\n");
        return -1;
    }

    // ===== CG_ProcessFakeEntity (00437410), case 6: CG_EntGetLinkToParent, then CG_LinkTransformForEntity (00416280)
    // into nextState.lerp.pos.trBase / apos.trBase =====
    // The link matrix times the parent's (CG_CalcTagParentAxis 00416190: its tag, or its pose).
    partial void ApplyClientEntityLink(int number, Entity entity, ClientCent cent)
    {
        if (ClientLinkParent(number) < 0) return;
        var link = cent.Link!;
        if (BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.clientLinkInfo)) != 0)
            throw new GscTrapException(0x00416280, $"Client entity {number} has a snapshot link parent (retail rebuilds the link matrix from the trajectory deltas).");
        Span<float> parent = stackalloc float[12], result = stackalloc float[12];
        if (link.Tag != null) TagMatrix(link.LinkEnt, link.Tag, parent);
        else
        {
            var pose = CentPose(link.LinkEnt);
            EntityAxis(pose.Angles, pose.Origin, parent);
        }
        T6MissilePresentation.Multiply43(link.Axis, parent, result);
        WriteVector(entity.Image, PosTrajectory + GL.trajectory_t.trBase, new(result[9], result[10], result[11]));
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(result[..9], angles);
        WriteVector(entity.Image, AposTrajectory + GL.trajectory_t.trBase, new(angles[0], angles[1], angles[2]));
        entity.Touch();
    }
}

internal static class T6ClientScriptLinkBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007c6cb0, (GscBuiltinMethod)((instance, reference) =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007c6cb0).LinkTo(instance, reference)));
        GscNatives.Register(0x007c6db0, (GscBuiltinMethod)((instance, reference) =>
            T6ClientEntityQueryBuiltins.World(instance, 0x007c6db0).Unlink(instance, reference)));
    }
}
