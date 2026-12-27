using System.IO.Compression;
using System.Text.Json;
using T6.Content;

/// <summary>
/// The first-person viewmodel tree as the client builds it (CG_CreateWeaponViewModelXAnimDefs, t6mp 007de890):
/// XAnimCreateAnims("VIEWMODEL", 0x58), XAnimCreate for the slots 1..0x57 and XAnimBlend(anims, 0, "root", 1, 0x57, 0),
/// over the one 12-bone model the viewmodel corpora give every DObj. The three corpora of codex/weapon-viewmodel
/// (xanim_oracle.py, setter_oracle.py, lifecycle_oracle.py) describe a slot by frequency / loop / loopEntryTime and the
/// model bones it animates; this builds the same XAnim_s for the general runtime.
/// </summary>
static class TreeViewHarness
{
    public const int SlotCount = 0x58;
    public const int ModelBones = 12;

    public static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    public static uint B(float f) => BitConverter.SingleToUInt32Bits(f);

    public static JsonDocument Open(string path)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return JsonDocument.Parse(gzip);
    }

    // The oracle's bone names: 0x300 + bone * 7.
    public static uint BoneName(int bone) => (uint)(0x300 + bone * 7);

    public static T6XAnimDObj NewObject() => new() { ModelBoneNames = [[.. Enumerable.Range(0, ModelBones).Select(BoneName)]] };

    /// <summary>The viewmodel XAnim_s of a corpus case's slots (anim, freq, loop, entry and, where recorded, bones).</summary>
    public static T6XAnims Anims(IEnumerable<JsonElement> slots)
    {
        var anims = new T6XAnims("VIEWMODEL", SlotCount);
        var given = new Dictionary<int, JsonElement>();
        foreach (JsonElement slot in slots)
            given[slot.GetProperty("anim").GetInt32()] = slot;
        for (int slot = 1; slot < SlotCount; ++slot)
        {
            var parts = new T6XAnimParts { Name = "slot" + slot };
            if (given.TryGetValue(slot, out JsonElement spec))
            {
                parts.Frequency = F(spec.GetProperty("freq"));
                parts.Loop = spec.GetProperty("loop").GetBoolean();
                parts.LoopEntryTime = F(spec.GetProperty("entry"));
                if (spec.TryGetProperty("bones", out JsonElement bones))
                    parts.BoneNames = [.. bones.EnumerateArray().Select(b => BoneName(b.GetInt32()))];
            }
            anims.Create((uint)slot, parts);
        }
        anims.Blend(0, "root", 1, SlotCount - 1, 0);
        return anims;
    }

    static int Flag(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => e.GetInt32(),
    };

    public static bool Same(T6XAnimInfo a, JsonElement e, bool poolIndex) =>
        B(a.CurrentAnimTime) == e.GetProperty("cur").GetUInt32() && B(a.OldTime) == e.GetProperty("old").GetUInt32() &&
        a.CycleCount == e.GetProperty("cycle").GetInt32() && a.OldCycleCount == e.GetProperty("ocycle").GetInt32() &&
        B(a.GoalTime) == e.GetProperty("gt").GetUInt32() && B(a.GoalWeight) == e.GetProperty("gw").GetUInt32() &&
        B(a.Weight) == e.GetProperty("w").GetUInt32() && B(a.Rate) == e.GetProperty("rate").GetUInt32() &&
        a.InstantWeightChange == (Flag(e.GetProperty("inst")) != 0) &&
        a.AnimIndex == e.GetProperty("anim").GetInt32() && (!poolIndex || a.PoolIndex == e.GetProperty("idx").GetInt32());

    /// <summary>The flat tree against a snapshot { root, leaves }.</summary>
    public static bool TreeSame(T6XAnimTree tree, JsonElement expected, bool poolIndex)
    {
        if (expected.GetProperty("root").ValueKind == JsonValueKind.Null)
            return tree.Root is null;
        JsonElement leaves = expected.GetProperty("leaves");
        if (tree.Root is not { } root || !Same(root, expected.GetProperty("root"), poolIndex))
            return false;
        T6XAnimInfo[] have = [.. tree.ChildrenOf(root)];
        return have.Length == leaves.GetArrayLength() && have.Zip(leaves.EnumerateArray()).All(p => Same(p.First, p.Second, poolIndex));
    }
}
