using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// Client script queries of the predicted player state (weapon, view link), the client infos (vehicle seat, perks) and
// the centity's previous lerp state. Every body was read against t6mp at its table address; the names are the
// recovered source's.
internal static class T6ClientPlayerStateBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007cc0d0 (body 0048ef40): CScr_GetCurrentWeapon =====
        // bg_weaponVariantDefs[predictedPlayerState.weapon & 0xff]->szInternalName.
        Function(0x007cc0d0, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            string name = world.Game.WeaponDefs.Variant(U32(world.PredictedPlayerState, GL.playerState_s.weapon)).szInternalName ??
                throw new GscTrapException(0x007cc0d0, "getcurrentweapon: the weapon variant has no internal name");
            GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(name + "\0"));
        });
        // ===== t6mp 007c0560 (body 0047d820): CScr_GetWeaponAmmoClip =====
        // (localClientNum, weapon name): BG_GetWeaponForFullName, BG_GetWeaponForAmmoClip (0086f260), then the first
        // of the 15 held-weapon slots holding that weapon: its ammoInClip count, 0 without one.
        Function(0x007c0560, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            string name = Text(instance, 1);
            // CG_GetWeaponForName_Internal: the weapons this client registered from the server's configstrings, the
            // same table the listen server's game holds.
            uint weapon = T6BgWeaponsAmmo.GetWeaponForAmmoClip(world.Game.WeaponDefs, world.Game.G_GetWeaponForFullName(name));
            byte[] ps = world.PredictedPlayerState;
            for (int slot = 0; slot < 15; ++slot)
                if (U32(ps, GL.playerState_s.heldWeapons + slot * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon) == weapon)
                {
                    GscVm.Scr_AddInt(instance, BinaryPrimitives.ReadInt32LittleEndian(
                        ps.AsSpan(GL.playerState_s.ammoInClip + slot * GL.AmmoClip.Size + GL.AmmoClip.count)));
                    return;
                }
            GscVm.Scr_AddInt(instance, 0);
        });
        // ===== t6mp 0042a4d0 (body 0048ef00): CScr_IsADS =====
        Function(0x0042a4d0, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, 0f < BitConverter.ToSingle(world.PredictedPlayerState, GL.playerState_s.fWeaponPosFrac) ? 1 : 0);
        });
        // ===== t6mp 007c0630 (body 0047d8f0): CScr_IsMeleeing: weaponstate 0x13 .. 0x15 =====
        Function(0x007c0630, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, I32(world.PredictedPlayerState, GL.playerState_s.weaponstate) is 0x13 or 0x14 or 0x15 ? 1 : 0);
        });
        // ===== t6mp 007c05c0 (body 0047d8b0): CScr_IsThrowingGrenade: weaponstate 0x16 .. 0x1d =====
        Function(0x007c05c0, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, I32(world.PredictedPlayerState, GL.playerState_s.weaponstate) is > 0x15 and < 0x1e ? 1 : 0);
        });
        // ===== t6mp 007c0730 (body 0047d990): CScr_IsOnTurret: predicted eFlags & 0x300 =====
        Function(0x007c0730, (instance, world) =>
        {
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, (U32(world.PredictedPlayerState, GL.playerState_s.eFlags) & 0x300) != 0 ? 1 : 0);
        });
        // ===== t6mp 006460c0 (body 00477a70): CScr_GetMapCenter: cls.mapCenter =====
        Function(0x006460c0, (instance, world) => GscVm.Scr_AddVector(instance, world.Engine.mapCenter));
        // ===== t6mp 007bfd50 (body 0047cbc0): CScr_SplitArgs =====
        // The string (at most 0x3ff characters) cut at every space; the piece after the last space is always added.
        Function(0x007bfd50, (instance, world) =>
        {
            var text = instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 0));
            int end = text.IndexOf((byte)0);
            byte[] copy = text[..Math.Min(end < 0 ? text.Length : end, 0x3ff)].ToArray();
            GscVm.Scr_MakeArray(instance);
            int start = 0;
            for (int space; (space = Array.IndexOf(copy, (byte)' ', start)) >= 0; start = space + 1)
                Add(copy.AsSpan(start, space - start));
            Add(copy.AsSpan(start));

            void Add(ReadOnlySpan<byte> piece)
            {
                GscVm.Scr_AddString(instance, [.. piece, 0]);
                GscVm.Scr_AddArray(instance);
            }
        });

        // ===== t6mp 007c0e40 (body 0047e950): CScrCmd_IsLocalPlayerViewLinked =====
        // (localClientNum): the predicted viewlocked_entNum is this entity's number.
        Method(0x007c0e40, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007c0e40) is not { } image) return;
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, BinaryPrimitives.ReadInt16LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.viewlocked_entNum)) ==
                BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number)) ? 1 : 0);
        });
        // ===== t6mp 007c0d90 (body 0047e8b0): CScrCmd_IsLocalPlayerWeaponViewOnlyLinked =====
        // CG_GetLocalClientFromEntity, then ((byte)linkFlags & 4) == 1 (007c0e1e: and al, 4; cmp al, 1), which no
        // value satisfies: 0 for every entity.
        Method(0x007c0d90, (instance, world, reference) =>
        {
            if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
            GscVm.Scr_AddInt(instance, 0);
        });
        // ===== t6mp 005e7a60 (body 0047e7a0): CScrCmd_IsDriving =====
        // (localClientNum) on a player slot (below com_maxclients): clientinfo[entnum].attachedVehEntNum != 0x3ff.
        Method(0x005e7a60, (instance, world, reference) =>
        {
            if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return; }
            if (reference.entnum >= Dvars.Dvar_GetInt(instance.host!.Dvars.Dvar_FindVar("com_maxclients")))
            {
                GscVm.Scr_Error(instance, "IsDriving not called on a player.", false);
                return;
            }
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, world.AttachedVehicleEntity(reference.entnum) != 0x3ff ? 1 : 0);
        });
        // ===== t6mp 00633280 (body 0047eb20): CScrCmd_GetLocalClientDriver =====
        // On a vehicle (eType 0xc .. 0xf): the active local client whose clientinfo[cg.clientNum].attachedVehEntNum is
        // this entity; nothing (undefined) when no local client drives it.
        Method(0x00633280, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x00633280) is not { } image) return;
            if (Type(image) is not (0xe or 0xc or 0xd or 0xf))
                GscVm.Scr_Error(instance, "GetLocalClientDriver not called on a vehicle.", false);
            if (world.LocalClientUiActive && world.AttachedVehicleEntity(world.ClientNum) ==
                BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number)))
                GscVm.Scr_AddInt(instance, 0);
        });
        // ===== t6mp 0068f1c0 (body 0047ea00): CScrCmd_IsLocalClientDriver =====
        // On a vehicle (eType 0xc .. 0xf): 0 without a cgVehicle_t (CG_Vehicle allocates cent->vehicle for 0xc, 0xe,
        // 0xf; 0xd planes go through CG_ScriptMover and never allocate one), else whether the predicted client's
        // attachedVehEntNum is this entity's number.
        Method(0x0068f1c0, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x0068f1c0) is not { } image) return;
            int eType = Type(image);
            if (eType is not (0xe or 0xc or 0xd or 0xf))
            {
                GscVm.Scr_Error(instance, "IsLocalClientDriver not called on a vehicle.", false);
                return;
            }
            if (eType == 0xd)
            {
                GscVm.Scr_AddInt(instance, 0);
                return;
            }
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int predictedClient = I32(world.PredictedPlayerState, GL.playerState_s.clientNum);
            GscVm.Scr_AddInt(instance, world.AttachedVehicleEntity(predictedClient) == I32(image, GL.entityState_s.number) ? 1 : 0);
        });
        // ===== t6mp 007cba40 (body 0048e760): CPlayerCmd_HasPerk =====
        // (localClientNum, perk) on a client slot: CG_ClientHasPerk (0042bd20).
        Method(0x007cba40, (instance, world, reference) =>
        {
            if (reference.entnum > 0x11)
                GscVm.Scr_Error(instance, $"hasperk() can only be called on local players {reference.entnum}", false);
            int localClient = GscVm.Scr_GetInt(instance, 0);
            if (localClient > 0)
                GscVm.Scr_Error(instance, "player hasperk(<localClientNum>, <perk>): localClientNum out of range", false);
            if (localClient != 0) throw new GscTrapException(0x007cba40, $"hasperk({localClient}): retail indexes cg_entitiesArray below local client 0");
            byte[] name = Encoding.Latin1.GetBytes(Text(instance, 1));
            int perk = BgPerks.BG_GetPerkIndexForName(name);
            if (perk == 0x3f) GscVm.Scr_Error(instance, $"Unknown perk: {Encoding.Latin1.GetString(name)}\n", false);
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007cba40, "hasperk has no cgame owner");
            GscVm.Scr_AddInt(instance, cg.ClientHasPerk(reference.entnum, perk, LuiCod.VisWeaponHasPerk) ? 1 : 0);
        });
        // ===== t6mp 007cb900 (body 0048e620): CScrCmd_IsRemoteControlling =====
        // prevState.eFlags2 (centity +0x164) & 0x10000002.
        Method(0x007cb900, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007cb900) is null) return;
            GscVm.Scr_AddInt(instance, (world.PreviousEntityFlags2(reference.entnum) & 0x10000002) != 0 ? 1 : 0);
        });
        // ===== t6mp 007cb850 (body 0048e570): CScrCmd_IsBurning =====
        // prevState.eFlags2 & 0x200000, or centity flags378 bit 0x100. No t6mp instruction sets that bit (its only
        // references are the clear in CG_ShutdownEntity 0048899d and the tests at 00446fef, 0060c0b5 and here), so it
        // reads 0.
        Method(0x007cb850, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007cb850) is null) return;
            GscVm.Scr_AddInt(instance, (world.PreviousEntityFlags2(reference.entnum) & 0x200000) != 0 ? 1 : 0);
        });
        // ===== t6mp 007c2c30 (body 00483070): CScrCmd_GetSpeed =====
        // A vehicle type reads its Nitrous forward velocity or its interpolated trDelta along its forward axis. The
        // local player (CG_GetLocalClientFromEntity): the length of the predicted velocity. Any other entity: the
        // distance between prevState.pos at cg.snap's time and nextState.pos at cg.nextSnap's, per second. Both lengths
        // are 00497e70's x87 square root; 0 without two snapshots or over a zero interval.
        Method(0x007c2c30, (instance, world, reference) =>
        {
            if (T6ClientEntityQueryBuiltins.Centity(instance, world, reference, 0x007c2c30) is not { } image) return;
            if (Type(image) is 0xe or 0xc or 0xd or 0xf)
            {
                // 007c2e03 (t6zm twin instruction-identical): with a NitrousVehicle its forward speed (+0x23c); else the
                // interpolated trDelta dotted with AnglesToAxis(cent->pose.angles)[0] (004d01f0), SSE in this order:
                // (ay * vy + ax * vx) + az * vz. No snapshot check on this arm.
                var velocity = T6ClientMotionBuiltins.VehicleLerpVelocity(world, reference.entnum, image, 0x007c2c30, "getspeed");
                var poseAngles = world.CentPose(reference.entnum).Angles;
                Span<float> axis = stackalloc float[9];
                T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([poseAngles.X, poseAngles.Y, poseAngles.Z], axis);
                float along = axis[1] * velocity.Y + axis[0] * velocity.X;
                GscVm.Scr_AddFloat(instance, along + axis[2] * velocity.Z);
                return;
            }
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007c2c30, "getspeed has no cgame owner");
            float speed = 0f;
            bool local = world.LocalClientUiActive && cg.nextSnap != null && (cg.nextSnap.ps.otherFlags & 6) != 0 &&
                reference.entnum == cg.nextSnap.ps.clientNum;
            if (cg.snap != null && cg.nextSnap != null)
            {
                if (local) speed = (float)Length(world.Motion.PredictedVelocity);
                else
                {
                    if (reference.entnum == world.ClientNum)
                        throw new GscTrapException(0x007c2c30,
                            "getspeed of the noncontrolled local centity needs the predicted entity's trajectory pair");
                    var (previous, next) = world.Motion.PacketPositions(reference.entnum, cg.snap.serverTime, cg.nextSnap.serverTime, name =>
                        Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar(name) ??
                            throw new GscTrapException(0x007c2c30, $"getspeed trajectory has no {name} dvar owner")));
                    int milliseconds = unchecked(cg.nextSnap.serverTime - cg.snap.serverTime);
                    if (milliseconds != 0)
                    {
                        // 007c2de8: fild (2^32 added to a negative interval), fdivp, fmul 1000.0f, fstp float.
                        double interval = milliseconds < 0 ? milliseconds + 4294967296.0 : milliseconds;
                        speed = (float)(Length(next - previous) / interval * 1000.0);
                    }
                }
            }
            GscVm.Scr_AddFloat(instance, speed);
        });
    }

    // 00497e70: sqrt((y * y + x * x) + z * z) on the x87 stack (53-bit precision).
    static double Length(Vector3 v) => Math.Sqrt(((double)v.Y * v.Y + (double)v.X * v.X) + (double)v.Z * v.Z);

    static void Function(uint address, Action<GscInstance, T6ClientScriptWorld> body) =>
        GscNatives.Register(address, (GscBuiltinFunction)(instance => body(instance, T6ClientEntityQueryBuiltins.World(instance, address))));
    static void Method(uint address, Action<GscInstance, T6ClientScriptWorld, scr_entref_t> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            if (reference.client != 0) throw new GscTrapException(address, "Client entity method has no local-client owner.");
            body(instance, world, reference);
        }));

    static string Text(GscInstance instance, uint index) =>
        Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, index))).TrimEnd('\0');
    static int Type(byte[] image) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
    static uint U32(byte[] image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));
    static int I32(byte[] image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
}

internal sealed partial class T6ClientScriptWorld
{
    // clientinfo[n].attachedVehEntNum: CG_SetNextSnap copies clientState_s.attachedVehEntNum of each client the snapshot
    // lists (the cgame's other clientinfo members follow the same copy, LuiCodCgameHudState.CG_SetNextSnapClients); a
    // slot no snapshot listed is zeroed cg memory.
    readonly int[] attachedVehicleEntities = new int[T6GameMemory.MAX_CLIENTS];
    ServerSnapshot? attachedVehicleSnapshot;
    internal int AttachedVehicleEntity(int client)
    {
        if ((uint)client >= (uint)attachedVehicleEntities.Length)
            throw new GscTrapException(0x005e7a60, $"clientinfo[{client}] is outside the client table");
        if (snapshot == null) { Array.Clear(attachedVehicleEntities); attachedVehicleSnapshot = null; }
        else if (!ReferenceEquals(snapshot, attachedVehicleSnapshot))
            throw new InvalidOperationException("The client infos were not admitted with the cgame snapshot.");
        return attachedVehicleEntities[client];
    }

    // Called by AdmitSnapshot with the snapshot being admitted.
    void AdmitClientInfos(ServerSnapshot next)
    {
        if (attachedVehicleSnapshot == null) Array.Clear(attachedVehicleEntities);
        foreach (byte[] image in next.ClientStates)
        {
            int client = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.clientState_s.clientIndex));
            if ((uint)client >= (uint)attachedVehicleEntities.Length)
                throw new InvalidDataException("Client state has an invalid client index.");
            attachedVehicleEntities[client] = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.clientState_s.attachedVehEntNum));
        }
        attachedVehicleSnapshot = next;
    }

    // centity.prevState.eFlags2 (+0x164). The predicted player entity's prevState is a copy of its nextState.lerp
    // (CG_PredictPlayerState, cg_predict_mp.cpp 173); a packet entity's is the lerp state it had before the last
    // transition, its own on the transition that reset it, and zeroed centity memory before any transition.
    internal uint PreviousEntityFlags2(int number)
    {
        if (number == ClientNum)
            return BinaryPrimitives.ReadUInt32LittleEndian((PredictedEntityImage ??
                throw new GscTrapException(0x007cb900, "The predicted centity has no image.")).AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
        return Motion.PreviousLerpWord(number, GL.LerpEntityState.eFlags2);
    }
}
