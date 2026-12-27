namespace T6.Game;

/// <summary>
/// The presentation owners one client host mounts on each cgame of a listen session. Retail builds them in CG_Init (t6mp
/// 004587b0) for every gamestate (the connect, a map change, a non-fast map_restart such as the ctf / sd round switch) and
/// frees them in the previous cgame's CG_Shutdown (00459710: CG_FreeClientDObjInfo, CG_FreeEntityDObjInfo,
/// FX_KillAllEffects, FX_ShutdownSystem) before that CG_Init. The client DObj owner (Com_GetClientDObj), the client script
/// FX owner, the cgame pose owners and the audio poses all belong to one cgame.
/// <para>
/// <see cref="T6ClientConnection.ClientScriptWorldCreated"/> is raised for every cgame before its CSC loads. This mount releases
/// the previous cgame's owners (the <see cref="IDisposable"/> the host's mount returned) and mounts the host's owners on the
/// new world. A cgame that already exists when the mount is created is mounted at once. The live host
/// (<c>WalkingCharacter</c>) and the headless flow harness (<c>T6ListenServerFlowHarness</c>) both mount through it, so a
/// round switch rebinds the same owners in both.
/// </para>
/// </summary>
internal sealed class T6CgameOwnerMount : IDisposable
{
    readonly T6ClientConnection listen;
    readonly Func<T6ClientScriptWorld, IDisposable?> mount;
    IDisposable? mounted;
    bool disposed;

    /// <summary>The cgame the owners are mounted on (the listen server's current client script world).</summary>
    internal T6ClientScriptWorld? World { get; private set; }
    /// <summary>How many distinct cgames have been mounted (diagnostic: the flow probe <c>cgames</c>); a remount of the same
    /// cgame does not count.</summary>
    internal int Mounts { get; private set; }

    /// <param name="mount">Mounts the host's owners on one cgame; the returned owner (or null) is released when the next
    /// cgame replaces it and when this mount is disposed.</param>
    internal T6CgameOwnerMount(T6ClientConnection listen, Func<T6ClientScriptWorld, IDisposable?> mount)
    {
        this.listen = listen ?? throw new ArgumentNullException(nameof(listen));
        this.mount = mount ?? throw new ArgumentNullException(nameof(mount));
        listen.ClientScriptWorldCreated += Mount;
        try
        {
            if (listen.ClientScriptWorld is { } existing) Mount(existing);
        }
        catch
        {
            listen.ClientScriptWorldCreated -= Mount;
            throw;
        }
    }

    /// <summary>Mounts the host's owners again on the current cgame (an owner the host creates only after the cgame exists,
    /// such as the harness's FX graph captured once the first gamestate loaded the level's effects).</summary>
    internal void Remount()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (World is { } current) Mount(current);
    }

    /// <summary>Whether <paramref name="world"/> is the cgame this mount holds owners for.</summary>
    internal bool IsMounted(T6ClientScriptWorld? world) => !disposed && world is not null && ReferenceEquals(world, World);

    void Mount(T6ClientScriptWorld world)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(world);
        bool next = !ReferenceEquals(world, World);
        // CG_Shutdown of the previous cgame, then CG_Init's owners of this one.
        Release();
        World = world;
        mounted = mount(world);
        if (next) ++Mounts;
    }

    void Release()
    {
        var previous = mounted;
        mounted = null; World = null;
        previous?.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        listen.ClientScriptWorldCreated -= Mount;
        disposed = true;
        Release();
    }
}
