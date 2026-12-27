namespace T6.Content.LuiCod;

/// <summary>The authenticated player branch of CG_SetNextSnap, after commands and
/// client fields have been processed. Inputs refer to the prior snap, not a PS that
/// the receive path has already overwritten.</summary>
internal static class LuiCodSnapshotTransition
{
    internal enum ActionKind { ResetEntity, Respawn, DetachViewmodelMarks, CopyOldTransitionState, MapRestart,
        RestartSnapshotSystems, InitialSnapshot, KillcamBegin, KillcamEnd }
    internal readonly record struct Action(ActionKind Kind, int Entity, int Mode, int SecondaryMode, LuiCodPlayerState PlayerState);
    internal readonly record struct Player(int Client, int PmType, uint OtherFlags, int RespawnCounter);
    internal readonly record struct Context(bool MapRestart, bool DemoPlaying, bool DemoJump,
        bool SpectatorOrDemoSpectator, bool PriorEntityPresent, uint PreviousLerpFlags, uint NextLerpFlags);
    internal readonly record struct Result(bool PlayerTeleported, bool CopyPlayerState,
        int? ResetEntityMode, int? RespawnMode, bool ClearPredictedError,
        bool ClearFlareRatio, bool ClearOldEntityMembership, bool CopyOldTransitionState,
        bool DetachViewmodelMarks);

    internal static Result Evaluate(Player previous, Player next, Context context)
    {
        bool counterChanges = (!context.DemoPlaying || next.RespawnCounter == 14) &&
            next.RespawnCounter != previous.RespawnCounter;
        bool discontinuity = context.MapRestart || counterChanges || previous.Client != next.Client || context.DemoJump;
        if ((next.OtherFlags & 6) == 0)
        {
            if (next.PmType == 5)
                return new(previous.PmType != 5, false, 1, null, false, false, true, false, false);
            if (discontinuity)
                return new(false, true, null, context.MapRestart ? 0 : 1, false, false, false, false, false);
            return default;
        }
        bool spectatorLeaves = context.SpectatorOrDemoSpectator && previous.PmType >= 10 && next.PmType < 10;
        if (discontinuity || spectatorLeaves)
            return new(true, true, 1, ((!context.MapRestart && (next.OtherFlags & 2) != 0) || context.DemoJump) ? 1 : 0,
                false, true, true, previous.Client != next.Client, true);
        if (!context.PriorEntityPresent)
            return new(true, true, 1, null, true, false, false, false, false);
        if (((context.PreviousLerpFlags ^ context.NextLerpFlags) & 2) != 0)
            return new(true, true, 0, null, true, false, false, false, false);
        return default;
    }
}

internal sealed partial class LuiCodCgame
{
    internal int wasInKillCam, killCamEntity = 1023, invalidKillCamEntity = 1023,
        killCamLastEntityNum = 1023, killCamLookAtEntity = 1023;
    internal int killCamEntityType, killCamLerpEndTime, killCamStoppedTime;
    internal bool killCamFirstFrameRan, clearMarks;
    internal System.Numerics.Vector3 killCamLookAt, killCamLastEntityOrg, killCamLastEntityAngles;
    internal bool mapRestart;
    internal bool demoJumpPending;
    internal bool demoSpectator;
    internal float flareRatioLastFrame;
    internal System.Numerics.Vector3 predictedError;
}

internal sealed partial class LuiCodCgameHudState
{
    // CG_TransitionKillcam007d22a0. deltaTime belongs to the admitted archived
    // playerState; pm_type alone is not a killcam transition.
    void ApplyKillcamTransition(LuiCodCgame cg)
    {
        var next = cg.nextSnap!.ps;
        cg.wasInKillCam = cg.inKillCam;
        bool entered = cg.inKillCam == 0 && next.deltaTime != 0;
        if (entered)
        {
            cg.inKillCam = 1;
            cg.killCamFirstFrameRan = false; cg.killCamLerpEndTime = 0;
            cg.killCamEntityType = 0; cg.killCamStoppedTime = 0;
            cg.invalidKillCamEntity = cg.killCamLastEntityNum = 1023;
            cg.killCamLookAt = cg.killCamLastEntityOrg = cg.killCamLastEntityAngles = default;
            cg.clearMarks = true;
            Dispatch(LuiCodSnapshotTransition.ActionKind.KillcamBegin);
        }
        if (cg.inKillCam == 0) return;
        if (next.deltaTime == 0)
        {
            cg.inKillCam = 0;
            Dispatch(LuiCodSnapshotTransition.ActionKind.KillcamEnd);
            return;
        }
        cg.killCamLastEntityNum = 1023;
        if (next.killCamEntity == 1023)
        {
            cg.killCamEntityType = 0; cg.invalidKillCamEntity = 1023;
            cg.killCamEntity = 1023;
        }
        else
        {
            // The client entity camera owner must classify the actual retained
            // entity and evaluate its source trajectory. Never substitute an
            // attacker camera for a projectile/vehicle/scripted killcam.
            int entity = next.killCamEntity == cg.invalidKillCamEntity ? 1023 :
                KillcamEntityUpdate?.Invoke(cg, next.killCamEntity) ??
                throw new T6.Content.Hks.HksTrapException(0x007d22a0,
                    "CG_TransitionKillcam requires its client entity camera owner");
            if (!entered && entity != cg.killCamEntity && entity == next.killCamEntity)
                cg.killCamLerpEndTime = cg.time + 300;
            cg.killCamEntity = entity;
        }
        cg.killCamLookAtEntity = next.killCamTargetEntity;
        void Dispatch(LuiCodSnapshotTransition.ActionKind kind)
        {
            var owned = new LuiCodPlayerState(); owned.CopyFrom(next);
            if (owned.image is { } image) owned.image = image.ToArray();
            TransitionConsumer?.Invoke(new(kind, next.clientNum, 0, 0, owned));
        }
    }

    internal Func<LuiCodCgame, int, int>? KillcamEntityUpdate { get; set; }
    /// <summary>Game-owned reset/respawn/mark consumers. Each callback is dispatched
    /// in source order and receives an immutable copy of the authoritative PS.</summary>
    internal System.Action<LuiCodSnapshotTransition.Action>? TransitionConsumer { get; set; }
    /// <summary>R_InitModifierVolumes at the end of CG_Init / CG_MapRestart.
    /// The consumer reads the actual retained refdef origin at that boundary.</summary>
    internal System.Action<LuiCodCgame>? ModifierVolumesInitialize { get; set; }
    readonly Dictionary<int, uint> priorEntityLerpFlags_ = new();

    static LuiCodSnapshotTransition.Player TransitionPlayer(LuiCodPlayerState ps) =>
        new(ps.clientNum, ps.pm_type, ps.otherFlags, ps.image is { Length: >= 0x248 }
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(ps.image.AsSpan(0x244)) : 0);

    void ApplyPlayerTransition(LuiCodCgame cg, LuiCodSnapshotMessage message)
    {
        var previous = cg.snap!.ps;
        var next = cg.nextSnap!.ps;
        var result = LuiCodSnapshotTransition.Evaluate(TransitionPlayer(previous), TransitionPlayer(next),
            new(cg.mapRestart, engine_.demoPlaying, cg.demoJumpPending,
                cg.clientinfo[cg.clientNum].team == 9 || (engine_.demoPlaying && cg.demoSpectator),
                priorEntityLerpFlags_.ContainsKey(next.clientNum),
                priorEntityLerpFlags_.GetValueOrDefault(next.clientNum), next.eFlags));
        cg.playerTeleported = result.PlayerTeleported;
        if (result.ClearFlareRatio) cg.flareRatioLastFrame = 0;
        if (result.CopyPlayerState) previous.CopyFrom(next);
        void Dispatch(LuiCodSnapshotTransition.ActionKind kind, int mode = 0, int secondary = 0)
        {
            var owned = new LuiCodPlayerState(); owned.CopyFrom(next);
            if (owned.image is { } image) owned.image = image.ToArray();
            TransitionConsumer?.Invoke(new(kind, next.clientNum, mode, secondary, owned));
        }
        if (result.ResetEntityMode is int reset) Dispatch(LuiCodSnapshotTransition.ActionKind.ResetEntity, reset);
        if (result.ClearPredictedError) cg.predictedError = System.Numerics.Vector3.Zero;
        if (result.RespawnMode is int respawn) Dispatch(LuiCodSnapshotTransition.ActionKind.Respawn, respawn);
        if (result.CopyOldTransitionState) Dispatch(LuiCodSnapshotTransition.ActionKind.CopyOldTransitionState);
        if (result.DetachViewmodelMarks) Dispatch(LuiCodSnapshotTransition.ActionKind.DetachViewmodelMarks);
        priorEntityLerpFlags_.Clear();
        foreach (var state in message.entityLerpFlags) priorEntityLerpFlags_.Add(state.Slot, state.Flags);
        // BG_PlayerStateToEntityState copies eFlags before adjusting unrelated
        // pm-type and stance bits. The local entity is reconstructed only here.
        if ((next.otherFlags & 6) != 0) priorEntityLerpFlags_[next.clientNum] = next.eFlags;
        cg.mapRestart = false;
        cg.demoJumpPending = false;
    }
}
