// bdDTLSHeader (chunk C2, recomp bdSocket/bdSocket_bdDTLSHeader.cpp: 00959ba0 default ctor, 00959bd0 (type, vtag, counter) ctor, 00959bc0 dtor,
// 00959cd0 deserialize, 00959c10 getCounter, 00959c00 getVtag, 00959c20 serialize).
//
// The 6 byte header of every DTLS-like packet of the socket router: type (1) | version (1, always 2 when sent) | vtag (2) | counter (2).
// All DTLS packet classes derive from it; serialize / deserialize are virtual (vtable +4 / +8) and return false with the offset reset on failure.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// bdDTLSPacketTypes (wire values)
enum class DTLSPacketType : uchar
{
    Init = 1,
    InitAck = 2,
    CookieEcho = 3,
    CookieAck = 4,
    Error = 5,
    Data = 6,
};

// bdDTLSErrorType (the byte of a DTLS error packet)
enum class DTLSErrorType : uchar
{
    BadSecurityId = 0,
    InvalidState = 1,
};

class DTLSHeader
{
public:
    static constexpr uint kSerializedSize = 6;
    static constexpr uchar kVersion = 2;

    DTLSHeader() : m_type(0), m_version(0), m_vtag(0), m_counter(0) {}
    DTLSHeader(DTLSPacketType type, ushort vtag, ushort counter) : m_type(static_cast<uchar>(type)), m_version(kVersion), m_vtag(vtag), m_counter(counter) {}
    virtual ~DTLSHeader() = default;

    uchar get_type() const { return m_type; }
    ushort get_vtag() const { return m_vtag; }
    ushort get_counter() const { return m_counter; }

    // `*new_offset` = offset + the bytes written / read; on failure serialize resets it to `offset` (deserialize to 0, like retail).
    virtual bool serialize(void* data, uint size, uint offset, uint* new_offset) const;
    virtual bool deserialize(const void* data, uint size, uint offset, uint* new_offset);

protected:
    uchar m_type;
    uchar m_version;
    ushort m_vtag;
    ushort m_counter;
};
} // namespace online_demonware::bd
