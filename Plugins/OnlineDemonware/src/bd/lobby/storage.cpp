// bdStorage. Recomp: bdLobby/bdLobby_bdStorage.cpp (the read/list bodies are the recomp team's rewritten versions, retail bdStorage 009e... of the
// Steam t6mp; uploadFile is the recovered body). Every task start goes through the allowlist RemoteTaskDispatcher (service 0x0a: tasks 3, 5, 6, 7
// Read / Allowed; task 1 uploadFile StorageWrite / Refused, no exceptions).
#include "bd/lobby/storage.hpp"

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
} // namespace

Reference<RemoteTask> Storage::read_file(const char* file_name, FileData* destination, bool user_file, ulong64 owner)
{
    Reference<RemoteTask> task;
    if (m_remoteTaskManager == nullptr || destination == nullptr) return task;
    uint filename_size = 0;
    if (file_name != nullptr) filename_size = bounded_length(file_name, kMaxFileNameLength) + 2; // type tag and terminator
    const uchar task_id = user_file ? kTaskGetFile : kTaskGetPublisherFile;
    Reference<TaskByteBuffer> buffer = make_service_buffer(filename_size + (user_file ? 0x49 : 0x40), kServiceId, task_id);
    if (buffer->write_string(file_name, kMaxFileNameLength) && (!user_file || buffer->write_uint64(owner)))
    {
        if (start_service_task(&task, m_remoteTaskManager, kServiceId, task_id, user_file ? "bdStorage::getFile" : "bdStorage::getPublisherFile", "storage",
                buffer) == LobbyErrorCode::NoError &&
            task)
            task->set_task_result(destination, 1);
    }
    else
        BD_LOG(LogType::Warning, "warn/", "storage", "Failed to write param into buffer");
    return task;
}

Reference<RemoteTask> Storage::get_file(const char* file_name, FileData* file_data, ulong64 owner_uid) { return read_file(file_name, file_data, true, owner_uid); }

Reference<RemoteTask> Storage::get_publisher_file(const char* file_name, FileData* file_data) { return read_file(file_name, file_data, false, 0); }

Reference<RemoteTask> Storage::list_files(ulong64 owner, uint start_date, FileInfo* destination, ushort max_results, ushort offset, const char* file_name, bool user_file)
{
    Reference<RemoteTask> task;
    if (m_remoteTaskManager == nullptr || destination == nullptr) return task;
    uint capacity = user_file ? 0x54 : 0x4b;
    if (file_name != nullptr) capacity += bounded_length(file_name, kMaxFileNameLength) + 2;
    const uchar task_id = user_file ? kTaskListFilesByOwner : kTaskListAllPublisherFiles;
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, task_id);
    if ((!user_file || buffer->write_uint64(owner)) && buffer->write_uint32(start_date) && buffer->write_uint16(max_results) && buffer->write_uint16(offset) &&
        (file_name == nullptr || buffer->write_string(file_name, kMaxFileNameLength)))
    {
        if (start_service_task(&task, m_remoteTaskManager, kServiceId, task_id, user_file ? "bdStorage::listFilesByOwner" : "bdStorage::listAllPublisherFiles",
                "storage", buffer) == LobbyErrorCode::NoError &&
            task)
            task->set_task_result(destination, max_results);
    }
    else
        BD_LOG(LogType::Warning, "warn/", "storage", "Failed to write param into buffer");
    return task;
}

Reference<RemoteTask> Storage::list_all_publisher_files(uint start_date, FileInfo* file_list, ushort max_num_results, ushort offset, const char* file_name)
{
    return list_files(0, start_date, file_list, max_num_results, offset, file_name, false);
}

Reference<RemoteTask> Storage::list_files_by_owner(
    ulong64 owner_id, uint start_date, FileInfo* file_list, ushort max_num_results, ushort offset, const char* file_name)
{
    return list_files(owner_id, start_date, file_list, max_num_results, offset, file_name, true);
}

Reference<RemoteTask> Storage::upload_file(
    const char* file_name, const void* file_data, uint file_size, Visibility visibility, ulong64 owner_id, FileInfo* file_info)
{
    // RECOVERY FIX (dwWriteFile comment, retail 005a2c30): the recovered argument list lost the hidden result slot and fileInfo; the real order is
    // (fileName, fileData, fileSize, visibility, ownerID, fileInfo). Whether the owner id is written when it is 0 is inferred from the buffer size
    // formula (+9 bytes only for a non zero owner); the pair is Refused, so these bytes never reach the wire.
    Reference<RemoteTask> task;
    uint name_size = file_name != nullptr ? bounded_length(file_name, kMaxFileNameLength) + 2 : 0;
    uint capacity = name_size + 0x47 + file_size;
    if (owner_id != 0) capacity += 9;
    Reference<TaskByteBuffer> buffer = make_service_buffer(capacity, kServiceId, kTaskUploadFile);
    bool ok = buffer->write_string(file_name, kMaxFileNameLength) && buffer->write_bool(visibility == Visibility::Private) &&
              buffer->write_blob(file_data, file_size);
    if (ok && owner_id != 0) ok = buffer->write_uint64(owner_id);
    if (!ok)
    {
        BD_LOG(LogType::Warning, "warn/", "storage", "Failed to write param into buffer");
        return task;
    }
    if (start_service_task(&task, m_remoteTaskManager, kServiceId, kTaskUploadFile, "bdStorage::uploadFile", "storage", buffer) == LobbyErrorCode::NoError &&
        task && file_info != nullptr)
        task->set_task_result(file_info, 1);
    return task;
}
} // namespace online_demonware::bd
