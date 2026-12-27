using System.Text.Json;
using T6.Content;

// Replay unchanged paired-client mask translations and rigid-list admissions.
internal static class SkeletalSectionVisibilityCommand
{
    internal static int Run(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("section-visibility <skeletal_surface_partbits_client.json>"); return 2; }
        using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
        var root = document.RootElement;
        if (root.GetProperty("sha256").GetString() != "7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752" ||
            root.GetProperty("function").GetString() != "0075f190" || root.GetProperty("preSkinFunction").GetString() != "0075ec60")
            throw new InvalidDataException("Section oracle provenance mismatch.");
        int checks = 0;
        static uint[] Words(JsonElement element) => element.EnumerateArray().Select(value => value.GetUInt32()).ToArray();
        static void Need(bool condition) { if (!condition) throw new Exception("Original-client section admission mismatch."); }
        foreach (var entry in root.GetProperty("cases").EnumerateArray())
        {
            uint[] source = Words(entry.GetProperty("surfaceWords")), translated = Words(entry.GetProperty("outputWords"));
            int offset = entry.GetProperty("boneOffset").GetInt32();
            var dependency = new T6SkeletalSectionVisibility(source[0], source[1], source[2], source[3], source[4]);
            foreach (uint[] hidden in new uint[][] { new uint[5], Enumerable.Repeat(uint.MaxValue, 5).ToArray(),
                [0xaaaaaaaa, 0x55555555, 0xaaaaaaaa, 0x55555555, 0x80000001], translated })
            {
                bool expected = Enumerable.Range(0, 5).Any(word => (translated[word] & ~hidden[word]) != 0);
                Need(dependency.IsVisible(hidden, offset) == expected); ++checks;
            }
        }
        foreach (var entry in root.GetProperty("rigidCases").EnumerateArray())
        {
            uint[] visible = Words(entry.GetProperty("visibleWords"));
            bool all = entry.GetProperty("allPartsVisible").GetBoolean();
            int offset = entry.GetProperty("boneOffset").GetInt32();
            var admitted = entry.GetProperty("admittedLists").EnumerateArray().Select(value => value.GetInt32()).ToHashSet();
            // A surface mask containing the three rigid bones reaches the actual
            // PreSkin branch whenever at least one authored part remains visible.
            uint[] source = [0xc0000001, 0, 0, 0, 0];
            uint[] hidden = visible.Select(value => ~value).ToArray();
            if (all) Array.Clear(hidden);
            foreach (int index in Enumerable.Range(0, 3))
            {
                int bone = new[] { 0, 1, 31 }[index];
                var dependency = new T6SkeletalSectionVisibility(source[0], 0, 0, 0, 0, bone);
                // Outer surface admission can drop an entirely invisible surface.
                bool any = new T6SkeletalSectionVisibility(source[0], 0, 0, 0, 0).IsVisible(hidden, offset);
                Need(dependency.IsVisible(hidden, offset) == (any && admitted.Contains(index))); ++checks;
            }
        }
        Console.WriteLine($"{checks} original-client skeletal section visibility checks passed.");
        return 0;
    }
}
