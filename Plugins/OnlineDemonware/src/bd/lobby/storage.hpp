// bdStorage (chunk C5a; recomp bdLobby/bdLobby_bdStorage.cpp: 00930f70 getFile, 009314c0 getPublisherFile, 009312f0 listAllPublisherFiles,
// 00931110 listFilesByOwner, 00930d80 uploadFile). Service 0x0a. Allowlist (rules_lobby_services.inc): task 3 getFile, 5 listFilesByOwner,
// 6 listAllPublisherFiles, 7 getPublisherFile = Read / Allowed; task 1 uploadFile = StorageWrite / REFUSED, never allowed (EXE_BAD_STATS: an upload
// after a match pairs old stats with the new server signed statsHash). The recomp-only upload guard BO2_ALLOW_ONLINE_UPLOADS and its validator hook
// (dwStorage) are NOT ported: there is no switch, the upload is simply never sent.
//
// Wire: getFile(3): string fileName (128), u64 ownerID ; getPublisherFile(7): string fileName ; listFilesByOwner(5): u64 owner, u32 startDate, u16 max,
// u16 offset, [string filter] ; listAllPublisherFiles(6): u32 startDate, u16 max, u16 offset, [string filter] ;
// uploadFile(1): string fileName (128), bool isPrivate, blob data, [u64 ownerID].
#pragma once

#include "bd/lobby/file_data.hpp"
#include "bd/lobby/file_info.hpp"
#include "bd/lobby/remote_task_manager.hpp"

namespace online_demonware::bd
{
class Storage
{
public:
    static constexpr uchar kServiceId = 0x0a;
    static constexpr uchar kTaskUploadFile = 1;
    static constexpr uchar kTaskGetFile = 3;
    static constexpr uchar kTaskListFilesByOwner = 5;
    static constexpr uchar kTaskListAllPublisherFiles = 6;
    static constexpr uchar kTaskGetPublisherFile = 7;
    static constexpr uint kMaxFileNameLength = 0x80;

    explicit Storage(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager) {}

    // Reads one file of `owner_uid` into `file_data` (a FileData wrapping the caller's memory).
    Reference<RemoteTask> get_file(const char* file_name, FileData* file_data, ulong64 owner_uid);
    Reference<RemoteTask> get_publisher_file(const char* file_name, FileData* file_data);
    Reference<RemoteTask> list_all_publisher_files(uint start_date, FileInfo* file_list, ushort max_num_results, ushort offset, const char* file_name);
    Reference<RemoteTask> list_files_by_owner(ulong64 owner_id, uint start_date, FileInfo* file_list, ushort max_num_results, ushort offset, const char* file_name);
    // Refused by the allowlist (service 0x0a task 1). `file_info` receives the stored file's description when the task result is registered.
    Reference<RemoteTask> upload_file(const char* file_name, const void* file_data, uint file_size, Visibility visibility, ulong64 owner_id, FileInfo* file_info);

private:
    Reference<RemoteTask> read_file(const char* file_name, FileData* destination, bool user_file, ulong64 owner);
    Reference<RemoteTask> list_files(ulong64 owner, uint start_date, FileInfo* destination, ushort max_results, ushort offset, const char* file_name, bool user_file);

    RemoteTaskManager* m_remoteTaskManager;
};
} // namespace online_demonware::bd
