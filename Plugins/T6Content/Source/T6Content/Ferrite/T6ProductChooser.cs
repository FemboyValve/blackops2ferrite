using System.Numerics;
using Ferrite.Managed;

namespace T6.Content.FerriteUi;

/// <summary>NOT RETAIL: the mode chooser shown at startup when the launch names no product. Choices: MULTIPLAYER, ZOMBIES and QUIT; the
/// choice starts the game again with <c>--product=...</c> so the process (and its Steam app id) belongs to one product. Online play is the
/// project's default <c>Retail</c> profile (play with retail players), so no profile argument is added. DEPRECATED: with
/// <c>T6_PRODUCT_CHOOSER_LEGACY=1</c> a hidden fourth row FERRITE PLAYERS DEPRECATED opens a notice screen
/// (<see cref="T6RetailProfile.FerriteWarningLines"/>) and its confirmation relaunches with <c>--online-profile=Ferrite</c> (Ferrite-to-Ferrite
/// play over the Steam lobby, for tests and tools). Like the mode switch's recovery view it owns no retail asset: plain quads and the
/// procedural bitmap font (<see cref="T6TransitionView"/>), so it works before any zone, database or Lua host exists.</summary>
internal sealed class T6ProductChooser
{
    internal enum Choice { None, Multiplayer, Zombies, Quit, FerriteMultiplayer, FerriteZombies }

    internal enum Screen { Modes, FerriteNotice }

    // The default modes screen: MULTIPLAYER, ZOMBIES, QUIT (rows 0..2).
    static readonly string[] DefaultLabels = ["MULTIPLAYER", "ZOMBIES", "QUIT"];
    // With the hidden deprecated row: MULTIPLAYER, ZOMBIES, FERRITE PLAYERS DEPRECATED, QUIT (rows 0..3).
    static readonly string[] LegacyLabels = ["MULTIPLAYER", "ZOMBIES", "FERRITE PLAYERS DEPRECATED", "QUIT"];
    const int FerriteRow = 2;
    // The notice screen: one confirmation per product, then BACK (rows 0..2).
    static readonly string[] NoticeLabels = ["CONTINUE WITH MULTIPLAYER", "CONTINUE WITH ZOMBIES", "BACK"];
    const float ModesTop = 0.34f, NoticeTop = 0.5f;
    static readonly int WidestLabel = Math.Max(LegacyLabels.Max(label => label.Length), NoticeLabels.Max(label => label.Length));

    readonly bool legacy_;
    int selected_;
    PointerButtons buttons_;

    /// <summary>Creates the chooser; <paramref name="showDeprecatedFerriteRow"/> adds the hidden DEPRECATED Ferrite players row.</summary>
    internal T6ProductChooser(bool showDeprecatedFerriteRow = false) => legacy_ = showDeprecatedFerriteRow;

    /// <summary>The screen shown.</summary>
    internal Screen Current { get; private set; }

    /// <summary>The highlighted row of the current screen.</summary>
    internal int Selected => selected_;
    /// <summary>A choice that started a relaunch: the screen only says so and takes no more input.</summary>
    internal bool Relaunching { get; set; }

    string[] Labels => Current == Screen.Modes ? (legacy_ ? LegacyLabels : DefaultLabels) : NoticeLabels;

    /// <summary>Returns to the modes screen (the deprecated row highlighted when it exists, else the first row).</summary>
    internal void Back()
    {
        Current = Screen.Modes;
        selected_ = legacy_ ? FerriteRow : 0;
    }

    internal void Move(int delta) => selected_ = ((selected_ + delta) % Labels.Length + Labels.Length) % Labels.Length;

    internal Choice Activate()
    {
        if (Relaunching) return Choice.None;
        if (Current == Screen.Modes)
        {
            if (selected_ == 0) return Choice.Multiplayer;
            if (selected_ == 1) return Choice.Zombies;
            if (legacy_ && selected_ == FerriteRow) { Current = Screen.FerriteNotice; selected_ = 2; return Choice.None; }   // the notice first; BACK is the safe default
            return Choice.Quit;
        }
        switch (selected_)
        {
            case 0: return Choice.FerriteMultiplayer;
            case 1: return Choice.FerriteZombies;
            default: Back(); return Choice.None;
        }
    }

    internal Choice OnKey(in KeyEvent key)
    {
        if (Relaunching || !key.IsPressed) return Choice.None;
        switch (key.Key)
        {
            case Keys.Up or Keys.W or Keys.Left: Move(-1); return Choice.None;
            case Keys.Down or Keys.S or Keys.Right or Keys.Tab: Move(1); return Choice.None;
            case Keys.Enter or Keys.Space: return key.IsRepeat ? Choice.None : Activate();
            case Keys.D1: selected_ = 0; return key.IsRepeat ? Choice.None : Activate();
            case Keys.D2: selected_ = 1; return key.IsRepeat ? Choice.None : Activate();
            case Keys.D3 when Current == Screen.Modes && legacy_: selected_ = FerriteRow; return key.IsRepeat ? Choice.None : Activate();
            case Keys.Escape or Keys.Back:
                if (Current == Screen.FerriteNotice) Back();
                else selected_ = Labels.Length - 1;
                return Choice.None;
        }
        return Choice.None;
    }

    /// <summary>A pointer move hovers a row; the primary button released over it picks it.</summary>
    internal Choice OnPointer(in PointerEvent pointer, Vector2 canvasSize)
    {
        if (Relaunching) return Choice.None;
        var previous = buttons_;
        buttons_ = pointer.Buttons;
        int row = RowAt(pointer.Position, canvasSize, Labels.Length, Current == Screen.Modes ? ModesTop : NoticeTop);
        if (row < 0) return Choice.None;
        selected_ = row;
        bool released = (previous & PointerButtons.Primary) != 0 && (pointer.Buttons & PointerButtons.Primary) == 0;
        return released ? Activate() : Choice.None;
    }

    static (Vector2 Position, Vector2 Size) RowRect(int row, Vector2 canvasSize, float top)
    {
        float scale = Math.Clamp(canvasSize.X / 320f, 1f, 3f);
        float width = WidestLabel * 6 * scale + 16 * scale, height = 7 * scale + 12 * scale;
        float left = (canvasSize.X - width) * 0.5f, y = canvasSize.Y * top + row * (height + 8 * scale);
        return (new(left, y), new(width, height));
    }

    static int RowAt(Vector2 position, Vector2 canvasSize, int rows, float top)
    {
        for (int row = 0; row < rows; ++row)
        {
            var (p, s) = RowRect(row, canvasSize, top);
            if (position.X >= p.X && position.X < p.X + s.X && position.Y >= p.Y && position.Y < p.Y + s.Y) return row;
        }
        return -1;
    }

    /// <summary>The default modes-screen row under a position (0 MULTIPLAYER, 1 ZOMBIES, 2 QUIT), or -1.</summary>
    internal static int RowAt(Vector2 position, Vector2 canvasSize) => RowAt(position, canvasSize, DefaultLabels.Length, ModesTop);

    internal void Paint(Canvas canvas)
    {
        canvas.DrawQuad(Vector2.Zero, canvas.Size, new Color(12, 14, 18, 255));
        float scale = Math.Clamp(canvas.Size.X / 320f, 1f, 3f);
        if (Relaunching)
        {
            T6TransitionView.Text(canvas, "STARTING", new(24, 48), scale);
            return;
        }
        float top = Current == Screen.Modes ? ModesTop : NoticeTop;
        if (Current == Screen.Modes)
        {
            T6TransitionView.Text(canvas, "CHOOSE A MODE", new(Math.Max(24f, (canvas.Size.X - 13 * 6 * scale) * 0.5f), canvas.Size.Y * 0.18f), scale);
            if (T6RetailProfile.LastRefusal is not null)
                T6TransitionView.Text(canvas, "RETAIL ONLINE UNAVAILABLE SEE THE LOG", new(Math.Max(8f, (canvas.Size.X - 37 * 6 * scale) * 0.5f), canvas.Size.Y * 0.9f), scale);
        }
        else
        {
            float y = canvas.Size.Y * 0.1f;
            foreach (string line in T6RetailProfile.FerriteWarningLines)
            {
                T6TransitionView.Text(canvas, line, new(Math.Max(8f, (canvas.Size.X - line.Length * 6 * scale) * 0.5f), y), scale);
                y += 11 * scale;
            }
        }
        string[] labels = Labels;
        for (int row = 0; row < labels.Length; ++row)
        {
            var (p, s) = RowRect(row, canvas.Size, top);
            bool on = row == selected_;
            canvas.DrawQuad(p, s, on ? new Color(70, 78, 92, 255) : new Color(30, 34, 42, 255));
            if (on) canvas.DrawQuad(p, new(Math.Max(2f, scale * 2f), s.Y), Color.White);
            float textWidth = labels[row].Length * 6 * scale;
            T6TransitionView.Text(canvas, labels[row], new(p.X + (s.X - textWidth) * 0.5f, p.Y + (s.Y - 7 * scale) * 0.5f), scale);
        }
    }
}
