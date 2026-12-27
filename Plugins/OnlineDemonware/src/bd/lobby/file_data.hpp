// bdFileData (chunk C5a; recomp bdLobby/bdLobby_bdFileData.cpp: 00937d90 ctor(fileData, fileSize), 00937dc0 dtor, 00937e00 deserialize). Header only.
// The result of a storage file read: one typed blob read into the caller's memory `m_fileData` (capacity m_fileSize on entry; on return the wire
// size, which may exceed the capacity: the blob read then truncates and warns, like retail).
#pragma once

#include "bd/lobby/task_result.hpp"

namespace online_demonware::bd
{
class FileData : public TaskResult
{
public:
    FileData(void* file_data, uint file_size) : m_fileData(file_data), m_fileSize(file_size) {}
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        m_received = true; // a row reached this object: m_fileSize is now the wire size, not the capacity it was constructed with
        return buffer->read_blob(static_cast<uchar*>(m_fileData), &m_fileSize);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(FileData)); }

    void* m_fileData;
    uint m_fileSize;
    bool m_received = false; // non retail: set by deserialize (the retail m_fileSize doubles as capacity and result, so "nothing arrived" is not detectable there)
};
} // namespace online_demonware::bd
