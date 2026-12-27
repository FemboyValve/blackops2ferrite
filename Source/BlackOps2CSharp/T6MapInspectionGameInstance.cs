using System.Globalization;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>Developer world viewer. Owns only a camera and viewport input, never a T6 client/server.</summary>
public sealed class T6MapInspectionGameInstance : GameInstance, IViewportClient
{
    readonly HashSet<int> held = [];
    string map = "";
    string status = "Preparing static inspection";
    Vector3 position = new(0, 0, 256);
    float pitch, yaw;
    Vector2? pointer;
    bool ready, dirty;
    bool awaitingUnload, smoke;
    int remainingCycles;
    double settledSince;
    ulong lastLoadedGeneration;
    bool failureProbe, failureIssued, recoveryPending, failureRecovered;
    // The world fog of the viewer camera (T6ViewWorldFog): bank 1 (no client script sets another), refdef time from the
    // real clock. Placing the camera (the world becoming ready) is a teleport; moving it is continuous.
    T6ViewWorldFog? worldFog;
    bool worldFogTeleported;
    (short Volume, short Modifier) worldFogLogged = (short.MinValue, short.MinValue);
    Texture? statusAtlas;
    BitmapFont? statusFont;

    public InputMode InputMode => InputMode.UiOnly;
    public bool ShowCursor => true;

    protected override void OnInit()
    {
        map = Environment.GetEnvironmentVariable(T6ContentPlugin.StaticInspectionMapVariable)
            ?? throw new InvalidOperationException("Use Tools/InspectZombiesMap.ps1 to select an explicit inspection map.");
        if (map == "zm_nuked")
        {
            // Decoded MapEnts info_intermission (guid 7BF087B9). This is a viewing position, not a gameplay spawn.
            position = new(296, -512, 104);
            yaw = 120;
        }
        string? camera = Environment.GetEnvironmentVariable("T6_STATIC_INSPECTION_CAMERA");
        if (!string.IsNullOrWhiteSpace(camera))
        {
            string[] parts = camera.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 5) throw new InvalidOperationException("Inspection camera requires x y z pitch yaw.");
            float[] values = parts.Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            if (values.Any(value => !float.IsFinite(value)) || values[3] is < -89 or > 89)
                throw new InvalidOperationException("Inspection camera values must be finite; pitch must be -89..89.");
            position = new(values[0], values[1], values[2]);
            pitch = values[3]; yaw = values[4];
        }
        string? cycles = Environment.GetEnvironmentVariable("T6_STATIC_INSPECTION_CYCLES");
        if (!string.IsNullOrEmpty(cycles))
        {
            if (!int.TryParse(cycles, out remainingCycles) || remainingCycles is < 1 or > 3)
                throw new InvalidOperationException("Inspection cycles must be 1..3.");
            smoke = true;
        }
        failureProbe = Environment.GetEnvironmentVariable("T6_STATIC_INSPECTION_FAILURE_PROBE") == "1";
        if (failureProbe && !smoke) throw new InvalidOperationException("Failure probe requires inspection cycles.");
        // The provider validates the exact immutable map/group tuple before any zone is loaded.
        Engine.Viewport.SetClient(this);
        Log($"T6 static inspection: {map}; no gameplay pawn, listen server, GSC or CSC startup.");
        Engine.OpenLevel(map);
    }

    protected override void OnPreLoadMap(string level)
    {
        ready = false;
        held.Clear();
        pointer = null;
        InspectionWorldProgramsOwner.ClearPendingFog();
        status = $"Loading {level}";
    }
    protected override void OnLoadProgress(string level, float progress, string detail) => status = $"Loading {level}: {detail}";
    protected override void OnLoadFailed(string level, string reason)
    {
        ready = false;
        status = $"Load failed: {reason}. R retries; Escape closes.";
        Log(status);
        if (failureProbe && failureIssued && !failureRecovered && level == "__t6_inspection_missing__")
        {
            recoveryPending = true;
            Log("T6 static inspection expected missing-world failure; viewport remains registered; recovering.");
        }
        else if (smoke)
        {
            smoke = false;
            Log("T6 static inspection lifecycle smoke failed.");
            Engine.Quit();
        }
    }
    protected override void OnPostLoadMap(string level)
    {
        if (level != map || !Engine.HasWorld || Engine.WorldGeneration <= lastLoadedGeneration)
            throw new InvalidOperationException("Inspection world publication must match the request and advance its generation.");
        lastLoadedGeneration = Engine.WorldGeneration;
        worldFog = T6ContentPlugin.ReadStaticInspectionWorld(T6ViewWorldFog.Capture);
        worldFog?.Initialize(position);
        if (worldFog is { } volumes && Environment.GetEnvironmentVariable("T6_STATIC_INSPECTION_FOG_VOLUMES") == "1")
            for (int i = 0; i < volumes.VolumeCount; ++i)
            {
                var volume = volumes.VolumeAt(i);
                Log(string.Create(CultureInfo.InvariantCulture,
                    $"T6 world fog volume {i}: control=0x{volume.Control:x} fogColor={volume.WorldFog.FogColor} halfDist={volume.WorldFog.HalfDist} planes={string.Join(' ', volumes.VolumePlanes(i).ToArray())}"));
            }
        worldFogTeleported = true;
        worldFogLogged = (short.MinValue, short.MinValue);
        ready = true;
        dirty = true;
        settledSince = Engine.RealTime;
        if (failureIssued) failureRecovered = true;
        status = $"{map} static inspection | WASD move, Q/E down/up, arrows look, right-drag look, Shift fast, R reload, Escape close";
        Log($"T6 static inspection world ready: {level}; generation={Engine.WorldGeneration}; gameplayStarted=false.");
    }
    protected override void OnTick(double deltaSeconds)
    {
        if (recoveryPending)
        {
            recoveryPending = false;
            Engine.OpenLevel(map);
            return;
        }
        if (awaitingUnload && !Engine.HasWorld)
        {
            if (Engine.WorldGeneration <= lastLoadedGeneration)
                throw new InvalidOperationException("Inspection unload did not retire the published world generation.");
            awaitingUnload = false;
            Log($"T6 static inspection empty world: generation={Engine.WorldGeneration}; reopening {map}.");
            Engine.OpenLevel(map);
            return;
        }
        if (!ready || !Engine.HasWorld) return;
        float dt = (float)Math.Clamp(deltaSeconds, 0, .1);
        float oldPitch = pitch, oldYaw = yaw;
        yaw += (Axis(Keys.Right, Keys.Left)) * 75 * dt;
        pitch = Math.Clamp(pitch + Axis(Keys.Down, Keys.Up) * 75 * dt, -89, 89);
        float a = yaw * MathF.PI / 180;
        Vector3 move = new Vector3(MathF.Cos(a), MathF.Sin(a), 0) * Axis(Keys.W, Keys.S)
            + new Vector3(MathF.Sin(a), -MathF.Cos(a), 0) * Axis(Keys.D, Keys.A)
            + Vector3.UnitZ * Axis(Keys.E, Keys.Q);
        if (move.LengthSquared() > 0)
        {
            position += Vector3.Normalize(move) * (held.Contains(Keys.LeftShift) || held.Contains(Keys.RightShift) ? 1200 : 300) * dt;
            dirty = true;
        }
        if (oldPitch != pitch || oldYaw != yaw) dirty = true;
        if (dirty)
        {
            Engine.ExecuteCommand(string.Create(CultureInfo.InvariantCulture,
                $"bench_camera {position.X:R} {position.Y:R} {position.Z:R} {pitch:R} {yaw:R} 75"));
            dirty = false;
        }
        if (worldFog is { } fog)
        {
            var settings = fog.UpdateSettings(position, unchecked((int)(long)(Engine.RealTime * 1000)), T6ViewWorldFog.DefaultBank,
                worldFogTeleported);
            worldFogTeleported = false;
            var constants = T6ClientFog.BuildFrameConstants(settings, position);
            T6WorldFogParameters.Publish(constants);
            InspectionWorldProgramsOwner.PublishCurrentFog(settings, constants);
            if (worldFogLogged != (fog.CurrentVolume, fog.CurrentModifierVolume))
            {
                worldFogLogged = (fog.CurrentVolume, fog.CurrentModifierVolume);
                Log(string.Create(CultureInfo.InvariantCulture,
                    $"T6 world fog: volume={fog.CurrentVolume}/{fog.VolumeCount} modifier={fog.CurrentModifierVolume}/{fog.ModifierVolumeCount} at {position}; fogColor={constants.FogColor} fogConsts={constants.FogConsts}"));
            }
        }
        if (smoke && Engine.RealTime - settledSince >= 2)
        {
            if (remainingCycles == 0)
            {
                if (failureProbe && !failureIssued)
                {
                    failureIssued = true;
                    ready = false;
                    Engine.OpenLevel("__t6_inspection_missing__");
                    return;
                }
                if (failureProbe && !failureRecovered)
                    throw new InvalidOperationException("Inspection failure recovery was not observed.");
                // Publication and elapsed time do not establish that a GPU frame rendered.
                Log("T6 static inspection lifecycle smoke complete; final world published; visual capture is a separate run.");
                Engine.Quit();
                smoke = false;
            }
            else
            {
                --remainingCycles;
                ready = false;
                awaitingUnload = true;
                held.Clear();
                // Distinct empty-world frame before the next request, rather than coalescing travel commands.
                Engine.Disconnect();
            }
        }
    }
    int Axis(int positive, int negative) => (held.Contains(positive) ? 1 : 0) - (held.Contains(negative) ? 1 : 0);
    public bool OnKey(in KeyEvent key)
    {
        if (key.IsPressed) held.Add(key.Key); else held.Remove(key.Key);
        if (key.IsPressed && !key.IsRepeat)
        {
            if (key.Key == Keys.Escape) Engine.Quit();
            if (key.Key == Keys.R) { ready = false; awaitingUnload = true; Engine.Disconnect(); }
        }
        return true;
    }
    public bool OnPointer(in PointerEvent value)
    {
        if ((value.Buttons & PointerButtons.Secondary) != 0 && pointer is { } previous)
        {
            Vector2 delta = value.Position - previous;
            yaw += delta.X * .15f;
            pitch = Math.Clamp(pitch + delta.Y * .15f, -89, 89);
            dirty = true;
        }
        pointer = value.Position;
        return true;
    }
    public void OnFocusChanged(bool focused) { held.Clear(); pointer = null; }
    public void OnPaint(Canvas canvas)
    {
        // Independent of retail UI assets, so loading failures cannot retire the error surface.
        canvas.DrawQuad(Vector2.Zero, new(canvas.Size.X, 46), new(0, 0, 0, 200));
        PaintText(canvas, status.ToUpperInvariant(), new(12, 8));
    }

    static readonly SamplerState PointSampler = new(TextureFilter.Point, TextureAddress.Clamp, TextureAddress.Clamp);

    BitmapFont GetOrCreateStatusFont()
    {
        if (statusAtlas is { IsValid: true } && statusFont is not null)
            return statusFont;

        // Minimal developer status glyphs; three columns by five rows in a procedural RGBA atlas (no retail assets).
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 .:/|-_?";
        const int glyphWidth = 3, glyphHeight = 5, pad = 1;
        const int cellWidth = glyphWidth + pad * 2, cellHeight = glyphHeight + pad * 2;
        int atlasWidth = alphabet.Length * cellWidth;
        int atlasHeight = cellHeight;
        byte[] rgba = new byte[atlasWidth * atlasHeight * 4];
        var records = new GlyphRecord[alphabet.Length];
        float invW = 1f / atlasWidth, invH = 1f / atlasHeight;

        for (int i = 0; i < alphabet.Length; ++i)
        {
            string bits = Glyphs[i];
            int originX = i * cellWidth + pad;
            for (int row = 0; row < glyphHeight; ++row)
            {
                for (int column = 0; column < glyphWidth; ++column)
                {
                    if (bits[row * glyphWidth + column] != '1') continue;
                    int offset = ((pad + row) * atlasWidth + originX + column) * 4;
                    rgba[offset] = 255;
                    rgba[offset + 1] = 255;
                    rgba[offset + 2] = 255;
                    rgba[offset + 3] = 255;
                }
            }
            bool blank = alphabet[i] == ' ';
            records[i] = new GlyphRecord(
                alphabet[i],
                blank ? Vector2.Zero : new Vector2(originX * invW, pad * invH),
                blank ? Vector2.Zero : new Vector2((originX + glyphWidth) * invW, (pad + glyphHeight) * invH),
                4f,
                Vector2.Zero,
                blank ? Vector2.Zero : new Vector2(glyphWidth, glyphHeight));
        }

        Texture atlas = Engine.Textures.FromRgba(rgba, atlasWidth, atlasHeight, TextureAlpha.Premultiplied);
        statusAtlas = atlas;
        statusFont = new BitmapFont(atlas, lineHeight: 7f, records, fallbackCodepoint: '?');
        return statusFont;
    }

    void PaintText(Canvas canvas, string text, Vector2 origin)
    {
        if (string.IsNullOrEmpty(text)) return;
        BitmapFont font = GetOrCreateStatusFont();
        float wrapWidth = MathF.Max(0f, canvas.Size.X - origin.X);
        SamplerState previous = canvas.Sampler;
        canvas.PushClip(Vector2.Zero, new(canvas.Size.X, 46));
        try
        {
            canvas.Sampler = PointSampler;
            canvas.DrawText(font, text, origin, scale: 2f, Color.White, TextAlign.Left, wrapWidth);
        }
        finally
        {
            canvas.Sampler = previous;
            canvas.PopClip();
        }
    }
    static readonly string[] Glyphs = [
        "010101111101101", "110101110101110", "111100100100111", "110101101101110",
        "111100110100111", "111100110100100", "111100101101111", "101101111101101",
        "111010010010111", "001001001101111", "101101110101101", "100100100100111",
        "101111111101101", "101111111111101", "111101101101111", "110101110100100",
        "111101101111001", "110101110101101", "111100111001111", "111010010010010",
        "101101101101111", "101101101101010", "101101111111101", "101101010101101",
        "101101010010010", "111001010100111", "111101101101111", "010110010010111",
        "111001111100111", "111001111001111", "101101111001001", "111100111001111",
        "111100111101111", "111001010010010", "111101111101111", "111101111001111",
        "000000000000000", "000000000000010", "000010000010000", "001001010100100",
        "010010010010010", "000000111000000", "000000000000111", "111001010000010"];
    protected override void OnShutdown()
    {
        held.Clear();
        InspectionWorldProgramsOwner.ClearPendingFog();
        statusAtlas?.Dispose();
        statusAtlas = null;
        statusFont = null;
        if (ReferenceEquals(Engine.Viewport.Client, this)) Engine.Viewport.SetClient(null);
        Log("T6 static inspection stopped.");
    }
}
