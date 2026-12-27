// bdMessage (chunk C2, recomp bdConnection_bdMessage.cpp: 009cd650 ctor, 009cd7c0 dtor, 009cd870 getPayload, 009cd640 getType,
// 009cd950 getUnencryptedPayload, 009cd940 hasPayload, 009cd980 hasUnencryptedPayload).
//
// One application message: a type byte, an optional bit packed (encrypted section) payload and an optional raw byte (unencrypted section)
// payload. The payload is stored as a BitBuffer whose first bit is the "type checked" flag.
#pragma once

#include "bd/core/bit_buffer.hpp"
#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class Message : public Referencable
{
public:
    // The retail constructor. `payload`/`size` = the serialized bytes of a BitBuffer (size in bytes, including the type checked bit
    // when has_type_checked_bit); `unenc_payload`/`unenc_size` = raw bytes copied into a ByteBuffer. Null or zero sized parts stay absent.
    Message(uchar type, const uchar* payload, uint size, bool has_type_checked_bit, const uchar* unenc_payload, uint unenc_size);
    // Not in the recomp (the writer side of the SDK): an empty message whose get_payload() creates a BitBuffer with the given type check.
    Message(uchar type, bool payload_type_checked);
    ~Message() override = default;

    uchar get_type() const { return m_type; }
    // Creates an empty payload BitBuffer when none exists (retail behaviour), so the result is never null.
    Reference<BitBuffer> get_payload();
    Reference<ByteBuffer> get_unencrypted_payload() const { return m_unencPayload; }
    bool has_payload() const { return m_payload.get() != nullptr; }
    bool has_unencrypted_payload() const { return m_unencPayload.get() != nullptr; }
    // Not in the recomp: attach an unencrypted payload (copies `size` bytes).
    void set_unencrypted_payload(const uchar* data, uint size);

private:
    uchar m_type;
    Reference<BitBuffer> m_payload;
    bool m_payloadTypeChecked;
    Reference<ByteBuffer> m_unencPayload;
};
} // namespace online_demonware::bd
