using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("smoke-restart-client")]
    static void ReplayClientSmokeRestart(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string path = Path.Combine(directory, "Tests", "LaneHOracle", "Data", "smoke_restart_client.json");
            if (File.Exists(path)) { fixture = path; break; }
        }
        using var original = JsonDocument.Parse(File.ReadAllText(fixture ??
            throw new FileNotFoundException("Run unchanged smoke_restart_client_oracle.py to capture original axis transactions.")));
        foreach (var row in original.RootElement.EnumerateArray())
        {
            string name = row.GetProperty("name").GetString()!;
            byte[] image = new byte[GL.entityState_s.Size];
            void I(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), value);
            I(4, row.GetProperty("flags").GetInt32()); I(84, row.GetProperty("launch").GetInt32());
            I(128, row.GetProperty("expiry").GetInt32()); I(228, 7);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(216), row.GetProperty("type").GetInt16());
            short sequence = row.GetProperty("sequence").GetInt16();
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(240), sequence);
            I(196 + ((sequence - 1) & 3) * 4, row.GetProperty("direction").GetInt32());
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(24), 10);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(28), 20);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(32), 30);
            var plays = row.GetProperty("calls").EnumerateArray().Where(call => call.GetProperty("kind").GetString() == "play").ToArray();
            bool present = row.GetProperty("hasSnapshot").GetBoolean() && row.GetProperty("count").GetInt32() != 0;
            bool captured = present && T6ClientSmokeGrenades.TryCapture(image, 5000, out _);
            rig.Check(captured == (plays.Length != 0), "original004b88c0 smoke eligibility " + name);
            if (!captured) continue;
            T6ClientSmokeGrenades.TryCapture(image, 5000, out var smoke);
            rig.Check(smoke.Weapon == 7 && smoke.Launch == plays[0].GetProperty("time").GetInt32() &&
                smoke.Origin == new Vector3(10, 20, 30), "original smoke launch/origin/weapon " + name);
            var axis = smoke.Axis;
            float[] values = [axis.Forward.X, axis.Forward.Y, axis.Forward.Z, axis.Right.X, axis.Right.Y,
                axis.Right.Z, axis.Up.X, axis.Up.Y, axis.Up.Z];
            uint[] bits = plays[0].GetProperty("axis").EnumerateArray().Select(value => value.GetUInt32()).ToArray();
            for (int i = 0; i < values.Length; ++i)
                rig.Check(BitConverter.SingleToUInt32Bits(values[i]) == bits[i], "original SIMD smoke axis " + name + " component " + i);
        }
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint fragWeapon = game.G_GetWeaponForFullName("frag_grenade_mp");
        uint grenade = game.WeaponDefs.Def(fragWeapon).projTrailEffect;
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, grenade, flash);
        var motion = new T6FxMotion(graph);
        var runtime = new T6FxRuntime(graph, () => 17, motion.Position) { ResetMotionForRewind = motion.ResetEffects };
        var owner = new T6ClientSmokeGrenades(game.WeaponDefs, runtime);
        owner.RegisterWeapon(fragWeapon);
        int registered = owner.RegisteredEffectCount;
        owner.RegisterWeapon(fragWeapon);
        rig.Check(registered > 0 && owner.RegisteredEffectCount == registered, "actual authored weapon registration de-duplicates grenade definitions");
        owner.ResetRegistration();
        byte[] bitmap = Enumerable.Repeat((byte)'0', 64).ToArray();
        int weaponIndex = (int)(fragWeapon & 255), nibble = 1 << (weaponIndex & 3);
        bitmap[weaponIndex >> 2] = (byte)(nibble < 10 ? '0' + nibble : 'a' + nibble - 10);
        owner.RegisterItems(bitmap);
        rig.Check(owner.RegisteredEffectCount == registered,
            "received CS_ITEMS hexadecimal bitmap reaches actual authored grenade registration without fire events");
        int smokeEffect = runtime.Play(grenade, 0, Frame.Identity); runtime.ReleaseCallerReference(smokeEffect);
        int unrelated = runtime.Play(flash, 0, Frame.Identity);
        runtime.Update(100);
        var saved = runtime.InspectReplay(unrelated);
        owner.Restart(null, 100);
        rig.Check(runtime.InspectReplay(smokeEffect) is null, "source selective grenade-definition kill releases unreferenced particles");
        rig.Check(runtime.InspectReplay(unrelated) == saved, "source current-time restart preserves unrelated authored weapon FX");
        owner.ResetRegistration();
        rig.Check(owner.RegisteredEffectCount == 0, "world retirement clears actual grenade registration owner");
    }
}
