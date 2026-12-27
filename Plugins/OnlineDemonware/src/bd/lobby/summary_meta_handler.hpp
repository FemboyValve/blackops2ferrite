// bdSummaryMetaHandler (chunk C5b; recomp bdLobby/bdLobby_bdSummaryMetaHandler.cpp: 009414f0 ctor, 00941520 sizeOf (0x184), 00941560 deserialize).
// Header only. The result row of the pre-download-summary task: a bdFileMetaData (chunk C5a) of which only two fields are read.
// Wire (typed): string url (0x180) into FileMetaData::m_url (recomp offset +234), u32 into FileMetaData::m_fileSize (offset +24).
#pragma once

#include "bd/lobby/file_meta_data.hpp"

namespace online_demonware::bd
{
class SummaryMetaHandler : public FileMetaData
{
public:
    bool deserialize(Reference<ByteBuffer> buffer) override
    {
        return buffer->read_string(m_url, sizeof(m_url)) && buffer->read_uint32(&m_fileSize);
    }
    uint size_of() const override { return static_cast<uint>(sizeof(SummaryMetaHandler)); }
};
} // namespace online_demonware::bd
