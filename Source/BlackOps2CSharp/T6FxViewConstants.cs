using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Ferrite.Managed;
using T6.Content.Ui;

namespace T6.Game;

// R_SetCustomCodeConstants (008afc60), retail mapping tables ab35b8/ab36e0.
// Every shader-read global is mandatory; unused backing bytes may remain zero.
internal sealed class T6FxViewConstants
{
    internal static readonly int[] SourceBufferSizes = [2448, 1040, 512, 192];
    readonly Dictionary<int, Vector4> values;
    // Per frame: this instance is built once per rendered frame (T6ClientFxViewInputs.Build) and its constants never change
    // afterwards, so the bytes captured for one source pass are identical for every draw of that pass in the frame.
    readonly Dictionary<T6FxMaterials.Pass, (WorldProgramConstantLayout[] Layout, WorldProgramConstantData[] Data)> captured =
        new(ReferenceEqualityComparer.Instance);
    readonly float[] transposedSourceToRender;
    readonly bool[] definedScratch = new bool[SourceBufferSizes.Max()];
    internal Matrix4x4 SourceToRender { get; }
    internal T6FxViewConstants(Matrix4x4 sourceToRender, IReadOnlyDictionary<int, Vector4> ownedCodeValues)
    {
        if (ownedCodeValues.Count > 211) throw new InvalidDataException("FX source code constant budget exceeded.");
        SourceToRender = sourceToRender;
        values = ownedCodeValues.ToDictionary(p => p.Key, p => p.Value);
        foreach (var v in values.Values)
            if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z) || !float.IsFinite(v.W))
                throw new InvalidDataException("FX frame code constants must be finite.");
        foreach (float v in MatrixValues(sourceToRender))
            if (!float.IsFinite(v)) throw new InvalidDataException("FX source-to-render matrix must be finite.");
        transposedSourceToRender = MatrixValues(Matrix4x4.Transpose(sourceToRender));
    }
    /// <summary>The frame code constant <paramref name="code"/> (CONST_SRC_CODE_*) this frame was built with.</summary>
    internal bool TryGetCode(int code, out Vector4 value) => values.TryGetValue(code, out value);
    internal readonly record struct Field(string Name, int Offset, int Size);
    internal sealed record Buffer(int Register, int Size, IReadOnlyList<Field> Used);
    // The bytecode of a captured program is immutable, so its reflection is computed once per program, not per draw.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<T6FxMaterials.Program, IReadOnlyList<Buffer>> reflected = new();
    internal static IReadOnlyList<Buffer> Reflect(T6FxMaterials.Program program) =>
        reflected.TryGetValue(program, out var buffers) ? buffers : reflected.GetValue(program, p => Reflect(p.Bytecode));
    internal static IReadOnlyList<Buffer> Reflect(ReadOnlyMemory<byte> program)
    {
        if (program.Length > 2 * 1024 * 1024) throw new InvalidDataException("FX shader capture exceeds reflection budget.");
        byte[] bytes = program.ToArray();
        uint U(int offset) => offset >= 0 && offset <= bytes.Length - 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4)) : throw new InvalidDataException("Truncated FX DXBC reflection.");
        if (bytes.Length < 32 || !bytes.AsSpan(0, 4).SequenceEqual("DXBC"u8) || U(24) != bytes.Length || U(28) > 64)
            throw new InvalidDataException("FX requires a bounded original DXBC container.");
        int start = -1, length = 0;
        for (int i = 0; i < U(28); ++i)
        {
            int chunk = checked((int)U(32 + i * 4));
            int size = checked((int)U(chunk + 4));
            if (chunk < 0 || chunk > bytes.Length - 8 || size > bytes.Length - chunk - 8)
                throw new InvalidDataException("FX DXBC chunk exceeds capture.");
            if (bytes.AsSpan(chunk, 4).SequenceEqual("RDEF"u8)) { start = chunk + 8; length = size; }
        }
        if (start < 0) throw new InvalidDataException("FX original program lacks RDEF ownership evidence.");
        uint R(int offset) => offset >= 0 && offset <= length - 4 ? U(start + offset) : throw new InvalidDataException("FX RDEF range invalid.");
        string Name(uint offset)
        {
            int first = checked((int)offset), end = first;
            if (first < 0 || first >= length) throw new InvalidDataException("FX RDEF name outside capture.");
            while (end < length && bytes[start + end] != 0 && end - first < 512) ++end;
            if (end >= length || end - first >= 512) throw new InvalidDataException("FX RDEF name not terminated.");
            return Encoding.UTF8.GetString(bytes, start + first, end - first);
        }
        // Captured T6 SM4 uses 24-byte variable records. SM5 has 40-byte records.
        int major = (int)(R(16) >> 8 & 255), stride = major >= 5 ? 40 : 24;
        if (major is not (4 or 5) || R(0) > 4 || R(8) > 128) throw new InvalidDataException("Unsupported FX reflection schema.");
        var registers = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < R(8); ++i)
        {
            int binding = checked((int)R(12) + i * 32);
            if (R(binding + 4) == 0 && R(binding + 24) == 1)
                registers.Add(Name(R(binding)), checked((int)R(binding + 20)));
        }
        var result = new List<Buffer>();
        for (int i = 0; i < R(0); ++i)
        {
            int cb = checked((int)R(4) + i * 24);
            if (!registers.TryGetValue(Name(R(cb)), out int register)) continue;
            if (register < 0 || register >= 4 || R(cb + 4) > 256 || R(cb + 12) > SourceBufferSizes[register])
                throw new InvalidDataException("FX original constant buffer exceeds source layout.");
            var fields = new List<Field>();
            for (int v = 0; v < R(cb + 4); ++v)
            {
                int variable = checked((int)R(cb + 8) + v * stride);
                if ((R(variable + 12) & 2) == 0) continue; // D3D_SVF_USED
                int offset = checked((int)R(variable + 4)), size = checked((int)R(variable + 8));
                if (offset < 0 || size < 1 || offset > SourceBufferSizes[register] - size) throw new InvalidDataException("FX used field outside source buffer.");
                fields.Add(new(Name(R(variable)), offset, size));
            }
            result.Add(new(register, SourceBufferSizes[register], fields.AsReadOnly()));
        }
        return result.AsReadOnly();
    }
    static readonly IReadOnlyDictionary<string, int> Implicit = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["hdrControl0"] = 123, ["fogColor"] = 49, ["fogConsts"] = 47, ["fogConsts2"] = 48,
        ["sunFogDir"] = 51, ["sunFogColor"] = 52, ["sunFog"] = 50, ["zNear"] = 40
    };
    static bool IsVertexArgument(T6MaterialArgumentType type) =>
        type is T6MaterialArgumentType.MaterialVertexConst or T6MaterialArgumentType.LiteralVertexConst or T6MaterialArgumentType.CodeVertexConst;
    static bool IsPixelArgument(T6MaterialArgumentType type) =>
        type is T6MaterialArgumentType.MaterialPixelConst or T6MaterialArgumentType.LiteralPixelConst or T6MaterialArgumentType.CodePixelConst;
    /// <summary>The constant buffers of <paramref name="pass"/> for this frame. Memoised per pass (reference identity): the
    /// reflection of the pass's immutable bytecode and the packing of this frame's constants happen once per pass per frame;
    /// every draw of the pass shares the returned arrays, which the engine copies when a draw is published.</summary>
    internal (WorldProgramConstantLayout[] Layout, WorldProgramConstantData[] Data) Capture(T6FxMaterials.Pass pass)
    {
        if (captured.TryGetValue(pass, out var memo)) return memo;
        var layout = new List<WorldProgramConstantLayout>(); var data = new List<WorldProgramConstantData>();
        for (int stageIndex = 0; stageIndex < 2; ++stageIndex)
        {
            var stage = stageIndex == 0 ? WorldProgramStage.Vertex : WorldProgramStage.Pixel;
            foreach (var cb in Reflect(stage == WorldProgramStage.Vertex ? pass.Vertex : pass.Pixel))
            {
                byte[] bytes = new byte[cb.Size];
                definedScratch.AsSpan(0, cb.Size).Clear();
                int vp = -1, sizePatch = -1;
                void Define(int offset, int count) => definedScratch.AsSpan(offset, count).Fill(true);
                void Write(int offset, ReadOnlySpan<float> floats)
                {
                    if (offset < 0 || offset > bytes.Length - floats.Length * 4) throw new InvalidDataException("FX constant write outside buffer.");
                    for (int i = 0; i < floats.Length; ++i) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + i * 4, 4), floats[i]);
                    Define(offset, floats.Length * 4);
                }
                // pass.Dynamic then pass.Stable: the arguments that belong to this stage and buffer.
                for (int list = 0; list < 2; ++list)
                {
                    var arguments = list == 0 ? pass.Dynamic : pass.Stable;
                    for (int index = 0; index < arguments.Count; ++index)
                    {
                        var a = arguments[index];
                        if (a.Buffer != cb.Register || !(stage == WorldProgramStage.Vertex ? IsVertexArgument(a.Type) : IsPixelArgument(a.Type))) continue;
                        if (a.Size == 0 || a.Location > bytes.Length - a.Size) throw new InvalidDataException("FX source argument exceeds full buffer.");
                        if (a.Type is T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst)
                        {
                            int code = (int)(a.Value & 65535), first = (int)(a.Value >> 16 & 255), rows = (int)(a.Value >> 24);
                            if (code == 229 && stage == WorldProgramStage.Vertex && first == 0 && rows == 4 && a.Size == 64)
                            { vp = a.Location; Define(vp, 64); }
                            else if (code == 213 && first == 0 && rows == 4 && a.Size == 64)
                                Write(a.Location, transposedSourceToRender);
                            else if (code == 17 && rows == 1 && first == 0 && a.Size == 16)
                            { sizePatch = a.Location; Define(sizePatch, 16); }
                            else if (rows == 1 && first == 0 && a.Size == 16 && values.TryGetValue(code, out var value))
                                Write(a.Location, [value.X, value.Y, value.Z, value.W]);
                            else throw new InvalidDataException($"FX missing exact code constant {code}, row {first}/{rows}.");
                        }
                        else if (a.Constant is { } c && a.Size == 16) Write(a.Location, [c.X, c.Y, c.Z, c.W]);
                        else if (a.Literal is { Count: 4 } literal && a.Size == 16) Write(a.Location, [literal[0], literal[1], literal[2], literal[3]]);
                        else throw new InvalidDataException("FX material constant capture incomplete.");
                    }
                }
                for (int fieldIndex = 0; fieldIndex < cb.Used.Count; ++fieldIndex)
                {
                    var field = cb.Used[fieldIndex];
                    if (!definedScratch.AsSpan(field.Offset, field.Size).Contains(false)) continue;
                    if (Implicit.TryGetValue(field.Name, out int implicitCode) && values.TryGetValue(implicitCode, out var implicitValue) && field.Size <= 16)
                        Write(field.Offset, [implicitValue.X, implicitValue.Y, implicitValue.Z, implicitValue.W]);
                    else throw new InvalidDataException($"FX requires actual {stage} b{cb.Register} {field.Name} frame input.");
                }
                layout.Add(new(stage, cb.Register, cb.Size));
                data.Add(new(bytes) { ViewProjectionOffset = vp, TransposeViewProjection = true, RenderTargetSizeOffset = sizePatch });
            }
        }
        var result = (layout.ToArray(), data.ToArray());
        captured.Add(pass, result);
        return result;
    }
    static float[] MatrixValues(Matrix4x4 m) => [m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44];
}
