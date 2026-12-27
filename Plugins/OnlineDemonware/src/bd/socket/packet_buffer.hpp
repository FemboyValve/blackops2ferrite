// bdPacketBuffer (chunk C3a): per-peer buffers that hold the datagrams sent before the DTLS association of a peer is connected; they are
// flushed through the association once it is. Up to 10 peers, 1 KiB per peer, packets stored as [length uint32 (host order)][payload].
// Recomp: Engine/Demonware/bdSocket/bdSocket_bdPacketBuffer.cpp (00957550 bufferPacket, 00957350 clearAll, 009575d0 clearBuffer,
// 00957370 findBuffer, 00957600 flushBuffer; bdPacketBufferInternal 009573d0 bufferPacket, 00957320 clearBuffer, 00957470 flushBuffer,
// 00957330 getKey, 00957340 setKey).
//
// The buffers are keyed by Endpoint::get_hash(); the key 0 marks an empty slot (like retail), so a peer whose endpoint hashes to 0 is
// never recognised as having a buffer and every packet for it opens a fresh slot.
// The router creates no PacketBuffer unless asked to (SocketRouter::set_send_to_buffer): in the retail image m_sendtoBuffer stays null.
//
// RECOVERY FIX (decision of this port): the security id that flush_buffer passes to the association is the flushed endpoint's own id.
// The decompiled expression was stack garbage (key bytes followed by an unrelated code address); SocketRouter::send_to sends with the
// address handle's endpoint security id, and cache_send_to flushes that same endpoint.
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/byte_packer.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/types.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
// bdPacketBufferInternal.
class PacketBufferInternal
{
public:
    static constexpr uint kBufferSize = 0x400;

    PacketBufferInternal() : m_offset(0), m_key(0) {}
    // Appends [length][data] when offset + 4 + length < 0x400 (strict, like retail), otherwise logs and returns false.
    bool buffer_packet(const void* data, uint length);
    void clear_buffer()
    {
        m_offset = 0;
        m_key = 0;
    }
    uint get_key() const { return m_key; }
    void set_key(uint key) { m_key = key; }
    uint get_offset() const { return m_offset; }

    // Sends every stored packet through `sender->send_to(real_addr, data, length, sec_id)`, clears the buffer and returns the number of
    // bytes the sender accepted. A negative send result stops the flush (logged) and drops the rest.
    template <class Sender>
    int flush_buffer(Sender* sender, const Addr& real_addr, const SecurityID& sec_id)
    {
        uint position = 0;
        int sent = 0;
        while (position < m_offset)
        {
            uint length = 0;
            if (!BytePacker::remove_buffer(m_buffer, m_offset, position, &position, &length, 4)) break;
            const int result = sender->send_to(real_addr, m_buffer + position, length, sec_id);
            if (result < 0)
            {
                char text[0x16] = {};
                real_addr.to_string(text, sizeof(text));
                BD_LOG(LogType::Warning, "warn/", "bdSocket/socketbuffer", "Failed to send buffered packet to %s, error %d", text, result);
                break;
            }
            sent += result;
            position += length;
        }
        clear_buffer();
        return sent;
    }

private:
    uchar m_buffer[kBufferSize];
    uint m_offset;
    uint m_key;
};

class PacketBuffer
{
public:
    static constexpr uint kMaxBuffers = 10;

    PacketBuffer() : m_numActiveBuffers(0) {}

    // Buffers `data` for `key`; opens a buffer for a new key. False (logged) when no buffer is free or the buffer is full.
    bool buffer_packet(uint key, const void* data, uint length);
    void clear_all();
    // Clears the buffer of `key` (no-op when there is none).
    void clear_buffer(uint key);

    // Flushes the buffer of `endpoint` (its hash is the key) through `sender`; 0 when nothing is buffered.
    template <class Sender>
    int flush_buffer(const Endpoint& endpoint, Sender* sender, const Addr& real_addr)
    {
        if (m_numActiveBuffers == 0) return 0;
        PacketBufferInternal* buffer = find_buffer(endpoint.get_hash(), false);
        if (buffer == nullptr) return 0;
        const int sent = buffer->flush_buffer(sender, real_addr, endpoint.get_security_id());
        --m_numActiveBuffers;
        return sent;
    }

    uint get_num_active_buffers() const { return m_numActiveBuffers; }

private:
    // find_empty = true: the buffer already holding `key`, else the first empty one, else null. find_empty = false: only a buffer
    // holding `key` (null otherwise).
    PacketBufferInternal* find_buffer(uint key, bool find_empty);

    PacketBufferInternal m_buffers[kMaxBuffers];
    uint m_numActiveBuffers;
};
} // namespace online_demonware::bd
