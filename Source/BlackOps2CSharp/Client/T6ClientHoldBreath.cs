using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ===== HoldBreathUpdate (server 004b9af0, source_part72.cpp 2539) =====
// CG_AddPlayerWeapon calls it for the view weapon (cg_weapons.cpp 318) once the viewmodel is admitted. While the predicted
// player holds breath (weapFlags bit 2): holdBreathFrac lerps to 1 at player_breath_snd_lerp, the first held frame notifies
// the player entity "playerBreathInSound" (when holdBreathDelay has run out), and every later frame past holdBreathInTime
// plays cgMedia.playerHeartBeatSound. On release: "playerBreathGaspSound" past player_breath_hold_time, else
// "playerBreathOutSound" (again gated by holdBreathDelay, which restarts at player_breath_snd_delay). The BREATH duck is
// "cod_hold_breath" while holdBreathFrac is non-zero, else "default". The breath sounds themselves are the CSC's: the
// notifies reach the client script (scr_const.playerBreath*Sound), which plays wpn_sniper_breath*.
internal static class T6ClientHoldBreath
{
    // NotifyPlayer(entity number, scr_const name): CScr_NotifyNum(localClientNum, number, 0, name, 0).
    // PlayHeartBeat(cg.clientNum): CG_PlaySound(localClientNum, clientNum, NULL, 0, false, 1.0, playerHeartBeatSound).
    internal sealed record Effects(Action<int, string> NotifyPlayer, Action<int> PlayHeartBeat, Action<string> SetBreathDuck);

    // The live owners: the client script world's started VM and the playback engine, read at each call.
    internal static Effects Bind(Func<T6ClientScriptWorld?> world, Func<T6ClientAudioEngine?> audio) => new(
        (number, name) =>
        {
            if (world()?.ScriptRuntime is not { Started: true } runtime) return;
            var instance = runtime.Instance;
            GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const![name], 0);
        },
        clientNum => audio()?.PlayLocalSoundHash(clientNum, T6CgMediaSounds.Hash(T6CgMediaSounds.PlayerHeartBeat)),
        name => audio()?.SetDuck(T6SndDuckCategory.Breath, name, 1f));

    internal static void Update(LuiCodCgame cg, T6PlayerState ps, Dvars dvars, Effects effects)
    {
        if (0 < cg.holdBreathDelay)
            cg.holdBreathDelay -= cg.frametime;
        if ((ps.WeapFlags & 4) == 0)
        {
            if (-1 < cg.holdBreathTime)
            {
                cg.holdBreathTime = cg.frametime + cg.holdBreathTime;
                float holdTime = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("player_breath_hold_time"u8));
                // (int)(player_breath_hold_time * DCONSTsnd_isbig_distance 1000.0f), CVTTSS2SI.
                if (Truncate(holdTime * 1000f) < cg.holdBreathTime)
                    effects.NotifyPlayer(ps.ClientNum, "playerBreathGaspSound");
                else if (cg.holdBreathDelay < 1)
                {
                    effects.NotifyPlayer(ps.ClientNum, "playerBreathOutSound");
                    cg.holdBreathDelay = Truncate((double)Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("player_breath_snd_delay"u8)) * 1000.0);
                }
            }
            cg.holdBreathTime = -1;
            cg.holdBreathInTime = 0;
            cg.holdBreathFrac = 0f;
        }
        else
        {
            float lerp = Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("player_breath_snd_lerp"u8));
            float frac = cg.holdBreathFrac;
            float remaining = 1f - frac;
            float step = (float)cg.frametime * 0.001f * remaining * lerp;   // delta_min
            remaining = MathF.Abs(remaining);
            float next = 1f;
            if (0.001f < remaining && MathF.Abs(step) <= remaining)
                next = step + frac;
            cg.holdBreathFrac = next;
            if (cg.holdBreathTime < 0)
            {
                cg.holdBreathTime = 0;
                if (cg.holdBreathDelay < 1)
                {
                    effects.NotifyPlayer(ps.ClientNum, "playerBreathInSound");
                    cg.holdBreathInTime = 1000;
                    int soundDelay = Truncate((double)Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("player_breath_snd_delay"u8)) * 1000.0);
                    cg.holdBreathTime += cg.frametime;
                    cg.holdBreathDelay = soundDelay;
                }
                else
                {
                    cg.holdBreathTime += cg.frametime;
                    cg.holdBreathInTime = 0;
                }
            }
            else
            {
                // CG_PlaySound(localClientNum, cg.clientNum, NULL, 0, false, 1.0, cgMedia.playerHeartBeatSound).
                if (cg.holdBreathInTime < cg.holdBreathTime)
                    effects.PlayHeartBeat(cg.clientNum);
                cg.holdBreathTime += cg.frametime;
            }
        }
        effects.SetBreathDuck(cg.holdBreathFrac != 0f ? "cod_hold_breath" : "default");
    }

    // CVTTSS2SI / CVTTSD2SI: the integer indefinite (int.MinValue) for NaN and out-of-range values.
    static int Truncate(double value) =>
        !double.IsFinite(value) || value <= int.MinValue - 1.0 || value >= 2147483648.0 ? int.MinValue : (int)value;
}
