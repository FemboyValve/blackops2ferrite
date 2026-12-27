using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-field-callbacks")]
    static void ZombiesActorFieldCallbacksRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc();
        // Allocation-backed unit field fixture only. This never enters the
        // active actor owner table, publishes a spawn, or claims gameplay.
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        game.mem.U32(actor + 4) = entity;
        var self = new T6HudRig.EntityArg(game.mem.I32(entity + GE.s_number));
        int Field(string name)
        {
            int index = Array.FindIndex(GameFields.ActorFields, entry => entry.Name == name);
            if (index < 0) throw new InvalidOperationException($"Missing retail actor field {name}");
            return index | 0x4000;
        }
        byte[] original = game.mem.Bytes(actor, ActorSize).ToArray();
        byte[] pattern = Enumerable.Range(0, ActorSize).Select(i => (byte)(i * 37 + 19)).ToArray();
        original.AsSpan(0, 16).CopyTo(pattern);
        void Restore() => pattern.CopyTo(game.mem.Bytes(actor, ActorSize));
        void CheckRecord(byte[] expected, string reason) =>
            rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(expected), reason);
        static void Int(byte[] bytes, int offset, int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, 4), value);
        static void Float(byte[] bytes, int offset, float value) => Int(bytes, offset, BitConverter.SingleToInt32Bits(value));

        // Expected mutations come directly from the authenticated retail
        // callback instructions, independently of the managed field helpers.
        string[] alerts = ["asleep", "noncombat", "alert", "combat"];
        for (int i = 0; i < alerts.Length; ++i)
        {
            Restore();
            byte[] expected = (byte[])pattern.Clone();
            Int(expected, 0xa00, i);
            rig.CheckResult(rig.SetField(self, Field("alertlevel"), alerts[i]), "none", $"alert token {alerts[i]} accepted");
            CheckRecord(expected, $"alert {alerts[i]} changes only native enum word");
            rig.CheckResult(rig.GetField(self, Field("alertlevel")), "string:" + alerts[i], $"alert {i} returns registered const token");
            CheckRecord(expected, "alert getter leaves entire actor record unchanged");
        }
        foreach (object value in new object[] { "unknown", "Combat", "", 3 })
        {
            Restore();
            rig.CheckResult(rig.SetField(self, Field("alertlevel"), value), $"error:unknown alert level '{value}'\n", "unknown or noncanonical alert errors before store");
            CheckRecord(pattern, "failed alert conversion retains every actor byte");
        }
        Restore();
        rig.Check(rig.SetField(self, Field("alertlevel"), T6HudRig.Undefined.Value).Failed, "undefined alert fails const-string conversion");
        CheckRecord(pattern, "undefined alert failure precedes enum store");

        foreach ((string name, uint mask) in new (string, uint)[]
        {
            ("ignoretriggers", 4), ("pushable", 8), ("ikpriority", 16), ("noplayermeleeblood", 32),
        })
        {
            foreach (uint flags in new uint[] { 0x80000001, 0xffffffff, 0x55aa55ab })
            foreach (int value in new[] { 0, 1, -1, int.MinValue, int.MaxValue })
            {
                Restore();
                game.mem.U32(actor) = flags;
                byte[] expected = game.mem.Bytes(actor, ActorSize).ToArray();
                uint nativeFlags = flags ^ (((value != 0 ? mask : 0) ^ flags) & mask);
                BinaryPrimitives.WriteUInt32LittleEndian(expected, nativeFlags);
                rig.CheckResult(rig.SetField(self, Field(name), value), "none", $"{name} accepts signed integer {value}");
                CheckRecord(expected, $"{name} changes only authenticated mask {mask:x}");
                rig.CheckResult(rig.GetField(self, Field(name)), value == 0 ? "int:0" : "int:1", $"{name} normalizes flag getter");
                CheckRecord(expected, $"{name} getter preserves all storage");
            }
            foreach (object invalid in new object[] { 1f, "1", T6HudRig.Undefined.Value })
            {
                Restore();
                rig.Check(rig.SetField(self, Field(name), invalid).Failed, $"{name} rejects noninteger VM argument");
                CheckRecord(pattern, $"{name} invalid argument does not touch flags or adjacent data");
            }
        }
        foreach ((int input, int clamped) in new (int, int)[]
        {
            (int.MinValue, 0), (-1, 0), (0, 0), (1, 1), (199, 199), (200, 200), (201, 200), (int.MaxValue, 200),
        })
        {
            Restore();
            byte[] expected = (byte[])pattern.Clone();
            Int(expected, 0x944, clamped);
            rig.CheckResult(rig.SetField(self, Field("pathrandompercent"), input), "none", $"signed path clamp input {input}");
            CheckRecord(expected, "path random clamp mutates only native 944 word");
            rig.CheckResult(rig.GetField(self, Field("pathrandompercent")), $"int:{clamped}", "generic getter retains retail 0..200 range");
        }
        Restore();
        rig.Check(rig.SetField(self, Field("pathrandompercent"), 1f).Failed, "path clamp requires int");
        CheckRecord(pattern, "invalid path type does not store clamped zero");

        foreach (byte valid in new byte[] { 0, 1, 255 })
        {
            Restore();
            game.mem.U8(actor + 0x408) = valid;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            if (valid == 0)
            {
                var getter = rig.GetField(self, Field("lastenemysightpos"));
                rig.CheckResult(getter, "none", "invalid sight position adds no VM value (undefined field)");
                rig.CheckEqual(getter.Pushed, 0, "invalid sight getter follows retail no-add return");
            }
            byte[] expected = (byte[])before.Clone();
            expected[0x408] = 0;
            rig.CheckResult(rig.SetField(self, Field("lastenemysightpos"), T6HudRig.Undefined.Value), "none", "undefined clears sight validity");
            CheckRecord(expected, "undefined sight setter retains all coordinates and neighboring bytes");
            rig.CheckResult(rig.SetField(self, Field("lastenemysightpos"), new T6HudRig.VectorArg(-123.5f, 0.25f, 4096)), "none", "vector sight setter accepted");
            expected[0x408] = 1;
            Float(expected, 0x40c, -123.5f); Float(expected, 0x410, 0.25f); Float(expected, 0x414, 4096);
            CheckRecord(expected, "sight setter writes three native floats before valid byte");
            rig.CheckResult(rig.GetField(self, Field("lastenemysightpos")), "vector:(-123.5, 0.25, 4096)", "valid sight vector returned through VM adapter");
            game.mem.U8(actor + 0x408) = 255;
            rig.CheckResult(rig.GetField(self, Field("lastenemysightpos")), "vector:(-123.5, 0.25, 4096)", "any nonzero native validity byte returns vector");
            foreach (object invalid in new object[] { 0, "position", 1f })
            {
                byte[] unchanged = game.mem.Bytes(actor, ActorSize).ToArray();
                rig.Check(rig.SetField(self, Field("lastenemysightpos"), invalid).Failed, "nonvector sight argument errors");
                CheckRecord(unchanged, "invalid vector conversion preserves prior validity and coordinates");
            }
        }
        original.CopyTo(game.mem.Bytes(actor, ActorSize));
    }
}
