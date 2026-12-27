using System.Numerics;
using T6.Game;

// The retail duck system (T6SndDuck.cs): SND_SetDuckByCategory / SND_DuckUpdate / SND_DuckStartAlias /
// SND_UpdateVoiceDuck / SND_StopDuck / SND_DuckReset, the faders and SND_GetLpfLevel's duck term.
static class SndDuckTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception($"SndDuckTests: {label}");
        }
        static bool Near(float a, float b, float tolerance = 1e-6f) => MathF.Abs(a - b) <= tolerance;
        static float[] Table(int group, float value)
        {
            var table = new float[32];
            Array.Fill(table, 1f);
            table[group] = value;
            return table;
        }
        static T6SndDuck Duck(string name, float fadeIn, float fadeOut, float distance = 0, float length = 0,
            float startDelay = 0, float[]? attenuation = null, float[]? filter = null) =>
            new(name, T6SndEmitterCommands.HashName(System.Text.Encoding.Latin1.GetBytes(name)), fadeIn, fadeOut, startDelay,
                distance, length, 0, 0, attenuation ?? Table(3, 0.2f), filter ?? Table(3, 0.4f), 0);
        static float FarAway(Vector3 _) => float.MaxValue;
        var defaultDuck = new T6SndDuck("default", T6SndDuckSystem.DefaultHash, 0, 0, 0, 0, 0, 0, 0, Table(0, 1f), Table(0, 1f), 0);

        // SND_DuckInit: all values 1, no category ducks.
        var ducks = new T6SndDuckSystem();
        Check("init attenuation 1", ducks.AttenuationLinear(3) == 1f && ducks.FilterValue(3) == 1f);
        Check("init no category", ducks.CategoryIndex(T6SndDuckCategory.Script) == T6SndDuckSystem.NoIndex);

        // Untimed category duck: fade-in envelope, the 0.1 per-frame rate limit and the cubic linear value.
        var ads = Duck("cod_ads", fadeIn: 0.5f, fadeOut: 1f);
        ducks.SetDuckByCategory(T6SndDuckCategory.Script, ads.Id, ads, 1f, 1000);
        Check("category duck takes slot 0", ducks.CategoryIndex(T6SndDuckCategory.Script) == 0 && ducks.Slots[0].InUse == 1);
        ducks.Update(0.016f, 1250, false, 1, 32, FarAway);
        Check("half way through the fade-in -> effect 0.5", Near(ducks.Slots[0].Effect, 0.5f));
        // target = 1 - (1 - 0.2) * 0.5 = 0.6, rate min(0.016 * 10, 0.1) = 0.1 -> value 0.9.
        Check("attenuation value rate-limited to 0.9", Near(ducks.AttenuationValue(3), 0.9f));
        Check("linear = value^3", Near(ducks.AttenuationLinear(3), 0.9f * (0.9f * 0.9f)));
        Check("filter value rate-limited to 0.9", Near(ducks.FilterValue(3), 0.9f));
        Check("other groups untouched", ducks.AttenuationLinear(2) == 1f && ducks.FilterValue(2) == 1f);
        // A small dt limits the step to dt * 10.
        ducks.Update(0.005f, 1300, false, 1, 32, FarAway);
        Check("step dt * con_outputBarSize", Near(ducks.AttenuationValue(3), 0.9f - 0.05f));
        for (int i = 0; i < 20; ++i) ducks.Update(0.016f, 1600 + i * 16, false, 1, 32, FarAway);
        Check("sustain converges to the row value", Near(ducks.AttenuationValue(3), 0.2f, 1e-5f) &&
            Near(ducks.FilterValue(3), 0.4f, 1e-5f));
        Check("sustain linear 0.2^3", Near(ducks.AttenuationLinear(3), 0.008f, 1e-5f));

        // Same id, positive amount: only the amount changes.
        ducks.SetDuckByCategory(T6SndDuckCategory.Script, ads.Id, ads, 0.5f, 2000);
        Check("same id updates the amount", ducks.Slots[0].Amount == 0.5f && ducks.Slots[1].InUse == 0);
        ducks.SetDuckByCategory(T6SndDuckCategory.Script, ads.Id, ads, 1f, 2000);

        // Back to "default": the untimed default ends the category duck (endTime = now) and starts nothing.
        ducks.SetDuckByCategory(T6SndDuckCategory.Script, T6SndDuckSystem.DefaultHash, defaultDuck, 1f, 3000);
        Check("default releases the category", ducks.CategoryIndex(T6SndDuckCategory.Script) == T6SndDuckSystem.NoIndex &&
            ducks.Slots[0].EndTime == 3000 && ducks.Slots[1].InUse == 0);
        ducks.Update(0.016f, 3500, false, 1, 32, FarAway);
        Check("release half way -> effect 0.5", Near(ducks.Slots[0].Effect, 0.5f));
        ducks.Update(0.016f, 4100, false, 1, 32, FarAway);
        Check("past fadeOut the duck stops", ducks.Slots[0].InUse == 0 && ducks.Slots[0].Duck is null);

        // Released during the fade-in: the release starts from the reached attack level.
        var slow = Duck("slow", fadeIn: 1f, fadeOut: 1f);
        ducks.SetDuckByCategory(T6SndDuckCategory.Ambient, slow.Id, slow, 1f, 0);
        ducks.Slots[0].EndTime = 500;
        ducks.Update(0.016f, 750, false, 1, 32, FarAway);
        // 1 - ((1 - 0.75) * 1 + 0.25) / 1 = 0.5
        Check("release during the fade-in", Near(ducks.Slots[0].Effect, 0.5f));
        ducks.Update(0.016f, 1000, false, 1, 32, FarAway);
        // elapsed 1.0 = fadeIn: the release term alone, 1 - 0.5 / 1.
        Check("past the fade-in the release is 1 - released / fadeOut", Near(ducks.Slots[0].Effect, 0.5f));
        ducks.Slots[0].EndTime = 900;
        ducks.Update(0.016f, 950, false, 1, 32, FarAway);
        // elapsed 0.95 < fadeIn: 1 - ((1 - 0.95) + 0.05) / 1 = 0.9.
        Check("release during the fade-in from 0.95", Near(ducks.Slots[0].Effect, 0.9f, 1e-5f));
        ducks.Stop(ducks.Slots[0]);

        // Start delay: nothing before it.
        var delayed = Duck("delayed", fadeIn: 0f, fadeOut: 1f, startDelay: 0.5f);
        ducks.SetDuckByCategory(T6SndDuckCategory.Health, delayed.Id, delayed, 1f, 0);
        ducks.Update(0.016f, 400, false, 1, 32, FarAway);
        Check("start delay holds the effect at 0", ducks.Slots[0].Effect == 0f);
        ducks.Update(0.016f, 600, false, 1, 32, FarAway);
        Check("after the start delay with no fade-in -> 1", ducks.Slots[0].Effect == 1f);
        ducks.Stop(ducks.Slots[0]);
        Check("stop clears the category index", ducks.CategoryIndex(T6SndDuckCategory.Health) == T6SndDuckSystem.NoIndex);

        // Timed duck: endTime = start + length * 1000, no category index.
        var timed = Duck("timed", fadeIn: 0f, fadeOut: 0.5f, length: 2f);
        ducks.SetDuckByCategory(T6SndDuckCategory.Menu, timed.Id, timed, 1f, 100);
        Check("timed duck end time", ducks.Slots[0].EndTime == 2100 &&
            ducks.CategoryIndex(T6SndDuckCategory.Menu) == T6SndDuckSystem.NoIndex);
        ducks.Stop(ducks.Slots[0]);

        // A distance duck is rejected for a category and accepted for a 3D alias voice.
        var near = Duck("near", fadeIn: 0f, fadeOut: 1f, distance: 100f);
        ducks.SetDuckByCategory(T6SndDuckCategory.Script, near.Id, near, 1f, 0);
        Check("category rejects a distance duck", ducks.Slots[0].InUse == 0);
        var link2d = new T6SndDuckSystem.VoiceLink { Duck = near };
        ducks.UpdateVoice(link2d, true, is3D: false, looping: true, 0, Vector3.Zero, "alias2d", 0);
        Check("2D voice drops a distance duck", link2d.Duck is null && link2d.ActiveDuck is null);
        var link3d = new T6SndDuckSystem.VoiceLink { Duck = near };
        ducks.UpdateVoice(link3d, true, is3D: true, looping: true, 0, new Vector3(30, 0, 0), "alias3d", 0);
        Check("3D voice starts an alias duck", link3d.ActiveDuck is { InUse: 1, Category: T6SndDuckCategory.Alias, EndTime: 0 } &&
            ReferenceEquals(link3d.ActiveDuck.Voice, link3d) && link3d.ActiveDuck.Position == new Vector3(30, 0, 0));
        ducks.Update(0.016f, 10, false, 1, 32, origin => Vector3.DistanceSquared(Vector3.Zero, origin));
        Check("distance scale 1 - 30 / 100", Near(link3d.ActiveDuck!.Effect, 0.7f));
        ducks.Update(0.016f, 20, false, 1, 32, origin => Vector3.DistanceSquared(new Vector3(500, 0, 0), origin));
        Check("outside the duck distance -> 0", link3d.ActiveDuck!.Effect == 0f);
        // Stopping the voice with a below-epsilon effect ends the duck at once and unlinks it.
        var released = link3d.ActiveDuck!;
        ducks.ReleaseVoice(link3d, paused: false, 30);
        Check("release with zero effect stops", released.InUse == 0 && link3d.ActiveDuck is null && link3d.Duck is null);

        // A one-shot alias duck ends fadeOut before the voice does.
        var shot = Duck("shot", fadeIn: 0f, fadeOut: 0.25f);
        var oneShot = new T6SndDuckSystem.VoiceLink { Duck = shot };
        ducks.UpdateVoice(oneShot, true, is3D: false, looping: false, totalMsec: 1000, Vector3.Zero, "shot", 5000);
        Check("one-shot duck endTime = totalMsec - fadeOut * 1000 + time", oneShot.ActiveDuck!.EndTime == 5750);
        ducks.Update(0.016f, 5100, false, 1, 32, FarAway);
        var activeShot = oneShot.ActiveDuck!;
        ducks.ReleaseVoice(oneShot, paused: false, 5200);
        Check("release with an effect fades out from now", activeShot.InUse == 1 && activeShot.EndTime == 5200);

        // SND_DuckReset releases only alias ducks.
        ducks.SetDuckByCategory(T6SndDuckCategory.Ads, ads.Id, ads, 1f, 6000);
        ducks.Reset();
        Check("reset clears alias ducks", activeShot.InUse == 0 && oneShot.ActiveDuck is null);
        Check("reset keeps category ducks", ducks.CategoryIndex(T6SndDuckCategory.Ads) != T6SndDuckSystem.NoIndex);

        // Retail scans only the first roundup4(duckGroupCount) duckActive records for the targets (007c4c46).
        var scan = new T6SndDuckSystem();
        var filler = Duck("filler", fadeIn: 0f, fadeOut: 1f, attenuation: Table(1, 1f), filter: Table(1, 1f));
        for (int i = 0; i < 5; ++i) scan.StartAlias(filler, 0);
        var late = Duck("late", fadeIn: 0f, fadeOut: 1f, attenuation: Table(1, 0f));
        scan.StartAlias(late, 0);   // slot 5
        scan.Update(0.016f, 10, false, 1, 2, FarAway);
        Check("slot past the rounded group count is not scanned", scan.AttenuationValue(1) == 1f);
        scan.Update(0.016f, 20, false, 1, 8, FarAway);
        Check("slot inside the rounded group count is scanned", Near(scan.AttenuationValue(1), 0.9f));

        // Split screen: the values are reset to 1 after the linear values are taken.
        scan.Update(0.016f, 30, false, 2, 8, FarAway);
        Check("two listeners reset the values", scan.AttenuationValue(1) == 1f && scan.FilterValue(1) == 1f &&
            Near(scan.AttenuationLinear(1), 0.8f * (0.8f * 0.8f)));

        // SND_FaderUpdate / SND_FaderSetGoal.
        var fader = new T6SndFader(1f, 0f, 2f);
        fader.Update(0.25f);
        Check("fader steps rate * dt", Near(fader.Value, 0.5f));
        fader.Update(1f);
        Check("fader stops at the goal", fader.Value == 0f);
        var snap = new T6SndFader(0.3f, 0.3f, 0f);
        snap.SetGoal(0.8f);
        Check("zero rate snaps the goal", snap.Value == 0.8f);
        var negative = new T6SndFader(0.3f, 0.9f, -1f);
        negative.Update(0.01f);
        Check("negative rate takes the goal", negative.Value == 0.9f);

        // SND_GetLpfLevel's duck term and min with the 3D distance term.
        Check("2D lpf is the duck term", T6SndDuckSystem.LpfLevel(0, 0, 0, 0.5f, 0, 0) == -17.5f);
        Check("unducked 2D lpf is 0", T6SndDuckSystem.LpfLevel(0, 0, 0, 1f, 0, 0) == 0f);
        // flags0 bits 1|2, distance 3000: d = 2200/2200 = 1 -> -30, min(0 duck, -30).
        Check("3D far distance lpf", Near(T6SndDuckSystem.LpfLevel(6, 0, 0, 1f, 0, 3000f), -30f, 1e-4f));

        // SND_GetBaseLevel takes duckAttenuationValueLinear as the duck factor.
        byte[] numeric = new byte[44];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(8, 2), 65535);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(numeric.AsSpan(10, 2), 65535);
        var alias = new T6SndBank.Alias("vol", 1, "", "", 1, "", 0, 0, 0, 0, 0, 0, 0, numeric);
        float level = T6SndVoiceMath.BaseLevel(alias, 0f, 1f, 1f, 0.008f, 1f, 1f, 0, new(1, 1, 1, 1, 1));
        Check("base level carries the duck", Near(level, 0.008f, 1e-6f));

        Console.WriteLine($"SndDuckTests: {checks} checks passed.");
    }
}
