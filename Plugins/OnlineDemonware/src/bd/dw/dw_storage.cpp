// dwStorage glue. Recomp: dw/dwStorage.cpp. The tasks start in bdStorage / bdKeyArchive through the allowlist RemoteTaskDispatcher.
#include "bd/dw/dw_storage.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
Storage* get_storage(uint controller_index)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    if (lobby == nullptr || lobby->get_status() != LobbyConnectionStatus::Connected) return nullptr;
    return lobby->get_service<Storage>("bdLobbyService::getStorage");
}
} // namespace

Reference<RemoteTask> dw_get_file_metadata(uint controller_index, const char* file_name, bool is_user_file, ulong64 owner, FileInfo* file_info)
{
    if (file_info == nullptr || file_name == nullptr) return Reference<RemoteTask>();
    Storage* storage = get_storage(controller_index);
    if (storage == nullptr) return Reference<RemoteTask>();
    return is_user_file ? storage->list_files_by_owner(owner, 0, file_info, 1, 0, file_name) : storage->list_all_publisher_files(0, file_info, 1, 0, file_name);
}

Reference<RemoteTask> dw_list_publisher_files(uint controller_index, const char* prefix, FileInfo* file_list, ushort max, ushort offset)
{
    if (file_list == nullptr || max == 0) return Reference<RemoteTask>();
    Storage* storage = get_storage(controller_index);
    if (storage == nullptr) return Reference<RemoteTask>();
    return storage->list_all_publisher_files(0, file_list, max, offset, (prefix != nullptr && prefix[0] != '\0') ? prefix : nullptr);
}

Reference<RemoteTask> dw_get_file(uint controller_index, const char* file_name, bool is_user_file, ulong64 owner, FileData* file_data)
{
    Storage* storage = get_storage(controller_index);
    if (storage == nullptr) return Reference<RemoteTask>();
    return is_user_file ? storage->get_file(file_name, file_data, owner) : storage->get_publisher_file(file_name, file_data);
}

Reference<RemoteTask> dw_key_archive_read(uint controller_index, ulong64 entity_id, ushort category, bool is_dedicated, KeyValuePair* values, uint count)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    KeyArchive* key_archive = lobby != nullptr ? lobby->get_service<KeyArchive>("bdLobbyService::getKeyArchive") : nullptr;
    if (key_archive == nullptr) return Reference<RemoteTask>();
    Reference<RemoteTask> task = key_archive->read(entity_id, category, is_dedicated, values, count);
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in dwKeyArchiveRead.");
    return task;
}

Reference<RemoteTask> dw_write_file(uint controller_index, const char* file_name, const void* data, uint data_size, FileInfo* file_info)
{
    Storage* storage = get_storage(controller_index);
    if (storage == nullptr || file_info == nullptr) return Reference<RemoteTask>();
    Reference<RemoteTask> task = storage->upload_file(file_name, data, data_size, Visibility::Public, 0, file_info);
    if (!task) BD_LOG(LogType::Error, "err/", "dw", "DW call failed immediately in dwWriteFile.");
    return task;
}
} // namespace online_demonware::bd
