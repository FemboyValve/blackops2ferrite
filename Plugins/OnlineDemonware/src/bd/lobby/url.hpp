// bdURL (chunk C5b; recomp bdLobby/bdLobby_bdURL.cpp: 00941760 ctor, 009417a0 sizeOf, 009417e0 deserialize). Header only.
// A content streaming server address handed out by the pre-upload / pre-download tasks.
// Wire (typed): string url (0x180), u16 serverType, string serverIndex (0x80), u64 fileID.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class URL : public TaskResult
{
public:
    static constexpr uint kMaxUrlSize = 0x180;
    static constexpr uint kMaxServerIndexSize = 0x80;

    URL() { m_url[0] = '\0'; m_serverIndex[0] = '\0'; }

    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_url, kMaxUrlSize) && buffer->read_uint16(&m_serverType) &&
               buffer->read_string(m_serverIndex, kMaxServerIndexSize) && buffer->read_uint64(&m_fileID);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(URL)); }

    char m_url[kMaxUrlSize] = {};
    ushort m_serverType = 0;
    char m_serverIndex[kMaxServerIndexSize] = {};
    ulong64 m_fileID = 0;
};
} // namespace online_demonware::bd
