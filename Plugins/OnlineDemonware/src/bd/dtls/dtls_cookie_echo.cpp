// bdDTLSCookieEcho (recomp bdSocket_bdDTLSCookieEcho.cpp: 009585c0 ctor, 009583f0 deserialize, 00958340 serialize).
#include "bd/dtls/dtls_cookie_echo.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
DTLSCookieEcho::DTLSCookieEcho()
{
    std::memset(m_ca, 0, sizeof(m_ca));
    std::memset(m_secID, 0, sizeof(m_secID));
    std::memset(m_ECCKey, 0, sizeof(m_ECCKey));
}

DTLSCookieEcho::DTLSCookieEcho(ushort vtag, const DTLSInitAck& cookie, const Reference<CommonAddr>& local_common_addr, ECCKey* ecc_key)
    : DTLSHeader(DTLSPacketType::CookieEcho, vtag, 0), m_cookie(cookie)
{
    std::memset(m_ca, 0, sizeof(m_ca));
    std::memset(m_secID, 0, sizeof(m_secID));
    std::memset(m_ECCKey, 0, sizeof(m_ECCKey));
    const SecurityID sec_id = cookie.get_sec_id();
    uchar ca[CommonAddr::kSerializedSize] = {};
    if (local_common_addr.get() != nullptr) local_common_addr->serialize(ca);
    uchar key[ECCKey::kExportedSize] = {};
    uint key_length = ECCKey::kExportedSize;
    const bool exported = ecc_key != nullptr && ecc_key->export_key(key, &key_length);
    if (!exported || key_length != ECCKey::kExportedSize) BD_LOG(LogType::Warning, "warn/", "dtls cookie echo", "problem with key");
    std::memcpy(m_ca, ca, sizeof(m_ca));
    std::memcpy(m_secID, sec_id.ab, 8);
    std::memcpy(m_ECCKey, key, sizeof(m_ECCKey));
}

bool DTLSCookieEcho::serialize(void* data, uint size, uint offset, uint* new_offset) const
{
    *new_offset = offset;
    if (DTLSHeader::serialize(data, size, offset, new_offset) && m_cookie.serialize(data, size, *new_offset, new_offset) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_ca, CommonAddr::kSerializedSize) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_secID, 8) &&
        BytePacker::append_buffer(data, size, *new_offset, new_offset, m_ECCKey, ECCKey::kExportedSize))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}

bool DTLSCookieEcho::deserialize(const void* data, uint size, uint offset, uint* new_offset)
{
    *new_offset = offset;
    if (DTLSHeader::deserialize(data, size, offset, new_offset) && m_cookie.deserialize(data, size, *new_offset, new_offset) &&
        BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_ca, CommonAddr::kSerializedSize) &&
        BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_secID, 8) &&
        BytePacker::remove_buffer(data, size, *new_offset, new_offset, m_ECCKey, ECCKey::kExportedSize))
    {
        return true;
    }
    *new_offset = offset;
    return false;
}
} // namespace online_demonware::bd
