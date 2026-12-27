// bdAuthTicket. Recomp: bdLobby/bdLobby_bdAuthTicket.cpp (009419d0, 00941a30).
#include "bd/lobby/auth_ticket.hpp"

#include "bd/core/byte_packer.hpp"

namespace online_demonware::bd
{
bool AuthTicket::deserialize(const void* buffer)
{
    if (buffer == nullptr) return false;
    uint offset = 0;
    const auto read = [&](void* field, uint size) { return BytePacker::remove_buffer(buffer, kSerializedSize, offset, &offset, field, size); };
    return read(&m_magicNumber, sizeof(m_magicNumber)) && read(&m_type, sizeof(m_type)) && read(&m_titleID, sizeof(m_titleID)) &&
           read(&m_timeIssued, sizeof(m_timeIssued)) && read(&m_timeExpires, sizeof(m_timeExpires)) && read(&m_licenseID, sizeof(m_licenseID)) &&
           read(&m_userID, sizeof(m_userID)) && read(m_username, sizeof(m_username)) && read(m_sessionKey, sizeof(m_sessionKey)) &&
           read(m_usingHashMagicNumber, sizeof(m_usingHashMagicNumber)) && read(m_hash, sizeof(m_hash));
}
} // namespace online_demonware::bd
