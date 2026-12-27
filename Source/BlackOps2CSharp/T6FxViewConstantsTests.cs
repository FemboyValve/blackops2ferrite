using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Ui;
using Ferrite.Managed;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    sealed class FxReleaseFault : IDisposable
    {
        internal bool FailOnce;
        internal int Releases;
        public void Dispose()
        {
            if (FailOnce) { FailOnce = false; throw new InvalidOperationException("fixture dependent release"); }
            ++Releases;
        }
    }
    [HudSuite("authored-fx-view-constants")]
    static void CheckAuthoredFxViewConstants(T6HudRig rig)
    {
        // Exercise the real publisher disposal loop with an injected owner-release
        // failure after one successful release. No native resource API is replaced.
        var owner = new T6FxSceneMaterials(new World(null), 1);
        rig.Check(!owner.LastProgramExternal, "T6FxSceneMaterials routes unconditionally through World.CreateIndexedProgram");
        var retained = (List<IDisposable>)typeof(T6FxSceneMaterials).GetField("programs",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(owner)!;
        var blocked = new FxReleaseFault { FailOnce = true }; var released = new FxReleaseFault();
        retained.Add(blocked); retained.Add(released);
        bool partial = false;
        try { owner.Dispose(); } catch (InvalidOperationException) { partial = true; }
        bool rejectsCapture = false;
        try { owner.Capture(null!, null!, null!, 0, []); } catch (ObjectDisposedException) { rejectsCapture = true; }
        rig.Check(partial && rejectsCapture && released.Releases == 1 && blocked.Releases == 0 && retained.Count == 1,
            "partial FX retirement rejects new capture and preserves failed release ownership");
        owner.Dispose(); owner.Dispose();
        rig.Check(blocked.Releases == 1 && released.Releases == 1 && retained.Count == 0,
            "FX retirement retries only the retained dependency and remains idempotent");
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        var roots = new List<uint>();
        foreach (string name in new[] { "frag_grenade_mp", "mk48_mp", "mp7_mp", "hamr_mp" })
        {
            var def = game.WeaponDefs.Def(game.G_GetWeaponForFullName(name));
            roots.Add(def.viewFlashEffect); roots.Add(def.worldFlashEffect); roots.Add(def.projTrailEffect);
        }
        var assets = new T6UiAssets(game.Database);
        var materials = T6FxMaterials.Capture(assets, T6FxGraph.Capture(game.Database.Memory, roots.ToArray()));
        foreach (var material in materials.Captured.Values)
        {
            var source = assets.MaterialAt(material.Header);
            var selected = source.Technique(3)!;
            rig.Check(material.TechniqueType == selected.Type && material.TechniqueName == selected.Name &&
                material.TechniqueFlags == selected.Flags,
                "authored FX captures exact selected emissive technique identity and flags");
            uint set = game.Database.Memory.U32(material.Header + L.Material.field8_0x5c);
            uint technique = game.Database.Memory.U32(set + L.MaterialTechniqueSet.techniques + 3 * 4);
            uint flagAddress = technique + L.MaterialTechnique.flags;
            ushort originalFlags = game.Database.Memory.U16(flagAddress);
            try
            {
                BinaryPrimitives.WriteUInt16LittleEndian(game.Database.Memory.Span(flagAddress, 2), (ushort)(originalFlags ^ 0x100));
                rig.Check(material.TechniqueFlags == originalFlags && source.Technique(3)!.Flags != material.TechniqueFlags,
                    "captured cloud velocity-axis flag survives original zone metadata overwrite");
            }
            finally { BinaryPrimitives.WriteUInt16LittleEndian(game.Database.Memory.Span(flagAddress, 2), originalFlags); }
        }
        var globals = new Dictionary<int, Vector4>();
        foreach (int code in new[] { 123, 49, 47, 48, 51, 52, 50, 40 }) globals.Add(code, new(code, code + 1, code + 2, code + 3));
        var frame = new T6FxViewConstants(Matrix4x4.CreateTranslation(11, 22, 33), globals);
        globals[40] = new(999); // owned frame must survive caller overwrite
        int feathered = 0, fogged = 0;
        foreach (var material in materials.Captured.Values)
        foreach (var pass in material.Passes)
        {
            var capture = frame.Capture(pass);
            rig.Check(capture.Layout.All(c => c.ByteCount == T6FxViewConstants.SourceBufferSizes[c.ShaderRegister]), "FX uses source full cbuffer sizes, not sparse argument extent");
            var vs = Array.FindIndex(capture.Layout, c => c.Stage == WorldProgramStage.Vertex && c.ShaderRegister == 0);
            rig.Check(vs >= 0 && capture.Data[vs].ViewProjectionOffset == 576 && capture.Data[vs].TransposeViewProjection, "actual source transpose VP code229 register mapping");
            int ps = Array.FindIndex(capture.Layout, c => c.Stage == WorldProgramStage.Pixel && c.ShaderRegister == 0);
            if (ps >= 0)
            {
                ++feathered;
                rig.Check(capture.Data[ps].RenderTargetSizeOffset == 1520 && BinaryPrimitives.ReadSingleLittleEndian(capture.Data[ps].Bytes.Span.Slice(928, 4)) == 40,
                    "authored zfeather receives original implicit owned ZNEAR and actual-view size patch");
                bool absent = false;
                try { new T6FxViewConstants(Matrix4x4.Identity, new Dictionary<int, Vector4>()).Capture(pass); }
                catch (InvalidDataException) { absent = true; }
                rig.Check(absent, "missing shader-read implicit frame globals rejected, never zero-defaulted");
            }
            if (T6FxViewConstants.Reflect(pass.Vertex.Bytecode).SelectMany(b => b.Used).Any(f => f.Name == "fogConsts"))
            {
                ++fogged;
                rig.Check(BinaryPrimitives.ReadSingleLittleEndian(capture.Data[vs].Bytes.Span.Slice(432, 4)) == 47,
                    "actual smoke DXBC implicit fog mapping supplied from owned frame");
            }
        }
        rig.Check(materials.Captured.Count == 10 && feathered == 7 && fogged == 3, "actual Raid material shader requirements census");
        bool malformed = false;
        try { T6FxViewConstants.Reflect(new byte[32]); } catch (InvalidDataException) { malformed = true; }
        rig.Check(malformed, "malformed DXBC cannot create an apparently valid FX constant layout");
        var resolvers = T6FxMaterials.CaptureFloatZResolvers(assets);
        rig.Check(resolvers.Captured.Count == 5 && resolvers.Captured.Values.All(m => m.Passes.Count > 0), "captures all real original FLOATZ sample-count resolver materials");
        foreach (var resolver in resolvers.Captured.Values)
        foreach (var pass in resolver.Passes)
        {
            // Reflect actual programs rather than replacing them with a test shader.
            var reflection = T6FxViewConstants.Reflect(pass.Vertex.Bytecode).Concat(T6FxViewConstants.Reflect(pass.Pixel.Bytecode));
            Console.WriteLine("FLOATZ " + resolver.Name + " " + pass.Vertex.Sha256 + " " + pass.Pixel.Sha256 + " " +
                string.Join(";", reflection.SelectMany(b => b.Used.Select(f => $"b{b.Register}:{f.Name}@{f.Offset}/{f.Size}"))));
            if (Environment.GetEnvironmentVariable("T6_FX_RESOLVER_EVIDENCE_DIR") is { Length: > 0 } evidenceDirectory)
            {
                Directory.CreateDirectory(evidenceDirectory);
                File.WriteAllBytes(Path.Combine(evidenceDirectory, pass.Vertex.Sha256 + ".vs.dxbc"), pass.Vertex.Bytecode.ToArray());
                File.WriteAllBytes(Path.Combine(evidenceDirectory, pass.Pixel.Sha256 + ".ps.dxbc"), pass.Pixel.Bytecode.ToArray());
                File.WriteAllText(Path.Combine(evidenceDirectory, pass.Pixel.Sha256 + ".json"),
                    System.Text.Json.JsonSerializer.Serialize(new { resolver.Name, pass.Vertex.Sha256,
                        Arguments = pass.Dynamic.Concat(pass.Stable).Select(a => new { a.Type, a.Location, a.Size, a.Buffer, a.Value }) }));
            }
            rig.Check(pass.Dynamic.Concat(pass.Stable).Any(a => a.Type == T6MaterialArgumentType.CodePixelSampler), "original FLOATZ resolver owns an actual code depth sampler");
        }
        // Per-view FLOATZ producer contract (SceneLinearDepth -> retail FLOATZ zNear.x / linearDepth).
        var floatZTexDesc = T6FxFloatZProducer.TextureDescription();
        rig.Check(floatZTexDesc.Format == WorldViewTextureFormat.R32Float && floatZTexDesc.ViewRelative &&
            floatZTexDesc.Width == 1 && floatZTexDesc.Height == 1 && floatZTexDesc.Denominator == 1,
            "FLOATZ producer declares a 1:1 view-relative R32Float target");
        var floatZProgDesc = T6FxFloatZProducer.ProgramDescription();
        var floatZPsRefl = T6FxViewConstants.Reflect(T6FxFloatZProducer.PixelShaderDxbc);
        var floatZVsRefl = T6FxViewConstants.Reflect(T6FxFloatZProducer.VertexShaderDxbc);
        rig.Check(floatZProgDesc.BytecodeFormat == WorldShaderBytecodeFormat.Dxbc &&
            !floatZProgDesc.DepthEnabled && !floatZProgDesc.DepthWrite &&
            floatZProgDesc.Cull == WorldProgramCull.None &&
            floatZProgDesc.DepthEncoding == WorldProgramDepthEncoding.InvocationProjection &&
            floatZProgDesc.Constants.Count == 1 && floatZProgDesc.Constants[0].Stage == WorldProgramStage.Pixel &&
            floatZProgDesc.Constants[0].ShaderRegister == 0 && floatZProgDesc.Constants[0].ByteCount == 16 &&
            floatZProgDesc.Textures.Count == 1 && floatZProgDesc.Textures[0].PerView &&
            floatZProgDesc.Textures[0].Stage == WorldProgramStage.Pixel && floatZProgDesc.Textures[0].ShaderRegister == 0 &&
            floatZVsRefl.Count == 0 && floatZPsRefl.Count == 1 && floatZPsRefl[0].Register == 0 &&
            floatZPsRefl[0].Used.Any(f => f.Name == "zNearParams" && f.Offset == 0 && f.Size == 16),
            "FLOATZ producer SM4.0 DXBC program reflects exact b0 zNearParams and per-view t0 SceneLinearDepth");
        float zNearX = 4f * 0.984375f;
        foreach (float depth in new[] { 4f, 12.5f, 120f, 1024f, 16384f })
        {
            float encoded = T6FxFloatZProducer.EncodeFloatZ(depth, zNearX);
            float reconstructed = zNearX / MathF.Abs(encoded);
            rig.Check(encoded > 0f && MathF.Abs(reconstructed - depth) / depth < 1e-6f,
                $"FLOATZ encoding inverts retail zfeather zNear.x / |floatZ| for linearDepth={depth}");
        }
        rig.Check(T6FxFloatZProducer.EncodeFloatZ(float.PositiveInfinity, zNearX) == 0f &&
            T6FxFloatZProducer.EncodeFloatZ(float.NaN, zNearX) == 0f &&
            T6FxFloatZProducer.EncodeFloatZ(0f, zNearX) == 0f &&
            T6FxFloatZProducer.EncodeFloatZ(-10f, zNearX) == 0f,
            "FLOATZ encoding maps sky (+Inf), NaN, zero and negative depths to 0.0 (full feather)");
        var stubTex = (WorldViewTexture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldViewTexture));
        var stubProg = (WorldIndexedProgram)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldIndexedProgram));
        var passDesc = T6FxFloatZProducer.PassDescription(stubTex, stubProg, zNearX);
        rig.Check(passDesc.Phase == WorldViewPhase.AfterOpaque &&
            passDesc.Operation == WorldViewPassOperation.IndexedDraw &&
            passDesc.Output.Source == WorldViewTextureSource.Owned && ReferenceEquals(passDesc.Output.Texture, stubTex) &&
            passDesc.OutputLoad == WorldViewOutputLoad.Clear &&
            passDesc.Bindings.Count == 1 && passDesc.Bindings[0].Binding == 0 &&
            passDesc.Bindings[0].Input.Source == WorldViewTextureSource.SceneLinearDepth &&
            passDesc.Draw is { Constants.Count: 1 } &&
            BinaryPrimitives.ReadSingleLittleEndian(passDesc.Draw.Constants[0].Bytes.Span.Slice(0, 4)) == zNearX,
            "FLOATZ view pass binds SceneLinearDepth in AfterOpaque and packs zNear.x into b0");
        using var nullProducer = new T6FxFloatZProducer(new World(null));
        rig.Check(nullProducer.TryEnsure(zNearX) is null, "FLOATZ producer degrades cleanly when host lacks view-pass support");
        nullProducer.Dispose();
    }
}
