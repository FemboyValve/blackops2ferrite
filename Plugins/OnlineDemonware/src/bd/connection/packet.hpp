// bdPacket (chunk C2, recomp bdConnection_bdPacket.cpp: 009cfb00 default ctor, 009cfb20 (tag, bufferSize) ctor, 009cfb60 dtor,
// 009cfa50 addChunk, 009cf5e0 deserialize, 009cfbe0 getNextChunk, 009cf550 isEmpty, 009cf2d0 serialize; list instances 009ccac0 clear,
// 00935960 insertAfter).
//
// One UDP datagram of the connection layer (after the DTLS layer decrypted it). Wire: encryptedLength (2) | tag (4, the verification tag of
// the receiver) | chunks... (encryptedLength counts the tag and the chunks) | unencrypted section (the unencrypted payload bytes of the data
// chunks, in chunk order). A packet holds at most 100 chunks on receive; padding chunks (type 1) are one byte.
#pragma once

#include "bd/connection/chunk.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/containers.hpp"

namespace online_demonware::bd
{
class Packet
{
public:
    static constexpr uint kHeaderSize = 6; // length (2) + tag (4)
    static constexpr uint kMaxChunks = 100;

    Packet() : m_tag(0), m_bufferSize(0), m_currentSize(0) {}
    // `buffer_size` = the datagram capacity; the packet reserves kHeaderSize twice like retail (m_bufferSize = size - 6, m_currentSize = 6).
    Packet(uint tag, uint buffer_size) : m_tag(tag), m_bufferSize(buffer_size - kHeaderSize), m_currentSize(kHeaderSize) {}

    // False when the chunk does not fit (the packet is unchanged).
    bool add_chunk(const Reference<Chunk>& chunk);
    // Takes the first chunk out of the packet (false when empty).
    bool get_next_chunk(Reference<Chunk>* chunk);
    bool is_empty() const { return m_chunks.size() == 0; }
    uint get_tag() const { return m_tag; }

    // Returns the total size written, 0 on failure. outBuffer == nullptr is the counting pass.
    uint serialize(uchar* out_buffer, uint out_size);
    bool deserialize(const uchar* in_data, uint in_size);

private:
    LinkedList<Reference<Chunk>> m_chunks;
    Reference<CommonAddr> m_me;
    uint m_tag;
    uint m_bufferSize;
    uint m_currentSize;
};
} // namespace online_demonware::bd
