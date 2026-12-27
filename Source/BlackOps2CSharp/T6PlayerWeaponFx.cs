namespace T6.Game;

// CG_AddPlayerWeaponFx00479e30 (recovered server label004be790).
// This is draw consumption, not event publication or an effect renderer.
internal static class T6PlayerWeaponFx
{
    internal enum Kind { Flash, Cooldown, Brass, TouchWeaponBones }
    internal readonly record struct Request(Kind Kind, int LocalClient, int Entity,
        uint Weapon, string Tag, bool ViewModel, bool Left, bool LastShot);
    internal readonly record struct Player(int RightState, int LeftState, int ChargeLevel);
    internal readonly record struct Frame(int LocalClient, int Entity, uint Weapon,
        uint EntityWeapon, bool ViewModel, bool DrawGun, uint SnapshotOtherFlags,
        int SnapshotClient, int RenderingThirdPerson, Player? PlayerState);
    internal readonly record struct Definition(int FireType, bool DualWield,
        int CooldownMinimum, bool AlternateFlashTag);
    internal struct Pending { internal uint Flags; internal int ShotsFiredLast; }
    internal sealed class Counters { internal int Right, Left; }

    internal static Definition ReadDefinition(IT6WeaponDefs defs, uint weapon)
    {
        var def = defs.Def(weapon);
        return new(T6BgWeapons.GetFireType(defs, weapon), T6BgWeapons.IsDualWield(defs, weapon),
            def.barrelCooldownMinCount, def.bUseAltTagFlash);
    }

    // Effect/pose owners receive the actual source requests in call order. They
    // must resolve authored assets and bolts; this policy creates no fake FX.
    // A charged-null selection is the only normal nonterminal return. No finally
    // block consumes flags when a missing authority or an emission fails.
    internal static bool Consume(in Frame frame, ref Pending pending, Counters counters,
        Func<uint, Definition> definition, Action<Request> emit,
        Func<uint, int, uint>? chargedSelection = null)
    {
        if (!frame.DrawGun || (!frame.ViewModel && (frame.SnapshotOtherFlags & 6) != 0 &&
            frame.Entity == frame.SnapshotClient && frame.RenderingThirdPerson != 1))
        {
            pending.Flags &= 0xffffff83;
            return true;
        }
        uint weapon = frame.Weapon;
        Definition def = definition(weapon);
        if (def.FireType == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
        {
            int level = frame.PlayerState?.ChargeLevel ?? 0;
            if (level == 0)
            {
                level = pending.ShotsFiredLast;
                if (level > 0) pending.ShotsFiredLast = 0;
            }
            if (level > 0)
            {
                if (chargedSelection is null)
                    throw new T6WeaponTrap(0x00479ec2,
                        "CG_GetWeaponDefBasedOnNumberOfBullets charged selection has no source query owner");
                weapon = chargedSelection(weapon, level);
                if ((weapon & 0xff) == 0) return false;
                def = definition(weapon);
            }
        }
        uint flags = pending.Flags;
        int viewEntity = frame.LocalClient + 0x700;
        if ((flags & 12) == 0)
        {
            if (frame.PlayerState is { } ps && ps.RightState is not (6 or 0x28))
            {
                if (def.CooldownMinimum > 0)
                {
                    if (counters.Right > def.CooldownMinimum)
                        emit(new(Kind.Cooldown, frame.LocalClient, viewEntity, weapon,
                            "tag_flash", true, false, false));
                    if (counters.Left > def.CooldownMinimum)
                        emit(new(Kind.Cooldown, frame.LocalClient, viewEntity, weapon,
                            "tag_flash1", true, true, false));
                }
                counters.Right = counters.Left = 0;
            }
        }
        else if (!frame.ViewModel)
        {
            emit(new(Kind.TouchWeaponBones, frame.LocalClient, frame.Entity, weapon, "", false, false, false));
            if ((flags & 8) != 0 && def.DualWield)
                emit(new(Kind.Flash, frame.LocalClient, frame.Entity, weapon, "tag_flash1", false, true, false));
            if ((flags & 4) != 0)
                emit(new(Kind.Flash, frame.LocalClient, frame.Entity, weapon,
                    def.AlternateFlashTag ? "tag_flash_alt" : "tag_flash", false, false, false));
        }
        else
        {
            if (def.DualWield)
            {
                Player ps = frame.PlayerState ?? throw new T6WeaponTrap(0x00479f96,
                    "dual view weapon FX requires the source playerState");
                if (FiringState(ps.RightState, (flags & 4) != 0))
                    emit(new(Kind.Flash, frame.LocalClient, viewEntity, weapon, "tag_flash", true, false, false));
                if (FiringState(ps.LeftState, (flags & 8) != 0))
                    emit(new(Kind.Flash, frame.LocalClient, viewEntity, weapon, "tag_flash1", true, true, false));
            }
            else
                emit(new(Kind.Flash, frame.LocalClient, viewEntity, weapon, "tag_flash", true, false, false));
            if ((flags & 4) != 0) counters.Right = unchecked(counters.Right + 1);
            if ((flags & 8) != 0) counters.Left = unchecked(counters.Left + 1);
        }
        bool last = (flags & 16) != 0;
        if ((flags & 32) != 0)
            emit(new(Kind.Brass, frame.LocalClient, frame.Entity, frame.EntityWeapon, "tag_brass", frame.ViewModel, false, last));
        if ((flags & 64) != 0)
            emit(new(Kind.Brass, frame.LocalClient, frame.Entity, frame.EntityWeapon, "tag_brass1", frame.ViewModel, true, last));
        pending.Flags &= 0xffffff83;
        return true;
    }

    static bool FiringState(int state, bool flag) => state is 6 or 0x28 || state == 0x32 && flag;
}
