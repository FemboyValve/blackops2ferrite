// bdPooledStorage (chunk C5a; recomp bdLobby/bdLobby_bdPooledStorage.cpp: 00932c60 ctor, 00932c80 dtor, 00932d30 getPooledMetaDataByID, 009332d0 _preDownload,
// 00933590 _preDownloadSummary, 00932e60 _preUpload, 00933050 _postUploadFile, 009333e0 _preUploadSummary, 009331d0 _postUploadSummary, 00932cd0 getFileID,
// 00932cc0 isFileIDReady, 00932cf0 getMaxMetaDataSize 0x200, 00932c90 handlePreHTTPComplete; download / downloadSummary / upload / uploadSummaryMetaData:
// 00933880, 00933c20, 009336a0, 00933a40). Service 0x3a.
//
// Allowlist (rules_lobby_services.inc): task 1 getPooledMetaDataByID, 9 _preDownload, 0x13 _preDownloadSummary = Read / Allowed (a metadata / URL
// lookup); task 5 _preUpload, 6 _postUploadFile, 0x11 _preUploadSummary, 0x12 _postUploadSummary = StorageWrite / REFUSED, never allowed.
//
// SCOPE (open, see Docs/DemonwarePort.md section 11): in retail the class derives from bdContentStreamingBase (chunk C5b), which owns the HTTP transfer
// state machine (initDownload / startDownload / handleHTTPComplete ...). That base is not part of this chunk, so this port holds the task emitters
// (the wire of the seven tasks) as a stand alone class with explicit parameters instead of base class fields; the HTTP orchestration of download() /
// downloadSummary() / upload() is NOT ported here. Dependent code calls pre_download() to learn the download URL and does the HTTP transfer itself.
//
// Wire: 1: array of u64 file ids ; 9 / 0x13: u64 fileID ; 5: string fileName (128), u16 category, array of u64 (2 per tag), string locale (16) ;
// 6: u64 fileID, u16 category, string fileName, u32 fileSize ; 0x11: u64 fileID, u32 summarySize, blob metaData, array of u64 (2 per tag)[, 32 byte blob] ;
// 0x12: u64 fileID, u32 summarySize.
#pragma once

#include "bd/lobby/file_id.hpp"
#include "bd/lobby/file_meta_data.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/tag.hpp"

namespace online_demonware::bd
{
class PooledStorage
{
public:
    static constexpr uchar kServiceId = 0x3a;
    static constexpr uchar kTaskGetPooledMetaDataByID = 1;
    static constexpr uchar kTaskPreUpload = 5;
    static constexpr uchar kTaskPostUploadFile = 6;
    static constexpr uchar kTaskPreDownload = 9;
    static constexpr uchar kTaskPreUploadSummary = 0x11;
    static constexpr uchar kTaskPostUploadSummary = 0x12;
    static constexpr uchar kTaskPreDownloadSummary = 0x13;
    static constexpr uint kMaxMetaDataSize = 0x200;

    explicit PooledStorage(RemoteTaskManager* remote_task_manager) : m_remoteTaskManager(remote_task_manager), m_fileIDReady(false), m_pooledStorageFileID(0) {}

    // getPooledMetaDataByID: `file_metas` receives `num_files` rows (it must outlive the task).
    Reference<RemoteTask> get_pooled_meta_data_by_id(uint num_files, const ulong64* file_ids, FileMetaData* file_metas);
    // _preDownload / _preDownloadSummary: the reply (one FileMetaData row with the download URL) goes into `meta_data` (outlives the task).
    Reference<RemoteTask> pre_download(ulong64 file_id, FileMetaData* meta_data);
    Reference<RemoteTask> pre_download_summary(ulong64 file_id, FileMetaData* meta_data);

    // Refused by the allowlist (service 0x3a tasks 5, 6, 0x11, 0x12). `results` / `num_results` is the task result array the caller registered (retail: 3 rows).
    Reference<RemoteTask> pre_upload(const char* file_name, ushort category, uint num_tags, const Tag* tags, const char* client_locale, TaskResult* results, uint num_results);
    Reference<RemoteTask> post_upload_file(ulong64 file_id, ushort category, const char* file_name, uint file_size, TaskResult* result);
    Reference<RemoteTask> pre_upload_summary(ulong64 file_id, uint summary_size, const void* meta_data, uint meta_data_size, uint num_tags, const Tag* tags,
        const uchar* encryption_key32, TaskResult* results, uint num_results);
    Reference<RemoteTask> post_upload_summary(ulong64 file_id, uint summary_size);

    // handlePreHTTPComplete (00932c90, the pooled part): the file id of the finished pre upload becomes available.
    void handle_pre_http_complete(ulong64 file_id)
    {
        m_fileIDReady = true;
        m_pooledStorageFileID = file_id;
    }
    bool is_file_id_ready() const { return m_fileIDReady; }
    // getFileID: 0 until the id is ready.
    ulong64 get_file_id() const { return m_fileIDReady ? m_pooledStorageFileID : 0; }
    uint get_max_meta_data_size() const { return kMaxMetaDataSize; }

private:
    RemoteTaskManager* m_remoteTaskManager;
    bool m_fileIDReady;
    ulong64 m_pooledStorageFileID;
};
} // namespace online_demonware::bd
