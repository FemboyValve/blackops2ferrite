namespace T6.Game;

// g_snd.envEffects[3] and g_snd.effect: the environment-effect priority slots of setreverb / deactivatereverb and the
// shellshock (SNDL_SetEnvironmentEffects 007ca120 snd_local.cpp 518-552, SNDL_DeactivateEnvironmentEffects 007ca1e0
// snd_local.cpp 12-43, SND_UpdateRoomEffects source_part124.cpp 1303-1342). Slot 0 is the default room (levels 1, active);
// 1 is "snd_enveffectsprio_level", 2 "snd_enveffectsprio_shellshock". Only the current slot's levels move, at the
// per-millisecond rates set when it became current. The current slot's reverbId names the SndRadverb row
// (SD_GetMixParam: 0 means the default row), its drylevel scales every voice's dry level (SND_GetDryLevel) and its
// wetlevel every wet level (SND_GetWetLevel). Ferrite has one listener, so g_snd.activeListenerCount == 1 always holds.
internal sealed class T6SndEnvEffects
{
    internal const int SlotCount = 3;
    internal sealed class Slot
    {
        internal uint ReverbId;
        internal float DryLevel, DryGoal, DryRate, WetLevel, WetGoal, WetRate;
        internal bool Active;
    }

    readonly Slot[] slots = [new(), new(), new()];
    int current;

    internal T6SndEnvEffects() => Reset();

    internal Slot Current => slots[current];
    internal int CurrentPriority => current;
    internal Slot this[int priority] => slots[priority];

    // SNDL_GameReset's env-effect half (snd_local.cpp 240-249): slot 0 the default room at full levels, the others off.
    internal void Reset()
    {
        for (int i = 0; i < SlotCount; ++i) slots[i] = new Slot();
        slots[0] = new Slot
        {
            ReverbId = T6SndDuckSystem.DefaultHash, DryLevel = 1f, DryGoal = 1f, WetLevel = 1f, WetGoal = 1f, Active = true,
        };
        current = 0;
    }

    // ===== SNDL_SetEnvironmentEffects(priority, roomstring, drylevel, wetlevel, fademsec) =====
    internal void Set(int priority, uint room, float dryLevel, float wetLevel, int fadeMs)
    {
        if ((uint)priority >= SlotCount) return;
        var slot = slots[priority];
        var effect = Current;
        slot.DryGoal = dryLevel;
        slot.Active = true;
        if (fadeMs < 1) fadeMs = 1;
        slot.DryLevel = effect.DryLevel;
        slot.DryRate = (dryLevel - effect.DryLevel) / fadeMs;
        slot.WetGoal = wetLevel;
        slot.WetLevel = effect.WetLevel;
        slot.WetRate = (wetLevel - effect.WetLevel) / fadeMs;
        slot.ReverbId = room;
        if (ReferenceEquals(slot, effect)) return;
        // A higher active slot keeps the current effect.
        for (int higher = priority + 1; higher < SlotCount; ++higher)
            if (slots[higher].Active) return;
        current = priority;
    }

    // ===== SNDL_DeactivateEnvironmentEffects(priority, fademsec) =====
    internal void Deactivate(int priority, int fadeMs)
    {
        if ((uint)priority >= SlotCount) return;
        var slot = slots[priority];
        slot.Active = false;
        if (current != priority) return;
        int next = priority - 1;
        while (next >= 0 && !slots[next].Active) --next;
        // Retail would index envEffects[-1] when nothing below is active; slot 0 is active from the reset on.
        if (next < 0) next = 0;
        if (fadeMs < 1) fadeMs = 1;
        var effect = slots[next];
        current = next;
        effect.DryLevel = slot.DryLevel;
        effect.DryRate = (effect.DryGoal - slot.DryLevel) / fadeMs;
        effect.WetLevel = slot.WetLevel;
        effect.WetRate = (effect.WetGoal - slot.WetLevel) / fadeMs;
    }

    // ===== SND_UpdateRoomEffects(frametime ms) =====
    // level += frametime * rate; reaching or passing the goal snaps to it and zeroes the rate.
    internal void Update(float frameMs)
    {
        var e = Current;
        Advance(ref e.DryLevel, e.DryGoal, ref e.DryRate, frameMs);
        Advance(ref e.WetLevel, e.WetGoal, ref e.WetRate, frameMs);
    }

    static void Advance(ref float level, float goal, ref float rate, float frameMs)
    {
        if (rate == 0f) return;
        level += frameMs * rate;
        if ((rate > 0f && level >= goal) || (rate < 0f && level <= goal))
        {
            level = goal;
            rate = 0f;
        }
    }
}
