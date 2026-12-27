// bdFileID (chunk C5a; recomp bdLobby/bdLobby_bdFileID.cpp: 0093bc50 ctor, 0093bc70 dtor, 0092dca0 deserialize, 0093bc80 serialize). Header only.
// One typed u64 (the id of a stored file). Used by storage / pooled storage replies and requests.
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class FileID : public TaskResult
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override { return buffer->read_uint64(&m_fileID); }
    uint size_of() const override { return static_cast<uint>(sizeof(FileID)); }
    void serialize(ByteBuffer* buffer) const { buffer->write_uint64(m_fileID); }

    ulong64 m_fileID = 0;
};
} // namespace online_demonware::bd
