// bdDTLSInit (chunk C2, recomp bdSocket_bdDTLSInit.cpp: 00958720 default ctor, 00958780 (initTag, secID) ctor, 009587f0 dtor, 009588e0 deserialize,
// 00958800 getInitTag, 00958810 getSecID, 00958860 serialize). Wire (16 bytes): header (type 1) | initTag (2) | security id (8).
#pragma once

#include "bd/core/security_id.hpp"
#include "bd/dtls/dtls_header.hpp"

namespace online_demonware::bd
{
class DTLSInit : public DTLSHeader
{
public:
    DTLSInit() : m_initTag(0) {}
    DTLSInit(ushort init_tag, const SecurityID& sec_id) : DTLSHeader(DTLSPacketType::Init, 0, 0), m_initTag(init_tag), m_secID(sec_id) {}
    ~DTLSInit() override = default;

    ushort get_init_tag() const { return m_initTag; }
    SecurityID get_sec_id() const { return m_secID; }

    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

private:
    ushort m_initTag;
    SecurityID m_secID;
};
} // namespace online_demonware::bd
