// bdAuthCommon. Recomp: bdLobby/bdLobby_bdAuthCommon.cpp (00929f20, 00929cd0, 00929be0, 00929da0).
#include "bd/lobby/auth_common.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/hash_tiger192.hpp"
#include "bd/platform/platform_log.hpp"

#include <algorithm>
#include <algorithm>
#include <cctype>
#include <cstring>
#include <mutex>

namespace online_demonware::bd
{
namespace
{
struct KeySource
{
    std::mutex mutex;
    std::string install_path;
    GameProduct product = GameProduct::Multiplayer;
    AuthUtility::MagicNumberProvider magic_provider = nullptr;
    void* magic_user = nullptr;
};

KeySource& key_source()
{
    static KeySource source;
    return source;
}
} // namespace

void AuthHostToServicePlainText::serialize(void* buffer, uint buffer_size) const
{
    uint offset = 0;
    std::memset(buffer, 0, buffer_size);
    BytePacker::append_buffer(buffer, buffer_size, 0, &offset, &m_licenseID, 8);
}

ulong64 AuthUtility::get_license_id(const char* license_code)
{
    if (license_code == nullptr) return 0;
    HashTiger192 tiger;
    uchar digest[24] = {};
    uint digest_size = 0x18;
    tiger.hash(reinterpret_cast<const uchar*>(license_code), static_cast<uint>(std::strlen(license_code)), digest, &digest_size);
    uint offset = 0;
    ulong64 id = 0;
    return BytePacker::remove_buffer(digest, digest_size, 0, &offset, &id, 8) ? id : 0;
}

bool AuthUtility::get_license_key(const char* license_code, uchar* key24, std::string* error)
{
    std::memset(key24, 0, 24);
    if (license_code == nullptr)
    {
        // BD_MAGIC_LICENSE_KEY: read at run time from the installed executable (owner decision 4); never a literal.
        std::string install_path;
        GameProduct product;
        {
            KeySource& source = key_source();
            std::lock_guard<std::mutex> lock(source.mutex);
            install_path = source.install_path;
            product = source.product;
        }
        ExeKeys keys;
        std::string local_error;
        std::vector<uchar> bytes;
        if (!keys.load(install_path, product, &local_error) || !keys.get(KeyId::LicenseKey, &bytes, &local_error) || bytes.size() < 24)
        {
            if (local_error.empty()) local_error = "BD_MAGIC_LICENSE_KEY could not be read";
            BD_LOG(LogType::Error, "err/", "bdCore/bdAuthUtility", "License key unavailable: %s", local_error.c_str());
            if (error != nullptr) *error = local_error;
            std::fill(bytes.begin(), bytes.end(), uchar{0});
            return false;
        }
        std::memcpy(key24, bytes.data(), 24);
        std::fill(bytes.begin(), bytes.end(), uchar{0});
        return true;
    }
    HashTiger192 tiger;
    uint digest_size = 0x18;
    return tiger.hash(reinterpret_cast<const uchar*>(license_code), static_cast<uint>(std::strlen(license_code)), key24, &digest_size);
}

ulong64 AuthUtility::get_user_id(const char* user_name)
{
    char lowered[0x41] = {};
    uint length = static_cast<uint>(std::strlen(user_name));
    if (length > 0x40) length = 0x40; // 00929da0: min(strlen, 0x40) bytes copied, the terminator written after them
    std::memcpy(lowered, user_name, length);
    lowered[length] = '\0';
    for (char* p = lowered; *p != '\0'; ++p) *p = static_cast<char>(std::tolower(static_cast<unsigned char>(*p)));
    HashTiger192 tiger;
    uchar digest[24] = {};
    uint digest_size = 0x18;
    // The hash covers up to the first NUL, or 0x41 bytes when there is none (retail memchr(buf, 0, 0x41)).
    const void* nul = std::memchr(lowered, 0, sizeof(lowered));
    const uint hashed = nul == nullptr ? static_cast<uint>(sizeof(lowered)) : static_cast<uint>(static_cast<const char*>(nul) - lowered);
    if (!tiger.hash(reinterpret_cast<const uchar*>(lowered), hashed, digest, &digest_size))
    {
        BD_LOG(LogType::Error, "err/", "bdCore/bdAuthUtility", "Hash failed.");
        return 0;
    }
    uint offset = 0;
    ulong64 id = 0;
    return BytePacker::remove_buffer(digest, digest_size, 0, &offset, &id, 8) ? id : 0;
}

void AuthUtility::set_key_source(const std::string& install_path, GameProduct product)
{
    KeySource& source = key_source();
    std::lock_guard<std::mutex> lock(source.mutex);
    source.install_path = install_path;
    source.product = product;
}

void AuthUtility::set_magic_number_provider(MagicNumberProvider provider, void* user)
{
    KeySource& source = key_source();
    std::lock_guard<std::mutex> lock(source.mutex);
    source.magic_provider = provider;
    source.magic_user = user;
}

bool AuthUtility::magic_number(uint* value, std::string* error)
{
    MagicNumberProvider provider;
    void* user;
    {
        KeySource& source = key_source();
        std::lock_guard<std::mutex> lock(source.mutex);
        provider = source.magic_provider;
        user = source.magic_user;
    }
    std::string local_error;
    if (provider == nullptr)
        local_error = "BD_MAGIC_NUMBER is not resolved (no provider registered; owner decision pending, Docs/DemonwarePort.md section 8)";
    else if (provider(user, value, &local_error))
        return true;
    if (error != nullptr) *error = local_error;
    return false;
}
} // namespace online_demonware::bd
