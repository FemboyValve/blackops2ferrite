# Character input authoring

Use the project-owned wrapper when creating or recreating character assets:

```powershell
python projects/BlackOps2CSharp/Tools/author_character.py --world-import bin/x64/Release/FerriteWorldImport.exe --content-root projects/BlackOps2CSharp/Content
```

For already authored content, including the launch worktree:

```powershell
python projects/BlackOps2CSharp/Tools/author_character.py --configure-only --content-root projects/BlackOps2CSharp/Content
```

The generic character preset uses `Normalize` for `IA_Move`. This project uses
`Clamp` instead: each axis is independently limited to [-1, 1]. Keyboard W+A
and W+D therefore produce forwardmove=127 and rightmove=-127/+127. Retail
`PM_CmdScale_Walk` already divides by the command's vector length; normalizing
the action first produces 89/89 commands and reduces diagonal speed to 89/127
(about 70%) of the intended speed. Partial analog axes must remain partial;
expanding a normalized vector in gameplay would destroy that information.

The wrapper validates the current FAS1/IAA1 envelope and identities before
atomically changing only the aggregation policy. It is idempotent. Regeneration
must go through this wrapper because the generic preset restores Normalize.
No input mapping, player movement arithmetic, or engine behavior changes.

## Prediction force-stance feedback

The client command builder consumes the local predicted player state's
`EV_STANCE_FORCE_STAND/CROUCH/PRONE` events before applying the next frame's
explicit input. Without this feedback, sprinting from prone stands the player
up in `PM_CheckDuck`, but the client keeps sending its old prone preference;
the next `PM_UpdateSprint` cancels sprint and prone returns.

The retail client `CG_EntityEvent` blocks at `0x004ef7e6`, `0x004ef80c` and
`0x004ef832` call `CL_SetStance` at `0x0060f9b0`. The setter updates the
preferred stance unless the direct `+prone` or `+movedown` key is held. The
current character input maps `togglestance` and `+stance`, so it uses the
setter's unblocked path. Adding direct hold mappings requires representing
those held keys and honoring the setter's guard.

Both local simulation and listen-server prediction feed events to the shared
builder. It tracks the four-entry ring's 8-bit sequence, ignores already
consumed events and older snapshot replays, and applies retained events in
order. Explicit input follows the events, preserving intentional crouch,
prone and dive presses. New local spawn/session initialization resets the
input latches and event history; ordinary snapshot replacement does not.

`Tests/ProneSprintInputTests.cs` exercises the production builder, sprint and
duck routines, including continuing/stopping sprint, force crouch/prone,
explicit press priority, held stance/release, replay, wraparound, ring overrun
and same-client session reset. The read-only
`Tests/LaneHOracle/stance_input_oracle.py` verifies the three retail event call
targets and runs the setter's direct-key guard matrix in isolated Unicorn.
Interactive gameplay remains unverified until the user tests it.
