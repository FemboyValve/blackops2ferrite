using System.Globalization;

namespace T6.Content.LuiCod;

// ============================================================================
// The emblem editor's layer state and its console commands (UI_Emblem*_f, the recomp's Game/Client/src/UI/ui_emblem.cpp [recomp-unproven]; the t6mp
// handler addresses are in RegisterCommands). 32 composite layers (s_emblem, CompositeEmblemLayer: icon, color, pos, scale, angle, outline, flip), one
// selected layer (s_selected / s_selectedLayer), and the default emblems the cfg records (BG_EmblemsSetDefaultForLevel). mp/default_emblems.cfg builds the
// default emblems with these commands.
// Evidence C / NOT RETAIL: UI_EmblemClampLayer's limits are data constants whose t6mp values are not read here: the position is clamped to [-1, 1],
// the angle wraps at 360, the scale is not clamped. The 32 layers start zeroed (icon 0), as the static buffer does. The emblem is not yet tied to the
// profile / stats (the editor getters, upload, copy / paste, undo are not ported).
// ============================================================================
internal sealed class LuiCodEmblemEditor
{
    public sealed class Layer
    {
        public short Icon;
        public readonly float[] Color = new float[4], Pos = new float[2], Scale = new float[2];
        public float Angle;
        public bool Outline, Flip;

        public Layer Copy()
        {
            var copy = new Layer { Icon = Icon, Angle = Angle, Outline = Outline, Flip = Flip };
            Color.CopyTo(copy.Color, 0);
            Pos.CopyTo(copy.Pos, 0);
            Scale.CopyTo(copy.Scale, 0);
            return copy;
        }
    }

    public const int LayerCount = 32, MaxDefaults = 24;

    public readonly Layer[] Layers = Enumerable.Range(0, LayerCount).Select(_ => new Layer()).ToArray();
    public int SelectedLayer = -1;
    public readonly List<(int MinLevel, int MaxLevel, Layer[] Layers)> Defaults = [];

    public Layer? Selected => (uint)SelectedLayer < LayerCount ? Layers[SelectedLayer] : null;

    static float Atof(LuiCodCmd c, int i) =>
        c.Cmd_Argc() > i && double.TryParse(System.Text.Encoding.Latin1.GetString(c.Cmd_Argv(i)), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? (float)d : 0f;

    static int Atoi(LuiCodCmd c, int i) => c.Cmd_Argc() > i ? LuiCodSeam.atoi(LuiCStr.Copy(c.Cmd_Argv(i))) : 0;

    // UI_EmblemClampLayer (006a5470): position, scale and angle limits (see the header).
    void Clamp(Layer layer)
    {
        layer.Pos[0] = Math.Clamp(layer.Pos[0], -1f, 1f);
        layer.Pos[1] = Math.Clamp(layer.Pos[1], -1f, 1f);
        if (layer.Angle >= 360f)
            layer.Angle -= 360f;
        if (layer.Angle < 0f)
            layer.Angle += 360f;
    }

    public void Register(LuiCodCmd cmd)
    {
        cmd.Cmd_AddCommand("emblemSelect", 0x00557280, c =>   // UI_EmblemSelect_f
        {
            int layer = Atoi(c, 1);
            SelectedLayer = (uint)layer < LayerCount ? layer : -1;
        });
        cmd.Cmd_AddCommand("emblemIcon", 0x00514200, c =>   // UI_EmblemIcon_f: the icon; a layer without a scale starts over; the icon's default colour
        {
            if (Selected is not { } layer)
                return;
            layer.Icon = (short)Atoi(c, 1);
            if (layer.Scale[0] == 0f || layer.Scale[1] == 0f)
            {
                layer.Pos[0] = layer.Pos[1] = 0f;
                layer.Scale[0] = layer.Scale[1] = 0f;
                layer.Angle = 0f;
                layer.Outline = layer.Flip = false;
            }
            bool valid = LuiCodEngine.Current.EmblemSet is { } set && layer.Icon >= 0 && layer.Icon < set.IconCount;   // BG_EmblemsGetIconDefaultColor: white for a valid icon, else 0
            for (int i = 0; i < 4; ++i)
                layer.Color[i] = valid ? 1f : 0f;
        });
        cmd.Cmd_AddCommand("emblemMove", 0x00685820, c =>   // UI_EmblemMove_f
        {
            if (Selected is not { } layer)
                return;
            layer.Pos[0] += Atof(c, 1);
            layer.Pos[1] += Atof(c, 2);
            Clamp(layer);
        });
        cmd.Cmd_AddCommand("emblemScale", 0x005362c0, c =>   // UI_EmblemScale_f
        {
            if (Selected is not { } layer)
                return;
            layer.Scale[0] += Atof(c, 1);
            layer.Scale[1] += Atof(c, 2);
            Clamp(layer);
        });
        cmd.Cmd_AddCommand("emblemRotate", 0x004d8540, c =>   // UI_EmblemRotate_f
        {
            if (Selected is not { } layer)
                return;
            layer.Angle += Atof(c, 1);
            Clamp(layer);
        });
        cmd.Cmd_AddCommand("emblemOutline", 0x0043c7f0, c =>   // UI_EmblemOutline_f
        {
            if (Selected is { } layer)
                layer.Outline = Atoi(c, 1) > 0;
        });
        cmd.Cmd_AddCommand("emblemFlip", 0x005fadb0, c =>   // UI_EmblemFlip_f
        {
            if (Selected is { } layer)
                layer.Flip = Atoi(c, 1) > 0;
        });
        cmd.Cmd_AddCommand("emblemPalette", 0x0060b510, c =>   // UI_EmblemPalette_f: r g b [a] (a missing argument reads as 0)
        {
            if (Selected is not { } layer)
                return;
            for (int i = 0; i < 4; ++i)
                layer.Color[i] = Atof(c, i + 1);
        });
        cmd.Cmd_AddCommand("emblemClear", 0x004c51a0, _ =>   // UI_EmblemClear_f
        {
            if (Selected is not { } layer)
                return;
            Array.Clear(layer.Color);
            Array.Clear(layer.Pos);
            Array.Clear(layer.Scale);
            layer.Angle = 0f;
            layer.Outline = layer.Flip = false;
            layer.Icon = -1;
        });
        cmd.Cmd_AddCommand("emblemReset", 0x004f8c70, _ =>   // UI_EmblemReset_f
        {
            if (Selected is not { } layer)
                return;
            Array.Clear(layer.Pos);
            Array.Clear(layer.Scale);
            layer.Angle = 0f;
            layer.Outline = layer.Flip = false;
        });
        // t6mp 004743f0 (recomp 006a6810 UI_EmblemClearAll_f [recomp]): every layer is zeroed (colour, position, scale, angle, outline, flip) with icon -1 (0xffff); the clipboard layer too (not kept here).
        cmd.Cmd_AddCommand("emblemClearAll", 0x004743f0, _ =>
        {
            foreach (var layer in Layers)
            {
                Array.Clear(layer.Color);
                Array.Clear(layer.Pos);
                Array.Clear(layer.Scale);
                layer.Angle = 0f;
                layer.Outline = layer.Flip = false;
                layer.Icon = -1;
            }
        });
        // t6mp 005ccf10 (recomp 006a7b10 UI_EmblemSetFromDefault_f -> BG_EmblemsGenerateDefault(level)): the layers become a copy of the default emblem whose level range holds the argument
        // (none: nothing changes). NOT RETAIL: the first matching record; retail picks among several by the player's id.
        cmd.Cmd_AddCommand("emblemSetFromDefault", 0x005ccf10, c =>
        {
            int level = Atoi(c, 1);
            foreach (var (min, max, layers) in Defaults)
            {
                if (level < min || level > max)
                    continue;
                for (int i = 0; i < LayerCount && i < layers.Length; ++i)
                    Layers[i] = layers[i].Copy();
                return;
            }
        });
        // t6mp 00411740 (recomp 006a7a50 UI_EmblemClearDefaults_f [recomp]): every default emblem record gets minlevel = maxlevel = -1 (unused): the list empties.
        cmd.Cmd_AddCommand("emblemClearDefaults", 0x00411740, _ => Defaults.Clear());
        cmd.Cmd_AddCommand("emblemSetAsDefault", 0x004513f0, c =>   // UI_EmblemSetAsDefault_f -> BG_EmblemsSetDefaultForLevel(minlevel, maxlevel)
        {
            if (Defaults.Count >= MaxDefaults)
            {
                LuiCodSeam.Print("Ran out of default emblem slots\n");
                return;
            }
            Defaults.Add((Atoi(c, 1), Atoi(c, 2), Layers.Select(l => l.Copy()).ToArray()));
        });
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The emblem editor's layers (UI_Emblem*; EmblemEditor.cs).</summary>
    public readonly LuiCodEmblemEditor EmblemEditor = new();
}
