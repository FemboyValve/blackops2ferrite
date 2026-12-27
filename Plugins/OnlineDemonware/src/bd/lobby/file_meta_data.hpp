// bdFileMetaData (chunk C5a; recomp bdLobby/bdLobby_bdFileMetaData.cpp: 0093a3f0 ctor, 0093a2f0 dtor, 0093a530 deserialize, 0093a4e0 reset,
// 0093a360 resetArrays, 0093a3e0 sizeOf = 0xa28).
//
// One content streaming / pooled storage file record. Wire (typed): u64 fileID, u32 createTime, u32 modifiedTime, u32 fileSize, u64 ownerID,
// string ownerName (64), u16 fileSlot, string fileName (128), string url (384), u16 category, blob metaData (<= 512), u32 summaryFileSize,
// array of u64 (two per tag: primary, secondary), u32 numCopiesMade, u64 originID.
// HARDENING (not retail): a tag count above the 60 slot array fails the read (retail wrote past the array).
#pragma once

#include "bd/lobby/tag.hpp"
#include "bd/lobby/task_result.hpp"

#include <cstring>

namespace online_demonware::bd
{
class FileMetaData : public TaskResult
{
public:
    static constexpr uint kMaxTags = 60;
    static constexpr uint kMaxMetaDataSize = 0x200;

    FileMetaData() { reset(); }
    bool deserialize(Reference<ByteBuffer> buffer) override;
    uint size_of() const override { return static_cast<uint>(sizeof(FileMetaData)); }
    void reset();
    void reset_arrays();

    ulong64 m_fileID = 0;
    uint m_createTime = 0;
    uint m_modifedTime = 0;
    uint m_fileSize = 0;
    ulong64 m_ownerID = 0;
    char m_ownerName[0x40];
    ushort m_fileSlot = 0;
    char m_fileName[0x80];
    char m_url[0x180];
    ushort m_category = 0;
    uint m_numTags = 0;
    uchar m_metaData[kMaxMetaDataSize];
    uint m_metaDataSize = 0;
    uint m_summaryFileSize = 0;
    Tag m_tags[kMaxTags];
    uint m_numCopiesMade = 0;
    ulong64 m_originID = 0;
};
} // namespace online_demonware::bd
