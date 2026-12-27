namespace T6.Game;

// ============================================================================
// PM_UpdateVisionAnims (server 008477e0, bg_pmove.obj): the third-person animation events of a shell-shocked or flared
// player, run by PmoveSingle after PM_UpdateScriptedAnim.
//
//   pm_type below 10 only.
//   pm_flags 0x10000 (shell shock) with bg_shellshockParms[ps->shellshockIndex].animation.affect:
//       BG_AnimScriptEvent(pm, ANIM_ET_SHELLSHOCK, isContinue 1, force 0, &pml->holdrand)
//   else ps->visionSetLerpRatio above 0 (a flashbang's flare):
//       BG_AnimScriptEvent(pm, ANIM_ET_FLARED, 1, 0, &pml->holdrand)
//   else, to leave the shell shock animation: BG_AnimScriptEventGetCommand's selection inlined for the shell shock
//       event (the script at animScriptData +0x27934 = scriptEvents[21]; BG_FirstValidItem against the conditions as the
//       last event left them, no condition update; the LCG advances pml->holdrand whenever an item with commands was
//       found); when the chosen command's first animation is the torso animation without its toggle bit (0x400):
//       BG_AnimScriptAnimation(pm, ANIM_MT_IDLE, force 1).
// ============================================================================
internal static class T6VisionAnims
{
    internal const int EventShellshock = 21, EventFlared = 34, MoveTypeIdle = 1;

    internal static void Update(T6Pmove pm, T6Pml pml, Func<int, bool> shellshockAnimationAffect, IT6PlayerAnimScript? scripts)
    {
        T6PlayerState ps = pm.Ps;
        if (ps.PmType >= 10)
            return;
        if ((ps.PmFlags & 0x10000) != 0 && shellshockAnimationAffect(ps.ShellshockIndex))
        {
            scripts?.AnimScriptEvent(pm, EventShellshock, 1, 0, ref pml.Holdrand);
            return;
        }
        if (0.0f < ps.VisionSetLerpRatio)
        {
            scripts?.AnimScriptEvent(pm, EventFlared, 1, 0, ref pml.Holdrand);
            return;
        }
        if (scripts is null)
            return;
        int torsoAnim = (ushort)ps.TorsoAnim;
        if (scripts.EventCommandAnimation(pm, EventShellshock, ref pml.Holdrand) is { } animation && animation == (torsoAnim & 0xfbff))
            scripts.AnimScriptAnimation(pm, MoveTypeIdle, 1);
    }
}
