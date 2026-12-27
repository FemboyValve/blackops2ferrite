// bdCookie (recomp bdConnection_bdCookie.cpp: 009ce540 / 009ce9b0 ctors, 009ce760 deserialize, 009ce5a0 serialize, 009ce750 getSerializedSize).
//
// Deviation (documented in DemonwareProvenance.md): deserialize requires the full 0x28 bytes before it touches the HMAC input (the recomp
// only required 0x15 and then hashed 20 bytes past the end of a short buffer).
#include "bd/connection/cookie.hpp"

#include "bd/core/byte_packer.hpp"
#include "bd/core/h_mac_sha1.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>
#include <mutex>

namespace online_demonware::bd
{
namespace
{
uchar g_cookieSecret[Cookie::kHmacSize]; // bdCookie::m_secret
std::once_flag g_cookieSecretOnce;       // bdCookie::m_secretInitialized

void ensure_cookie_secret()
{
    std::call_once(g_cookieSecretOnce, []() { TrulyRandomImpl::get_instance().get_random_ubyte8(g_cookieSecret, Cookie::kHmacSize); });
}
} // namespace

Cookie::Cookie(uint local_tag, uint peer_tag, uint local_tie_tag, uint peer_tie_tag)
    : m_localTag(local_tag), m_peerTag(peer_tag), m_localTieTag(local_tie_tag), m_peerTieTag(peer_tie_tag)
{
    ensure_cookie_secret();
}

uint Cookie::serialize(uchar* data, uint size) const
{
    uint offset = kHmacSize;
    const uint reserved = 0;
    if (BytePacker::append_buffer(data, size, kHmacSize, &offset, &reserved, 4) &&
        BytePacker::append_buffer(data, size, offset, &offset, &m_localTag, 4) &&
        BytePacker::append_buffer(data, size, offset, &offset, &m_peerTag, 4) &&
        BytePacker::append_buffer(data, size, offset, &offset, &m_peerTieTag, 4))
    {
        BytePacker::append_buffer(data, size, offset, &offset, &m_localTieTag, 4);
    }
    if (data != nullptr)
    {
        ensure_cookie_secret();
        std::memset(data, 0, kHmacSize);
        HMacSHA1 hmac(g_cookieSecret, kHmacSize);
        hmac.process(data + kHmacSize, offset - kHmacSize);
        uint length = kHmacSize;
        hmac.get_data(data, &length);
    }
    return offset;
}

bool Cookie::deserialize(const uchar* data, uint size, uint* offset)
{
    uint local = *offset;
    if (size - local < kSerializedSize || size < local) return false;
    ensure_cookie_secret();
    const uchar* wire = data + local;
    uchar expected[kHmacSize] = {};
    {
        HMacSHA1 hmac(g_cookieSecret, kHmacSize);
        hmac.process(wire + kHmacSize, get_serialized_size() - kHmacSize);
        uint length = kHmacSize;
        hmac.get_data(expected, &length);
    }
    if (bd_memcmp(wire, expected, kHmacSize) != 0)
    {
        BD_LOG(LogType::Warning, "warn/", "bdConnection/packet", "cookie failed HMac test.");
        return false;
    }
    local += kHmacSize;
    uint reserved = 0;
    uint local_tag = 0;
    uint peer_tag = 0;
    uint peer_tie_tag = 0;
    uint local_tie_tag = 0;
    if (BytePacker::remove_buffer(data, size, local, &local, &reserved, 4) && BytePacker::remove_buffer(data, size, local, &local, &local_tag, 4) &&
        BytePacker::remove_buffer(data, size, local, &local, &peer_tag, 4) && BytePacker::remove_buffer(data, size, local, &local, &peer_tie_tag, 4) &&
        BytePacker::remove_buffer(data, size, local, &local, &local_tie_tag, 4))
    {
        m_localTag = local_tag;
        m_peerTag = peer_tag;
        m_peerTieTag = peer_tie_tag;
        m_localTieTag = local_tie_tag;
        *offset = local;
        return true;
    }
    return false;
}
} // namespace online_demonware::bd
