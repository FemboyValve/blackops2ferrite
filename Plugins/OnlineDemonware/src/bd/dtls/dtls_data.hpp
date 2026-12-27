// bdDTLSData (chunk C2, recomp bdSocket_bdDTLSData.cpp: 00959d90 default ctor, 00959db0 (vtag, counter) ctor, 00959de0 dtor, 00959e50 / 0095a100
// deserialize (header form / payload form), 00959df0 / 00959ee0 serialize (header form / payload form)).
//
// The data packet of the socket router. Wire: header (type 6, counter = the association's sequence) | shared key tag (8 bytes = the first 8 bytes
// of the association key, compared on receive) | plaintext prefix length (2) | prefix, padded with 0x01 up to a multiple of 8 and XORed with the
// 8 byte security id | the rest of the payload in clear.
//
// The payload passed to serialize / returned by deserialize is: prefixLength (2 bytes, host order) | prefix (prefixLength bytes) | rest. The prefix
// is the small block of the application packet that the router hides (the lobby/connection layer header); everything after it is sent as is.
// The retail `cypher` and `lastSequenceNumber` parameters are accepted for signature fidelity and are not used by the algorithm.
#pragma once

#include "bd/core/cypher.hpp"
#include "bd/core/security_id.hpp"
#include "bd/core/sequence_number.hpp"
#include "bd/dtls/dtls_header.hpp"

namespace online_demonware::bd
{
class DTLSData : public DTLSHeader
{
public:
    static constexpr uint kHmacSize = 8;

    DTLSData() { for (uint i = 0; i < kHmacSize; ++i) m_hmac[i] = 0; }
    DTLSData(ushort vtag, ushort counter) : DTLSHeader(DTLSPacketType::Data, vtag, counter) { for (uint i = 0; i < kHmacSize; ++i) m_hmac[i] = 0; }
    ~DTLSData() override = default;

    const uchar* get_hmac() const { return m_hmac; }

    // Header + the 8 byte key tag.
    bool serialize(void* data, uint size, uint offset, uint* new_offset) const override;
    bool deserialize(const void* data, uint size, uint offset, uint* new_offset) override;

    // Payload forms (see the file comment). `in_data` of serialize holds prefixLength | prefix | rest.
    bool serialize(void* out_data, uint out_size, uint out_offset, uint* out_new_offset, const SequenceNumber* last_sequence_number, const uchar* shared_key,
        const uchar* in_data, uint in_size, Cypher* cypher, const SecurityID& sec_id);
    // `out_data` receives prefixLength | prefix | rest; `*out_size` its size. Needs out_max_size >= *out_size + 8.
    bool deserialize(const void* in_data, uint in_size, uint in_offset, uint* in_new_offset, const SequenceNumber* last_sequence_number, const uchar* shared_key,
        uchar* out_data, uint out_max_size, uint* out_size, Cypher* cypher, const SecurityID& sec_id);

private:
    uchar m_hmac[kHmacSize];
};
} // namespace online_demonware::bd
