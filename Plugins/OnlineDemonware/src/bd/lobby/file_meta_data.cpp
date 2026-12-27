// bdFileMetaData. Recomp: bdLobby/bdLobby_bdFileMetaData.cpp. No task is started here.
#include "bd/lobby/file_meta_data.hpp"

namespace online_demonware::bd
{
void FileMetaData::reset()
{
    m_fileID = 0;
    m_fileSlot = 0;
    m_createTime = 0;
    m_modifedTime = 0;
    m_fileSize = 0;
    m_ownerID = 0;
    m_numTags = 0;
    m_metaDataSize = 0;
    m_summaryFileSize = 0;
    m_numCopiesMade = 0;
    m_originID = 0;
    m_category = 0;
    reset_arrays();
}

void FileMetaData::reset_arrays()
{
    std::memset(m_fileName, 0, sizeof(m_fileName));
    std::memset(m_url, 0, sizeof(m_url));
    std::memset(m_ownerName, 0, sizeof(m_ownerName));
    std::memset(m_metaData, 0, sizeof(m_metaData));
    for (uint i = 0; i < m_numTags && i < kMaxTags; ++i) m_tags[i].set(0, 0);
}

bool FileMetaData::deserialize(Reference<ByteBuffer> buffer)
{
    reset(); // retail call 0093a4e0
    bool ok = buffer->read_uint64(&m_fileID) && buffer->read_uint32(&m_createTime) && buffer->read_uint32(&m_modifedTime) &&
              buffer->read_uint32(&m_fileSize) && buffer->read_uint64(&m_ownerID) && buffer->read_string(m_ownerName, 0x40) &&
              buffer->read_uint16(&m_fileSlot) && buffer->read_string(m_fileName, 0x80) && buffer->read_string(m_url, 0x180) &&
              buffer->read_uint16(&m_category);
    m_metaDataSize = kMaxMetaDataSize;
    ok = ok && buffer->read_blob(m_metaData, &m_metaDataSize) && buffer->read_uint32(&m_summaryFileSize);
    const bool array_started = ok && buffer->read_array_start(10, &m_numTags);
    ok = array_started;
    if (m_numTags != 0) m_numTags >>= 1; // the array counts u64 words, two per tag
    if (m_numTags > kMaxTags)
    {
        m_numTags = 0;
        ok = false;
    }
    for (uint i = 0; i < m_numTags && ok; ++i) ok = m_tags[i].deserialize(buffer);
    if (array_started) buffer->read_array_end(); // restores the type check mode saved by read_array_start
    return ok && buffer->read_uint32(&m_numCopiesMade) && buffer->read_uint64(&m_originID);
}
} // namespace online_demonware::bd
