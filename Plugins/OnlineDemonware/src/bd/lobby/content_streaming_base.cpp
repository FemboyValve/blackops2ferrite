// bdContentStreamingBase. Recomp: bdLobby/bdLobby_bdContentStreamingBase.cpp (addresses in the header). The PRE / POST remote tasks are started by
// ContentStreaming through the allowlist RemoteTaskDispatcher; this class only drives the HTTP step and the state machine.
#include "bd/lobby/content_streaming_base.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstdio>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "lobby/contentStreamingBase";
constexpr const char* kStateNames[6] = {"BD_READY", "BD_PRE_HTTP_OPERATION", "BD_HTTP_OPERATION", "BD_POST_HTTP_OPERATION", "BD_DONE", "BD_FAILED"};

// bdStrlcpy: copies at most size - 1 characters and always terminates.
void copy_string(char* destination, uint size, const char* source)
{
    if (size == 0) return;
    uint i = 0;
    for (; source != nullptr && i + 1 < size && source[i] != '\0'; ++i) destination[i] = source[i];
    destination[i] = '\0';
}
} // namespace

ContentStreamingBase::ContentStreamingBase(RemoteTaskManager* remote_task_manager)
    : m_operation(0), m_state(ContentStreamingState::Ready), m_uploadHandler(nullptr), m_uploadData(nullptr), m_uploadFileID(nullptr), m_thumbData(nullptr),
      m_thumbDataSize(0), m_httpSite(0), m_sendChecksum(false), m_copySourceFileID(0), m_wasCopyingPooledFile(false), m_downloadHandler(nullptr),
      m_downloadMetaData(nullptr), m_downloadData(nullptr), m_downloadDataSize(0), m_startByte(0), m_endByte(0), m_uploadSummary(false),
      m_testURLs(nullptr), m_testAddressCount(0), m_useTestAddresses(false), m_finalizeOnComplete(true), m_remoteTaskManager(remote_task_manager)
{
    std::memset(m_checksum, 0, sizeof(m_checksum));
    std::memset(m_clientLocale, 0, sizeof(m_clientLocale));
    // Retail wires the pre-copy result i to the URL i the same task answers.
    for (uint i = 0; i < kMaxSites; ++i) m_preCopyResults[i].m_source = &m_URLs[i];
}

ContentStreamingBase::~ContentStreamingBase() = default; // members (HTTPWrapper, tasks) release themselves, like the retail destructor

bool ContentStreamingBase::ready() { return m_http.is_okay_to_start() && m_operation == 0; }

bool ContentStreamingBase::init_download(void* file_data, uint file_size, DownloadInterceptor* download_handler, FileMetaData* file_meta_data,
    uint start_byte, uint end_byte)
{
    if (!ready())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "BD_CONTENTSTREAMING_FAILED_TO_START_HTTP");
        return false;
    }
    m_downloadData = file_data;
    m_downloadDataSize = file_size;
    m_downloadHandler = download_handler;
    m_downloadMetaData = file_meta_data;
    m_startByte = start_byte;
    m_endByte = end_byte;
    return true;
}

bool ContentStreamingBase::init_delete()
{
    if (!ready())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "BD_CONTENTSTREAMING_FAILED_TO_START_HTTP");
        return false;
    }
    m_httpSite = 0;
    return true;
}

bool ContentStreamingBase::init_upload(ushort file_slot, void* file_data, UploadInterceptor* upload_handler, uint file_size, const char* file_name,
    ushort category, void* thumb_data, uint thumb_data_size, uint num_tags, const Tag* tags, FileID* file_id, const char* client_locale, bool is_summary)
{
    if (thumb_data_size > get_max_meta_data_size())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "Failed to init upload of meta data size %d (max %d)", static_cast<int>(thumb_data_size),
            static_cast<int>(get_max_meta_data_size()));
        return false;
    }
    if (!ready())
    {
        BD_LOG(LogType::Warning, "warn/", kChannel, "BD_CONTENTSTREAMING_FAILED_TO_START_HTTP");
        return false;
    }
    m_uploadData = file_data;
    m_uploadHandler = upload_handler;
    m_uploadSummary = is_summary;
    m_uploadFileID = file_id;
    m_thumbData = thumb_data;
    m_thumbDataSize = thumb_data_size;
    if (client_locale == nullptr)
        m_clientLocale[0] = '\0';
    else
        copy_string(m_clientLocale, kClientLocaleSize, client_locale); // retail: at most 15 characters + NUL
    m_taskData.m_fileSlot = file_slot;
    m_taskData.m_fileSize = file_size;
    m_taskData.m_category = category;
    m_taskData.m_numTags = num_tags;
    m_taskData.m_fileID = file_id == nullptr ? 0 : file_id->m_fileID;
    if (file_name == nullptr)
        m_taskData.m_fileName[0] = '\0';
    else
        copy_string(m_taskData.m_fileName, kMaxFileNameSize, file_name);
    // The tag array is copied as is (the retail loop trusts num_tags; the port stays inside the 60 tag array).
    const uint copied_tags = num_tags < FileMetaData::kMaxTags ? num_tags : FileMetaData::kMaxTags;
    for (uint i = 0; tags != nullptr && i < copied_tags; ++i) m_taskData.m_tags[i] = tags[i];
    m_sendChecksum = false;
    if (m_uploadData != nullptr && m_taskData.m_fileSize != 0)
    {
        // The checksum is the MD5 of the file as 32 lower case hex characters (retail "%02x" x 16 of the digest).
        uchar digest[HashMD5::kDigestSize] = {};
        uint digest_size = sizeof(digest);
        m_sendChecksum = true;
        m_md5Hash.hash(static_cast<const uchar*>(m_uploadData), m_taskData.m_fileSize, digest, &digest_size);
        static const char kHex[] = "0123456789abcdef";
        for (uint i = 0; i < HashMD5::kDigestSize; ++i)
        {
            m_checksum[i * 2] = kHex[digest[i] >> 4];
            m_checksum[i * 2 + 1] = kHex[digest[i] & 0xf];
        }
        m_checksum[HashMD5::kDigestSize * 2] = '\0';
    }
    m_httpSite = 0;
    return true;
}

Reference<RemoteTask> ContentStreamingBase::start(ContentStreamingOperation operation)
{
    m_operation = static_cast<uint>(operation);
    Reference<RemoteTask> task = make_reference<ContentStreamingTask>();
    m_overallTask = task;
    m_overallTask->set_status(TaskStatus::Pending);
    set_state(ContentStreamingState::PreHttpOperation, LobbyErrorCode::NoError);
    return m_overallTask;
}

void ContentStreamingBase::set_state(ContentStreamingState new_state, LobbyErrorCode error_code)
{
    if (new_state == ContentStreamingState::Done)
    {
        m_overallTask->set_status(TaskStatus::Done);
        m_overallTask->set_error_code(LobbyErrorCode::NoError);
    }
    else if (new_state == ContentStreamingState::Failed)
    {
        m_overallTask->set_status(TaskStatus::Failed);
        if (error_code == LobbyErrorCode::NoError)
        {
            if ((m_state == ContentStreamingState::PreHttpOperation || m_state == ContentStreamingState::PostHttpOperation) && m_remoteTask)
                m_overallTask->set_error_code(m_remoteTask->get_error_code());
            else
                m_overallTask->set_error_code(error_code);
        }
        else
            m_overallTask->set_error_code(error_code);
    }
    if (m_finalizeOnComplete && (new_state == ContentStreamingState::Done || new_state == ContentStreamingState::Failed) &&
        m_state != ContentStreamingState::Done && m_state != ContentStreamingState::Failed)
        m_http.finalize();
    BD_LOG(LogType::Info, "info/", kChannel, "state %s -> %s", kStateNames[static_cast<int>(m_state)], kStateNames[static_cast<int>(new_state)]);
    m_state = new_state;
}

bool ContentStreamingBase::no_more_sites() const
{
    return !m_remoteTask || m_httpSite >= m_remoteTask->get_num_results() || m_httpSite > 2;
}

void ContentStreamingBase::pump()
{
    if (m_operation != 0 && m_overallTask && m_overallTask->get_status() == TaskStatus::Cancelled) abort_http_operation(false);
    switch (m_state)
    {
    case ContentStreamingState::PreHttpOperation:
    {
        const TaskStatus status = m_remoteTask ? m_remoteTask->get_status() : TaskStatus::Failed;
        if (status == TaskStatus::Done)
            handle_pre_http_complete();
        else if (status != TaskStatus::Pending)
            set_state(ContentStreamingState::Failed, LobbyErrorCode::NoError);
        break;
    }
    case ContentStreamingState::HttpOperation:
    {
        const TaskStatus status = m_http.get_status();
        if (status == TaskStatus::Done)
            handle_http_complete();
        else if (static_cast<int>(status) - static_cast<int>(TaskStatus::Failed) < 3 && static_cast<int>(status) >= static_cast<int>(TaskStatus::Failed))
            handle_http_failed();
        break;
    }
    case ContentStreamingState::PostHttpOperation:
    {
        const TaskStatus status = m_remoteTask ? m_remoteTask->get_status() : TaskStatus::Failed;
        if (status != TaskStatus::Pending)
            set_state(status == TaskStatus::Done ? ContentStreamingState::Done : ContentStreamingState::Failed, LobbyErrorCode::NoError);
        break;
    }
    default: break;
    }
    if (m_state == ContentStreamingState::Failed || m_state == ContentStreamingState::Done) m_operation = 0;
}

void ContentStreamingBase::handle_pre_http_complete()
{
    if (m_useTestAddresses)
    {
        if (m_downloadMetaData != nullptr) swap_url_info(m_downloadMetaData->m_url);
        swap_url_info(m_URLs[m_httpSite].m_url);
    }
    TaskStatus started = TaskStatus::Empty;
    const ulong64 transaction_id = m_remoteTask ? m_remoteTask->get_transaction_id() : 0;
    switch (m_operation)
    {
    case static_cast<uint>(ContentStreamingOperation::Upload):
        if (m_remoteTask && m_remoteTask->get_num_results() == 0)
        {
            set_state(ContentStreamingState::Done, LobbyErrorCode::NoError);
        }
        else
        {
            BD_LOG(LogType::Info, "info/", kChannel, "HTTP PUT %s", m_URLs[m_httpSite].m_url);
            m_taskData.m_fileID = m_URLs[m_httpSite].m_fileID;
            if (m_uploadHandler == nullptr)
                started = m_http.start_upload(m_URLs[m_httpSite].m_url, m_uploadData, nullptr, m_taskData.m_fileSize, transaction_id,
                    m_sendChecksum ? m_checksum : nullptr);
            else
                started = m_http.start_upload(m_URLs[m_httpSite].m_url, nullptr, m_uploadHandler, m_taskData.m_fileSize, transaction_id, nullptr);
        }
        break;
    case static_cast<uint>(ContentStreamingOperation::Copy):
        BD_LOG(LogType::Info, "info/", kChannel, "HTTP COPY from %s", m_preCopyResults[m_httpSite].m_source->m_url);
        BD_LOG(LogType::Info, "info/", kChannel, "HTTP COPY to %s", m_preCopyResults[m_httpSite].m_destination);
        started = m_http.start_copy(m_preCopyResults[m_httpSite].m_source->m_url, m_preCopyResults[m_httpSite].m_destination, transaction_id);
        break;
    case static_cast<uint>(ContentStreamingOperation::Download):
        if (m_downloadMetaData == nullptr) break;
        BD_LOG(LogType::Info, "info/", kChannel, "HTTP GET %s", m_downloadMetaData->m_url);
        if (m_downloadHandler == nullptr)
            started = m_http.start_download(m_downloadMetaData->m_url, m_downloadData, m_downloadDataSize, nullptr, transaction_id, m_startByte, m_endByte);
        else
            started = m_http.start_download(m_downloadMetaData->m_url, nullptr, 0, m_downloadHandler, transaction_id, m_startByte, m_endByte);
        break;
    case static_cast<uint>(ContentStreamingOperation::Delete):
        BD_LOG(LogType::Info, "info/", kChannel, "HTTP DELETE %s", m_URLs[m_httpSite].m_url);
        started = m_http.start_delete(m_URLs[m_httpSite].m_url, transaction_id);
        break;
    default: break;
    }
    if (m_state != ContentStreamingState::Done)
    {
        if (started == TaskStatus::Pending || started == TaskStatus::Done)
            set_state(ContentStreamingState::HttpOperation, LobbyErrorCode::NoError);
        else
            set_state(ContentStreamingState::Failed, LobbyErrorCode::ContentstreamingFailedToStartHttp);
    }
}

Reference<RemoteTask> ContentStreamingBase::post_upload()
{
    const uint transferred = m_http.get_transfer_progress();
    if (m_taskData.m_fileSize != 0 && m_taskData.m_fileSize != transferred && m_http.get_status() == TaskStatus::Done)
        BD_LOG(LogType::Warning, "warn/", "sim", "Upload completed with %d bytes sent. Expected %d", static_cast<int>(transferred),
            static_cast<int>(m_taskData.m_fileSize));
    m_taskData.m_fileSize = transferred;
    Reference<RemoteTask> task = m_uploadSummary ? post_upload_summary() : post_upload_file();
    m_uploadSummary = false;
    return task;
}

void ContentStreamingBase::handle_http_complete()
{
    const float kib_per_byte = 0.0009765625f; // retail constant 3f50000000000000 (1 / 1024)
    ContentStreamingState new_state = ContentStreamingState::PreHttpOperation;
    switch (m_operation)
    {
    case static_cast<uint>(ContentStreamingOperation::Upload):
        BD_LOG(LogType::Info, "info/", kChannel, "Uploaded: \"%s\" @ %.2f KB/sec", m_taskData.m_fileName,
            static_cast<double>(m_http.get_transfer_speed() * kib_per_byte));
        m_remoteTask = post_upload();
        new_state = m_remoteTask ? ContentStreamingState::PostHttpOperation : ContentStreamingState::Failed;
        break;
    case static_cast<uint>(ContentStreamingOperation::Copy):
        ++m_httpSite;
        if (no_more_sites())
        {
            m_remoteTask = post_copy();
            new_state = m_remoteTask ? ContentStreamingState::PostHttpOperation : ContentStreamingState::Failed;
        }
        break;
    case static_cast<uint>(ContentStreamingOperation::Download):
        BD_LOG(LogType::Info, "info/", kChannel, "Transfered: %d KB @ %0.2f KB/sec", static_cast<int>(m_http.get_transfer_progress() >> 10),
            static_cast<double>(m_http.get_transfer_speed() * kib_per_byte));
        set_state(ContentStreamingState::Done, LobbyErrorCode::NoError);
        overall()->set_num_results(1);
        return;
    case static_cast<uint>(ContentStreamingOperation::Delete):
        ++m_httpSite;
        if (no_more_sites()) new_state = ContentStreamingState::Done;
        break;
    default: return;
    }
    set_state(new_state, LobbyErrorCode::NoError);
}

void ContentStreamingBase::handle_http_failed()
{
    switch (m_operation)
    {
    case static_cast<uint>(ContentStreamingOperation::Upload):
        BD_LOG(LogType::Error, "err/", kChannel, "HTTP PUT failed for site %s", m_URLs[m_httpSite].m_url);
        ++m_httpSite;
        if (no_more_sites())
        {
            BD_LOG(LogType::Error, "err/", kChannel, "HTTP PUT failed");
            set_state(ContentStreamingState::Failed, LobbyErrorCode::ContentstreamingHttpError);
            return;
        }
        set_state(ContentStreamingState::PreHttpOperation, LobbyErrorCode::NoError);
        return;
    case static_cast<uint>(ContentStreamingOperation::Delete):
        BD_LOG(LogType::Error, "err/", kChannel, "HTTP DELETE failed for site %s", m_URLs[m_httpSite].m_url);
        ++m_httpSite;
        if (no_more_sites())
        {
            BD_LOG(LogType::Error, "err/", kChannel, "HTTP DELETE failed");
            set_state(ContentStreamingState::Failed, LobbyErrorCode::ContentstreamingHttpError);
            return;
        }
        set_state(ContentStreamingState::PreHttpOperation, LobbyErrorCode::NoError);
        return;
    case static_cast<uint>(ContentStreamingOperation::Download):
        BD_LOG(LogType::Error, "err/", kChannel, "HTTP GET failed %s", m_downloadMetaData != nullptr ? m_downloadMetaData->m_url : "");
        break;
    case static_cast<uint>(ContentStreamingOperation::Copy):
        BD_LOG(LogType::Error, "err/", kChannel, "HTTP COPY failed for site %s", m_preCopyResults[m_httpSite].m_source->m_url);
        break;
    default: return;
    }
    set_state(ContentStreamingState::Failed, LobbyErrorCode::ContentstreamingHttpError);
    overall()->set_num_results(0);
}

void ContentStreamingBase::abort_http_operation(bool join_thread)
{
    if (m_overallTask)
    {
        if (m_state == ContentStreamingState::HttpOperation && !m_http.abort_in_progress())
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "Aborting HTTP operation");
            m_http.abort_operation();
        }
        m_overallTask->cancel_task();
        if (m_remoteTask) m_remoteTask->cancel_task();
    }
    if (join_thread) m_http.finalize();
}

void ContentStreamingBase::check_progress(uint* bytes_transfered, float* data_rate)
{
    *bytes_transfered = m_http.get_transfer_progress();
    *data_rate = m_http.get_transfer_speed();
}

int ContentStreamingBase::get_last_http_error() { return m_http.get_last_http_error(); }

void ContentStreamingBase::swap_url_info(char* url)
{
    // Replaces the host of `url` ("host/path") by the test address that follows the matching test entry (retail test hook of the content servers).
    const char* slash = std::strchr(url, '/');
    if (slash == nullptr) return;
    const size_t host_length = static_cast<size_t>(slash - url);
    for (uint i = 0; i + 1 < m_testAddressCount; ++i)
    {
        if (std::strlen(m_testURLs[i].m_url) != host_length || std::memcmp(url, m_testURLs[i].m_url, host_length) != 0) continue;
        char swapped[URL::kMaxUrlSize] = {};
        std::snprintf(swapped, sizeof(swapped), "%s%s", m_testURLs[i + 1].m_url, slash);
        std::memcpy(url, swapped, URL::kMaxUrlSize);
        return;
    }
}
} // namespace online_demonware::bd
