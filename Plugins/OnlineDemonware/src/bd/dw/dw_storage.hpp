// dwStorage (chunk C5a; recomp dw/dwStorage.cpp: 00535190 dwGetFileMetadata, 00536340 dwKeyArchiveRead, 00535500 dwWriteFile). Glue between the title and
// bdStorage / bdKeyArchive over the per controller lobby service. The TaskManager2 records and the file share functions (content streaming, chunk C5b)
// are not ported here.
// Allowlist: dwGetFileMetadata = (0x0a, 5 / 6) Read / Allowed; dwKeyArchiveRead = (0x0f, 2) Read / Allowed; dwWriteFile = (0x0a, 1) StorageWrite / REFUSED.
// RECOVERY FIX kept (dwWriteFile, retail 005a2c30): uploadFile(filename, data, dataSize, BD_VISIBLE_PUBLIC, ownerID 0, fileInfo).
// NOT RETAIL, NOT ported: the BO2_ALLOW_ONLINE_UPLOADS environment guard and the g_dwUploadValidator hook of the recomp (account protection of that
// client): this plugin has no switch at all, the upload is refused by the dispatcher unconditionally.
#pragma once

#include "bd/lobby/key_archive.hpp"
#include "bd/lobby/storage.hpp"

namespace online_demonware::bd
{
// dwGetFileMetadata: one listing row (max 1, offset 0) of `file_name` into `file_info`; `owner` is only used for user files.
Reference<RemoteTask> dw_get_file_metadata(uint controller_index, const char* file_name, bool is_user_file, ulong64 owner, FileInfo* file_info);
// Reads a file (user file of `owner`, or a publisher file).
// Lists up to `max` publisher files whose name matches `prefix` (listAllPublisherFiles, 0x0a/6; an empty prefix lists every file) into file_list[0 .. max).
Reference<RemoteTask> dw_list_publisher_files(uint controller_index, const char* prefix, FileInfo* file_list, ushort max, ushort offset);
Reference<RemoteTask> dw_get_file(uint controller_index, const char* file_name, bool is_user_file, ulong64 owner, FileData* file_data);
Reference<RemoteTask> dw_key_archive_read(uint controller_index, ulong64 entity_id, ushort category, bool is_dedicated, KeyValuePair* values, uint count);
// Refused by the allowlist.
Reference<RemoteTask> dw_write_file(uint controller_index, const char* file_name, const void* data, uint data_size, FileInfo* file_info);
} // namespace online_demonware::bd
