# OnlineDemonware Thirdparty

Chunk C1 (foundation) vendors the upstream libraries below as plain source trees (no installs for players, nothing linked
from the recompiled client's recovered copies). They stay inside this plugin and never enter the engine, the editor, the
templates or the SDK. Keep each library's licence file next to its sources and list the licence in the project's third party
notices. Compile them through `online_demonware.buildscript` (source globs per library; only chunk C1 edits that script).

| Folder | Upstream | Version to vendor | Licence | Used for |
|---|---|---|---|---|
| `libtomcrypt/` | libtom/libtomcrypt | 1.18.2 (latest release tag) | public domain / WTFPL | 3DES, AES, SHA-1, MD5, Tiger-192, HMAC, RSA, ECC, PRNG (the recomp's `bdCypher*`, `bdHash*`, `bdHMac*`, `bdRSAKey`, `bdECCKey`, `bdCryptoUtils`) |
| `libtommath/` | libtom/libtommath | 1.3.0 (math backend of libtomcrypt; the recomp calls it `ltm_desc`) | public domain / WTFPL | big numbers for RSA / ECC |
| `zlib/` | madler/zlib | 1.3.1 (the recomp carries 1.2.3 under `vendor/zlib-1.2.3`) | zlib licence | inflate / deflate of lobby payloads and storage files |

Tiger-192 comes from libtomcrypt (`hashes/tiger.c`), not from a separate library. No curl: the recomp's `bdHTTPWrapper-curl`
is ported on the platform HTTP stack (WinHTTP on Windows; chunk C4 decides the POSIX backend without adding an install).

## Key material

Activision key material and constants are NOT stored here or anywhere in the repository. Chunk C1's `exe_keys` reader reads
them at run time from the data sections of the user's installed `t6mp.exe` / `t6zm.exe` (the folder from the
`GameInstallPath` setting, else the Steam install). Anything that cannot be read from the executables is listed in
`Docs/DemonwarePort.md` (section "Key material") for an owner decision instead of being embedded.

## Status and build wiring

Vendored (unmodified upstream): libtomcrypt 1.18.2, libtommath 1.3.0, zlib 1.3.1. `online_demonware_thirdparty.buildscript` (this folder) builds
them as the static library `OnlineDemonwareThirdparty` with an EXPLICIT source list (regenerate it when a library is updated: libtomcrypt without
aes_tab.c, safer_tab.c, twofish_tab.c, whirltab.c, sober128tab.c (included by other files), math/gmp_desc.c, math/tfm_desc.c, math/fp/*; zlib without
the example/minigzip programs). Defines: LTC_SOURCE (library only), LTM_DESC, USE_LTM, LTC_NO_FILE (library and plugin). The plugin links it with
`target_link_libraries(PRIVATE OnlineDemonwareThirdparty)`. `tests/run_tests.ps1|sh` compile the same selection for the foundation tests.

## Drop-in steps (status: folders created, sources NOT vendored yet: no internet when C1 was written)

1. Copy the unmodified upstream trees (libtomcrypt 1.18.2, libtommath 1.3.0, zlib 1.3.1) into `libtomcrypt/`, `libtommath/`, `zlib/` with their licence
   files (`libtomcrypt/src/headers/tomcrypt.h`, `libtommath/tommath.h`, `zlib/zlib.h` must exist).
2. In `online_demonware.buildscript` add the three `.c` source globs and the defines `LTM_DESC, USE_LTM, LTC_SOURCE, LTC_NO_FILE` (see the comment there).
3. Regenerate. `src/bd/core/crypto_backend.hpp` then finds `<tomcrypt.h>` and the crypto classes become real; `tests/run_tests.ps1` stops skipping crypto checks.
Until then the plugin compiles and every crypto operation fails with a logged "not vendored" error.
