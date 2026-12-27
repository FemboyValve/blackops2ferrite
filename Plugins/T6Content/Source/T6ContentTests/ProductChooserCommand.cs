using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.FerriteUi;

// The startup product chooser and the relaunch request (NOT RETAIL): product argument parsing, the chooser's choices from keys and the
// pointer, and the relaunch arguments a choice requests. The relaunch itself is recorded through the T6ProductRelaunch seam, as the
// engine's `--relaunch-dry-run` records it in the live process (see Tests/Flow/product_chooser.txt).
internal static class ProductChooserCommand
{
    public static int Run()
    {
        int failures = 0;
        void Check(bool condition, string label)
        {
            if (condition) return;
            ++failures;
            Console.Error.WriteLine("FAIL: " + label);
        }

        Check(T6ProductChoice.FromArguments(["--product=zombies"]) == T6ProductMode.Zombies, "--product=zombies");
        Check(T6ProductChoice.FromArguments(["--x", "--product=Multiplayer"]) == T6ProductMode.Multiplayer, "--product=Multiplayer (any case)");
        Check(T6ProductChoice.FromArguments(["--product", "zm"]) == T6ProductMode.Zombies, "--product zm (bare form, short name)");
        Check(T6ProductChoice.FromArguments(["--product=mp", "--product=zombies"]) == T6ProductMode.Zombies, "the last product argument wins");
        Check(T6ProductChoice.FromArguments(["--product=campaign"]) is null && T6ProductChoice.FromArguments([]) is null, "unknown or no product is null");
        Check(T6ProductChoice.ArgumentFor(T6ProductMode.Zombies) == "--product=zombies" &&
              T6ProductChoice.ArgumentFor(T6ProductMode.Multiplayer) == "--product=multiplayer", "the relaunch arguments");

        // When the chooser opens.
        static string? None(string _) => null;
        Check(T6ProductChoice.ChooserWanted(["--project=x.femproj"], None), "a plain launch opens the chooser");
        Check(!T6ProductChoice.ChooserWanted(["--product=zombies"], None), "a named product skips the chooser");
        Check(!T6ProductChoice.ChooserWanted(["--frames=100"], None) && !T6ProductChoice.ChooserWanted(["+map", "mp_raid"], None),
            "an automated run (frame limit, startup map) skips the chooser");
        Check(T6ProductChoice.ChooserWanted(["--frames=100"], name => name == "T6_PRODUCT_CHOOSER_AUTOPICK" ? "zombies" : null),
            "an autopick opens it even in an automated run");
        Check(!T6ProductChoice.ChooserWanted([], name => name == "T6_PRODUCT_CHOOSER" ? "0" : null), "T6_PRODUCT_CHOOSER=0 turns it off");

        // The chooser's rows: MULTIPLAYER, ZOMBIES, QUIT (the default Retail online profile needs no profile row).
        var chooser = new T6ProductChooser();
        Check(chooser.Selected == 0 && chooser.Activate() == T6ProductChooser.Choice.Multiplayer, "the first row is MULTIPLAYER");
        chooser.OnKey(new KeyEvent(Keys.Down, true, false, KeyModifiers.None));
        Check(chooser.Selected == 1, "down moves to ZOMBIES");
        Check(chooser.OnKey(new KeyEvent(Keys.Enter, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.Zombies, "Enter picks ZOMBIES");
        chooser.Move(1);
        Check(chooser.Selected == 2 && chooser.Activate() == T6ProductChooser.Choice.Quit, "the third row is QUIT");
        chooser.Move(1);
        Check(chooser.Selected == 0, "the rows wrap");
        Check(chooser.OnKey(new KeyEvent(Keys.D2, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.Zombies, "2 picks ZOMBIES");
        Check(chooser.OnKey(new KeyEvent(Keys.Enter, false, false, KeyModifiers.None)) == T6ProductChooser.Choice.None, "a key release picks nothing");
        Check(chooser.OnKey(new KeyEvent(Keys.D3, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.None && chooser.Current == T6ProductChooser.Screen.Modes,
            "there is no hidden row without the legacy option");

        // DEPRECATED Ferrite players row: hidden unless asked for (T6_PRODUCT_CHOOSER_LEGACY=1), behind a notice screen.
        var legacy = new T6ProductChooser(showDeprecatedFerriteRow: true);
        legacy.Move(2);
        Check(legacy.Selected == 2 && legacy.Current == T6ProductChooser.Screen.Modes, "the third row is the deprecated Ferrite players row");
        Check(legacy.Activate() == T6ProductChooser.Choice.None && legacy.Current == T6ProductChooser.Screen.FerriteNotice && legacy.Selected == 2,
            "the deprecated row opens the notice screen on BACK and relaunches nothing");
        Check(legacy.Activate() == T6ProductChooser.Choice.None && legacy.Current == T6ProductChooser.Screen.Modes && legacy.Selected == 2, "BACK returns to the modes screen");
        legacy.Activate();
        Check(legacy.OnKey(new KeyEvent(Keys.Escape, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.None &&
              legacy.Current == T6ProductChooser.Screen.Modes, "Escape leaves the notice screen");
        legacy.Activate();
        Check(legacy.OnKey(new KeyEvent(Keys.D2, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.FerriteZombies, "the notice screen confirms Ferrite ZOMBIES");
        legacy.Back();
        legacy.Activate();
        Check(legacy.OnKey(new KeyEvent(Keys.D1, true, false, KeyModifiers.None)) == T6ProductChooser.Choice.FerriteMultiplayer, "the notice screen confirms Ferrite MULTIPLAYER");
        legacy.Back();
        legacy.Move(1);
        Check(legacy.Selected == 3 && legacy.Activate() == T6ProductChooser.Choice.Quit, "QUIT is the fourth row with the deprecated row");

        var size = new Vector2(1280, 720);
        int zombiesRow = -1;
        for (float y = 0; y < size.Y; y += 2)
            if (T6ProductChooser.RowAt(new Vector2(size.X * 0.5f, y), size) == 1) { zombiesRow = (int)y; break; }
        Check(zombiesRow > 0, "the ZOMBIES row is on screen");
        var pointer = new T6ProductChooser();
        var at = new Vector2(size.X * 0.5f, zombiesRow);
        Check(pointer.OnPointer(new PointerEvent(at, PointerButtons.Primary), size) == T6ProductChooser.Choice.None && pointer.Selected == 1,
            "pressing over a row highlights it and picks nothing yet");
        Check(pointer.OnPointer(new PointerEvent(at, PointerButtons.None), size) == T6ProductChooser.Choice.Zombies, "releasing over the row picks it");
        pointer.Relaunching = true;
        Check(pointer.Activate() == T6ProductChooser.Choice.None, "after a relaunch request the chooser takes no more choices");

        // A choice requests the relaunch with its argument; a refusal (Play In Editor) answers false so the caller boots in process.
        var requested = new List<string>();
        T6ProductRelaunch.Requester = arguments => { requested.AddRange(arguments); return true; };
        try
        {
            Check(T6ProductRelaunch.TryRequest(T6ProductMode.Zombies) && requested.SequenceEqual(["--product=zombies"]), "ZOMBIES requests --product=zombies");
            Check(T6ProductRelaunch.TryRequest(T6ProductMode.Multiplayer) && requested[^1] == "--product=multiplayer", "MULTIPLAYER requests --product=multiplayer");
            T6ProductRelaunch.Requester = _ => false;
            Check(!T6ProductRelaunch.TryRequest(T6ProductMode.Zombies), "a refused relaunch answers false (in-process switch)");
        }
        finally { T6ProductRelaunch.Requester = null; }
        // The default choices carry no online profile (Retail is the project default); only the hidden deprecated row asks for Ferrite.
        var profileRequested = new List<IReadOnlyList<string>>();
        T6ProductRelaunch.Requester = arguments => { profileRequested.Add(arguments); return true; };
        try
        {
            Check(T6ProductRelaunch.TryRequest(T6ProductMode.Multiplayer, ferrite: true) &&
                  profileRequested[^1].SequenceEqual(["--product=multiplayer", "--online-profile=Ferrite"]), "the deprecated row requests the product and --online-profile=Ferrite");
            Check(T6ProductRelaunch.TryRequest(T6ProductMode.Zombies) && profileRequested[^1].SequenceEqual(["--product=zombies"]),
                "the plain choices never carry an online profile (Retail is the default)");
            Check(T6RetailProfile.FromArguments(["--x", "--online-profile=Retail"]) == "Retail" &&
                  T6RetailProfile.FromArguments(["--online-profile", "Ferrite", "--online-profile=Retail"]) == "Retail" &&
                  T6RetailProfile.FromArguments([]) is null, "--online-profile parsing");

            // The Retail profile refuses to start without its platform: a clear message, the run stays offline, no relaunch to Ferrite.
            profileRequested.Clear();
            T6RetailProfile.ResetForTests();
            var said = new List<string>();
            T6RetailProfile.Probe = () => ("Ferrite", false, false, "STEAM", "");
            Check(T6RetailProfile.RefusalReason() is null && !T6RetailProfile.EnforceOnce(said.Add) && profileRequested.Count == 0, "the Ferrite profile is never refused");
            Check(T6RetailProfile.ReportDeprecatedProfile(said.Add) && said.Exists(line => line.Contains("is deprecated")), "the Ferrite profile logs its deprecation");
            int deprecationLines = said.Count(line => line.Contains("is deprecated"));
            T6RetailProfile.ReportDeprecatedProfile(said.Add);
            Check(said.Count(line => line.Contains("is deprecated")) == deprecationLines, "the deprecation is logged once");
            T6RetailProfile.Probe = () => ("Retail", true, false, "DEMONWARE", "");
            Check(T6RetailProfile.RefusalReason() is null && !T6RetailProfile.EnforceOnce(said.Add) && !T6RetailProfile.ReportDeprecatedProfile(said.Add),
                "the Retail profile runs when the retail platform is up");
            T6RetailProfile.Probe = () => ("Retail", false, false, "", "the installed game executable does not validate: no install");
            Check(T6RetailProfile.RefusalReason() is { } reason && reason.Contains("does not validate"), "a failed platform refuses the Retail profile with its reason");
            Check(T6RetailProfile.EnforceOnce(said.Add) && profileRequested.Count == 0 && said.Exists(line => line.Contains("does not validate") && line.Contains("offline")) &&
                  T6RetailProfile.LastRefusal is not null, "a refusal says why and stays offline: it never relaunches on the Ferrite profile");
            Check(T6RetailProfile.EnforceOnce(said.Add) && profileRequested.Count == 0, "the refusal is reported once");
            T6RetailProfile.ResetForTests();
            T6RetailProfile.Probe = () => ("Retail", true, true, "LOCAL", "");
            Check(T6RetailProfile.RefusalReason() is not null, "a fallback platform is not the retail platform");
        }
        finally
        {
            T6RetailProfile.Probe = null;
            T6RetailProfile.ResetForTests();
            T6ProductRelaunch.Requester = null;
        }

        Check(!T6ProductRelaunch.TryRequest(T6ProductMode.Zombies), "without an engine the relaunch is not requested (headless harness)");

        Console.WriteLine(failures == 0 ? "product-chooser: all checks passed" : $"product-chooser: {failures} failed");
        return failures == 0 ? 0 : 1;
    }
}
