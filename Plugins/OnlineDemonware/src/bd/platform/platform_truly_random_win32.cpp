// bdPlatformTrulyRandom (recomp bdPlatform/bdPlatform_bdPlatformTrulyRandom-win32.cpp: 00947ff0 bdGetRandomUChar8, 00a47e50 provider
// initializer, 00a48ac0 provider release). CryptoAPI (CryptAcquireContext/CryptGenRandom) is replaced by BCryptGenRandom (Windows) or
// /dev/urandom (POSIX): same contract, no provider object to acquire.
#include "bd/platform/platform_truly_random_win32.hpp"

#include <cstdio>
#include <cstring>

#if defined(_WIN32)
#include <windows.h>
#include <bcrypt.h>
#pragma comment(lib, "bcrypt.lib")
#endif

namespace online_demonware::bd
{
bool get_random_uchar8(uchar* buffer, uint length)
{
    if (buffer == nullptr || length == 0) return true;
#if defined(_WIN32)
    const NTSTATUS status = BCryptGenRandom(nullptr, buffer, static_cast<ULONG>(length), BCRYPT_USE_SYSTEM_PREFERRED_RNG);
    if (status >= 0) return true;
#else
    if (std::FILE* urandom = std::fopen("/dev/urandom", "rb"))
    {
        const std::size_t got = std::fread(buffer, 1, length, urandom);
        std::fclose(urandom);
        if (got == length) return true;
    }
#endif
    std::memset(buffer, 0, length);
    return false;
}
} // namespace online_demonware::bd
