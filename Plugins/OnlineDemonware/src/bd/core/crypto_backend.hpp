// Private crypto backend glue (chunk C1): detects the vendored libtomcrypt 1.18.2 and registers the ciphers/hashes/PRNG once.
// Include only from the .cpp files of the bdCore crypto classes. The headers of those classes never include tomcrypt.h.
//
// While Thirdparty/libtomcrypt is not vendored yet (see Thirdparty/README.md) OD_HAVE_TOMCRYPT is 0: every crypto class compiles and
// every operation fails with a logged error ("crypto backend not vendored"); crypto_available() is false.
#pragma once

#if defined(__has_include)
#if __has_include(<tomcrypt.h>)
#define OD_HAVE_TOMCRYPT 1
#endif
#endif
#ifndef OD_HAVE_TOMCRYPT
#define OD_HAVE_TOMCRYPT 0
#endif

#if OD_HAVE_TOMCRYPT
#include <tomcrypt.h>
#endif

namespace online_demonware::bd
{
// True when libtomcrypt is compiled in.
bool crypto_available();
// Registers aes, 3des, sha1, md5, tiger, yarrow and installs the libtommath math descriptor (retail copies _ltm_desc into _ltc_mp).
// Idempotent and thread safe. False when the backend is missing or a registration failed.
bool ensure_crypto_registered();
// Logs "crypto backend not vendored" once per call site category.
void log_crypto_unavailable(const char* what);
} // namespace online_demonware::bd
