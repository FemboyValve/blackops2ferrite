// bdContentStreamingBase (chunk C5b; recomp bdLobby/bdLobby_bdContentStreamingBase.cpp: 00931910 ctor, 00931ac0 dtor, 00931640 ready, 00931670 initDownload,
// 009316f0 initDelete, 00931f10 initUpload, 009321d0 start (startUpload 00932b10, startDownload 00932b50, startDelete 00932b70, startCopy 00932b30),
// 00932b90 pump, 009322c0 handlePreHTTPComplete, 009326b0 handleHTTPComplete, 00932920 handleHTTPFailed, 00931d50 setState, 00931e30 abortHTTPOperation,
// 00931ec0 _postCopy (the empty default), 00931bf0 _postUpload, 00931740 checkProgress, 00931770 getLastHTTPError, 00931780 swapURLInfo).
//
// The state machine every content streaming file transfer runs through. A transfer is a PRE remote task (hands out up to three URLs: upload / delete /
// copy sites or the download URL) -> an HTTP operation on those URLs (HTTPWrapper, C4) -> for upload / copy a POST remote task (confirms the file).
// The caller polls pump(); the overall task returned by startX() reports Pending until the machine reaches Done or Failed.
//
//   state (bdStatus__alt3)   0 Ready  1 PreHttpOperation  2 HttpOperation  3 PostHttpOperation  4 Done  5 Failed
//   operation               0x65 upload  0x66 download  0x67 delete  0x68 copy
//
// ALLOWLIST: every remote task of the machine (the PRE and POST tasks) is started by ContentStreaming through the allowlist dispatcher; the
// upload / delete / copy PRE tasks and every POST task are classified Refused (rules_lobby_extra.inc), so those transfers never reach the HTTP step.
// Only the download PRE tasks (1/3/9/0x0a/0x0e/0x13: reads) are Allowed, and a download is a plain HTTP GET of a URL the server handed out.
//
// x64 notes (rewritten 32-bit parts): the retail vtable slots become virtuals (1 handlePreHTTPComplete, 2 _postUploadFile, 3 _postUploadSummary, 4
// _postCopy, 5 getMaxMetaDataSize); the decompiler's identical-code-folded call to the remote task's `getNumResults` (it printed
// bdInitAckChunk::getPeerTag) is RemoteTask::get_num_results(); the overall task's numResults (a protected member) is set through
// ContentStreamingTask. HTTPWrapper::reset_transfer_stats (private in C4's class) is performed by the wrapper's own start_* calls.
#pragma once

#include "bd/core/hash_md5.hpp"
#include "bd/lobby/download_interceptor.hpp"
#include "bd/lobby/file_id.hpp"
#include "bd/lobby/file_meta_data.hpp"
#include "bd/lobby/http_wrapper_curl.hpp"
#include "bd/lobby/pre_copy_result.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/summary_meta_handler.hpp"
#include "bd/lobby/tag.hpp"
#include "bd/lobby/upload_interceptor.hpp"
#include "bd/lobby/url.hpp"

namespace online_demonware::bd
{
enum class ContentStreamingState : int
{
    Ready = 0,
    PreHttpOperation = 1,
    HttpOperation = 2,
    PostHttpOperation = 3,
    Done = 4,
    Failed = 5,
};

enum class ContentStreamingOperation : uint
{
    None = 0,
    Upload = 0x65,
    Download = 0x66,
    Delete = 0x67,
    Copy = 0x68,
};

// The overall task handed to the caller: a RemoteTask whose result count the machine sets itself (retail wrote the protected member directly).
class ContentStreamingTask : public RemoteTask
{
public:
    void set_num_results(uint num_results) { m_numResults = num_results; }
};

class ContentStreamingBase
{
public:
    static constexpr uint kMaxSites = 3;
    static constexpr uint kMaxFileNameSize = 0x80;
    static constexpr uint kClientLocaleSize = 16;
    static constexpr uint kChecksumSize = 33; // 32 hex characters + NUL

    explicit ContentStreamingBase(RemoteTaskManager* remote_task_manager);
    virtual ~ContentStreamingBase();
    ContentStreamingBase(const ContentStreamingBase&) = delete;
    ContentStreamingBase& operator=(const ContentStreamingBase&) = delete;

    // Drives the state machine; call every frame.
    void pump();
    // True when no operation is running and the HTTP worker is idle.
    bool ready();
    // Cancels the overall task (and the PRE / POST task) and aborts a running HTTP transfer; joins the HTTP thread when `join_thread`.
    void abort_http_operation(bool join_thread);
    void check_progress(uint* bytes_transfered, float* data_rate);
    int get_last_http_error();

    // Retail test hook (m_useTestAddresses): swap_url_info() replaces the host of every URL by the pair that follows it in this list.
    void set_test_addresses(URL* test_urls, uint count)
    {
        m_testURLs = test_urls;
        m_testAddressCount = count;
        m_useTestAddresses = test_urls != nullptr && count != 0;
    }
    void set_finalize_on_complete(bool finalize) { m_finalizeOnComplete = finalize; }

    ContentStreamingState get_state() const { return m_state; }
    ContentStreamingOperation get_operation() const { return static_cast<ContentStreamingOperation>(m_operation); }
    const Reference<RemoteTask>& get_overall_task() const { return m_overallTask; }
    const Reference<RemoteTask>& get_remote_task() const { return m_remoteTask; }

protected:
    // Retail vtable (slot 1: handlePreHTTPComplete; 2/3/4: the POST task builders; 5: getMaxMetaDataSize).
    virtual void handle_pre_http_complete();
    virtual Reference<RemoteTask> post_upload_file() = 0;
    virtual Reference<RemoteTask> post_upload_summary() = 0;
    virtual Reference<RemoteTask> post_copy() { return Reference<RemoteTask>(); }
    virtual uint get_max_meta_data_size() = 0;

    bool init_download(void* file_data, uint file_size, DownloadInterceptor* download_handler, FileMetaData* file_meta_data, uint start_byte, uint end_byte);
    bool init_delete();
    bool init_upload(ushort file_slot, void* file_data, UploadInterceptor* upload_handler, uint file_size, const char* file_name, ushort category,
        void* thumb_data, uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale, bool is_summary);
    Reference<RemoteTask> start_upload() { return start(ContentStreamingOperation::Upload); }
    Reference<RemoteTask> start_download() { return start(ContentStreamingOperation::Download); }
    Reference<RemoteTask> start_delete() { return start(ContentStreamingOperation::Delete); }
    Reference<RemoteTask> start_copy() { return start(ContentStreamingOperation::Copy); }

    void set_state(ContentStreamingState new_state, LobbyErrorCode error_code);

    uint m_operation;
    ContentStreamingState m_state;
    UploadInterceptor* m_uploadHandler;
    FileMetaData m_taskData;
    void* m_uploadData;
    FileID* m_uploadFileID;
    URL m_URLs[kMaxSites];
    void* m_thumbData;
    uint m_thumbDataSize;
    ushort m_httpSite;
    bool m_sendChecksum;
    char m_checksum[kChecksumSize];
    char m_clientLocale[kClientLocaleSize];
    ulong64 m_copySourceFileID;
    bool m_wasCopyingPooledFile;
    DownloadInterceptor* m_downloadHandler;
    FileMetaData* m_downloadMetaData;
    void* m_downloadData;
    uint m_downloadDataSize;
    uint m_startByte;
    uint m_endByte;
    PreCopyResult m_preCopyResults[kMaxSites];
    bool m_uploadSummary;
    SummaryMetaHandler m_summaryMeta;
    Reference<RemoteTask> m_overallTask;
    Reference<RemoteTask> m_remoteTask;
    HTTPWrapper m_http;
    HashMD5 m_md5Hash;
    URL* m_testURLs;
    uint m_testAddressCount;
    bool m_useTestAddresses;
    bool m_finalizeOnComplete;
    RemoteTaskManager* m_remoteTaskManager;

private:
    Reference<RemoteTask> start(ContentStreamingOperation operation);
    // bdContentStreamingBase::_postUpload: builds the POST task of an upload (file or summary).
    Reference<RemoteTask> post_upload();
    void handle_http_complete();
    void handle_http_failed();
    void swap_url_info(char* url);
    // True when the pre task answered fewer results than sites, or every site was tried.
    bool no_more_sites() const;
    ContentStreamingTask* overall() const { return static_cast<ContentStreamingTask*>(m_overallTask.get()); }
};
} // namespace online_demonware::bd
