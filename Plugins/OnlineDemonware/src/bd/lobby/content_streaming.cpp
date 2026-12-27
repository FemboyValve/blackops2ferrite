// bdContentStreaming. Recomp: bdLobby/bdLobby_bdContentStreaming.cpp (addresses in the header). Every task start passes through the allowlist
// RemoteTaskDispatcher (RemoteTaskManager::submit_task inside start_service_task): the read tasks of service 0x32 are Allowed, the upload / delete /
// copy tasks are Refused (rules_lobby_extra.inc), so a refused pre task leaves the transfer machine untouched and the method returns an empty task.
#include "bd/lobby/content_streaming.hpp"

#include "bd/lobby/service_task.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "lobby/contentStreaming";

// strlen bounded by `max` plus the terminator and the type byte (the retail memchr / "+ 2" capacity estimate).
uint bounded_size(const char* text, uint max)
{
    if (text == nullptr) return 0;
    const void* end = std::memchr(text, '\0', max);
    return (end == nullptr ? max : static_cast<uint>(static_cast<const char*>(end) - text)) + 2;
}

const uchar kEmptyBlob = 0;
} // namespace

// ---- reads ----------------------------------------------------------------------------------------------------------------------------------

Reference<RemoteTask> ContentStreaming::get_file_meta_data_by_id(uint num_file_ids, const ulong64* file_ids, FileMetaData* file_descriptors)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_file_ids * 8 + 0x45, kServiceId, kTaskGetFileMetaDataByID);
    bool ok = buffer->write_uint32(num_file_ids);
    for (uint i = 0; i < num_file_ids && ok; ++i) ok = buffer->write_uint64(file_ids[i]);
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskGetFileMetaDataByID, "bdContentStreaming::getFileMetaDataByID",
                kChannel, buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(file_descriptors, num_file_ids);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::list_all_publisher_files(uint start_date, ushort category, FileMetaData* file_descriptors, ushort max_num_results,
    ushort offset, const char* file_name)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4b + bounded_size(file_name, kMaxFileNameSize), kServiceId, kTaskListAllPublisherFiles);
    bool ok = buffer->write_uint32(start_date) && buffer->write_uint16(max_num_results) && buffer->write_uint16(offset) && buffer->write_uint16(category);
    if (ok && file_name != nullptr) ok = buffer->write_string(file_name, kMaxFileNameSize + 1);
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskListAllPublisherFiles, "bdContentStreaming::listAllPublisherFiles",
                kChannel, buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(file_descriptors, max_num_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::list_files_by_owners(const ulong64* owner_ids, uint num_owners, uint start_date, ushort category,
    FileMetaData* file_descriptors, ushort max_num_results, ushort offset, const char* file_name)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer =
        make_service_buffer(num_owners * 8 + 0x4b + bounded_size(file_name, kMaxFileNameSize), kServiceId, kTaskListFilesByOwners);
    bool ok = buffer->write_array_start(10, num_owners, 8);
    for (uint i = 0; i < num_owners; ++i) ok = ok && buffer->write_uint64(owner_ids[i]);
    buffer->write_array_end();
    ok = ok && buffer->write_uint32(start_date) && buffer->write_uint16(max_num_results) && buffer->write_uint16(offset) && buffer->write_uint16(category);
    if (ok && file_name != nullptr) ok = buffer->write_string(file_name, kMaxFileNameSize + 1);
    if (ok)
    {
        if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskListFilesByOwners, "bdContentStreaming::listFilesByOwners", kChannel,
                buffer) == LobbyErrorCode::NoError)
            remote_task->set_task_result(file_descriptors, max_num_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to write param into buffer");
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::download(ulong64 file_id, DownloadInterceptor* download_handler, FileMetaData* file_meta_data, uint start_byte,
    uint end_byte)
{
    if (!init_download(nullptr, 0, download_handler, file_meta_data, start_byte, end_byte)) return Reference<RemoteTask>();
    return run_pre_task(pre_download_by_file_id(file_id, kMaxDownloadSize, file_meta_data), [this] { return start_download(); });
}

Reference<RemoteTask> ContentStreaming::download(ulong64 file_id, void* file_data, uint file_size, FileMetaData* file_meta_data, uint start_byte,
    uint end_byte)
{
    if (!init_download(file_data, file_size, nullptr, file_meta_data, start_byte, end_byte)) return Reference<RemoteTask>();
    return run_pre_task(pre_download_by_file_id(file_id, file_size, file_meta_data), [this] { return start_download(); });
}

Reference<RemoteTask> ContentStreaming::download_publisher_file(ulong64 file_id, DownloadInterceptor* download_handler, FileMetaData* file_meta_data,
    uint start_byte, uint end_byte)
{
    if (!init_download(nullptr, 0, download_handler, file_meta_data, start_byte, end_byte)) return Reference<RemoteTask>();
    return run_pre_task(pre_download_publisher_file(file_id, kMaxDownloadSize, file_meta_data), [this] { return start_download(); });
}

Reference<RemoteTask> ContentStreaming::download_publisher_file(ulong64 file_id, void* file_data, uint file_size, FileMetaData* file_meta_data,
    uint start_byte, uint end_byte)
{
    if (!init_download(file_data, file_size, nullptr, file_meta_data, start_byte, end_byte)) return Reference<RemoteTask>();
    return run_pre_task(pre_download_publisher_file(file_id, file_size, file_meta_data), [this] { return start_download(); });
}

Reference<RemoteTask> ContentStreaming::download_user_summary(ulong64 file_id, void* summary_data, uint summary_data_size, uint start_byte, uint end_byte)
{
    m_summaryMeta.reset();
    if (!init_download(summary_data, summary_data_size, nullptr, &m_summaryMeta, start_byte, end_byte)) return Reference<RemoteTask>();
    m_taskData.m_fileID = file_id;
    return run_pre_task(pre_download_summary(), [this] { return start_download(); });
}

// ---- writes (refused by the allowlist) --------------------------------------------------------------------------------------------------------

Reference<RemoteTask> ContentStreaming::upload(ushort file_slot, UploadInterceptor* upload_handler, uint file_size, const char* file_name, ushort category,
    void* thumb_data, uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale)
{
    if (!init_upload(file_slot, nullptr, upload_handler, file_size, file_name, category, thumb_data, thumb_data_size, num_tags, tags, file_id,
            client_locale, false))
        return Reference<RemoteTask>();
    return run_pre_task(pre_upload(file_name, file_slot, file_size, category, m_URLs), [this] { return start_upload(); });
}

Reference<RemoteTask> ContentStreaming::upload(ushort file_slot, void* file_data, uint file_size, const char* file_name, ushort category, void* thumb_data,
    uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale)
{
    if (!init_upload(file_slot, file_data, nullptr, file_size, file_name, category, thumb_data, thumb_data_size, num_tags, tags, file_id, client_locale,
            false))
        return Reference<RemoteTask>();
    return run_pre_task(pre_upload(file_name, file_slot, file_size, category, m_URLs), [this] { return start_upload(); });
}

Reference<RemoteTask> ContentStreaming::upload_user_summary_meta_data(ulong64 file_id, void* summary_data, uint summary_data_size, void* meta_data,
    uint meta_data_size, uint num_tags, const Tag* tags)
{
    if (!init_upload(0, summary_data, nullptr, summary_data_size, nullptr, 0, meta_data, meta_data_size, num_tags, tags, nullptr, nullptr, true))
        return Reference<RemoteTask>();
    m_taskData.m_fileID = file_id;
    return run_pre_task(pre_upload_summary(), [this] { return start_upload(); });
}

Reference<RemoteTask> ContentStreaming::start_copy_from(ulong64 source_file_id, bool pooled, ushort file_slot, const char* file_name, ushort category,
    void* meta_data, uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id)
{
    if (!init_upload(file_slot, nullptr, nullptr, 0, file_name, category, meta_data, meta_data_size, num_tags, tags, file_id, nullptr, false))
        return Reference<RemoteTask>();
    m_copySourceFileID = source_file_id;
    m_wasCopyingPooledFile = pooled;
    return run_pre_task(pre_copy(source_file_id, pooled ? kTaskPreCopyFromPooledStorage : kTaskPreCopyFromUserStorage), [this] { return start_copy(); });
}

Reference<RemoteTask> ContentStreaming::copy_from_pooled_storage(ulong64 pooled_file_id, ushort file_slot, const char* file_name, ushort category,
    void* meta_data, uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id)
{
    return start_copy_from(pooled_file_id, true, file_slot, file_name, category, meta_data, meta_data_size, num_tags, tags, file_id);
}

Reference<RemoteTask> ContentStreaming::copy_from_user_storage(ulong64 user_file_id, ushort file_slot, const char* file_name, ushort category,
    void* meta_data, uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id)
{
    return start_copy_from(user_file_id, false, file_slot, file_name, category, meta_data, meta_data_size, num_tags, tags, file_id);
}

Reference<RemoteTask> ContentStreaming::remove_file(ushort file_slot)
{
    if (!init_delete()) return Reference<RemoteTask>();
    return run_pre_task(pre_delete_file(file_slot, m_URLs), [this] { return start_delete(); });
}

// ---- task builders ------------------------------------------------------------------------------------------------------------------------------

Reference<RemoteTask> ContentStreaming::pre_upload(const char* file_name, ushort file_slot, uint file_size, ushort category, URL* upload_urls)
{
    Reference<RemoteTask> remote_task;
    const uint capacity = bounded_size(file_name, kMaxFileNameSize) + (m_sendChecksum ? 0x70u : 0x50u) + bounded_size(m_clientLocale, kClientLocaleSize);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, kTaskPreUpload);
    buffer->write_string(file_name, kMaxFileNameSize + 1);
    buffer->write_uint16(file_slot);
    buffer->write_uint32(file_size);
    buffer->write_uint16(category);
    if (m_sendChecksum)
        buffer->write_blob(m_checksum, 0x20);
    else
        buffer->write_blob(&kEmptyBlob, 0);
    buffer->write_string(m_clientLocale, kClientLocaleSize);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreUpload, "bdContentStreaming::_preUpload", kChannel, buffer) ==
        LobbyErrorCode::NoError)
        remote_task->set_task_result(upload_urls, kMaxSites);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::post_upload_file()
{
    Reference<RemoteTask> remote_task;
    const URL& site = m_URLs[m_httpSite];
    const uint capacity = bounded_size(m_taskData.m_fileName, kMaxFileNameSize) + 0x5e + m_taskData.m_numTags * 0x10 + m_thumbDataSize +
                          bounded_size(site.m_serverIndex, URL::kMaxServerIndexSize) + bounded_size(m_clientLocale, kClientLocaleSize);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, kTaskPostUploadFile);
    buffer->write_string(m_taskData.m_fileName, kMaxFileNameSize + 1);
    buffer->write_uint16(m_taskData.m_fileSlot);
    buffer->write_uint16(site.m_serverType);
    buffer->write_string(site.m_serverIndex, URL::kMaxServerIndexSize + 1);
    buffer->write_uint32(m_taskData.m_fileSize);
    buffer->write_uint16(m_taskData.m_category);
    buffer->write_blob(m_thumbData != nullptr ? m_thumbData : &kEmptyBlob, m_thumbData != nullptr ? m_thumbDataSize : 0);
    buffer->write_array_start(10, m_taskData.m_numTags * 2, 8);
    for (uint i = 0; i < m_taskData.m_numTags && i < FileMetaData::kMaxTags; ++i)
    {
        buffer->write_uint64(m_taskData.m_tags[i].m_priTag);
        buffer->write_uint64(m_taskData.m_tags[i].m_secTag);
    }
    buffer->write_array_end();
    buffer->write_string(m_clientLocale, kClientLocaleSize);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPostUploadFile, "bdContentStreaming::_postUploadFile", kChannel, buffer) ==
            LobbyErrorCode::NoError &&
        m_uploadFileID != nullptr)
        remote_task->set_task_result(m_uploadFileID, 1);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_upload_summary()
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(m_thumbDataSize + 0x5e + m_taskData.m_numTags * 0x10, kServiceId, kTaskPreUploadSummary);
    buffer->write_uint64(m_taskData.m_fileID);
    buffer->write_uint32(m_taskData.m_fileSize);
    buffer->write_blob(m_thumbData != nullptr ? m_thumbData : &kEmptyBlob, m_thumbData != nullptr ? m_thumbDataSize : 0);
    buffer->write_array_start(10, m_taskData.m_numTags * 2, 8);
    for (uint i = 0; i < m_taskData.m_numTags && i < FileMetaData::kMaxTags; ++i)
    {
        buffer->write_uint64(m_taskData.m_tags[i].m_priTag);
        buffer->write_uint64(m_taskData.m_tags[i].m_secTag);
    }
    buffer->write_array_end();
    if (m_sendChecksum) buffer->write_blob(m_checksum, 0x20);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreUploadSummary, "bdContentStreaming::_preUploadSummary", kChannel,
            buffer) == LobbyErrorCode::NoError)
        remote_task->set_task_result(m_URLs, kMaxSites);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::post_upload_summary()
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4e, kServiceId, kTaskPostUploadSummary);
    buffer->write_uint64(m_taskData.m_fileID);
    buffer->write_uint32(m_taskData.m_fileSize);
    start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPostUploadSummary, "bdContentStreaming::_postUploadSummary", kChannel, buffer);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_copy(ulong64 file_id, uchar task_id)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4c, kServiceId, task_id);
    buffer->write_uint64(file_id);
    buffer->write_uint16(m_taskData.m_fileSlot);
    // The recomp classifies both ids (0x0f pooled, 0x14 user storage) in rules_lobby_extra.inc; any other id is refused as unknown.
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, task_id, "bdContentStreaming::_preCopy", kChannel, buffer) ==
        LobbyErrorCode::NoError)
        remote_task->set_task_result(m_preCopyResults, kMaxSites);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::post_copy()
{
    Reference<RemoteTask> remote_task;
    const URL* source = m_preCopyResults[0].m_source;
    const uint capacity = bounded_size(m_taskData.m_fileName, kMaxFileNameSize) + 0x6e + m_taskData.m_numTags * 0x10 + m_thumbDataSize +
                          bounded_size(source->m_serverIndex, URL::kMaxServerIndexSize);
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, kTaskPostCopy);
    // Retail: the second u32 is 0 for the first two sites, else the file size the second site answered (the decompile elided the branch structure).
    const uint second_size = m_httpSite < 2 ? 0 : m_preCopyResults[1].m_fileSize;
    buffer->write_string(m_taskData.m_fileName, kMaxFileNameSize + 1);
    buffer->write_uint16(m_taskData.m_fileSlot);
    buffer->write_uint16(source->m_serverType);
    buffer->write_string(source->m_serverIndex, URL::kMaxServerIndexSize);
    buffer->write_uint32(m_preCopyResults[0].m_fileSize);
    buffer->write_uint16(m_taskData.m_category);
    buffer->write_uint32(second_size);
    buffer->write_blob(m_thumbData != nullptr ? m_thumbData : &kEmptyBlob, m_thumbData != nullptr ? m_thumbDataSize : 0);
    buffer->write_array_start(10, m_taskData.m_numTags * 2, 8);
    for (uint i = 0; i < m_taskData.m_numTags && i < FileMetaData::kMaxTags; ++i)
    {
        buffer->write_uint64(m_taskData.m_tags[i].m_priTag);
        buffer->write_uint64(m_taskData.m_tags[i].m_secTag);
    }
    buffer->write_array_end();
    buffer->write_bool(m_wasCopyingPooledFile);
    buffer->write_uint64(m_copySourceFileID);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPostCopy, "bdContentStreaming::_postCopy", kChannel, buffer) ==
            LobbyErrorCode::NoError &&
        m_uploadFileID != nullptr)
        remote_task->set_task_result(m_uploadFileID, 1);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_delete_file(ushort file_slot, URL* delete_urls)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x43, kServiceId, kTaskPreDeleteFile);
    buffer->write_uint16(file_slot);
    start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreDeleteFile, "bdContentStreaming::_preDeleteFile", kChannel, buffer);
    if (remote_task) remote_task->set_task_result(delete_urls, 2); // retail reads two URLs of the delete reply
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_download_by_file_id(ulong64 file_id, uint file_size, FileMetaData* file_meta_data)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4e, kServiceId, kTaskPreDownloadByFileID);
    buffer->write_uint64(file_id);
    buffer->write_uint32(file_size);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreDownloadByFileID, "bdContentStreaming::_preDownloadByFileID", kChannel,
            buffer) == LobbyErrorCode::NoError)
        remote_task->set_task_result(file_meta_data, 1);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_download_publisher_file(ulong64 file_id, uint file_size, FileMetaData* file_meta_data)
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4e, kServiceId, kTaskPreDownloadPublisherFile);
    buffer->write_uint64(file_id);
    buffer->write_uint32(file_size);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreDownloadPublisherFile, "bdContentStreaming::_preDownloadPublisherFile",
            kChannel, buffer) == LobbyErrorCode::NoError)
        remote_task->set_task_result(file_meta_data, 1);
    return remote_task;
}

Reference<RemoteTask> ContentStreaming::pre_download_summary()
{
    Reference<RemoteTask> remote_task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x49, kServiceId, kTaskPreDownloadSummary);
    buffer->write_uint64(m_taskData.m_fileID);
    if (start_service_task(&remote_task, m_remoteTaskManager, kServiceId, kTaskPreDownloadSummary, "bdContentStreaming::_preDownloadSummary", kChannel,
            buffer) == LobbyErrorCode::NoError)
        remote_task->set_task_result(&m_summaryMeta, 1);
    return remote_task;
}
} // namespace online_demonware::bd
