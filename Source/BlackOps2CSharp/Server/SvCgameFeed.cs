using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The HUD feed: the loopback transport's messages into the cgame's snapshot receiver (LuiCodCgameHudState,
// Plugins/T6Content Docs/T6HudPort.md "The transport contract"). The server's snapshot carries t6mp-layout images
// (ServerSnapshot); the cgame model (LuiCodSnapshotMessage) is the client's own object graph, so this is the parse
// CL_ParseSnapshot does. One offset table, GL (the generated game layout), serves both ends.
// ============================================================================

internal static class CgameSnapshotFeed
{
    // Publish the client's complete owned prediction, preserving authoritative
    // snapshots and unmodeled client-field/HUD bytes. The view owns cg.time in
    // the current transport domain; individual view helpers apply deltaTime.
    internal static bool PublishPredicted(T6PredictionClient prediction, LuiCodCgame cg)
    {
        byte[]? image = cg.predictedPlayerState.image;
        if (!prediction.CopyPredictedImageTo(ref image)) return false;
        ParsePlayerState(image!, cg.predictedPlayerState);
        cg.predictedPlayerState.image = image;
        cg.time = prediction.ClientTime;
        for (int i = 0; i < 3; ++i)
            cg.predictedViewAngles[i] = F32(image, GL.playerState_s.viewangles + i * 4);
        cg.playerYaw = cg.predictedViewAngles[1];
        cg.Unsourced.Remove("predictedPlayerState.origin");
        cg.Unsourced.Remove("predictedPlayerState.viewangles");
        return true;
    }

    /// <summary>Delivers everything queued for <paramref name="slot"/> to <paramref name="receiver"/>, in arrival order.</summary>
    public static int Pump(LoopbackSnapshotTransport transport, int slot, LuiCodCgameHudState receiver)
    {
        int delivered = 0;
        while (transport.TryReceive(slot, out LoopbackSnapshotTransport.Message? message))
        {
            switch (message)
            {
                case LoopbackSnapshotTransport.Gamestate g:
                    receiver.ReceiveGamestate(g.Configstrings, g.ServerCommandSequence);
                    break;
                case LoopbackSnapshotTransport.ServerCommand c:
                    receiver.ReceiveServerCommand(c.Text);
                    break;
                case LoopbackSnapshotTransport.Snapshot s:
                    receiver.ReceiveSnapshot(Parse(s.Value));
                    break;
            }
            ++delivered;
        }
        return delivered;
    }

    /// <summary>CL_ParseSnapshot: the images into the cgame's snapshot message.</summary>
    public static LuiCodSnapshotMessage Parse(ServerSnapshot s)
    {
        var message = new LuiCodSnapshotMessage
        {
            snapFlags = s.SnapFlags,
            serverTime = s.ServerTime,
            serverCommandSequence = s.ServerCommandSequence,
        };
        ParsePlayerState(s.PlayerState, message.ps);
        ParseMatchState(s.MatchState, message.matchState);
        message.ps.image = s.PlayerState;                    // G4: the raw images the client-field system reads (GHudClientFields.cs)
        message.matchState.image = s.MatchState;
        foreach (byte[] image in s.ClientStates)
            message.clients.Add(ParseClientState(image));
        if (s.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out byte[]? entityBytes))
            foreach (var state in T6MovementEntitySnapshot.Decode(entityBytes))
            {
                short type = I16(state.Image, GL.entityState_s.eType);
                message.entityLerpFlags.Add((state.Slot, U32(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags)));
                if (state.Slot < LuiCodCgame.MAX_CLIENTS)
                {
                    message.entityTypes.Add((state.Slot, type));
                    message.entityWeapons.Add((state.Slot, U32(state.Image, GL.entityState_s.weapon)));
                    int posBase = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
                    int aposBase = GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase;
                    var origin = new System.Numerics.Vector3(F32(state.Image, posBase), F32(state.Image, posBase + 4), F32(state.Image, posBase + 8));
                    float yaw = F32(state.Image, aposBase + 4);
                    uint eFlags2 = U32(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2);
                    message.entityPoses.Add((state.Slot, origin, yaw, eFlags2));
                }
                if (type is 0x8b or 0x8c)
                    message.entityEvents.Add(new(state.Slot, state.Generation, type,
                        U16(state.Image, GL.entityState_s.otherEntityNum),
                        U16(state.Image, GL.entityState_s.attackerEntityNum),
                        U32(state.Image, GL.entityState_s.eventParm),
                        state.Image[GL.entityState_s.weaponModel],
                        U32(state.Image, GL.entityState_s.eventParms)));
            }
        return message;
    }

    static int I32(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    static short I16(byte[] b, int o) => BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(o));
    static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    static float F32(byte[] b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o));

    static void ParsePlayerState(byte[] ps, LuiCodPlayerState o)
    {
        if (ps.Length != GL.playerState_s.Size)
            throw new InvalidDataException($"playerState image is {ps.Length} bytes, expected {GL.playerState_s.Size}");
        o.pm_type = I32(ps, GL.playerState_s.pm_type);
        o.weapFlags = U32(ps, GL.playerState_s.weapFlags);
        o.otherFlags = U32(ps, GL.playerState_s.otherFlags);
        o.eFlags = U32(ps, GL.playerState_s.eFlags);
        o.eFlags2 = U32(ps, GL.playerState_s.eFlags2);
        o.clientNum = I32(ps, GL.playerState_s.clientNum);
        o.momentum = I32(ps, GL.playerState_s.momentum);
        o.weapon = U32(ps, GL.playerState_s.weapon);
        o.offHandWeapon = U32(ps, GL.playerState_s.offHandWeapon);
        o.meleeWeapon = U32(ps, GL.playerState_s.meleeWeapon);
        o.grenadeTimeLeft = I32(ps, GL.playerState_s.grenadeTimeLeft);
        o.lastWeaponAltModeSwitch = U32(ps, GL.playerState_s.lastWeaponAltModeSwitch);
        for (int i = 0; i < o.heldWeapons.Length; ++i)
        {
            o.heldWeapons[i] = U32(ps, GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size + GL.PlayerHeldWeapon.weapon);
            o.ammoNotInClip[i] = I32(ps, GL.playerState_s.ammoNotInClip + i * 4);
            o.ammoInClip[i] = I32(ps, GL.playerState_s.ammoInClip + i * 4);
        }
        for (int i = 0; i < o.actionSlotType.Length; ++i)
        {
            o.actionSlotType[i] = I32(ps, GL.playerState_s.actionSlotType + i * 4);
            o.actionSlotWeapon[i] = U32(ps, GL.playerState_s.actionSlotParam + i * 4);
        }
        o.inventoryWeapon = U32(ps, GL.playerState_s.inventoryWeapon);
        o.viewlockedEntNum = I16(ps, GL.playerState_s.viewlocked_entNum);
        o.vehiclePos = I32(ps, GL.playerState_s.vehiclePos);
        o.linkFlags = I32(ps, GL.playerState_s.linkFlags);
        o.deltaTime = I32(ps, GL.playerState_s.deltaTime);
        o.killCamEntity = I32(ps, GL.playerState_s.killCamEntity);
        o.killCamTargetEntity = I32(ps, GL.playerState_s.killCamTargetEntity);
        for (int i = 0; i < 3; ++i)
            o.origin[i] = F32(ps, GL.playerState_s.origin + i * 4);
        o.weaponstate = I32(ps, GL.playerState_s.weaponstate);
        o.iCompassPlayerInfo = I32(ps, GL.playerState_s.iCompassPlayerInfo);
        o.radarEnabled = I32(ps, GL.playerState_s.spyplaneTypeEnabled);
        o.satelliteTypeEnabled = I32(ps, GL.playerState_s.satelliteTypeEnabled);
        o.locationSelectionInfo = I32(ps, GL.playerState_s.locationSelectionInfo);
        o.locationSelectionType = I32(ps, GL.playerState_s.locationSelectionType);
        o.perks[0] = U32(ps, GL.playerState_s.perks);
        o.perks[1] = U32(ps, GL.playerState_s.perks + 4);
        o.compassPlayerInfo = I32(ps, GL.playerState_s.artilleryInboundIconLocation);
        o.thirdPerson_desc = ps[GL.playerState_s.bThirdPerson];
        o.fWeaponPosFrac = F32(ps, GL.playerState_s.fWeaponPosFrac);
        o.float5dc_desc = F32(ps, GL.playerState_s.visionSetLerpRatio);
        for (int i = 0; i < LuiCodPlayerState.MAX_HUDELEMS; ++i)
        {
            ParseHudElem(ps, GL.playerState_s.hud + i * GL.hudelem_s.Size, o.hudCurrent[i]);
            ParseHudElem(ps, GL.playerState_s.hud + (LuiCodPlayerState.MAX_HUDELEMS + i) * GL.hudelem_s.Size, o.hudArchival[i]);
        }
        for (int i = 0; i < o.objective.Length; ++i)
            ParseObjective(ps, GL.playerState_s.objective + i * GL.objective_t.Size, o.objective[i]);
    }

    static void ParseHudElem(byte[] b, int at, LuiCodHudElem e)
    {
        e.x = F32(b, at + GL.hudelem_s.x); e.y = F32(b, at + GL.hudelem_s.y); e.z = F32(b, at + GL.hudelem_s.z);
        e.fontScale = F32(b, at + GL.hudelem_s.fontScale); e.fromFontScale = F32(b, at + GL.hudelem_s.fromFontScale);
        e.fontScaleStartTime = I32(b, at + GL.hudelem_s.fontScaleStartTime);
        e.color = U32(b, at + GL.hudelem_s.color); e.fromColor = U32(b, at + GL.hudelem_s.fromColor);
        e.fadeStartTime = I32(b, at + GL.hudelem_s.fadeStartTime); e.scaleStartTime = I32(b, at + GL.hudelem_s.scaleStartTime);
        e.fromX = F32(b, at + GL.hudelem_s.fromX); e.fromY = F32(b, at + GL.hudelem_s.fromY);
        e.moveStartTime = I32(b, at + GL.hudelem_s.moveStartTime); e.time = I32(b, at + GL.hudelem_s.time);
        e.duration = I32(b, at + GL.hudelem_s.duration);
        e.value = F32(b, at + GL.hudelem_s.value); e.sort = F32(b, at + GL.hudelem_s.sort);
        e.glowColor = U32(b, at + GL.hudelem_s.glowColor); e.fxBirthTime = I32(b, at + GL.hudelem_s.fxBirthTime);
        e.flags = U32(b, at + GL.hudelem_s.flags);
        e.targetEntNum = I16(b, at + GL.hudelem_s.targetEntNum); e.fontScaleTime = I16(b, at + GL.hudelem_s.fontScaleTime);
        e.fadeTime = I16(b, at + GL.hudelem_s.fadeTime); e.label = I16(b, at + GL.hudelem_s.label);
        e.width = I16(b, at + GL.hudelem_s.width); e.height = I16(b, at + GL.hudelem_s.height);
        e.fromWidth = I16(b, at + GL.hudelem_s.fromWidth); e.fromHeight = I16(b, at + GL.hudelem_s.fromHeight);
        e.scaleTime = I16(b, at + GL.hudelem_s.scaleTime); e.moveTime = I16(b, at + GL.hudelem_s.moveTime);
        e.text = I16(b, at + GL.hudelem_s.text); e.fxLetterTime = U16(b, at + GL.hudelem_s.fxLetterTime);
        e.fxDecayStartTime = U16(b, at + GL.hudelem_s.fxDecayStartTime); e.fxDecayDuration = U16(b, at + GL.hudelem_s.fxDecayDuration);
        e.fxRedactDecayStartTime = U16(b, at + GL.hudelem_s.fxRedactDecayStartTime);
        e.fxRedactDecayDuration = U16(b, at + GL.hudelem_s.fxRedactDecayDuration);
        e.type = b[at + GL.hudelem_s.type]; e.font = b[at + GL.hudelem_s.font];
        e.alignOrg = b[at + GL.hudelem_s.alignOrg]; e.alignScreen = b[at + GL.hudelem_s.alignScreen];
        e.materialIndex = b[at + GL.hudelem_s.materialIndex]; e.offscreenMaterialIdx = b[at + GL.hudelem_s.offscreenMaterialIdx];
        e.fromAlignOrg = b[at + GL.hudelem_s.fromAlignOrg]; e.fromAlignScreen = b[at + GL.hudelem_s.fromAlignScreen];
        e.soundID = b[at + GL.hudelem_s.soundID]; e.ui3dWindow = b[at + GL.hudelem_s.ui3dWindow];
    }

    static void ParseObjective(byte[] b, int at, LuiCodObjective o)
    {
        o.state = I32(b, at + GL.objective_t.state);
        for (int i = 0; i < 3; ++i)
            o.origin[i] = F32(b, at + GL.objective_t.origin + i * 4);
        o.entNum = I16(b, at + GL.objective_t.entNum);
        o.size[0] = F32(b, at + GL.objective_t.size);
        o.size[1] = F32(b, at + GL.objective_t.size + 4);
        o.icon = I32(b, at + GL.objective_t.icon);
        o.ownerNum = I16(b, at + GL.objective_t.ownerNum);
        o.name = U16(b, at + GL.objective_t.name);
        o.teamMask = I16(b, at + GL.objective_t.teamMask);
        o.progress = b[at + GL.objective_t.progress];
        o.clientUseMask[0] = I32(b, at + GL.objective_t.clientUseMask);
        o.gamemodeFlags = b[at + GL.objective_t.gamemodeFlags];
        o.teamNum = b[at + GL.objective_t.teamNum];
    }

    /// <summary>snapshot_s.matchState: archivedState.roundsPlayed (ArchivedMatchState +0xc, after matchUIVisibilityFlags and
    /// bombTimer[2]: MatchState +0x10, the dword Engine.GetRoundsPlayed t6zm 00974110 / t6mp 00977540 reads at snapshot +0x23b10 and
    /// setroundsplayed t6zm 00852270 writes) and the unarchived team scores (nine ints). archivedState +0x10 is worldFields[0].</summary>
    const int ArchivedRoundsPlayed = 0xc;

    internal static void ParseMatchState(byte[] image, LuiCodMatchState o)
    {
        o.matchUIVisibilityFlags = U32(image, GL.MatchState.archivedState);
        o.roundsPlayed = I32(image, GL.MatchState.archivedState + ArchivedRoundsPlayed);
        for (int i = 0; i < 9; ++i)
            o.teamScores[i] = I32(image, GL.MatchState.unarchivedState + i * 4);
    }

    static LuiCodClientStateMessage ParseClientState(byte[] image)
    {
        if (image.Length != GL.clientState_s.Size)
            throw new InvalidDataException($"clientState image is {image.Length} bytes, expected {GL.clientState_s.Size}");
        return new LuiCodClientStateMessage
        {
            clientIndex = I32(image, GL.clientState_s.clientIndex),
            team = I32(image, GL.clientState_s.team),
            ffaTeam = I32(image, GL.clientState_s.ffaTeam),
            perks0 = U32(image, GL.clientState_s.perks),
            perks1 = U32(image, GL.clientState_s.perks + 4),
            name = image.AsSpan(GL.clientState_s.name, 32).ToArray(),
            rank = I32(image, GL.clientState_s.rank),
            prestige = I32(image, GL.clientState_s.field10_0x6c),
            xuid = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(GL.clientState_s.field15_0x80, 8)),
            leagueTeamID = BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(GL.clientState_s.field16_0x88, 8)),
            clanAbbrevEV = I32(image, GL.clientState_s.clanAbbrevEV) != 0,
            lastStandStartTime = I32(image, GL.clientState_s.lastStandStartTime),
            turnedHumanTime = I32(image, GL.clientState_s.turnedHumanTime),
            leagueDivisionID = I32(image, GL.clientState_s.leagueDivisionID),
            leagueSubdivisionRank = I32(image, GL.clientState_s.leagueSubdivisionRank),
            score = ParseScore(image.AsSpan(GL.clientState_s.score, GL.score_s.Size)),
            clanAbbrev = image.AsSpan(GL.clientState_s.clanAbbrev, 8).ToArray(),
            clientUIVisibilityFlags = U32(image, GL.clientState_s.clientUIVisibilityFlags),
            modelindex = I32(image, GL.clientState_s.modelindex),
            attachedVehEntNum = I32(image, GL.clientState_s.attachedVehEntNum),
            needsRevive = I32(image, GL.clientState_s.needsRevive) != 0,
        };
    }

    static LuiCodScore ParseScore(ReadOnlySpan<byte> b)
    {
        var score = new LuiCodScore
        {
            ping = BinaryPrimitives.ReadInt32LittleEndian(b),
            statusIcon = BinaryPrimitives.ReadInt32LittleEndian(b[4..]),
            place = BinaryPrimitives.ReadInt32LittleEndian(b[8..]),
            value = BinaryPrimitives.ReadInt32LittleEndian(b[12..]),
            currentStreak = BinaryPrimitives.ReadInt32LittleEndian(b[68..]),
        };
        for (int i = 0; i < 5; ++i)
            score.columns[i] = BinaryPrimitives.ReadInt32LittleEndian(b[(32 + 4 * i)..]);
        return score;
    }
}
