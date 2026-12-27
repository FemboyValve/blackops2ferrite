// bdFileInfo (chunk C5a; recomp bdLobby/bdLobby_bdFileInfo.cpp: 00937e80 ctor, 00937ed0 dtor, 00937f20 deserialize, 00937ee0 sizeOf = 0xb0). Header only.
// One row of a storage listing. Wire (typed): u32 fileSize, u64 fileID, u32 createTime, u32 modifiedTime, bool visibility (true = private),
// u64 ownerID, string fileName (128). The retail constructor sets the visibility to the invalid value BD_MAX_VISIBILITY_TYPE (2).
#pragma once

#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
// bdVisibility.
enum class Visibility : uint
{
    Public = 0,
    Private = 1,
    Max = 2,
};

class FileInfo : public TaskResult
{
public:
    FileInfo() { std::memset(m_fileName, 0, sizeof(m_fileName)); }
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        bool is_private = false;
        bool ok = buffer->read_uint32(&m_fileSize) && buffer->read_uint64(&m_fileID) && buffer->read_uint32(&m_createTime) &&
                  buffer->read_uint32(&m_modifedTime) && buffer->read_bool(&is_private);
        m_visibility = is_private ? Visibility::Private : Visibility::Public;
        return ok && buffer->read_uint64(&m_ownerID) && buffer->read_string(m_fileName, 0x80);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(FileInfo)); }

    ulong64 m_fileID = 0;
    uint m_createTime = 0;
    uint m_modifedTime = 0;
    Visibility m_visibility = Visibility::Max;
    ulong64 m_ownerID = 0;
    char m_fileName[0x80];
    uint m_fileSize = 0;
};
} // namespace online_demonware::bd
