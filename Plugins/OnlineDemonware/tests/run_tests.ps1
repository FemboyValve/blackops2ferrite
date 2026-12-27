# Builds and runs the standalone OnlineDemonware unit tests (no engine, no network, no game needed). Run from anywhere:
#   powershell -File Plugins/OnlineDemonware/tests/run_tests.ps1 [-Test remote_task_dispatcher|c1_foundation|all]
# Needs an MSVC developer shell (cl.exe on PATH, e.g. "x64 Native Tools Command Prompt"). Objects go to %TEMP%\od_tests (not the repo).
# Library sources: the foundation tests compile src/bd/core + src/bd/platform; when Thirdparty/libtomcrypt is vendored it is compiled in
# too (compiled automatically below) and the crypto checks run.
param([string]$Test = 'all')
$ErrorActionPreference = 'Stop'
$plugin = Split-Path -Parent $PSScriptRoot
$out = Join-Path $env:TEMP 'od_tests'
New-Item -ItemType Directory -Force $out | Out-Null
$tp = Join-Path $plugin 'Thirdparty'
$common = @('/nologo', '/std:c++20', '/EHsc', '/W4', '/D_CRT_SECURE_NO_WARNINGS', '/DNOMINMAX', '/DLTM_DESC', '/DUSE_LTM', '/DLTC_NO_FILE',
    "/I$plugin\src", "/I$plugin\src\bd\dispatch", "/I$tp\libtomcrypt\src\headers", "/I$tp\libtommath")
# Third party (libtomcrypt + libtommath, unmodified upstream) compiled once as C into $out\tp and linked into the foundation test; the file
# selection is the one of Thirdparty/online_demonware_thirdparty.buildscript (no tab files that other sources #include, no gmp/tfm backends).
$tpObj = Join-Path $out 'tp'
$thirdparty = @()
if (Test-Path "$tp\libtomcrypt\src\headers\tomcrypt.h") {
    $skip = 'aes_tab.c', 'safer_tab.c', 'twofish_tab.c', 'whirltab.c', 'sober128tab.c', 'gmp_desc.c', 'tfm_desc.c'
    $c = @(Get-ChildItem "$tp\libtomcrypt\src" -Recurse -Filter *.c | Where-Object { $skip -notcontains $_.Name -and $_.FullName -notmatch '[\\/]math[\\/]fp[\\/]' }) +
         @(Get-ChildItem "$tp\libtommath" -Filter *.c)
    if (-not (Test-Path "$tpObj\done_o2.txt")) {
        New-Item -ItemType Directory -Force $tpObj | Out-Null
        Write-Host "== third party ($($c.Count) C files)"
        # ~560 paths do not fit the 32767 character command line limit: pass them through a response file.
        ($c | ForEach-Object { '"' + $_.FullName + '"' }) | Set-Content "$tpObj\sources.rsp" -Encoding ascii
        & cl /nologo /c /MP /O2 /W1 /DLTC_SOURCE /DLTM_DESC /DUSE_LTM /DLTC_NO_FILE /D_CRT_SECURE_NO_WARNINGS "/I$tp\libtomcrypt\src\headers" "/I$tp\libtommath" "/Fo$tpObj\" "@$tpObj\sources.rsp"
        if ($LASTEXITCODE -ne 0) { throw 'third party compile failed' }
        'ok' | Set-Content "$tpObj\done_o2.txt"
    }
    $thirdparty = @(Get-ChildItem $tpObj -Filter *.obj | ForEach-Object FullName)
}
function Run-One($name, $sources, $extra) {
    Write-Host "== $name"
    $exe = Join-Path $out "$name.exe"
    $rsp = Join-Path $out "$name.rsp"   # object/source list in a response file (command line limit)
    # EVERY target links the third party objects (the bd core crypto classes reference libtomcrypt); the LTM_DESC / USE_LTM / LTC_NO_FILE defines and
    # include paths are in $common for every target.
    $all = @($sources) + @($thirdparty | Where-Object { $sources -notcontains $_ })
    ($all | ForEach-Object { '"' + $_ + '"' }) | Set-Content $rsp -Encoding ascii
    & cl @common @extra "/Fo$out\" "/Fe$exe" "@$rsp" ws2_32.lib advapi32.lib bcrypt.lib
    if ($LASTEXITCODE -ne 0) { throw "compile failed: $name" }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw "test failed: $name" }
}
if ($Test -in 'all', 'remote_task_dispatcher') {
    Run-One 'remote_task_dispatcher_tests' @("$plugin\tests\remote_task_dispatcher_tests.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") @()
}
if ($Test -in 'all', 'c1_foundation') {
    $src = @("$plugin\tests\c1_foundation_tests.cpp") +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c1_foundation_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'c3a_router') {
    # C3a: the router parts that need no DTLS association / NAT client, plus the dwNet endpoint table.
    $c3aSocket = 'addr_handle_ref_wrapper', 'address_map', 'packet_buffer', 'security_key_map', 'service_bandwidth_arbitrator', 'socket_router_config' |
        ForEach-Object { "$plugin\src\bd\socket\$_.cpp" }
    $src = @("$plugin\tests\c3a_router_tests.cpp", "$plugin\src\bd\dw\dw_common_addr_table.cpp") + $c3aSocket +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c3a_router_tests' $src @()
}
if ($Test -in 'all', 'c3b_nat_qos') {
    # C3b: NAT traversal / NAT type / IP discovery / QoS / UPnP / dwQoS. Uses loopback UDP sockets only (no internet).
    $c3bSocket = 'ip_discovery_client', 'ip_discovery_config', 'ip_discovery_packet', 'ip_discovery_packet_reply', 'nat_trav_client', 'nat_trav_client_data',
        'nat_trav_listener', 'nat_traversal_packet', 'nat_type_discovery_client', 'nat_type_discovery_config', 'nat_type_discovery_packet',
        'nat_type_discovery_packet_reply', 'qos_payload', 'qos_probe', 'qos_probe_listener', 'qos_reply_packet', 'qos_request_packet',
        'service_bandwidth_arbitrator' | ForEach-Object { "$plugin\src\bd\socket\$_.cpp" }
    $c3bNet = 'upnp', 'upnp_config', 'upnp_device' | ForEach-Object { "$plugin\src\bd\net\$_.cpp" }
    $src = @("$plugin\tests\c3b_nat_qos_tests.cpp", "$plugin\src\bd\dw\dw_qos.cpp") + $c3bSocket + $c3bNet +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c3b_nat_qos_tests' $src @()
}
if ($Test -in 'all', 'c4_lobby') {
    # C4: lobby core, auth, remote tasks, anticheat, HTTP wrapper (WinHTTP), dwUtils. Loopback TCP only (no internet). Explicit file list: the other
    # chunks' lobby classes (src/bd/lobby/*.cpp of C5) depend on the connection layer and are not part of this target.
    $c4Lobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $src = @("$plugin\tests\c4_lobby_tests.cpp", "$plugin\src\bd\dw\dw_utils.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $c4Lobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c4_lobby_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'd2_login') {
    # D2: the sign-in decisions (src/login_flow.cpp) against a fake engine host, plus the auth request / reply of the C4 lobby core. No network.
    # The engine's ABI header (ferrite_online_platform_abi.h) is the only engine file needed.
    $abi = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $plugin)))) 'FerriteEngine\include\FerriteRuntime\online'
    $d2Lobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $src = @("$plugin\tests\d2_login_tests.cpp", "$plugin\src\login_flow.cpp", "$plugin\src\bd\dw\dw_utils.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $d2Lobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'd2_login_tests' ($src + $thirdparty) @("/I$abi")
}
if ($Test -in 'all', 'c2_connection') {
    # C2: connection layer + DTLS packets/association. The classes that need the socket router chunk (connection, unicast connection, store, dispatcher,
    # loopback, association) are compiled only when the router sources exist; then the router and its siblings in src/bd/socket are linked as well and
    # the test is built with -DC2_FULL. Loopback only, no network.
    $c2Router = Test-Path "$plugin\src\bd\socket\socket_router.cpp"
    $c2NeedsRouter = 'connection', 'loopback_connection', 'dispatcher', 'unicast_connection', 'connection_store'
    $c2Src = @(Get-ChildItem "$plugin\src\bd\connection" -Filter *.cpp | Where-Object { $c2Router -or ($c2NeedsRouter -notcontains $_.BaseName) } | ForEach-Object FullName) +
        @(Get-ChildItem "$plugin\src\bd\dtls" -Filter *.cpp | Where-Object { $c2Router -or $_.BaseName -ne 'dtls_association' } | ForEach-Object FullName)
    $c2Extra = @()
    if ($c2Router) {
        $c2Src += @(Get-ChildItem "$plugin\src\bd\socket" -Filter *.cpp | ForEach-Object FullName)
        $c2Extra = @('/DC2_FULL')
    }
    $src = @("$plugin\tests\c2_connection_tests.cpp") + $c2Src +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c2_connection_tests' ($src + $thirdparty) $c2Extra
}
if ($Test -in 'all', 'c5b_extra') {
    # C5b: leagues, Twitch, YouTube, UCD, content streaming (state machine against a closed loopback port), vote rank, team / channel / rating types, Misc/*,
    # the extra push message decoder and the dispatcher rows (rules_lobby_extra.inc). Needs the C4 lobby core and two C5a classes (StatsInfo, FileMetaData).
    $c5bLobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl',
        'league', 'twitch', 'you_tube', 'vote_rank', 'ucd', 'ucd_account_info', 'ucd_public_key_info', 'content_streaming', 'content_streaming_base',
        'extra_push_handler', 'stats_info', 'file_meta_data' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $c5bDw = 'dw_utils', 'dw_twitch', 'dw_you_tube', 'dw_vote', 'match_recorder' | ForEach-Object { "$plugin\src\bd\dw\$_.cpp" }
    $src = @("$plugin\tests\c5b_extra_tests.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $c5bDw + $c5bLobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c5b_extra_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'c5a_services') {
    # C5a: matchmaking search, stats read, storage + pooled storage, key archive, DML, group, event log, messaging, bandwidth test, the dw glue and the
    # dispatcher rows (rules_lobby_services.inc). Needs the C4 lobby core. No network (a fake lobby link).
    $c5aLobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl',
        'match_making', 'match_making_info', 'stats', 'stats_info', 'storage', 'file_meta_data', 'pooled_storage', 'key_archive', 'dml', 'group', 'event_log',
        'messaging', 'bandwidth_test', 'bandwidth_test_results' | ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $c5aDw = 'dw_utils', 'dw_match_making', 'dw_stats', 'dw_storage', 'dw_messaging', 'dw_record_event' | ForEach-Object { "$plugin\src\bd\dw\$_.cpp" }
    $src = @("$plugin\tests\c5a_services_tests.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $c5aDw + $c5aLobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'c5a_services_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'product_argument') {
    Run-One 'product_argument_tests' @("$plugin\tests\product_argument_tests.cpp") @()
}
if ($Test -in 'all', 'e2_storage') {
    # E2: the Storage read path (src/storage_reader.cpp over the allowlisted bdStorage read tasks) against a fake lobby link. No engine, no network.
    $e2Lobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl', 'storage' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $src = @("$plugin\tests\e2_storage_tests.cpp", "$plugin\src\storage_reader.cpp", "$plugin\src\bd\dw\dw_utils.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $e2Lobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    # storage_gate.hpp (included by the tests) uses the engine online ABI header.
    $abi = Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $plugin)))) 'FerriteEngine\include\FerriteRuntime\online'
    Run-One 'e2_storage_tests' ($src + $thirdparty) @("/I$abi")
}
if ($Test -in 'all', 'e2_population') {
    # E2: the Population read path (src/population_reader.cpp over the allowlisted bdGroup::getGroupCounts read task) against a fake lobby link. No engine, no network.
    $e2pLobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl', 'group' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $src = @("$plugin\tests\e2_population_tests.cpp", "$plugin\src\population_reader.cpp", "$plugin\src\bd\dw\dw_utils.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $e2pLobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'e2_population_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'e2_presence') {
    # E2: the presence publish path (src/presence_publisher.cpp over the ONE allowlisted write bdRichPresenceService::setInfo 0x44/1) against a fake lobby link, and the
    # allowlist rows (every other write stays refused). No engine, no network.
    $e2rLobby = 'task_byte_buffer', 'remote_task', 'remote_task_manager', 'lobby_connection', 'lobby_service', 'lobby_error_code', 'auth_common', 'auth_ticket',
        'auth_service', 'auth_service_steam', 'anti_cheat', 'anti_cheat_challenge', 'anti_cheat_challenge_param', 'anti_cheat_challenges',
        'anti_cheat_responses', 'client_anticheat_report', 'title_utilities', 'http_wrapper_base', 'http_wrapper_curl', 'rich_presence', 'group', 'messaging' |
        ForEach-Object { "$plugin\src\bd\lobby\$_.cpp" }
    $src = @("$plugin\tests\e2_presence_tests.cpp", "$plugin\src\presence_publisher.cpp", "$plugin\src\bd\dw\dw_utils.cpp", "$plugin\src\bd\dispatch\remote_task_dispatcher.cpp") + $e2rLobby +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'e2_presence_tests' ($src + $thirdparty) @()
}
if ($Test -in 'all', 'e3_transport') {
    # E3: the retail packet framing of the Demonware transport (src/platform_wire.cpp: Sys_Checksum, Sys_SendPacket / Sys_GetPacket framing, content split). No engine, no network.
    Run-One 'e3_transport_tests' @("$plugin\tests\e3_transport_tests.cpp", "$plugin\src\platform_wire.cpp") @()
}
if ($Test -in 'all', 'e3_dtls') {
    # E3: the DTLS DATA packet against the recomp's formulas (golden bytes). No network.
    $src = @("$plugin\tests\e3_dtls_data_tests.cpp", "$plugin\src\platform_wire.cpp", "$plugin\src\bd\dtls\dtls_data.cpp", "$plugin\src\bd\dtls\dtls_header.cpp") +
        (Get-ChildItem "$plugin\src\bd\core", "$plugin\src\bd\platform" -Filter *.cpp | ForEach-Object FullName)
    Run-One 'e3_dtls_data_tests' ($src + $thirdparty) @()
}
Write-Host 'all requested tests passed'
