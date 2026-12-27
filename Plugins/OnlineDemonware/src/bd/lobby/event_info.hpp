// bdEventInfo (chunk C5a; recomp bdLobby/bdLobby_bdEventInfo.cpp: 0092dac0 ctor, 0092dae0 dtor, 0092db80 deserialize, 0092daf0 serialize, sizeOf 0x14).
// One telemetry event: wire (typed) u32 category, bool isBinary, then a blob (binary) or a string of `m_length` bytes. m_eventDesc points at caller memory
// (borrowed). Telemetry: the task that sends it (bdEventLog::recordEventsMixed) is Refused by the allowlist.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class EventInfo : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        const bool ok = buffer->read_uint32(&m_category) && buffer->read_bool(&m_isBinary);
        // Retail reads the payload regardless of `ok` (and ignores its result); a null destination just consumes it.
        if (!m_isBinary)
            buffer->read_string(reinterpret_cast<char*>(m_eventDesc), m_length);
        else
            buffer->read_blob(m_eventDesc, &m_length);
        return ok;
    }
    uint size_of() const override { return static_cast<uint>(sizeof(EventInfo)); }
    void serialize(ByteBuffer* buffer) const
    {
        buffer->write_uint32(m_category);
        buffer->write_bool(m_isBinary);
        if (m_isBinary)
            buffer->write_blob(m_eventDesc, m_length);
        else
            buffer->write_string(reinterpret_cast<const char*>(m_eventDesc), m_length);
    }

    bool m_isBinary = false;
    uint m_category = 0;
    uint m_length = 0;
    uchar* m_eventDesc = nullptr;
};
} // namespace online_demonware::bd
