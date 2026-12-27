using System.Numerics;

namespace T6.Game;

// The player-presentation snapshot transport (T6RemotePlayerPresentation.cs, "Snapshot transport"): model tables once per
// recipient, poses by index afterwards, and a reader that fails safe on anything it cannot resolve.
internal static class T6PlayerPresentationWireTests
{
    sealed record Spec(uint Header, string Name, string[] Bones, Vector3[] Positions, Quaternion[] Rotations);

    const int Slots = 4, Refresh = 1000, Repeat = 500;

    static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    static Spec MakeSpec(Random random, uint header, string name, int bones)
    {
        float Next() => (float)(random.NextDouble() * 400 - 200);
        var names = new string[bones];
        var positions = new Vector3[bones];
        var rotations = new Quaternion[bones];
        for (int i = 0; i < bones; ++i)
        {
            names[i] = $"j_{name}_{i}";
            positions[i] = new(Next(), Next(), Next());
            rotations[i] = new(Next(), Next(), Next(), Next());
        }
        // Values a text or rounding path would damage: negative zero, a NaN with a payload, a denormal, the extremes.
        positions[0] = new(-0f, BitConverter.Int32BitsToSingle(0x7FC12345), float.Epsilon);
        rotations[0] = new(float.MaxValue, float.MinValue, BitConverter.Int32BitsToSingle(unchecked((int)0xFFC00001)), -0f);
        return new(header, name, names, positions, rotations);
    }

    // One packet for one recipient with a single entity carrying the given models, laid out as BuildPlayerPresentation does.
    static byte[] Build(T6PresentationWireWriter writer, int slot, long generation, object transport, object owner, int time, params Spec[] models)
    {
        var body = writer.Begin(slot, generation, transport, owner, time);
        body.Write(1);                                            // playerCount
        body.Write(7); body.Write(1);                             // slot, useCount
        for (int n = 0; n < 10; ++n) body.Write((float)n);        // origin, rotation, trajectory delta
        body.Write(4u); body.Write(1);                            // eFlags, eType
        for (int w = 0; w < 5; ++w) body.Write(w == 0 ? 0x80000000u : 0u); // hidePartBits
        body.Write(models.Length);
        foreach (var model in models)
        {
            if (!writer.TryModel(model.Header, model.Bones.Length, out int id)) id = writer.Define(model.Header, model.Name, model.Bones);
            body.Write(id); body.Write(model.Header == 0x2000 ? (byte)3 : (byte)0xff); body.Write(model.Header == 0x2000);
            body.Write(model.Bones.Length);
            for (int b = 0; b < model.Bones.Length; ++b)
            {
                body.Write(model.Positions[b].X); body.Write(model.Positions[b].Y); body.Write(model.Positions[b].Z);
                body.Write(model.Rotations[b].X); body.Write(model.Rotations[b].Y); body.Write(model.Rotations[b].Z); body.Write(model.Rotations[b].W);
            }
        }
        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream);
        writer.Finish(output);
        output.Flush();
        return stream.ToArray();
    }

    // Reads the one entity of a packet. preamble: the version was accepted; known: every model resolved; consumed: no byte left over.
    static (bool Preamble, bool Known, bool Consumed) Read(T6PresentationWireReader reader, byte[] packet, int models)
    {
        using var input = new BinaryReader(new MemoryStream(packet, writable: false));
        if (!reader.ReadPreamble(input)) return (false, false, false);
        if (input.ReadInt32() != 1) throw new InvalidDataException("test packet player count");
        _ = input.ReadInt32(); _ = input.ReadInt32();
        for (int n = 0; n < 10; ++n) _ = input.ReadSingle();
        _ = input.ReadUInt32(); _ = input.ReadInt32();
        for (int w = 0; w < 5; ++w) _ = input.ReadUInt32();
        if (input.ReadInt32() != models) throw new InvalidDataException("test packet model count");
        bool known = reader.ReadModels(input, models);
        return (true, known, input.BaseStream.Position == input.BaseStream.Length);
    }

    static bool Contains(byte[] packet, string text) => packet.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(text)) >= 0;

    [HudSuite("player-presentation-wire")]
    static void CheckPlayerPresentationWire(T6HudRig rig)
    {
        var random = new Random(4242);
        var body = MakeSpec(random, 0x1000, "body", 12);
        var weapon = MakeSpec(random, 0x2000, "weapon", 5);
        object transport = new(), owner = new();
        var writer = new T6PresentationWireWriter(Slots, Refresh, Repeat);

        // Round trip: the first packet carries the tables, and every pose float comes back with the same bits.
        byte[] first = Build(writer, 1, 3, transport, owner, 1000, body, weapon);
        var reader = new T6PresentationWireReader();
        var (preamble, known, consumed) = Read(reader, first, 2);
        rig.Check(preamble && known && consumed, "wire: first packet decodes whole with its tables");
        bool bits = true, names = true;
        foreach (var (spec, at) in new[] { (body, 0), (weapon, 1) })
        {
            var record = reader.At(at);
            names &= record.Known && record.Name == spec.Name && record.Count == spec.Bones.Length && record.Bones.AsSpan().SequenceEqual(spec.Bones);
            for (int b = 0; b < spec.Bones.Length; ++b)
            {
                bits &= SameBits(record.Positions[b].X, spec.Positions[b].X) && SameBits(record.Positions[b].Y, spec.Positions[b].Y) &&
                    SameBits(record.Positions[b].Z, spec.Positions[b].Z) && SameBits(record.Rotations[b].X, spec.Rotations[b].X) &&
                    SameBits(record.Rotations[b].Y, spec.Rotations[b].Y) && SameBits(record.Rotations[b].Z, spec.Rotations[b].Z) &&
                    SameBits(record.Rotations[b].W, spec.Rotations[b].W);
            }
        }
        rig.Check(names, "wire: model names and bone-name tables round-trip by index");
        rig.Check(reader.At(0).Parent == 0xff && !reader.At(0).IgnoreCollision && reader.At(1).Parent == 3 && reader.At(1).IgnoreCollision,
            "wire: each model's DObj composition (modelParents byte, ignore-collision bit) round-trips");
        rig.Check(bits, "wire: pose floats (-0, NaN payloads, denormals, extremes) round-trip bit-identically");
        rig.CheckEqual(reader.TableCount, 2, "wire: the reader holds one table per model");

        // Table once: past the repeat window and before the refresh, the names are gone and the packet is smaller.
        byte[] later = Build(writer, 1, 3, transport, owner, 1000 + Repeat + 100, body, weapon);
        rig.Check(Contains(first, body.Bones[3]) && Contains(first, body.Name), "wire: the first packet carries names");
        rig.Check(!Contains(later, body.Bones[3]) && !Contains(later, body.Name) && !Contains(later, weapon.Bones[1]),
            "wire: a later snapshot omits the model and bone names");
        rig.Check(later.Length < first.Length, "wire: a later snapshot is smaller than the table-bearing one");
        var (laterPreamble, laterKnown, laterConsumed) = Read(reader, later, 2);
        rig.Check(laterPreamble && laterKnown && laterConsumed && reader.At(0).Bones.AsSpan().SequenceEqual(body.Bones),
            "wire: a later snapshot resolves through the tables the reader already holds");

        // A definition is repeated for a short window after it was first sent: a client that skipped the first snapshot recovers.
        var repeatWriter = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        _ = Build(repeatWriter, 0, 1, transport, owner, 5000, body);
        byte[] repeated = Build(repeatWriter, 0, 1, transport, owner, 5050, body);
        var skipper = new T6PresentationWireReader();
        var repeatedRead = Read(skipper, repeated, 1);
        rig.Check(repeatedRead.Known && repeatedRead.Consumed, "wire: a definition inside the repeat window lets a reader that missed the first packet resolve it");

        // Unknown table (a late joiner, a lost packet): fail safe, the entity is skipped but its bytes are consumed.
        var late = new T6PresentationWireReader();
        var lateRead = Read(late, later, 2);
        rig.Check(lateRead.Preamble && !lateRead.Known && lateRead.Consumed && !late.At(0).Known && late.At(0).Name.Length == 0,
            "wire: unknown model ids fail safe without desynchronising the stream");
        // ...and recovers from the periodic refresh.
        byte[] refreshed = Build(writer, 1, 3, transport, owner, 1000 + Refresh, body, weapon);
        rig.Check(Contains(refreshed, body.Bones[3]), "wire: the full table is resent once per refresh interval");
        var recovered = Read(late, refreshed, 2);
        rig.Check(recovered.Known && recovered.Consumed, "wire: a reader without tables recovers on the refresh");

        // A new client in the slot (generation) or a new transport starts from the full table again.
        byte[] regenerated = Build(writer, 1, 4, transport, owner, 1000 + Refresh + 50, body, weapon);
        byte[] replaced = Build(writer, 1, 4, new object(), owner, 1000 + Refresh + 100, body, weapon);
        rig.Check(Contains(regenerated, body.Bones[3]) && Contains(replaced, body.Bones[3]),
            "wire: a changed client generation or transport restarts with the full table");

        // A new epoch (new game instance or database) invalidates every table the reader holds.
        var restarted = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        object restartOwner = new();
        _ = Build(restarted, 1, 3, transport, restartOwner, 1000, body, weapon);
        byte[] restartedLater = Build(restarted, 1, 3, transport, restartOwner, 1000 + Repeat + 100, body, weapon);
        var stale = new T6PresentationWireReader();
        _ = Read(stale, first, 2);
        rig.Check(stale.TableCount == 2, "wire: fixture reader holds the first writer's tables");
        var epochRead = Read(stale, restartedLater, 2);
        rig.Check(epochRead.Preamble && !epochRead.Known && epochRead.Consumed && stale.TableCount == 0,
            "wire: ids of an earlier epoch never resolve against a restarted writer's omitted tables");
        rig.Check(restarted.Epoch != writer.Epoch, "wire: a new writer starts a new epoch");

        // Version mismatch: ignored whole, nothing changes.
        byte[] wrongVersion = (byte[])later.Clone();
        BitConverter.GetBytes(6).CopyTo(wrongVersion, 0);
        var versioned = new T6PresentationWireReader();
        _ = Read(versioned, first, 2);
        var wrong = Read(versioned, wrongVersion, 2);
        rig.Check(!wrong.Preamble && versioned.TableCount == 2 && versioned.At(0).Known,
            "wire: a version mismatch ignores the packet and leaves the reader untouched");
        bool threw = false;
        try { T6PresentationWire.SkipPreamble(new BinaryReader(new MemoryStream(wrongVersion, writable: false))); }
        catch (InvalidDataException) { threw = true; }
        rig.Check(threw, "wire: the table-less skipper rejects an unsupported version");

        // The table-less skipper walks a packet whole (what the prediction entity-pose reader relies on).
        using (var skipInput = new BinaryReader(new MemoryStream(first, writable: false)))
        {
            T6PresentationWire.SkipPreamble(skipInput);
            _ = skipInput.ReadInt32();
            _ = skipInput.ReadInt32(); _ = skipInput.ReadInt32();
            for (int n = 0; n < 10; ++n) _ = skipInput.ReadSingle();
            _ = skipInput.ReadUInt32(); _ = skipInput.ReadInt32();
            for (int w = 0; w < 5; ++w) _ = skipInput.ReadUInt32();
            T6PresentationWire.SkipModels(skipInput, skipInput.ReadInt32());
            rig.Check(skipInput.BaseStream.Position == skipInput.BaseStream.Length, "wire: SkipPreamble/SkipModels consume exactly one packet");
        }

        // Buffer reuse: the staging arrays are the same instances across reads of the same bone count, and only grow.
        var buffers = new T6PresentationWireReader();
        _ = Read(buffers, first, 2);
        var positions = buffers.At(0).Positions;
        var rotations = buffers.At(0).Rotations;
        var weaponPositions = buffers.At(1).Positions;
        _ = Read(buffers, later, 2);
        rig.Check(ReferenceEquals(positions, buffers.At(0).Positions) && ReferenceEquals(rotations, buffers.At(0).Rotations) &&
            ReferenceEquals(weaponPositions, buffers.At(1).Positions), "wire: receive buffers are reused across reads of the same bone count");
        var big = MakeSpec(random, 0x3000, "big", 40);
        var growWriter = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        _ = Read(buffers, Build(growWriter, 2, 1, transport, owner, 0, big, weapon), 2);
        var grown = buffers.At(0).Positions;
        rig.Check(grown.Length >= 40 && !ReferenceEquals(grown, positions), "wire: a larger pose grows the buffer");
        _ = Read(buffers, Build(growWriter, 2, 1, transport, owner, 50, body, weapon), 2);
        rig.Check(ReferenceEquals(grown, buffers.At(0).Positions), "wire: a smaller pose reuses the grown buffer");

        // UndoFinish: a packet that was not sent leaves its recipient's state as it was, so the definitions it carried are owed again.
        var undoWriter = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        _ = Build(undoWriter, 1, 3, transport, owner, 5000, body, weapon);
        undoWriter.UndoFinish(0);                                // another recipient's packet was not the one dropped: nothing changes
        byte[] notUndone = Build(undoWriter, 1, 3, transport, owner, 5000 + Repeat + 100, body, weapon);
        rig.Check(!Contains(notUndone, body.Bones[3]) && !Contains(notUndone, body.Name),
            "wire: undoing another recipient's packet leaves the definitions sent");
        var undone = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        _ = Build(undone, 1, 3, transport, owner, 5000, body, weapon);
        undone.UndoFinish(1);
        byte[] resent = Build(undone, 1, 3, transport, owner, 5000 + Repeat + 100, body, weapon);
        rig.Check(Contains(resent, body.Bones[3]) && Contains(resent, weapon.Name), "wire: definitions of a dropped packet are sent again by the next one");
        var resentRead = Read(new T6PresentationWireReader(), resent, 2);
        rig.Check(resentRead.Preamble && resentRead.Known && resentRead.Consumed, "wire: the packet after a dropped one decodes on a reader that held no table");
        undone.UndoFinish(1);                                    // a second undo has nothing left to take back
        // the refresh schedule is restored too: the dropped packet was the full one, so the next one is still a full one
        var schedule = new T6PresentationWireWriter(Slots, Refresh, Repeat);
        _ = Build(schedule, 1, 3, transport, owner, 5000, body, weapon);
        _ = Build(schedule, 1, 3, transport, owner, 6000, body, weapon);        // the refresh: a full packet
        schedule.UndoFinish(1);
        byte[] rescheduled = Build(schedule, 1, 3, transport, owner, 6100, body, weapon);
        rig.Check(Contains(rescheduled, body.Bones[3]), "wire: a dropped refresh packet leaves the refresh due");

        // v10 derived records (Docs/T6ClientAnimation.md): animation numbers and attachment instead of poses, and with poses (compare).
        foreach (bool withPoses in new[] { false, true })
        {
            var derivedWriter = new T6PresentationWireWriter(Slots, Refresh, Repeat);
            var derivedBody = derivedWriter.Begin(1, 3, transport, owner, 100);
            derivedBody.Write(1);
            derivedBody.Write(7); derivedBody.Write(1);
            for (int n = 0; n < 10; ++n) derivedBody.Write((float)n);
            derivedBody.Write(4u); derivedBody.Write(1);
            for (int w = 0; w < 5; ++w) derivedBody.Write(0u);
            derivedBody.Write(2);
            for (int m = 0; m < 2; ++m)
            {
                var spec = m == 0 ? body : weapon;
                int id = derivedWriter.Define(spec.Header, spec.Name, spec.Bones);
                derivedBody.Write(id); derivedBody.Write(m == 0 ? (byte)0xff : (byte)3); derivedBody.Write(false);
                derivedBody.Write(spec.Bones.Length | T6PresentationWire.DerivedInfo | (withPoses ? 0 : T6PresentationWire.PoseOmitted) |
                    (m == 1 ? T6PresentationWire.ExplicitAttach : 0));
                derivedBody.Write((short)0x412); derivedBody.Write((short)-3);
                if (m == 1) { for (int n = 0; n < 7; ++n) derivedBody.Write(n + 0.5f); }
                for (int b = 0; withPoses && b < spec.Bones.Length; ++b)
                {
                    derivedBody.Write(spec.Positions[b].X); derivedBody.Write(spec.Positions[b].Y); derivedBody.Write(spec.Positions[b].Z);
                    derivedBody.Write(spec.Rotations[b].X); derivedBody.Write(spec.Rotations[b].Y); derivedBody.Write(spec.Rotations[b].Z); derivedBody.Write(spec.Rotations[b].W);
                }
            }
            using var derivedStream = new MemoryStream();
            using var derivedOutput = new BinaryWriter(derivedStream);
            derivedWriter.Finish(derivedOutput);
            derivedOutput.Flush();
            byte[] derivedPacket = derivedStream.ToArray();
            var derivedReader = new T6PresentationWireReader();
            var derivedRead = Read(derivedReader, derivedPacket, 2);
            string kind = withPoses ? "with poses" : "without poses";
            rig.Check(derivedRead.Preamble && derivedRead.Known && derivedRead.Consumed, $"wire: a derived record {kind} decodes whole");
            rig.Check(derivedReader.At(0).Derived && derivedReader.At(0).HasPoses == withPoses && derivedReader.At(0).Legs == 0x412 &&
                derivedReader.At(0).Torso == -3 && derivedReader.At(0).Count == body.Bones.Length, $"wire: a derived record {kind} carries the animation numbers and the bone count");
            rig.Check(derivedReader.At(1).AttachRotation.W == 3.5f && derivedReader.At(1).AttachTranslation.Z == 6.5f &&
                derivedReader.At(0).AttachRotation == Quaternion.Identity, $"wire: a derived record {kind} carries its explicit attachment only");
            using var derivedSkip = new BinaryReader(new MemoryStream(derivedPacket, writable: false));
            T6PresentationWire.SkipPreamble(derivedSkip);
            _ = derivedSkip.ReadInt32(); _ = derivedSkip.ReadInt32(); _ = derivedSkip.ReadInt32();
            for (int n = 0; n < 10; ++n) _ = derivedSkip.ReadSingle();
            _ = derivedSkip.ReadUInt32(); _ = derivedSkip.ReadInt32();
            for (int w = 0; w < 5; ++w) _ = derivedSkip.ReadUInt32();
            T6PresentationWire.SkipModels(derivedSkip, derivedSkip.ReadInt32());
            rig.Check(derivedSkip.BaseStream.Position == derivedSkip.BaseStream.Length, $"wire: SkipModels walks a derived record {kind} exactly");
        }
    }
}
