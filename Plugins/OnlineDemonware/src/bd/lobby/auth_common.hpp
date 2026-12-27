// bdAuthCommon (chunk C4; recomp bdLobby/bdLobby_bdAuthCommon.cpp: 00929f20 bdAuthHostToServicePlainText::serialize, 00929cd0
// bdAuthUtility::getLicenseID, 00929be0 bdAuthUtility::getLicenseKey, 00929da0 bdAuthUtility::getUserID) plus the plain structs of
// ghidra_types.h that travel with it (bdAuthInfo, the plain text blocks of the user/host tickets).
//
// KEY MATERIAL (owner decisions 4 and 8 of Docs/DemonwarePort.md): no Activision constant is embedded here.
//  * BD_MAGIC_LICENSE_KEY (the key bdAuthUtility::getLicenseKey(nullptr) returns) is read through exe_keys (KeyId::LicenseKey). Its table
//    row holds the installed-image addresses (validated structurally, see Docs/DemonwarePort.md section 8).
//  * BD_MAGIC_NUMBER (the 4 byte constant a decrypted auth ticket starts with, and half of the Steam authorization discriminator) is the
//    exe_keys row KeyId::MagicNumber; plugin_module.cpp registers it as the provider (AuthUtility::set_magic_number_provider); until one is registered,
//    magic_number() fails ("BD_MAGIC_NUMBER is not resolved") and every code path that needs it fails closed.
#pragma once

#include "bd/core/exe_keys.hpp"
#include "bd/core/types.hpp"

#include <string>

namespace online_demonware::bd
{
// bdAuthInfo: what a successful authentication hands to the lobby connection (title, IV seed, the 128 byte opaque service ticket, the 24
// byte 3DES session key). Layout is the wire/handshake layout (4 + 4 + 128 + 24 = 160 bytes).
struct AuthInfo
{
    uint m_titleID = 0;
    uint m_IVSeed = 0;
    char m_data[128] = {};
    uchar m_sessionKey[24] = {};
};
static_assert(sizeof(AuthInfo) == 160, "bdAuthInfo is 160 bytes");

// bdAuthHostToServicePlainText: the 8 byte block of a host-to-service ticket request.
struct AuthHostToServicePlainText
{
    ulong64 m_licenseID = 0;
    // 00929f20: zeroes the buffer then appends the 8 license id bytes (RECOVERY FIX: the id was split into two stack locals).
    void serialize(void* buffer, uint buffer_size) const;
};

struct AuthUserToHostPlainText
{
    ulong64 m_userID = 0;
    ulong64 m_hostLicenseID = 0;
};

struct AuthUserToServicePlainText
{
    ulong64 m_userID = 0;
};

class AuthUtility
{
public:
    // Tiger-192 of the NUL terminated text; the first 8 digest bytes are the id. 0 for a null text or a failed hash.
    static ulong64 get_license_id(const char* license_code);
    // Tiger-192 of the text (24 bytes) into `key24`; a null text asks the exe key reader for BD_MAGIC_LICENSE_KEY (false + *error when
    // that row is unresolved). On false `key24` is zeroed.
    static bool get_license_key(const char* license_code, uchar* key24, std::string* error = nullptr);
    // Lower cased (at most 63 characters) user name hashed with Tiger-192, first 8 bytes. 0 when the hash fails.
    static ulong64 get_user_id(const char* user_name);

    // Where the default license key is read from (setting GameInstallPath, product). Default: empty path (Steam library), multiplayer.
    static void set_key_source(const std::string& install_path, GameProduct product);

    // BD_MAGIC_NUMBER provider. The provider writes the value and returns true, or returns false with *error.
    using MagicNumberProvider = bool (*)(void* user, uint* value, std::string* error);
    static void set_magic_number_provider(MagicNumberProvider provider, void* user);
    static bool magic_number(uint* value, std::string* error = nullptr);
};
} // namespace online_demonware::bd
