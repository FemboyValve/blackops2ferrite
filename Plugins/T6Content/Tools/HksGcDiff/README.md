# HKS GC differential harness

Verifies `Source/T6Content/Hks/HksGc.cs` against the reference C++ collector of the BlackOps2 reconstruction
(`E:\GitHub\BlackOps2\Game\Client\Executable\modules\hks_pc\hks_gc.cpp`) byte for byte.

1. Dump heap snapshots from the C# VM around every GC operation:
   `T6ContentTests hks-gc trace --dump <dir>`.
2. Build the x86 reference replayer (needs the BlackOps2 checkout and its MSVC x86 environment helper):
   `python build.py <outdir> diff_replay` (or `gc_trace` for the standalone reference trace).
3. Run `<outdir>\diff_replay.exe <dir>`: it maps the heap and static strings at the same addresses, rebinds stored
   function addresses to the reference build, replays each operation and compares the entire heap afterwards.

Result when committed (d10011fa): 446/446 operations byte-identical (443 incremental steps over 3 cycles with barriers,
back barriers, weak tables and `__gc`, 2 full collections, `lua_close`); an injected corruption is detected.
