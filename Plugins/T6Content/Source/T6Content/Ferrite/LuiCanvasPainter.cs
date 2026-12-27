using System.Numerics;
using Ferrite.Managed;
using T6.Content.Ui;

namespace T6.Content.FerriteUi;

/// <summary>
/// Replays the passes of a <see cref="LuiCanvasRenderSink"/> frame on a Ferrite <see cref="Canvas"/> and owns what they
/// sample: the UI textures (one upload per <see cref="LuiTextureKey"/>, decoded with <see cref="T6UiAssets.DecodeImage"/>),
/// the retail render targets as canvas render targets (<see cref="TextureLibrary.CreateRenderTarget"/>, re-created
/// when the sink's size for them changes) and the UI materials of the transcribed special shaders (one per shader and
/// blend mode). Must be used on the engine's main thread inside a paint.
/// </summary>
internal sealed class LuiCanvasPainter : IDisposable
{
    readonly Dictionary<LuiTextureKey, Texture?> textures_ = [];
    readonly Dictionary<int, (Texture Texture, int Width, int Height)> targets_ = [];
    readonly Dictionary<(LuiSpecialShader Shader, MaterialBlendMode Blend), UiMaterialInstance?> materials_ = [];
    readonly HashSet<string> reported_ = new(StringComparer.Ordinal);
    readonly Action<string> report_;
    readonly Dictionary<int, UiTextureSnapshot> outputSnapshots_ = [];

    public LuiCanvasPainter(Action<string> report) => report_ = report;

    /// <summary>
    /// Paints the sink's executed frame: every render-target pass in order into its canvas render target, then the
    /// frame's draws. Frame coordinates are LUI display pixels (the sink's display size); a canvas of another size
    /// scales them (the LUI root keeps the size it booted with, like retail until a vid_restart).
    /// </summary>
    public void Paint(Canvas canvas, T6UiAssets assets, LuiCanvasRenderSink sink)
    {
        using var profile = Profiler.Scope(global::T6.Content.ContentProfileScopes.LuiCanvasReplay);
        outputSnapshots_.Clear();
        int displayWidth = sink.DisplayWidth, displayHeight = sink.DisplayHeight;
        var scale = new Vector2(canvas.Size.X / displayWidth, canvas.Size.Y / displayHeight);
        bool scaled = scale != Vector2.One;
        if (scaled)
            ReportOnce("scale", $"T6 front end: the LUI root was built for {displayWidth}x{displayHeight}; the " +
                                $"{canvas.Size.X}x{canvas.Size.Y} viewport scales it (LUI is not re-laid out on resize)");
        foreach (var pass in sink.Passes)
        {
            if (pass.Target == LuiRenderTargets.Frame)
            {
                if (scaled)
                    canvas.PushTransform(Matrix3x2.CreateScale(scale));
                try
                {
                    PaintDraws(canvas, assets, sink, pass.Draws, LuiRenderTargets.Frame);
                }
                finally
                {
                    if (scaled)
                        canvas.PopTransform();
                }
                continue;
            }
            if (TargetFor(sink, pass.Target) is not { } target)
                continue;   // reported by TargetFor
            Color? clear = pass.Clear is { } c ? Color.FromFloats(c.X, c.Y, c.Z, c.W) : null;
            canvas.PushRenderTarget(target, clear);
            try
            {
                PaintDraws(canvas, assets, sink, pass.Draws, pass.Target);
            }
            finally
            {
                canvas.PopRenderTarget();
            }
        }
        canvas.Blend = BlendMode.Alpha;
        outputSnapshots_.Clear();
    }

    void PaintDraws(Canvas canvas, T6UiAssets assets, LuiCanvasRenderSink sink, List<LuiCanvasDraw> draws, int target)
    {
        foreach (var draw in draws)
        {
            if (draw.CaptureOutput is { } snapshotIndex)
            {
                outputSnapshots_.Add(snapshotIndex, canvas.CaptureOutput());
                continue;
            }
            if (draw.SpecialMaterial is { } special)
            {
                PaintSpecial(canvas, assets, sink, draw, special);
                continue;
            }
            Texture? texture = draw.Texture is { } key ? TextureFor(assets, sink, key) : null;
            if (draw.Texture is not null && texture is null)
                continue;   // reported by TextureFor
            canvas.Blend = draw.Blend;
            if (draw.Clips is null)
            {
                canvas.DrawTriangles(draw.Vertices, draw.Indices, texture);
                continue;
            }
            foreach (var clip in draw.Clips)
            {
                canvas.PushClip(new Vector2(clip.X0, clip.Y0), new Vector2(clip.Width, clip.Height));
                canvas.DrawTriangles(draw.Vertices, draw.Indices, texture);
                canvas.PopClip();
            }
        }
    }

    // A special-shader draw: the UI material of (shader, blend) with this draw's parameter values.
    void PaintSpecial(Canvas canvas, T6UiAssets assets, LuiCanvasRenderSink sink, LuiCanvasDraw draw, LuiMaterialDraw special)
    {
        var binding = special.Binding;
        UiMaterialInstance? instance = MaterialFor(binding);
        if (instance is null)
            return;   // reported by MaterialFor
        var shader = binding.Shader;
        for (int register = 0; register < shader.Constants.Count; ++register)
            instance.SetVectorParameterValue(shader.Constants[register].Name,
                new Vector4(special.Constants[register * 4], special.Constants[register * 4 + 1],
                            special.Constants[register * 4 + 2], special.Constants[register * 4 + 3]));
        for (int slot = 0; slot < shader.Textures.Count; ++slot)
        {
            if (special.Textures[slot].OutputSnapshot is { } snapshotIndex)
            {
                if (!outputSnapshots_.TryGetValue(snapshotIndex, out var snapshot))
                    throw new InvalidOperationException("The source resolved-scene snapshot was not published before its pass.");
                instance.SetSnapshotTextureParameterValue(shader.Textures[slot].Name, snapshot, binding.Textures[slot].Sampler);
                continue;
            }
            Texture? texture = TextureFor(assets, sink, special.Textures[slot]);
            if (texture is null)
                return;   // reported by TextureFor
            instance.SetTextureParameterValue(shader.Textures[slot].Name, texture, binding.Textures[slot].Sampler);
        }
        if (draw.Clips is null)
        {
            canvas.DrawMaterial(instance, draw.Vertices, draw.Indices);
            return;
        }
        foreach (var clip in draw.Clips)
        {
            canvas.PushClip(new Vector2(clip.X0, clip.Y0), new Vector2(clip.Width, clip.Height));
            canvas.DrawMaterial(instance, draw.Vertices, draw.Indices);
            canvas.PopClip();
        }
    }

    UiMaterialInstance? MaterialFor(LuiSpecialBinding binding)
    {
        var key = (binding.Shader, binding.Blend);
        if (materials_.TryGetValue(key, out var instance) && (instance is null || instance.Parent.IsValid))
            return instance;
        instance = null;
        try
        {
            var parameters = new List<MaterialParameter>();
            parameters.AddRange(binding.Shader.Constants.Select(c => MaterialParameter.Vector(c.Name)));
            parameters.AddRange(binding.Shader.Textures.Select(t => MaterialParameter.Texture(t.Name)));
            var material = Engine.UiMaterials.Create(new UiMaterialDescription
            {
                Name = $"{binding.Shader.ZoneName} ({binding.Blend})",
                PixelShader = binding.Shader.Hlsl,
                EntryPoint = "Main",
                VertexShader = binding.Shader.VertexHlsl,
                VertexEntryPoint = "MainVS",
                CustomizedUVs = binding.Shader.CustomizedUVs,
                BlendMode = binding.Blend,
                Parameters = parameters,
            });
            instance = material.CreateInstance();
        }
        catch (InvalidOperationException error)
        {
            ReportOnce("shader:" + key, $"T6 front end: the UI material for {binding.Shader.ZoneName} ({binding.Blend}) " +
                                        $"could not be created; its draws are skipped: {error.Message}");
        }
        materials_[key] = instance;
        return instance;
    }

    // A retail render target as a canvas render target of the sink's size for it (re-created on a size change, e.g.
    // after a UI3D re-init).
    Texture? TargetFor(LuiCanvasRenderSink sink, int target)
    {
        var (width, height) = sink.TargetSize(target);
        if (width <= 0 || height <= 0)
        {
            ReportOnce("target:" + target, $"T6 front end: render target {target} has no size; its passes are skipped");
            return null;
        }
        if (targets_.TryGetValue(target, out var existing) && existing.Texture.IsValid && existing.Width == width &&
            existing.Height == height)
            return existing.Texture;
        if (targets_.TryGetValue(target, out existing))
            existing.Texture.Dispose();
        try
        {
            var texture = Engine.Textures.CreateRenderTarget(width, height);
            targets_[target] = (texture, width, height);
            return texture;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            targets_.Remove(target);
            ReportOnce("target:" + target, $"T6 front end: render target {target} ({width}x{height}) could not be created: {error.Message}");
            return null;
        }
    }

    Texture? TextureFor(T6UiAssets assets, LuiCanvasRenderSink sink, LuiTextureKey key)
    {
        if (key.RenderTarget != LuiRenderTargets.None)
            return TargetFor(sink, key.RenderTarget);
        if (textures_.TryGetValue(key, out var texture) && (texture is null || texture.IsValid))
            return texture;
        texture = null;
        try
        {
            T6WindowPump.Service();   // the first paint decodes the screen's images one by one on the engine's thread
            var image = assets.DecodeImage(key.Image);
            if (image is null)
                ReportOnce("image:" + key.Image, $"T6 front end: image '{key.Image}' could not be decoded; its draws are skipped");
            else
                texture = Engine.Textures.FromRgba(Pixels(image.Rgba, key.FontCoverage), image.Width, image.Height,
                    key.Raw ? TextureAlpha.Premultiplied : TextureAlpha.Straight);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException)
        {
            ReportOnce("image:" + key.Image, $"T6 front end: image '{key.Image}' failed to load: {error.Message}");
        }
        textures_[key] = texture;
        return texture;
    }

    // sw4_2d_alphafont: the atlas (A8, sampled as (0, 0, 0, a)) contributes only its coverage; the colour is the
    // vertex colour, so the uploaded RGB is white.
    static byte[] Pixels(byte[] rgba, bool fontCoverage)
    {
        if (!fontCoverage)
            return rgba;
        var pixels = (byte[])rgba.Clone();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 1] = 255;
            pixels[i + 2] = 255;
        }
        return pixels;
    }

    void ReportOnce(string key, string message)
    {
        if (reported_.Add(key))
            report_(message);
    }

    /// <summary>Releases every texture, render target and material (valid only on the main thread inside an engine
    /// callback).</summary>
    public void Dispose()
    {
        foreach (var texture in textures_.Values)
            texture?.Dispose();
        textures_.Clear();
        foreach (var (texture, _, _) in targets_.Values)
            texture.Dispose();
        targets_.Clear();
        foreach (var instance in materials_.Values)
            instance?.Parent.Dispose();
        materials_.Clear();
    }
}
