# HKS interpreter oracle

Reference build of the BlackOps2 reconstruction's HavokScript VM (`E:\GitHub\BlackOps2\Game\Client\Executable\modules\
hks_pc`) with a `print` that emits numbers as exact float bits, used to verify `Source/T6Content/Hks/HksVm.Execute.cs`.

1. Build (needs the BlackOps2 checkout and its MSVC x86 helper): `python build.py <outdir>` -> `hks_oracle.exe`.
2. Run `T6ContentTests hks-vm ops --oracle <outdir>\hks_oracle.exe`: the command assembles 7 test modules in the real
   chunk format, runs them through `require` in a LUI_Init-shaped state on both VMs and compares the transcripts line by
   line. The expected SHA-256 is embedded in the test, so it also runs without the oracle.

Result when committed (9d26c262, 5f687bcb): 547-line transcripts identical; all 92 opcodes executed (52 used by the
front-end corpus).
