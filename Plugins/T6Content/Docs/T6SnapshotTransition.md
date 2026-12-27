# Client snapshot transition authority

The receive queue now admits every snapshot in arrival order. For each admitted
snapshot the client installs `nextSnap` and its time, executes reliable commands
through that snapshot's sequence, hydrates its client records, evaluates the
player transition, processes its entity events, and invokes the HUD hook. The
host publishes prediction/view after those transitions. An initial inactive
snapshot (`snapFlags & 2`) is discarded. A non-demo server-time reversal raises a
source trap; a non-demo restart flag change establishes an initial snapshot and
emits the distinct restart-system lifecycle action.

The player's teleport decision is the original `CG_SetNextSnap` decision, not a
distance threshold. The previous local entity's membership and lerp flags survive
between admitted snapshots. Movement entity images supply their actual flags;
`BG_PlayerStateToEntityState` reconstructs the local entity only when PS
`otherFlags & 6` is nonzero. That function copies PS eFlags and modifies unrelated
stance/type bits, preserving the teleport bit. The client retains its initialized
local `cg.clientNum` while a followed snapshot's PS client number may change.

Source behavior has important distinctions:

* An ordinary entity-player snapshot does not teleport. Missing prior membership
  resets with `(1, 0)`, while a changed lerp eFlags bit 2 resets with `(0, 0)`.
  Both copy the new PS into the old snap and clear predicted error.
* Restart, respawn-counter/client changes, demo jump, or a spectator transition
  from pm_type >= 10 to < 10 take the discontinuity path: clear flare history,
  copy PS, reset `(1, 0)`, call the source-selected respawn mode, copy old transition
  event state on client switch, then detach viewmodel marks.
* Demo playback ignores respawn-counter changes except a new counter of 14.
* When `otherFlags & 6` is zero, entering pm_type 5 sets teleport and resets `(1, 0)`;
  retained pm_type 5 still resets without setting teleport. An ordinary respawn or
  restart in this branch copies PS and calls Respawn but leaves teleport false.

`LuiCodSnapshotTransition.Action` supplies separate game-owned lifecycle actions
and deeply owns its PS byte image. Consumers must implement the named source
action rather than substitute a blanket weapon/FX reset. The native decision
fixture records these consumers at their boundaries; it does not validate their
implementations. `InitialSnapshot` corresponds to `CG_SetInitialSnapshot`
(source 004996a0). `RestartSnapshotSystems` precedes it and corresponds to the
FX worker wait / KillAll / shutdown / init / clear entity handles in
`CG_ProcessSnapshots` (0049c9f0). `ResetEntity`, `Respawn`, old transition-state
copy, and viewmodel-mark detach correspond to the player branch at client
006493be–006496a4 (server source 0049a8d0).

Reliable `J` and `U` dispatch `MapRestart` with savepersist 0 and 1 respectively
(unchanged client 007d0d68 and 007d0c9d, actual callee 006b01a0). The broader
CG_MapRestart subsystem work belongs to the game lifecycle consumer and remains
an integration requirement. The pending mapRestart authority is consumed only
after the admitted player transition.

`ModifierVolumesInitialize` marks the end-of-CG_Init and end-of-CG_MapRestart
`R_InitModifierVolumes` boundary. It reads the current retained refdef origin,
not a replacement PS origin. Initial snapshot/respawn callbacks do not initialize
exposure. The actual render camera must still bind the retained exposure owner
and update it once for each render invocation using `cg.playerTeleported`.

Evidence:

* `Tests/LaneHOracle/snapshot_transition_client_oracle.py` executes unchanged client
  decision suffixes 006493be/006495bb through 006496a4, original demo/team
  predicates, and original memcpy. Reset/respawn/mark/old-state consumers are
  recorded at their boundary, explicitly outside this numeric fixture. All 18
  cases pass in `build/t6-snapshot-transition-original-tests.log`.
* `SnapshotTransitionChecks` pairs those 18 cases and checks queued transition
  ordering, PS-copy timing, distinct reset modes, J/U savepersist, and callback PS
  ownership. It has not been built/run in this agent's cohort; the root owns builds.
* Live game testing remains closed at the user's request. Neither this decision
  fixture nor the callback contracts establish full respawn/restart/killcam or
  exposure render acceptance.
