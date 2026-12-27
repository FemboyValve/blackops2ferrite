using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ===== SndDuck (ghidra_types.h 54539; L.SndDuck, 76 bytes), the bank-owned duck rows (SndBank.ducks / duckCount) =====
// attenuation / filter are the 32-float arrays Load_SndDuck (00514c30) streams (0x80 bytes each), indexed by an alias's
// duckGroup. Captured as owned copies; Bank / Incarnation name the bank they came from (SND_BankUnload stops its ducks).
internal sealed record T6SndDuck(string Name, uint Id, float FadeIn, float FadeOut, float StartDelay, float Distance,
    float Length, uint FadeInCurve, uint FadeOutCurve, float[]? Attenuation, float[]? Filter, int UpdateWhilePaused)
{
    internal long Incarnation { get; init; } = -1;

    internal static T6SndDuck Capture(XMemory memory, uint p, long incarnation)
    {
        var raw = memory.Span(p, 32);
        int end = raw.IndexOf((byte)0);
        string name = System.Text.Encoding.Latin1.GetString(end < 0 ? raw : raw[..end]);
        float[]? Table(uint pointer)
        {
            if (pointer == 0) return null;
            var bytes = memory.Span(pointer, T6SndDuckSystem.GroupCapacity * 4);
            var table = new float[T6SndDuckSystem.GroupCapacity];
            for (int i = 0; i < table.Length; ++i) table[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(i * 4, 4));
            return table;
        }
        return new(name, memory.U32(p + L.SndDuck.id), memory.F32(p + L.SndDuck.fadeIn), memory.F32(p + L.SndDuck.fadeOut),
            memory.F32(p + L.SndDuck.startDelay), memory.F32(p + L.SndDuck.distance), memory.F32(p + L.SndDuck.length),
            memory.U32(p + L.SndDuck.fadeInCurve), memory.U32(p + L.SndDuck.fadeOutCurve),
            Table(memory.U32(p + L.SndDuck.attenuation)), Table(memory.U32(p + L.SndDuck.filter)),
            memory.I32(p + L.SndDuck.updateWhilePaused)) { Incarnation = incarnation };
    }
}

// SndDuckCategoryType (ghidra_types.h 12893).
internal enum T6SndDuckCategory
{
    Alias = 0, Ambient = 1, Script = 2, Shellshock = 3, Breath = 4, Ads = 5, Menu = 6, Enemies = 7, Health = 8,
    Debug = 9, LevelFade = 10, Movie = 11,
}

// ===== SndFader (value, goal, rate) and SND_FaderUpdate (server 007bf220, snd.cpp 611) =====
// value moves toward goal by rate * dt; a rate <= 0 (the -rate >= 0 sign-xor test) snaps it to the goal.
internal struct T6SndFader
{
    internal float Value, Goal, Rate;
    internal T6SndFader(float value, float goal, float rate) { Value = value; Goal = goal; Rate = rate; }

    internal void Update(float dt)
    {
        float difference = Goal - Value;
        float sign = 0f <= difference ? 1f : -1f;   // DCONSTcg_hudSplitscreenCompassScale 1.0 / DCONSTr_polygonOffsetScale -1.0
        float magnitude = MathF.Abs(difference);
        float step = Rate * dt;
        if (magnitude - step < 0f) step = magnitude;
        float value = step * sign + Value;
        if (0f <= -Rate) value = Goal;
        Value = value;
    }

    // SND_FaderSetGoal (007bf1e0) and the inlined copies in SNDL_SetPlaybackAttenuation / SNDL_SetPlaybackPitch:
    // goal = g; with |rate| <= 0 (0 <= -|rate|) the value snaps to g.
    internal void SetGoal(float goal)
    {
        Goal = goal;
        if (0f <= -MathF.Abs(Rate)) Value = goal;
    }
}

// ===== The g_snd duck state (SndLocal.duckActive[128], duckCategoryIndex[12], the ten 32-float duck arrays) =====
// Ported functions (addresses of the recovered server build unless marked t6mp): SND_DuckInit (t6mp 0044c4a0),
// SND_DuckReset (007c44e0), SND_DuckFindFree (007c4560),
// SND_DuckRateLimit (007c4590), SND_DuckScaleMin (007c4640), SND_SetDuckByCategory (007c4710), SND_DuckStartAlias
// (007c4830), SND_StopDuck (007c48b0), SND_DuckUpdate (007c4920) and the duck half of SND_UpdateVoiceDuck (007c3530)
// and SND_ResetVoiceInfo (007bf690). Times are g_snd.time milliseconds; the caller owns the clock and the listener.
internal sealed class T6SndDuckSystem
{
    internal const int ActiveCount = 128, CategoryCount = 12, GroupCapacity = 32;
    internal const uint NoIndex = 0xffffffff;
    // __real_37803e84 (1.52879e-05): every duck epsilon test.
    internal static readonly float Epsilon = BitConverter.UInt32BitsToSingle(0x37803e84);
    const float DeltaMin = 0.001f;            // delta_min (00ea2ac8)
    const float RateScale = 10f;              // con_outputBarSize (00ad1924) = 10.0
    const float RateCeiling = 0.1f;           // MINIMUM_Z_NEAR_DEPTHHACK (00ab63ac) = 0.1
    const float SecondsToMs = -1000f;         // __real_c47a0000
    const float VoiceFadeOutToMs = 1000f;     // DCONSTsnd_isbig_distance = 1000.0

    // SndVoice.duck / SndVoice.activeDuck of one playing voice.
    internal sealed class VoiceLink
    {
        internal T6SndDuck? Duck;
        internal Active? ActiveDuck;
    }

    // SndDuckActive (ghidra_types.h 54555, 0x40 bytes).
    internal sealed class Active
    {
        internal readonly int Index;
        internal Active(int index) => Index = index;
        internal int InUse;
        internal T6SndDuckCategory Category;
        internal int StartTime, EndTime, PingTime;
        internal Vector3 Position;
        internal uint Id;
        internal T6SndDuck? Duck;
        internal float Amount, Effect;
        internal VoiceLink? Voice;

        internal void Clear()
        {
            InUse = 0; Category = 0; StartTime = EndTime = PingTime = 0; Position = Vector3.Zero; Id = 0;
            Duck = null; Amount = Effect = 0; Voice = null;
        }
    }

    readonly Active[] active = new Active[ActiveCount];
    readonly uint[] categoryIndex = new uint[CategoryCount];
    readonly float[] attenuationValue = new float[GroupCapacity], attenuationValueLinear = new float[GroupCapacity],
        filterValue = new float[GroupCapacity], attenuationTarget = new float[GroupCapacity],
        filterTarget = new float[GroupCapacity];
    readonly Action<string>? log;

    // g_snd.defaultHash = SND_HashName("default").
    internal static readonly uint DefaultHash = T6SndEmitterCommands.HashName("default"u8);

    internal T6SndDuckSystem(Action<string>? log = null)
    {
        this.log = log;
        for (int i = 0; i < ActiveCount; ++i) active[i] = new Active(i);
        Init();
    }

    internal IReadOnlyList<Active> Slots => active;
    internal uint CategoryIndex(T6SndDuckCategory category) => categoryIndex[(int)category];
    internal float AttenuationValue(int group) => attenuationValue[group];
    // g_snd.duckAttenuationValueLinear[alias.duckGroup], the SND_GetBaseLevel duck factor.
    internal float AttenuationLinear(int group) => attenuationValueLinear[group];
    // g_snd.duckFilterValue[alias.duckGroup], the SND_GetLpfLevel duck input.
    internal float FilterValue(int group) => filterValue[group];

    // ===== SND_DuckInit (t6mp 0044c4a0, snd_init_client.cpp 387) =====
    internal void Init()
    {
        foreach (var duck in active) duck.InUse = 0;
        Array.Fill(categoryIndex, NoIndex);
        Array.Fill(attenuationTarget, 1f);
        Array.Fill(attenuationValue, 1f);
        Array.Fill(attenuationValueLinear, 1f);
        Array.Fill(filterTarget, 1f);
        Array.Fill(filterValue, 1f);
    }

    // ===== SND_DuckReset (007c44e0, snd.cpp 161) =====
    // Only in-use ducks of category ALIAS (SndDuckActive.category == 0) are released here: their duckCategoryIndex entry is
    // cleared, the owning voice's duck / activeDuck are cleared, and the record is zeroed.
    internal void Reset()
    {
        foreach (var duck in active)
        {
            if (duck.InUse == 0 || duck.Category != T6SndDuckCategory.Alias) continue;
            for (int c = 0; c < CategoryCount; ++c)
            {
                if (categoryIndex[c] == (uint)duck.Index) { categoryIndex[c] = NoIndex; break; }
            }
            if (duck.Voice is { } voice && ReferenceEquals(voice.ActiveDuck, duck))
            {
                voice.ActiveDuck = null;
                voice.Duck = null;
            }
            duck.Clear();
        }
    }

    // ===== SND_DuckFindFree (007c4560, source_part123.cpp 2888) =====
    Active? FindFree()
    {
        foreach (var duck in active)
            if (duck.InUse == 0) return duck;
        return null;
    }

    // ===== SND_SetDuckByCategory (007c4710, snd.cpp 1520) =====
    internal void SetDuckByCategory(T6SndDuckCategory category, uint duckId, T6SndDuck duck, float amount, int time)
    {
        if (Epsilon < duck.Distance)
        {
            log?.Invoke($"SOUND: Sound duck cannot have a distance if it is not associtated with an alias: {duck.Name}");
            return;
        }
        uint index = categoryIndex[(int)category];
        if (index == NoIndex)
        {
            if (duckId == DefaultHash) return;
        }
        else
        {
            var current = active[index];
            if (current.Id == duckId && Epsilon < amount)
            {
                current.Amount = amount;
                return;
            }
            // The NEW duck's length decides: an untimed one ends the category's current duck (endTime = now).
            if (duck.Length <= Epsilon && Epsilon != duck.Length)
            {
                current.EndTime = time;
                categoryIndex[(int)category] = NoIndex;
            }
        }
        if (duckId == DefaultHash || !(Epsilon <= amount)) return;
        var slot = FindFree();
        if (slot == null)
        {
            log?.Invoke("SOUND: no free sound ducks.");
            return;
        }
        slot.InUse = 1;
        slot.StartTime = time;
        slot.EndTime = 0;
        slot.Position = Vector3.Zero;
        slot.Id = duck.Id;
        slot.Duck = duck;
        slot.Category = category;
        slot.Amount = amount;
        if (Epsilon <= duck.Length)
        {
            // endTime = startTime - (int)(length * -1000.0): a timed duck fades out length seconds after it starts.
            slot.EndTime = slot.StartTime - (int)(duck.Length * SecondsToMs);
            return;
        }
        categoryIndex[(int)category] = (uint)slot.Index;
    }

    // ===== SND_DuckStartAlias (007c4830, snd.cpp 294) =====
    internal Active? StartAlias(T6SndDuck duck, int time)
    {
        var slot = FindFree();
        if (slot == null)
        {
            log?.Invoke("no free ducks");
            return null;
        }
        slot.InUse = 1;
        slot.StartTime = time;
        slot.EndTime = 0;
        slot.Amount = 1f;
        slot.Id = duck.Id;
        slot.Duck = duck;
        slot.Category = T6SndDuckCategory.Alias;
        slot.Position = Vector3.Zero;
        return slot;
    }

    // ===== SND_StopDuck (007c48b0, snd.cpp 2120) =====
    internal void Stop(Active duck)
    {
        for (int c = 0; c < CategoryCount; ++c)
        {
            if (categoryIndex[c] == (uint)duck.Index) { categoryIndex[c] = NoIndex; break; }
        }
        if (duck.Voice is { } voice && ReferenceEquals(voice.ActiveDuck, duck))
        {
            voice.ActiveDuck = null;
            voice.Duck = null;
        }
        duck.Clear();
    }

    // SND_BankUnload's duck pass (snd_bank.cpp 1710-1719): every in-use duck whose SndDuck row belongs to the bank stops.
    internal void StopBankDucks(Func<long, bool> bankRetired)
    {
        foreach (var duck in active)
            if (duck.InUse != 0 && duck.Duck is { } row && bankRetired(row.Incarnation)) Stop(duck);
    }

    // ===== SND_UpdateVoiceDuck (007c3530, source_part124.cpp 1349) =====
    // voiceLoaded is voice->startDelay == 0 && loadingState == SFLS_LOADED; is3D is alias flags0 bit 1; looping is flags0
    // bit 0; totalMsec is SndVoice.totalMsec. Returns false when the voice's duck was rejected (a distance duck on a 2D
    // alias), after the error print.
    internal void UpdateVoice(VoiceLink voice, bool voiceLoaded, bool is3D, bool looping, int totalMsec,
        Vector3 position, string aliasName, int time)
    {
        var duck = voice.Duck;
        if (duck != null && voice.ActiveDuck == null && voiceLoaded)
        {
            if (duck.Distance <= Epsilon || is3D)
            {
                var started = StartAlias(duck, time);
                voice.ActiveDuck = started;
                if (started == null)
                {
                    voice.Duck = null;
                    return;
                }
                started.Voice = voice;
                float length = duck.Length;
                if (length <= Epsilon)
                {
                    if (!looping)
                        started.EndTime = totalMsec - (int)(started.Duck!.FadeOut * VoiceFadeOutToMs) + time;
                }
                else
                {
                    started.EndTime = time - (int)(length * SecondsToMs);
                }
            }
            else
            {
                log?.Invoke($"SOUND: cannot use a duck with distance ({duck.Name}) on a 2d sound ({aliasName})");
                voice.Duck = null;
            }
        }
        if (voice.ActiveDuck is { } activeDuck && is3D)
            activeDuck.Position = position;
    }

    // SND_ResetVoiceInfo (007bf690, snd.cpp 1488-1496): a stopping voice ends its duck at once when it is paused or the
    // duck's effect is below epsilon, else starts the duck's fade-out now (endTime = g_snd.time).
    internal void ReleaseVoice(VoiceLink voice, bool paused, int time)
    {
        if (voice.ActiveDuck is not { } duck) return;
        if (paused || (duck.Effect <= Epsilon && Epsilon != duck.Effect)) Stop(duck);
        else duck.EndTime = time;
    }

    // ===== SND_DuckUpdate (007c4920, snd.cpp 329; checked against the retail disassembly 007c4920..007c4e9c) =====
    // dt is SND_Update's (frametime ms * delta_min) seconds. nearestListenerDistanceSq is
    // SND_GetListenerIndexNearestToOrigin's minimum squared distance (FLT_MAX without an active listener).
    // duckGroupCount is g_snd.global_constants->duckGroupCount.
    internal void Update(float dt, int time, bool paused, int activeListenerCount, uint duckGroupCount,
        Func<Vector3, float> nearestListenerDistanceSq)
    {
        for (int i = 0; i < ActiveCount; ++i)
        {
            var slot = active[i];
            if (slot.InUse == 0) continue;
            var duck = slot.Duck!;
            if (paused && duck.UpdateWhilePaused == 0) continue;
            float elapsed = (float)(time - slot.StartTime) * DeltaMin - duck.StartDelay;
            float envelope;
            float released;
            if (slot.EndTime == 0 || !((released = (float)(time - slot.EndTime) * DeltaMin) > 0f))
            {
                // Attack / sustain: 0 before the start delay, elapsed / fadeIn while fading in, then 1.
                if (0f > elapsed) envelope = 0f;
                else if (duck.FadeIn > elapsed) envelope = elapsed / duck.FadeIn;
                else envelope = 1f;
            }
            else
            {
                if (0f > elapsed || released > duck.FadeOut)
                {
                    if (categoryIndex[(int)slot.Category] == (uint)i) categoryIndex[(int)slot.Category] = NoIndex;
                    Stop(slot);
                    continue;
                }
                if (duck.FadeIn > elapsed)
                {
                    // Released during the fade-in: the release starts from the reached attack level.
                    envelope = 1f - ((1f - elapsed / duck.FadeIn) * duck.FadeOut + released) / duck.FadeOut;
                    if (0f <= -envelope) envelope = 0f;
                }
                else
                {
                    envelope = 1f - released / duck.FadeOut;
                }
            }
            float scale = 1f;
            if (duck.Distance > Epsilon)
            {
                float distanceSq = nearestListenerDistanceSq(slot.Position);
                float limitSq = duck.Distance * duck.Distance;
                // x87: sqrt(distanceSq) / distance, 1 - that, stored as float (007c4abc..007c4add).
                scale = limitSq > distanceSq ? (float)(1.0 - Math.Sqrt(distanceSq) / duck.Distance) : 0f;
            }
            if (envelope - scale >= 0f) envelope = scale;
            slot.Effect = slot.Amount * envelope;
        }

        // The group count rounded up to a multiple of four (the SSE lanes).
        int groups = (int)(duckGroupCount + ((4 - (duckGroupCount & 3)) & 3));
        groups = Math.Min(groups, GroupCapacity);
        for (int g = 0; g < groups; ++g) { attenuationTarget[g] = 1f; filterTarget[g] = 1f; }
        // Retail walks the first `groups` duckActive records here, not all 128 (007c4c46: ebx = esi, the rounded count).
        for (int i = 0; i < groups; ++i)
        {
            var slot = active[i];
            if (slot.InUse == 0) continue;
            ScaleMin(groups, slot.Effect, slot.Duck!.Attenuation, attenuationTarget);
            ScaleMin(groups, slot.Effect, slot.Duck.Filter, filterTarget);
        }
        float rate = dt * RateScale;
        if (0f <= dt * RateScale - RateCeiling) rate = RateCeiling;
        RateLimit(groups, rate, attenuationTarget, attenuationValue);
        RateLimit(groups, rate, filterTarget, filterValue);
        for (int g = 0; g < groups; ++g)
        {
            float v = attenuationValue[g];
            attenuationValueLinear[g] = v * (v * v);
        }
        if (activeListenerCount > 1)
        {
            Array.Fill(attenuationValue, 1f);
            Array.Fill(filterValue, 1f);
        }
    }

    // ===== SND_DuckScaleMin (007c4640) =====
    // target[i] = min(target[i], 1 - (1 - scale[i]) * effect). PORT-DIVERGENCE: a duck row without its attenuation / filter
    // array (a null zone pointer; Load_SndDuck streams one only when the pointer is set) would be a null read in retail; it
    // is taken as all ones, a row that ducks nothing.
    internal static void ScaleMin(int count, float effect, float[]? scale, float[] target)
    {
        for (int i = 0; i < count; ++i)
        {
            float s = scale is null || i >= scale.Length ? 1f : scale[i];
            float temp = 1f - (1f - s) * effect;
            // MINPS(minSrc, temp): the second operand is returned when either is NaN.
            target[i] = target[i] < temp ? target[i] : temp;
        }
    }

    // ===== SND_DuckRateLimit (007c4590, source_part124.cpp 12) =====
    // value += max(min(target - value, rate), -rate).
    internal static void RateLimit(int count, float rate, float[] target, float[] value)
    {
        for (int i = 0; i < count; ++i)
        {
            float delta = target[i] - value[i];
            delta = delta < rate ? delta : rate;      // MINPS(delta, rate)
            delta = delta > -rate ? delta : -rate;    // MAXPS(delta, negrate)
            value[i] = delta + value[i];
        }
    }

    // ===== SND_GetLpfLevel (007c33d0, snd.cpp 861) =====
    // The voice low-pass level: the duck term (0 down to -35 as duckFilterValue goes 1 -> 0), min'd with the 3D occlusion
    // and distance terms. losOcclusion is SndVoice.losOcclusion.value, baseDistance SndVoice.baseDistance.
    internal static float LpfLevel(uint flags0, uint futzPatch, byte occlusionLevel, float duckFilter,
        float losOcclusion, float baseDistance)
    {
        float duck = duckFilter * 0f - (1f - duckFilter) * 35f;
        if ((flags0 >> 1 & 1) == 0 || futzPatch != 0) return duck;
        float lpf = occlusionLevel * BitConverter.UInt32BitsToSingle(0x3b808081) * -35f * losOcclusion + (1f - losOcclusion) * 0f;
        if ((flags0 >> 2 & 1) != 0)
        {
            float far = baseDistance - 800f;
            float d = far;
            if (0f <= far - 2200f) d = 2200f;
            if (0f <= -far) d = 0f;
            d *= BitConverter.UInt32BitsToSingle(0x39ee500f);   // 1 / 2200
            float distance = (1f - d) * 0f - d * 30f;
            if (!(0f <= distance - lpf)) lpf = distance;
        }
        if ((flags0 >> 4 & 1) != 0 && losOcclusion < 1f)
        {
            float d = baseDistance;
            if (0f <= baseDistance - 1000f) d = 1000f;
            if (0f <= -baseDistance) d = 0f;
            d *= 0.001f;
            lpf = lpf * d + (1f - d) * 0f;
        }
        return 0f <= duck - lpf ? lpf : duck;
    }
}
