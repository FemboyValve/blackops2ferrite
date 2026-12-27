// bdContentStreaming (chunk C5b; recomp bdLobby/bdLobby_bdContentStreaming.cpp: 0092e710 ctor, 0092e740 getMaxMetaDataSize (0xff), 0092e780
// getFileMetaDataByID, 0092ea40 listAllPublisherFiles, 0092e8a0 listFilesByOwners, 00930520 / 00930680 download, 009307d0 / 00930920 downloadPublisherFile,
// 0092fc70 downloadUserSummary, 00930a80 removeFile, 0092fe40 / 0092ffc0 upload, 0092fa90 uploadUserSummaryMetaData, 00930140 copyFromPooledStorage, 00930330
// copyFromUserStorage, and the task builders 0092eba0 _preUpload, 0092ef10 _postUploadFile, 0092ed60 _preUploadSummary, 0092f1b0 _postUploadSummary,
// 0092f2b0 _preCopy, 0092f3d0 _postCopy, 0092f990 _preDeleteFile, 0092f660 _preDownloadByFileID, 0092f770 _preDownloadPublisherFile, 0092f880
// _preDownloadSummary).
//
// The content streaming service (Demonware service 0x32): file listing, file download, and the upload / delete / copy file storage of the title's file
// share (theater films, screenshots, summaries). Remote tasks (service 0x32):
//   READS  (Allowed): 1 getFileMetaDataByID, 3 listAllPublisherFiles, 0x0e listFilesByOwners, 9 preDownloadByFileID, 0x0a preDownloadPublisherFile,
//                     0x13 preDownloadSummary (the pre-download tasks answer the download URL, the HTTP GET is not a Demonware task).
//   WRITES (Refused): 5 preUpload, 6 postUploadFile, 8 preDeleteFile, 0x0f preCopy (pooled storage), 0x14 preCopy (user storage), 0x10 postCopy,
//                     0x11 preUploadSummary, 0x12 postUploadSummary.
// Every start passes through the allowlist dispatcher (RemoteTaskManager::submit_task via start_service_task). A refused pre task never reaches the
// HTTP step, so no upload / delete / copy can leave the plugin; the returned task is empty and the refusal is logged.
//
// The flow of every public method is the retail one: init the transfer (init_download / init_upload / init_delete), start the PRE task, and when that
// task is pending start the state machine (start_download ...) and return the OVERALL task; when the PRE task failed to start return it as is.
#pragma once

#include "bd/lobby/content_streaming_base.hpp"

namespace online_demonware::bd
{
class ContentStreaming : public ContentStreamingBase
{
public:
    static constexpr uchar kServiceId = 0x32;
    static constexpr uchar kTaskGetFileMetaDataByID = 1;
    static constexpr uchar kTaskListAllPublisherFiles = 3;
    static constexpr uchar kTaskPreUpload = 5;
    static constexpr uchar kTaskPostUploadFile = 6;
    static constexpr uchar kTaskPreDeleteFile = 8;
    static constexpr uchar kTaskPreDownloadByFileID = 9;
    static constexpr uchar kTaskPreDownloadPublisherFile = 0x0a;
    static constexpr uchar kTaskListFilesByOwners = 0x0e;
    static constexpr uchar kTaskPreCopyFromPooledStorage = 0x0f;
    static constexpr uchar kTaskPostCopy = 0x10;
    static constexpr uchar kTaskPreUploadSummary = 0x11;
    static constexpr uchar kTaskPostUploadSummary = 0x12;
    static constexpr uchar kTaskPreDownloadSummary = 0x13;
    static constexpr uchar kTaskPreCopyFromUserStorage = 0x14;
    static constexpr uint kMaxDownloadSize = 0x40000000; // retail passes 1 GiB as the size of a download into an interceptor

    explicit ContentStreaming(RemoteTaskManager* remote_task_manager) : ContentStreamingBase(remote_task_manager) {}

    // ---- reads ----
    // Wire: u32 numFileIDs, u64 fileID x numFileIDs. Result: numFileIDs FileMetaData.
    Reference<RemoteTask> get_file_meta_data_by_id(uint num_file_ids, const ulong64* file_ids, FileMetaData* file_descriptors);
    // Wire: u32 startDate, u16 maxNumResults, u16 offset, u16 category, [string fileName (0x81)]. Result: max_num_results FileMetaData.
    Reference<RemoteTask> list_all_publisher_files(uint start_date, ushort category, FileMetaData* file_descriptors, ushort max_num_results, ushort offset,
        const char* file_name);
    // Wire: array(u64) of owners, u32 startDate, u16 maxNumResults, u16 offset, u16 category, [string fileName (0x81)].
    Reference<RemoteTask> list_files_by_owners(const ulong64* owner_ids, uint num_owners, uint start_date, ushort category, FileMetaData* file_descriptors,
        ushort max_num_results, ushort offset, const char* file_name);
    Reference<RemoteTask> download(ulong64 file_id, DownloadInterceptor* download_handler, FileMetaData* file_meta_data, uint start_byte, uint end_byte);
    Reference<RemoteTask> download(ulong64 file_id, void* file_data, uint file_size, FileMetaData* file_meta_data, uint start_byte, uint end_byte);
    Reference<RemoteTask> download_publisher_file(ulong64 file_id, DownloadInterceptor* download_handler, FileMetaData* file_meta_data, uint start_byte,
        uint end_byte);
    Reference<RemoteTask> download_publisher_file(ulong64 file_id, void* file_data, uint file_size, FileMetaData* file_meta_data, uint start_byte,
        uint end_byte);
    Reference<RemoteTask> download_user_summary(ulong64 file_id, void* summary_data, uint summary_data_size, uint start_byte, uint end_byte);

    // ---- writes (every start is refused by the allowlist) ----
    Reference<RemoteTask> upload(ushort file_slot, UploadInterceptor* upload_handler, uint file_size, const char* file_name, ushort category,
        void* thumb_data, uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale);
    Reference<RemoteTask> upload(ushort file_slot, void* file_data, uint file_size, const char* file_name, ushort category, void* thumb_data,
        uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale);
    Reference<RemoteTask> upload_user_summary_meta_data(ulong64 file_id, void* summary_data, uint summary_data_size, void* meta_data, uint meta_data_size,
        uint num_tags, const Tag* tags);
    Reference<RemoteTask> copy_from_pooled_storage(ulong64 pooled_file_id, ushort file_slot, const char* file_name, ushort category, void* meta_data,
        uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id);
    Reference<RemoteTask> copy_from_user_storage(ulong64 user_file_id, ushort file_slot, const char* file_name, ushort category, void* meta_data,
        uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id);
    Reference<RemoteTask> remove_file(ushort file_slot);

    uint get_max_meta_data_size() override { return 0xff; }

protected:
    Reference<RemoteTask> post_upload_file() override;
    Reference<RemoteTask> post_upload_summary() override;
    Reference<RemoteTask> post_copy() override;

private:
    Reference<RemoteTask> pre_upload(const char* file_name, ushort file_slot, uint file_size, ushort category, URL* upload_urls);
    Reference<RemoteTask> pre_upload_summary();
    Reference<RemoteTask> pre_copy(ulong64 file_id, uchar task_id);
    Reference<RemoteTask> pre_delete_file(ushort file_slot, URL* delete_urls);
    Reference<RemoteTask> pre_download_by_file_id(ulong64 file_id, uint file_size, FileMetaData* file_meta_data);
    Reference<RemoteTask> pre_download_publisher_file(ulong64 file_id, uint file_size, FileMetaData* file_meta_data);
    Reference<RemoteTask> pre_download_summary();

    // Shared tail of the public methods: remember the PRE task and start the machine when it is pending, else return the PRE task itself.
    template <class StartFn>
    Reference<RemoteTask> run_pre_task(const Reference<RemoteTask>& pre_task, StartFn&& start)
    {
        m_remoteTask = pre_task;
        if (m_remoteTask && m_remoteTask->get_status() == TaskStatus::Pending) return start();
        return m_remoteTask;
    }
    Reference<RemoteTask> start_copy_from(ulong64 source_file_id, bool pooled, ushort file_slot, const char* file_name, ushort category, void* meta_data,
        uint meta_data_size, uint num_tags, const Tag* tags, FileID* file_id);
};
} // namespace online_demonware::bd
