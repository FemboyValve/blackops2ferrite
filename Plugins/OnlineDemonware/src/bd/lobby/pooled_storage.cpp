// bdPooledStorage. Recomp: bdLobby/bdLobby_bdPooledStorage.cpp (see the header for the scope). Every task start goes through the allowlist
// RemoteTaskDispatcher (service 0x3a: tasks 1, 9, 0x13 Read / Allowed; tasks 5, 6, 0x11, 0x12 StorageWrite / Refused).
#include "bd/lobby/pooled_storage.hpp"

#include "bd/lobby/service_task.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
uint bounded_length(const char* text, uint maximum)
{
    uint length = 0;
    if (text != nullptr)
        while (length < maximum && text[length] != '\0') ++length;
    return length;
}

bool write_tags(ByteBuffer* buffer, uint num_tags, const Tag* tags)
{
    bool ok = buffer->write_array_start(static_cast<uchar>(BitBufferDataType::UnsignedInteger64), num_tags * 2, 8);
    for (uint i = 0; i < num_tags && ok; ++i) ok = buffer->write_uint64(tags[i].m_priTag) && buffer->write_uint64(tags[i].m_secTag);
    buffer->write_array_end();
    return ok;
}
} // namespace

Reference<RemoteTask> PooledStorage::get_pooled_meta_data_by_id(uint num_files, const ulong64* file_ids, FileMetaData* file_metas)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_files * 8 + 0x4b, kServiceId, kTaskGetPooledMetaDataByID);
    bool ok = buffer->write_array_start(static_cast<uchar>(BitBufferDataType::UnsignedInteger64), num_files, 8);
    for (uint i = 0; i < num_files && ok; ++i) ok = buffer->write_uint64(file_ids[i]);
    buffer->write_array_end();
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "pooled storage", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskGetPooledMetaDataByID, "bdPooledStorage::getPooledMetaDataByID", "pooled storage",
            buffer) == LobbyErrorCode::NoError &&
        task)
        task->set_task_result(file_metas, num_files);
    return task;
}

Reference<RemoteTask> PooledStorage::pre_download(ulong64 file_id, FileMetaData* meta_data)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x49, kServiceId, kTaskPreDownload);
    buffer->write_uint64(file_id);
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPreDownload, "bdPooledStorage::_preDownload", "pooled storage", buffer) ==
            LobbyErrorCode::NoError &&
        task)
        task->set_task_result(meta_data, 1);
    return task;
}

Reference<RemoteTask> PooledStorage::pre_download_summary(ulong64 file_id, FileMetaData* meta_data)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x49, kServiceId, kTaskPreDownloadSummary);
    buffer->write_uint64(file_id);
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPreDownloadSummary, "bdPooledStorage::_preDownloadSummary", "pooled storage",
            buffer) == LobbyErrorCode::NoError &&
        task)
        task->set_task_result(meta_data, 1);
    return task;
}

Reference<RemoteTask> PooledStorage::pre_upload(
    const char* file_name, ushort category, uint num_tags, const Tag* tags, const char* client_locale, TaskResult* results, uint num_results)
{
    Reference<RemoteTask> task;
    const uint name_size = file_name != nullptr ? bounded_length(file_name, 0x80) + 2 : 0;
    const uint locale_size = client_locale != nullptr ? bounded_length(client_locale, 0x10) + 2 : 0;
    Reference<TaskByteBuffer> buffer = make_service_buffer(num_tags * 0x10 + locale_size + 0x4e + name_size, kServiceId, kTaskPreUpload);
    bool ok = buffer->write_string(file_name, 0x81) && buffer->write_uint16(category) && write_tags(buffer.get(), num_tags, tags) &&
              buffer->write_string(client_locale, 0x10);
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "pooled storage", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPreUpload, "bdPooledStorage::_preUpload", "pooled storage", buffer) ==
            LobbyErrorCode::NoError &&
        task && results != nullptr)
        task->set_task_result(results, num_results);
    return task;
}

Reference<RemoteTask> PooledStorage::post_upload_file(ulong64 file_id, ushort category, const char* file_name, uint file_size, TaskResult* result)
{
    Reference<RemoteTask> task;
    const uint name_size = file_name != nullptr ? bounded_length(file_name, 0x80) + 2 : 0;
    Reference<TaskByteBuffer> buffer = make_service_buffer(name_size + 0x51, kServiceId, kTaskPostUploadFile);
    buffer->write_uint64(file_id);
    buffer->write_uint16(category);
    buffer->write_string(file_name, 0x81);
    buffer->write_uint32(file_size);
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPostUploadFile, "bdPooledStorage::_postUploadFile", "pooled storage", buffer) ==
            LobbyErrorCode::NoError &&
        task && result != nullptr)
        task->set_task_result(result, 1);
    return task;
}

Reference<RemoteTask> PooledStorage::pre_upload_summary(ulong64 file_id, uint summary_size, const void* meta_data, uint meta_data_size, uint num_tags, const Tag* tags,
    const uchar* encryption_key32, TaskResult* results, uint num_results)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(meta_data_size + 0x5e + num_tags * 0x10, kServiceId, kTaskPreUploadSummary);
    buffer->write_uint64(file_id);
    buffer->write_uint32(summary_size);
    buffer->write_blob(meta_data, meta_data_size);
    write_tags(buffer.get(), num_tags, tags);
    if (encryption_key32 != nullptr) buffer->write_blob(encryption_key32, 0x20);
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPreUploadSummary, "bdPooledStorage::_preUploadSummary", "pooled storage", buffer) ==
            LobbyErrorCode::NoError &&
        task && results != nullptr)
        task->set_task_result(results, num_results);
    return task;
}

Reference<RemoteTask> PooledStorage::post_upload_summary(ulong64 file_id, uint summary_size)
{
    Reference<RemoteTask> task;
    Reference<TaskByteBuffer> buffer = make_service_buffer(0x4e, kServiceId, kTaskPostUploadSummary);
    buffer->write_uint64(file_id);
    buffer->write_uint32(summary_size);
    start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskPostUploadSummary, "bdPooledStorage::_postUploadSummary", "pooled storage", buffer);
    return task;
}
} // namespace online_demonware::bd
