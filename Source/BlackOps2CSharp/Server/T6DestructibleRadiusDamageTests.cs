using System.Text.Json;
using T6.Content.Gsc;
using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("destructible-box-point")]
    static void OriginalDestructibleBoxPoint(T6HudRig rig)
    {
        using var isolate=rig.Isolate();var g=rig.Game;
        string? file=null;
        for(string? d=AppContext.BaseDirectory;d!=null;d=Path.GetDirectoryName(d))
        {
            string p=Path.Combine(d,"Tests","ViewOracle","Data","destructible_box_point_client.json");
            if(File.Exists(p)){file=p;break;}
        }
        using var fixture=JsonDocument.Parse(File.ReadAllText(file??throw new FileNotFoundException("complete original destructible box geometry")));
        uint ent=T6GameMemory.Ent(21);
        g.mem.U32(ent+(uint)GL.gentity_t.destructible)=1;
        Span<float> closest=stackalloc float[3];
        foreach(var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            float[] Floats(string name)=>row.GetProperty(name).EnumerateArray().Select(x=>x.GetSingle()).ToArray();
            void Write(uint offset,string name)
            {
                var values=Floats(name);
                for(uint i=0;i<3;++i)g.mem.F32(ent+offset+i*4)=values[i];
            }
            Write((uint)(GL.gentity_t.r+GL.entityShared_t.mins),"mins");
            Write((uint)(GL.gentity_t.r+GL.entityShared_t.maxs),"maxs");
            Write(GE.r_currentAngles,"angles");Write(GE.r_currentOrigin,"position");
            var origin=Floats("origin");
            g.G_EntityNearestBoxPoint(ent,origin,closest);
            uint[] expected=row.GetProperty("closest").EnumerateArray().Select(x=>x.GetUInt32()).ToArray();
            for(int i=0;i<3;++i)
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(closest[i]),expected[i],"unchanged client face point bits");
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(g.G_GetRadiusDamageDistanceSquared(origin,ent)),
                row.GetProperty("distanceBits").GetUInt32(),"unchanged client destructible radius distance bits");
            var min=Floats("mins");var max=Floats("maxs");
            var dobj=new T6ServerDObj{Shapes=[new(0,new(min[0],min[1],min[2]),new(max[0],max[1],max[2]),0,0),
                new(0,new(-1000),new(1000),0,0)]};
            DObjPhysicsGetBounds(dobj,out var physicsMin,out var physicsMax);
            var physics=new[]{physicsMin.X,physicsMin.Y,physicsMin.Z,physicsMax.X,physicsMax.Y,physicsMax.Z};
            var expectedBounds=row.GetProperty("physicsMinBits").EnumerateArray().Concat(row.GetProperty("physicsMaxBits").EnumerateArray()).Select(x=>x.GetUInt32()).ToArray();
            for(int i=0;i<6;++i)
                rig.CheckEqual(BitConverter.SingleToUInt32Bits(physics[i]),expectedBounds[i],"physics bounds use only first model, preserving authored extents");
        }
    }

    [HudSuite("destructible-radius")]
    static void OriginalDestructibleRadiusTransactions(T6HudRig rig)
    {
        using var isolate = rig.Isolate(); var g = rig.Game;
        // The rig omits G_InitGame; register its genuine server-game catalog
        // before leasing the shielding value read by the radius owner.
        rig.RegisterServerDvars();
        g.G_SetupWeaponDef();
        string? file = null;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string p = Path.Combine(d, "Tests", "LaneHOracle", "Data", "destructible_radius_client.json");
            if (File.Exists(p)) { file = p; break; }
        }
        using var fixture = JsonDocument.Parse(File.ReadAllText(file ?? throw new FileNotFoundException("destructible radius original transactions")));
        foreach (var row in fixture.RootElement.GetProperty("geometry").EnumerateArray())
        {
            float[] Floats(string name) => row.GetProperty(name).EnumerateArray().Select(x => BitConverter.UInt32BitsToSingle(x.GetUInt32())).ToArray();
            var pose = Floats("pose"); var offset = Floats("offset"); var axis = Floats("axis");
            var actual = DestructibleRadiusBonePosition(new(new Quaternion(pose[0], pose[1], pose[2], pose[3]),
                new Vector3(pose[4], pose[5], pose[6]), pose[7]), new(offset[0], offset[1], offset[2]), axis);
            uint[] expected = row.GetProperty("world").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
            rig.Check(new[] { BitConverter.SingleToUInt32Bits(actual.X), BitConverter.SingleToUInt32Bits(actual.Y), BitConverter.SingleToUInt32Bits(actual.Z) }
                .SequenceEqual(expected), "original raw quaternion then world-axis radius geometry bits");
        }
        const uint Heap = 0x40000000;
        var rows = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        var flagRows = fixture.RootElement.GetProperty("damageFlags").EnumerateArray().ToArray();
        int bytes = rows.Concat(flagRows).Max(c => Convert.FromBase64String(c.GetProperty("heap").GetString()!).Length);
        g.Database.Memory.Map(Heap, (uint)bytes, "original radius definitions");
        g.mem.Space.Map(Heap, (uint)bytes, "original radius mutable transactions");
        var previousRunner = g.Scripts; uint previousCallback = g.g_scr_data.destructible_callback;
        uint seed = g.animHoldrand_; int time = g.level_time;
        var constants = new[] { ("left_tread", (ushort)101), ("right_tread", (ushort)102),
            ("tag_fx_front", (ushort)201), ("tag_fx_right", (ushort)202), ("tag_fx_left", (ushort)203) };
        ushort[] oldConstants = constants.Select(c => g.scr_const[c.Item1]).ToArray();
        var runner = new DestructibleRecordingRunner(rig);
        using var forceValues = new T6ClientWeaponMotionTests.DvarLease(g.Dvars, ("vehicle_damage_max_shielding", .25f));
        try
        {
            for (int i = 0; i < constants.Length; ++i) g.scr_const.values[GscConsts.MemberIndex(constants[i].Item1)] = constants[i].Item2;
            g.Scripts = runner; g.g_scr_data.destructible_callback = 1;
            foreach (var c in rows)
            {
                byte[] before = Convert.FromBase64String(c.GetProperty("heap").GetString()!);
                byte[] after = Convert.FromBase64String(c.GetProperty("after").GetString()!);
                before.CopyTo(g.Database.Memory.Span(Heap, before.Length)); before.CopyTo(g.mem.Bytes(Heap, before.Length));
                uint ent = c.GetProperty("entity").GetUInt32(), eventEntity = c.GetProperty("event").GetUInt32();
                int events = 0, models = 0; runner.Calls.Clear();
                g.DestructibleEventTestBoundary = (_, ev) =>
                { rig.Check(ev == 0x46, "original explosive event kind"); ++events; g.mem.Bytes(eventEntity, 0x31c).Fill(0xa5); return eventEntity; };
                g.DestructibleModelTestBoundary = e => { rig.Check(e == ent, "original radius rebuild entity"); ++models; };
                g.level_time = 95600; g.animHoldrand_ = 1;
                uint labelCount = g.mem.U32(DestructibleLabelCount); g.mem.U32(DestructibleLabelCount) = 0;
                float result;
                try { result = g.DestructibleRadiusDamage(ent, [0, 0, 0], c.GetProperty("inner").GetSingle(),
                    c.GetProperty("outer").GetSingle(), c.GetProperty("radius").GetSingle(), 3, 0, 255); }
                finally { g.mem.U32(DestructibleLabelCount) = labelCount; }
                string name = $"radius distance{c.GetProperty("distance")} inner{c.GetProperty("inner")} outer{c.GetProperty("outer")} treads{c.GetProperty("treads")}";
                rig.Check(BitConverter.SingleToUInt32Bits(result) == c.GetProperty("result").GetUInt32(), name + " original return bits");
                rig.Check(g.mem.Bytes(Heap, after.Length).SequenceEqual(after), name + " entire mutable transaction image");
                rig.Check(g.animHoldrand_ == c.GetProperty("seed").GetUInt32(), name + " original shared RNG state");
                rig.Check(events == c.GetProperty("eventCount").GetInt32() && models == events, name + " event/model ownership count");
                int callbacks = c.GetProperty("records").EnumerateArray().Count(r => r[0].GetString() is "broken" or "breakafter");
                rig.Check(runner.Calls.Count == callbacks, name + " VM callback count and parameter release");
                rig.Check(g.Database.Memory.Span(Heap, before.Length).SequenceEqual(before), name + " immutable captured definition");
            }
            foreach (var c in flagRows)
            {
                byte[] before = Convert.FromBase64String(c.GetProperty("heap").GetString()!);
                byte[] after = Convert.FromBase64String(c.GetProperty("after").GetString()!);
                before.CopyTo(g.Database.Memory.Span(Heap, before.Length)); before.CopyTo(g.mem.Bytes(Heap, before.Length));
                uint ent = c.GetProperty("entity").GetUInt32(), eventEntity = c.GetProperty("event").GetUInt32();
                int events = 0, models = 0; runner.Calls.Clear();
                g.DestructibleEventTestBoundary = (_, ev) =>
                { rig.Check(ev == 0x45, "G_Damage retains genuine direct-hit event kind"); ++events; g.mem.Bytes(eventEntity, 0x31c).Fill(0xa5); return eventEntity; };
                g.DestructibleModelTestBoundary = _ => ++models;
                g.animHoldrand_ = 1;
                uint labelCount = g.mem.U32(DestructibleLabelCount); g.mem.U32(DestructibleLabelCount) = 0;
                try { g.G_Damage(ent, ent, ent, [1, 0, 0], [0, 0, 0], 30, c.GetProperty("flags").GetInt32(), 3, 0, 2, 0, 412, 0, 0); }
                finally { g.mem.U32(DestructibleLabelCount) = labelCount; }
                string name = "G_Damage flags" + c.GetProperty("flags");
                rig.Check(c.GetProperty("records").EnumerateArray().Count(r => r[0].GetString() == "direct") == 1,
                    name + " original instruction path calls direct piece owner once");
                rig.Check(g.mem.Bytes(Heap, after.Length).SequenceEqual(after), name + " complete original entity/piece image");
                rig.Check(events == c.GetProperty("eventCount").GetInt32() && models == events,
                    name + " production performs actual direct-piece event/model transaction");
                rig.Check(g.animHoldrand_ == c.GetProperty("seed").GetUInt32(), name + " shared RNG state");
            }
        }
        finally
        {
            for (int i = 0; i < constants.Length; ++i) g.scr_const.values[GscConsts.MemberIndex(constants[i].Item1)] = oldConstants[i];
            g.DestructibleEventTestBoundary = null; g.DestructibleModelTestBoundary = null;
            g.g_scr_data.destructible_callback = previousCallback; g.Scripts = previousRunner;
            g.animHoldrand_ = seed; g.level_time = time;
            g.Database.Memory.Unmap(Heap); g.mem.Space.Unmap(Heap);
        }
    }
}
