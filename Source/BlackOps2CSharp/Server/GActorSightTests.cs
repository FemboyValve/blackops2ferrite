namespace T6.Game;
internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-sight-scheduling")]
    static void ZombiesActorSightSchedulingRegression(T6HudRig rig)
    {
        {
            uint[] bits = [];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {}), "unchanged retail CRT qsort ordering: ties/0");
        }
        {
            uint[] bits = [];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {}), "unchanged retail CRT qsort ordering: descending/0");
        }
        {
            uint[] bits = [];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {}), "unchanged retail CRT qsort ordering: mixed/0");
        }
        {
            uint[] bits = [0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u}), "unchanged retail CRT qsort ordering: ties/1");
        }
        {
            uint[] bits = [0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u}), "unchanged retail CRT qsort ordering: descending/1");
        }
        {
            uint[] bits = [0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u}), "unchanged retail CRT qsort ordering: mixed/1");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 0u}), "unchanged retail CRT qsort ordering: ties/2");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 0u}), "unchanged retail CRT qsort ordering: descending/2");
        }
        {
            uint[] bits = [0x00000000u, 0x00000000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 0u}), "unchanged retail CRT qsort ordering: mixed/2");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 2u, 3u, 4u, 5u, 6u, 0u}), "unchanged retail CRT qsort ordering: ties/7");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/7");
        }
        {
            uint[] bits = [0x40000000u, 0x3f800000u, 0xbf800000u, 0x7fc00000u, 0x00000000u, 0x00000000u, 0x7f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {2u, 3u, 6u, 0u, 1u, 5u, 4u}), "unchanged retail CRT qsort ordering: mixed/7");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 2u, 3u, 4u, 5u, 6u, 7u, 0u}), "unchanged retail CRT qsort ordering: ties/8");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u, 0x3ff00000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {7u, 6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/8");
        }
        {
            uint[] bits = [0x3f800000u, 0x40000000u, 0xbf800000u, 0x3f800000u, 0x3f800000u, 0x7fc00000u, 0x00000000u, 0x00000000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {2u, 5u, 1u, 4u, 3u, 0u, 7u, 6u}), "unchanged retail CRT qsort ordering: mixed/8");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u, 1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u}), "unchanged retail CRT qsort ordering: ties/9");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u, 0x3ff00000u, 0x40000000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {8u, 7u, 6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/9");
        }
        {
            uint[] bits = [0xbf800000u, 0x7f800000u, 0x40000000u, 0x40000000u, 0x3f800000u, 0x3f800000u, 0x7fc00000u, 0x00000000u, 0x40000000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u, 6u, 1u, 8u, 3u, 2u, 4u, 5u, 7u}), "unchanged retail CRT qsort ordering: mixed/9");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u, 1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 10u, 11u, 12u, 13u, 14u, 15u}), "unchanged retail CRT qsort ordering: ties/16");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u, 0x3ff00000u, 0x40000000u, 0x40100000u, 0x40200000u, 0x40300000u, 0x40400000u, 0x40500000u, 0x40600000u, 0x40700000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {15u, 14u, 13u, 12u, 11u, 10u, 9u, 8u, 7u, 6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/16");
        }
        {
            uint[] bits = [0x40000000u, 0xbf800000u, 0xbf800000u, 0x40000000u, 0xbf800000u, 0x3f800000u, 0xbf800000u, 0x00000000u, 0xbf800000u, 0x7fc00000u, 0x7fc00000u, 0x40000000u, 0x3f800000u, 0x7fc00000u, 0x3f800000u, 0x00000000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 2u, 14u, 4u, 12u, 6u, 8u, 5u, 15u, 7u, 13u, 9u, 10u, 3u, 0u, 11u}), "unchanged retail CRT qsort ordering: mixed/16");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u, 1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 10u, 11u, 12u, 13u, 14u, 15u, 16u, 17u, 18u, 19u, 20u, 21u, 22u, 23u, 24u, 25u, 26u, 27u, 28u, 29u, 30u, 31u, 32u}), "unchanged retail CRT qsort ordering: ties/33");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u, 0x3ff00000u, 0x40000000u, 0x40100000u, 0x40200000u, 0x40300000u, 0x40400000u, 0x40500000u, 0x40600000u, 0x40700000u, 0x40800000u, 0x40900000u, 0x40a00000u, 0x40b00000u, 0x40c00000u, 0x40d00000u, 0x40e00000u, 0x40f00000u, 0x41000000u, 0x41100000u, 0x41200000u, 0x41300000u, 0x41400000u, 0x41500000u, 0x41600000u, 0x41700000u, 0x41800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {32u, 31u, 30u, 29u, 28u, 27u, 26u, 25u, 24u, 23u, 22u, 21u, 20u, 19u, 18u, 17u, 16u, 15u, 14u, 13u, 12u, 11u, 10u, 9u, 8u, 7u, 6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/33");
        }
        {
            uint[] bits = [0x7f800000u, 0x3f800000u, 0x7fc00000u, 0x3f800000u, 0x40000000u, 0xbf800000u, 0x7fc00000u, 0x7f800000u, 0x7f800000u, 0x3f800000u, 0x7fc00000u, 0x7f800000u, 0x7f800000u, 0x40000000u, 0x7fc00000u, 0x7f800000u, 0xbf800000u, 0xbf800000u, 0x40000000u, 0x7fc00000u, 0x7fc00000u, 0x00000000u, 0x40000000u, 0xbf800000u, 0x40000000u, 0x7f800000u, 0xbf800000u, 0x00000000u, 0x7fc00000u, 0x7f800000u, 0x7fc00000u, 0x7fc00000u, 0xbf800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {1u, 3u, 27u, 21u, 5u, 23u, 26u, 16u, 17u, 9u, 32u, 19u, 28u, 31u, 14u, 6u, 10u, 20u, 30u, 2u, 7u, 0u, 15u, 29u, 25u, 12u, 11u, 8u, 24u, 18u, 13u, 22u, 4u}), "unchanged retail CRT qsort ordering: mixed/33");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {0u, 1u, 2u, 3u, 4u, 5u, 6u, 7u, 8u, 9u, 10u, 11u, 12u, 13u, 14u, 15u, 16u, 17u, 18u, 19u, 20u, 21u, 22u, 23u, 24u, 25u, 26u, 27u, 28u, 29u, 30u, 31u, 32u, 33u, 34u, 35u, 36u, 37u, 38u, 39u, 40u, 41u, 42u, 43u, 44u, 45u, 46u, 47u, 48u, 49u, 50u, 51u, 52u, 53u, 54u, 55u, 56u, 57u, 58u, 59u, 60u, 61u, 62u, 63u, 64u, 65u, 66u, 67u, 68u, 69u, 70u, 71u}), "unchanged retail CRT qsort ordering: ties/72");
        }
        {
            uint[] bits = [0x3f800000u, 0x3f900000u, 0x3fa00000u, 0x3fb00000u, 0x3fc00000u, 0x3fd00000u, 0x3fe00000u, 0x3ff00000u, 0x40000000u, 0x40100000u, 0x40200000u, 0x40300000u, 0x40400000u, 0x40500000u, 0x40600000u, 0x40700000u, 0x40800000u, 0x40900000u, 0x40a00000u, 0x40b00000u, 0x40c00000u, 0x40d00000u, 0x40e00000u, 0x40f00000u, 0x41000000u, 0x41100000u, 0x41200000u, 0x41300000u, 0x41400000u, 0x41500000u, 0x41600000u, 0x41700000u, 0x41800000u, 0x41900000u, 0x41a00000u, 0x41b00000u, 0x41c00000u, 0x41d00000u, 0x41e00000u, 0x41f00000u, 0x42000000u, 0x42100000u, 0x42200000u, 0x42300000u, 0x42400000u, 0x42500000u, 0x42600000u, 0x42700000u, 0x42800000u, 0x42900000u, 0x42a00000u, 0x42b00000u, 0x42c00000u, 0x42d00000u, 0x42e00000u, 0x42f00000u, 0x43000000u, 0x43100000u, 0x43200000u, 0x43300000u, 0x43400000u, 0x43500000u, 0x43600000u, 0x43700000u, 0x43800000u, 0x43900000u, 0x43a00000u, 0x43b00000u, 0x43c00000u, 0x43d00000u, 0x43e00000u, 0x43f00000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {71u, 70u, 69u, 68u, 67u, 66u, 65u, 64u, 63u, 62u, 61u, 60u, 59u, 58u, 57u, 56u, 55u, 54u, 53u, 52u, 51u, 50u, 49u, 48u, 47u, 46u, 45u, 44u, 43u, 42u, 41u, 40u, 39u, 38u, 37u, 36u, 35u, 34u, 33u, 32u, 31u, 30u, 29u, 28u, 27u, 26u, 25u, 24u, 23u, 22u, 21u, 20u, 19u, 18u, 17u, 16u, 15u, 14u, 13u, 12u, 11u, 10u, 9u, 8u, 7u, 6u, 5u, 4u, 3u, 2u, 1u, 0u}), "unchanged retail CRT qsort ordering: descending/72");
        }
        {
            uint[] bits = [0x00000000u, 0x7f800000u, 0x7fc00000u, 0x3f800000u, 0x40000000u, 0x7fc00000u, 0x7f800000u, 0x7f800000u, 0x40000000u, 0x40000000u, 0x7fc00000u, 0x7fc00000u, 0x7fc00000u, 0x7f800000u, 0x3f800000u, 0x7fc00000u, 0x7fc00000u, 0x40000000u, 0x3f800000u, 0xbf800000u, 0x3f800000u, 0x7fc00000u, 0x00000000u, 0x7fc00000u, 0x3f800000u, 0xbf800000u, 0x00000000u, 0xbf800000u, 0x00000000u, 0x40000000u, 0x00000000u, 0x7f800000u, 0x40000000u, 0x7fc00000u, 0x00000000u, 0xbf800000u, 0x40000000u, 0x40000000u, 0x40000000u, 0x40000000u, 0x3f800000u, 0x40000000u, 0xbf800000u, 0x7fc00000u, 0x3f800000u, 0x40000000u, 0x7f800000u, 0xbf800000u, 0x7fc00000u, 0x3f800000u, 0x40000000u, 0xbf800000u, 0x7f800000u, 0x40000000u, 0x3f800000u, 0xbf800000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x40000000u, 0xbf800000u, 0x00000000u, 0xbf800000u, 0x00000000u, 0x3f800000u, 0x40000000u, 0x00000000u, 0xbf800000u, 0xbf800000u, 0x00000000u, 0x7fc00000u, 0x7f800000u];
            var entries = bits.Select((b, i) => new ActorSightCandidate((uint)i, BitConverter.UInt32BitsToSingle(b), 0f)).ToArray();
            Actor_SortSight(entries, 0, entries.Length - 1);
            rig.Check(entries.Select(e => e.Sentient).SequenceEqual(new uint[] {60u, 47u, 25u, 19u, 67u, 27u, 42u, 51u, 35u, 68u, 55u, 62u, 12u, 10u, 33u, 15u, 16u, 5u, 43u, 70u, 2u, 21u, 11u, 23u, 48u, 71u, 46u, 6u, 13u, 7u, 1u, 31u, 52u, 9u, 32u, 8u, 53u, 37u, 38u, 39u, 29u, 41u, 17u, 4u, 50u, 45u, 59u, 36u, 65u, 49u, 44u, 40u, 3u, 14u, 54u, 18u, 56u, 20u, 64u, 24u, 26u, 61u, 22u, 63u, 58u, 57u, 66u, 28u, 30u, 69u, 34u, 0u}), "unchanged retail CRT qsort ordering: mixed/72");
        }
    }
}