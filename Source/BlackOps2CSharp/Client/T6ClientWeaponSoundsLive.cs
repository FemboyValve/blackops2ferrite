using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// The listen client's binding of the cgame weapon sounds (T6ClientWeaponSounds.cs): the cg_t words from the admitted
// cgame (cg.predictedPlayerState is the script world's predicted image, cg.nextSnap->ps the last snapshot's), the
// centities from the admitted packet entities and cg.predictedPlayerEntity, the client dvars, bg_vehicleDefs.
//
// Substitutions, each a word the port's cgame does not keep:
//   * clientinfo.DObjWeapon (CG_GetClientWeapon on foot): the entity's nextState.weapon;
//   * clientinfo.attachedVehSeat: the entity's lerp.u player vehicle seat byte (+32, BG_PlayerStateToEntityState's
//     vehiclePos), and the predicted vehiclePos for the local player;
//   * CG_FireWeapon_OriginAndDirection: tag_flash of the view model / the entity's DObj, else the caller's origin (the
//     entity pose); the direction is not used by the port's sound system.
internal sealed class T6ClientWeaponSoundsLive
{
    readonly T6ClientConnection listen;
    readonly T6.Content.T6LiveSession session;
    readonly T6ClientWeaponSounds sounds;
    readonly List<T6ClientWeaponSounds.Entity> players = [], turretList = [];
    readonly Dictionary<int, T6ClientWeaponSounds.Entity> frameEntities = [];

    internal T6ClientWeaponSounds Sounds => sounds;

    internal T6ClientWeaponSoundsLive(T6ClientConnection listen, T6ClientAudioEngine engine, T6.Content.T6LiveSession session, Action<string> log)
    {
        this.listen = listen;
        this.session = session;
        sounds = new T6ClientWeaponSounds(listen.ClientGame.WeaponDefs, engine, log)
        {
            EntityState = number => frameEntities.TryGetValue(number, out var ent) ? ent : null,
            ClientTeam = client => Cgame() is { } cg && (uint)client < (uint)cg.clientinfo.Length ? cg.clientinfo[client].team : 0,
            AttachedVehEntNum = client => Cgame() is { } cg && (uint)client < (uint)cg.clientinfo.Length ? cg.clientinfo[client].attachedVehEntNum : 0x3ff,
            AttachedVehSeat = VehicleSeat,
            VehicleGunnerWeapons = GunnerWeapons,
            TagFlash = TagFlash,
            ClientSurfaceType = client => listen.WeaponEvents.Events.ClientSurfaceTypes[client & 63],
            FloatDvar = name => session.Client.ClientDvars.Dvar_FindVar(Encoding.ASCII.GetBytes(name)) is { } dvar ? Dvars.Dvar_GetFloat(dvar) : null,
            BoolDvar = name => session.Client.ClientDvars.Dvar_FindVar(Encoding.ASCII.GetBytes(name)) is { } dvar ? Dvars.Dvar_GetBool(dvar) : null,
        };
        // The server restart bit resets the client's entities (CG_ResetEntity of every centity, the map_restart
        // CG_Init's CG_InitWeapons memset of g_snd_autosims): the weapon sound state goes with them.
        listen.WeaponEvents.ResetOccurred += sounds.Reset;
        // EV_STOPSOUNDS' CG_SndKillAutoSimEnt(CG_SndEntHandle(lcn, number)).
        listen.WeaponEvents.Events.KillAutoSimEnt = number =>
        {
            Refresh();
            sounds.SndKillAutoSimEnt(sounds.SndEntHandle(number));
        };
    }

    LuiCodCgame? Cgame() => session.Client.ClientEngine.cgArray;

    static uint U32(byte[] image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));
    static short I16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset));
    const int LerpU = GL.entityState_s.lerp + GL.LerpEntityState.u;

    int VehicleSeat(int client)
    {
        if (listen.ClientScriptWorld is { } world &&
            client == BinaryPrimitives.ReadInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.clientNum)))
            return BinaryPrimitives.ReadInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.vehiclePos));
        return listen.ClientScriptWorld?.FindPacketEntity(client) is { } packet ? packet.Image[LerpU + 32] : 0;
    }

    ushort[]? GunnerWeapons(int defIndex)
    {
        var game = listen.ClientGame;
        if ((uint)defIndex >= (uint)game.VehicleDefs.Count) return null;
        uint def = game.VehicleDefs.Def(defIndex);
        if (def == 0) return null;
        var memory = game.Database.Memory;
        var guns = new ushort[4];
        for (uint i = 0; i < 4; ++i)
            guns[i] = memory.U16(def + (uint)T6.Content.Loader.L.VehicleDef.gunnerWeaponIndex + i * 2);
        return guns;
    }

    Vector3? TagFlash(int number)
    {
        if (listen.ClientScriptWorld is not { } world) return null;
        if (world.FindPacketEntity(number) is { } packet && world.HasClientDObj(number))
            return world.DObjs.SampleTag(new(number, packet.Generation, false, "tag_flash", world.ClientTime))?.Origin;
        return null;
    }

    static T6ClientWeaponSounds.Entity FromImage(byte[] image, int generation, Vector3 origin) => new(
        BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number)), generation,
        I16(image, GL.entityState_s.eType), U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags),
        U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2), U32(image, GL.entityState_s.weapon),
        I16(image, GL.entityState_s.lerp + GL.LerpEntityState.useCount), image[GL.entityState_s.clientNum], origin,
        image[GL.entityState_s.un2 + 2], I16(image, GL.entityState_s.un2), image[LerpU + GL.LerpEntityStateTurret.flags],
        BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(LerpU + GL.LerpEntityStateTurret.overheating)), true);

    // The cg_t words and the centities of this frame.
    bool Refresh()
    {
        frameEntities.Clear();
        players.Clear();
        turretList.Clear();
        if (listen.ClientScriptWorld is not { } world || Cgame() is not { } cg) return false;
        var c = sounds.Cg;
        byte[] ps = world.PredictedPlayerState;
        c.ClientNum = cg.clientNum;
        c.Time = cg.time;
        c.FrameTime = cg.frametime;
        if (listen.LastSnapshot is { } snap && snap.PlayerState.Length == GL.playerState_s.Size)
        {
            c.NextSnapOtherFlags = U32(snap.PlayerState, GL.playerState_s.otherFlags);
            c.NextSnapClientNum = BinaryPrimitives.ReadInt32LittleEndian(snap.PlayerState.AsSpan(GL.playerState_s.clientNum));
        }
        else
        {
            c.NextSnapClientNum = listen.LocalClient;
        }
        c.PredictedOtherFlags = U32(ps, GL.playerState_s.otherFlags);
        c.PredictedEFlags = U32(ps, GL.playerState_s.eFlags);
        c.PredictedVehiclePos = BinaryPrimitives.ReadInt32LittleEndian(ps.AsSpan(GL.playerState_s.vehiclePos));
        c.ViewlockedEntNum = I16(ps, GL.playerState_s.viewlocked_entNum);
        c.InKillCam = cg.inKillCam != 0;
        c.KillCamEntityEnabled = T6ClientKillcamCamera.Enabled(cg);
        c.KillCamEntity = cg.killCamEntity;
        c.MatchUIVisibilityFlags = cg.serverVisibilityBits | cg.matchUIVisibilityFlags;
        c.ViewOrigin = new(cg.refdefVieworg[0], cg.refdefVieworg[1], cg.refdefVieworg[2]);
        c.Paused = session.Client.ClientDvars.Dvar_FindVar("cl_paused"u8) is { } paused && Dvars.Dvar_GetInt(paused) != 0;
        if (listen.Prediction.Predicted is { } predicted)
            c.DoubleTap = (predicted.Perks1 >> 20 & 1) != 0 ||
                LuiCod.VisWeaponHasPerk(T6BgWeaponsPs.GetViewmodelWeapon(listen.ClientGame.WeaponDefs, predicted), 0x34);
        int viewedClient = c.NextSnapClientNum;
        foreach (var packet in world.PacketEntities)
        {
            var ent = FromImage(packet.Image, packet.Generation, Vector3.Zero);
            if (ent.Number == viewedClient) continue;
            ent = ent with { Origin = world.CentPose(ent.Number).Origin };
            frameEntities[ent.Number] = ent;
            if (ent.EType == 1) players.Add(ent);
            else if (ent.EType == T6ClientTurret.EntityType) turretList.Add(ent);
        }
        // cg.predictedPlayerEntity: the viewed player's centity.
        if (world.PredictedEntityImage is { } self)
        {
            var ent = FromImage(self, 0, world.CentPose(viewedClient).Origin);
            frameEntities[viewedClient] = ent with { Number = viewedClient };
            players.Add(frameEntities[viewedClient]);
        }
        return true;
    }

    /// <summary>CG_FireWeapon's sound half for one fire event (T6ClientWeaponEvents.Fired).</summary>
    internal void Fire(in T6ClientWeaponEvents.Fire fire, Vector3 entityOrigin)
    {
        if (!Refresh() || listen.ClientScriptWorld is not { } world) return;
        // CG_FireWeapon_OriginAndDirection: the view model's tag of the viewed player (not on a vehicle weapon), else the
        // entity DObj's tag, else the entity's trajectory.
        var c = sounds.Cg;
        bool viewed = (c.NextSnapOtherFlags & 6) != 0 && fire.Entity == c.NextSnapClientNum;
        Vector3? origin = null;
        if (viewed) origin = world.DObjs.SampleTag(new(0x700, 0, false, fire.Tag, world.ClientTime))?.Origin;
        else if (world.FindPacketEntity(fire.Entity) is { } packet && world.HasClientDObj(fire.Entity))
            origin = world.DObjs.SampleTag(new(fire.Entity, packet.Generation, false, fire.Tag, world.ClientTime))?.Origin;
        sounds.FireWeapon(fire, origin ?? entityOrigin, Vector3.Zero);
    }

    /// <summary>The frame's weapon sounds; <paramref name="rangeFinderLoop"/>: CG_RangeFinderUpdate's loop condition.</summary>
    internal void Frame(bool rangeFinderLoop = false)
    {
        // CG_UpdateLoopingFireSounds (0049ed80) runs from the per-player cgame frame (cg_players_mp.cpp): the tag_flash
        // reads of the client DObjs belong to the gameplay phase.
        using var phase = listen.EnterGameplayPhase();
        if (!Refresh()) return;
        sounds.Frame(players, turretList, rangeFinderLoop);
    }
}
