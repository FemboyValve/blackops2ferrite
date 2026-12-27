// bdPreCopyResult (chunk C5b; recomp bdLobby/bdLobby_bdPreCopyResult.cpp: 00941630 ctor, 00941620 reset, 00941610 sizeOf (0x18c on x86),
// 00941680 deserialize). Header only.
//
// One copy source / destination pair of the pre-copy task. `m_source` points at the content streaming URL the same index of the pre-copy task
// result list fills (bdContentStreamingBase wires m_preCopyResults[i].m_source = &m_URLs[i]). Wire: the URL (see URL), then string destination
// (0x180), u32 fileSize. deserialize() fails without a source (retail checked the pointer).
#pragma once

#include "bd/lobby/task_result.hpp"
#include "bd/lobby/url.hpp"

namespace online_demonware::bd
{
class PreCopyResult : public TaskResult
{
public:
    static constexpr uint kMaxDestinationSize = 0x180;

    PreCopyResult() { reset(); }

    void reset()
    {
        m_destination[0] = '\0';
        m_fileSize = 0;
    }
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        reset();
        if (m_source == nullptr) return false;
        return m_source->deserialize(buffer) && buffer->read_string(m_destination, kMaxDestinationSize) && buffer->read_uint32(&m_fileSize);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(PreCopyResult)); }

    URL* m_source = nullptr;
    char m_destination[kMaxDestinationSize];
    uint m_fileSize = 0;
};
} // namespace online_demonware::bd
