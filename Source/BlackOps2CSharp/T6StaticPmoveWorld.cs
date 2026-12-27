using Ferrite.Managed;
using System.Numerics;

namespace T6.Game;

/// <summary>
/// An <see cref="IT6PmoveWorld"/> over the static retail clip map only (the T6 CM trace over the provider geometry,
/// <see cref="T6CmTrace"/>): no entities. The base of the Ferrite-world implementation and the world of the headless pmove
/// probe (<see cref="T6PmoveHeadless"/>). Weapon definitions beyond defaultweapon_mp and entity ground are loud traps until
/// the weapon and entity systems (G5, G6) land.
/// </summary>
internal class T6StaticPmoveWorld(CollisionQueryGeometry geometry) : IT6PmoveWorld
{
    protected const float WalkableNormalZ = 0.7f;
    /// <summary>The hit entity id of the world (retail's ENTITYNUM_WORLD, 0x3fe).</summary>
    protected const int WorldEntity = T6CmTrace.WorldEntityNum;

    protected readonly CollisionQueryGeometry geometry = geometry;

    public virtual T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
        T6CmTrace.StaticHandlerTrace(geometry, start, mins, maxs, end, contentMask);

    public virtual T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) =>
        T6CmTrace.ToPmoveTrace(T6CmTrace.Clip(geometry, start, end, Vector3.Zero, Vector3.Zero, contentMask));

    public virtual T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) =>
        throw new NotSupportedException($"SV_TracePointToEntity({entityNum}): the waterbrush entity is not ported");

    // G_IsEntWalkable (server 0x0059d260): the world entity (no client, not eType 6, no actor) is walkable; a client's
    // entity is not; any other entity needs the entity system.
    public virtual bool IsEntWalkable(T6Pmove pm, int entityNum) => entityNum == WorldEntity ? true
        : entityNum == pm.Ps.ClientNum ? false
        : throw new NotSupportedException($"G_IsEntWalkable({entityNum}): entity ground is not ported");

    // CM_GetWaterForce over the map's undertow volumes. The undertow volumes are not extracted, so no volume contains the
    // point (documented gap).
    public virtual bool GetWaterForce(Vector3 point, out Vector3 direction, out float force)
    {
        direction = Vector3.Zero;
        force = 0f;
        return false;
    }

    // s_mantleAnims (PLAYER_MANTLE XAnims) are a G6 dependency; null means not available.
    public virtual IT6MantleAnims? MantleAnims => null;

    // bg_weaponVariantDefs[weaponData & 0xff]. Index 0 is defaultweapon_mp (values read from the retail zone, see
    // T6MoveWeaponDef.DefaultWeaponMp). Other weapons need the weapon system (G5): a loud trap.
    public virtual T6MoveWeaponDef WeaponDef(uint weaponData) => (weaponData & 0xff) == 0
        ? T6MoveWeaponDef.DefaultWeaponMp
        : throw new NotSupportedException($"weapon {weaponData:x}: bg_weaponVariantDefs is not ported (G5)");
    public virtual T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) =>
        throw new NotSupportedException($"weapon {weaponData:x} attachment {index}: weapon attachments are not ported (G5)");
    public virtual T6MoveWeaponAttachment DefaultWeaponAttachment() =>
        throw new NotSupportedException("bg_weaponAttachmentDefault is not ported (G5)");
    // ps->ammoInClip[BG_ClipForWeapon(weapon)]: weapon 0 has no clip entry, so 0.
    public virtual int AmmoInClip(T6PlayerState ps, uint weaponData) => (weaponData & 0xff) == 0
        ? 0
        : throw new NotSupportedException("BG_GetAmmoInClip: the weapon system is not ported (G5)");
    // The weapon's freezeMovementWhenFiring: defaultweapon_mp does not freeze.
    public virtual bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => false;
}
