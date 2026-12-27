namespace T6.Content;

// Keeps the game window answering the operating system while retail's synchronous load code runs on the engine's thread (the front end's
// zone loads, the `map` command's stats wait): the engine cannot read the window's messages while a managed callback runs, and Windows marks
// a window that has not answered for a few seconds "Not Responding". Ferrite.Managed.LoadingScreen.ServiceWindow moves the OS messages into
// the engine's queue and runs no game code, so it is safe at any point of a load loop. Cheap enough for a per-asset loop: a call off the
// engine's thread, or less than 8 ms after the last one, returns after a thread id compare and a clock read.
public static class T6WindowPump
{
    static int engineThread;
    static long lastTick;

    /// <summary>Records the engine's thread (the viewport paint callback's), the only one that may service the window.</summary>
    internal static void SetEngineThread(int managedThreadId) => Volatile.Write(ref engineThread, managedThreadId);

    /// <summary>Services the window when called on the engine's thread and at least 8 ms passed since the last service.</summary>
    public static void Service()
    {
        if (Environment.CurrentManagedThreadId != Volatile.Read(ref engineThread)) return;
        long now = Environment.TickCount64;
        if (now - lastTick < 8) return;
        lastTick = now;
        try { Ferrite.Managed.LoadingScreen.ServiceWindow(); }
        catch (InvalidOperationException) { }   // not inside an engine callback (a harness): nothing to service
    }
}
