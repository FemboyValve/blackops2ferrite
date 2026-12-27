using System.Text.Json;
using T6.Content.Loader;

internal static class DynEntRetirementCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("dynent-retirement <original-oracle.json>");
        using var json = JsonDocument.Parse(File.ReadAllText(args[0]));
        if (json.RootElement.GetProperty("sha256").GetString() != "293647b8c9adac63a54eb21f1add24ca5aee8c0219814409b6c84c4bf457e2ce")
            throw new InvalidDataException("Unexpected original DynEnt image");
        int checks = 0, failures = 0;
        void Check(bool condition, string name) { ++checks; if (!condition) { ++failures; Console.WriteLine("FAIL " + name); } }
        foreach (var test in json.RootElement.GetProperty("cases").EnumerateArray())
        {
            var memory = new XMemory();
            memory.Map(0x1000, 0x5000, "original DynEnt input fixture");
            const uint map = 0x1000, def = 0x2000, client = 0x3000, constraints = 0x4000;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(map + L.clipMap_t.dynEntCount, 2), 1);
            memory.W32(map + L.clipMap_t.dynEntDefList, def);
            memory.W32(map + L.clipMap_t.dynEntClientList, client);
            memory.W32(map + L.clipMap_t.constraints, constraints);
            memory.W32(def + L.DynEntityDef.xModel, test.GetProperty("model").GetUInt32());
            memory.W32(def + L.DynEntityDef.destroyedxModel, test.GetProperty("destroyedModel").GetUInt32());
            memory.W32(client, test.GetProperty("id").GetUInt32());
            ushort[] indices = [0, 0x1ff, 2, 0];
            for (uint i = 0; i < 4; ++i) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(memory.Span(def + L.DynEntityDef.physConstraints + i * 2, 2), indices[i]);
            for (uint i = 0; i < 3; ++i) memory.W32(constraints + i * L.PhysConstraint.Size + L.PhysConstraint.constraintHandle, 100 + i);
            List<uint> queries = []; List<int> ids = []; List<bool> clearBefore = [];
            int count = T6DynEntRetirement.Check(memory, map, model =>
            {
                queries.Add(model);
                return test.GetProperty(model == 1 ? "primaryDefault" : "secondaryDefault").GetBoolean();
            }, id => { ids.Add(id); clearBefore.Add(memory.U32(client) == 0); });
            Check(count == 1 && queries.SequenceEqual(test.GetProperty("queries").EnumerateArray().Select(v => v.GetUInt32())), "original default lookup ordering");
            Check(ids.SequenceEqual(test.GetProperty("destroyedIds").EnumerateArray().Select(v => v.GetInt32())) &&
                clearBefore.SequenceEqual(test.GetProperty("clearBefore").EnumerateArray().Select(v => v.GetBoolean())), "original physics clear-before-destroy");
            Check(memory.U32(client) == test.GetProperty("resultId").GetUInt32() &&
                Enumerable.Range(0, 3).Select(i => memory.U32(constraints + (uint)i * L.PhysConstraint.Size + L.PhysConstraint.constraintHandle))
                    .SequenceEqual(test.GetProperty("handles").EnumerateArray().Select(v => v.GetUInt32())), "original constraint sentinel and repeated-index retirement");
            memory.W32(client, 42);
            bool rejected = false;
            try { T6DynEntRetirement.DestroyPhysics(memory, map, def, client, null); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && memory.U32(client) == 42, "missing physics owner preserves active handle");
            memory.W32(client, 0);
            for (uint i = 0; i < 3; ++i) memory.W32(constraints + i * L.PhysConstraint.Size + L.PhysConstraint.constraintHandle, 100 + i);
            T6DynEntRetirement.DestroyPhysics(memory, map, def, client, null);
            Check(memory.U32(constraints + L.PhysConstraint.constraintHandle) == 0 &&
                memory.U32(constraints + L.PhysConstraint.Size + L.PhysConstraint.constraintHandle) == 101 &&
                memory.U32(constraints + 2 * L.PhysConstraint.Size + L.PhysConstraint.constraintHandle) == 0,
                "direct zero-ID DestroyPhysics clears constraints while Check skips zero-ID destruction");
        }
        Console.WriteLine($"dynent-retirement checks={checks} failures={failures}");
        return failures == 0 ? 0 : 1;
    }
}
