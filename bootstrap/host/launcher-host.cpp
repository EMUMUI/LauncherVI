#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <cwchar>
#include <set>
#include <string>
#include <string_view>

#if !defined(_WIN64) || !defined(__x86_64__)
#error Launcher VI requires Windows x64.
#endif

// This MinGW distribution enables globbing by default. The SDK apphost does not.
int _dowildcard = 0;

namespace {
constexpr wchar_t manifest_name[] = L"LauncherVI.runtime-files";
constexpr wchar_t repair_name[] = L"LauncherVI.RuntimeRepair.exe";
constexpr wchar_t app_name[] = L"LauncherVI.dll";
constexpr wchar_t update_health_flag[] = L"--launchervi-health-v1";
constexpr std::array core_files{"hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll",
                                "system.private.corelib.dll"};
constexpr std::array app_files{app_name, L"LauncherVI.deps.json", L"LauncherVI.runtimeconfig.json"};
constexpr DWORD manifest_limit = 128 * 1024;
constexpr size_t path_limit = 32768;
constexpr DWORD dll_search = LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32;

// Only probe/bootstrap errors use these codes. Once hostfxr is called its exit code is returned verbatim.
enum Exit : int { ready = 0, missing_runtime = 110, invalid_package = 111, cancelled = 112,
                  repair_failed = 113, host_load_failed = 114, internal_error = 115 };

struct Text {
    const wchar_t* consent;
    const wchar_t* package;
    const wchar_t* repair;
    const wchar_t* launch;
    const wchar_t* internal;
};
constexpr Text en{
    L"Some required .NET runtime files are missing. Allow Launcher VI to run the bundled repair tool? "
    L"Repair may use the internet to download the required files. Choose No to exit without running repair.",
    L"The Launcher VI installation is incomplete or invalid. Reinstall from a complete Launcher VI package.",
    L".NET repair did not complete. Check that the installation directory is writable, or reinstall from a complete Launcher VI package.",
    L"Launcher VI could not start from its local runtime. Reinstall from a complete Launcher VI package.",
    L"The Launcher VI bootstrap could not start."};
constexpr Text zh_cn{
    L"缺少必要的 .NET 运行时文件。是否允许运行包内的修复工具？修复可能联网下载必要文件。选择“否”将退出，不运行修复。",
    L"Launcher VI 安装不完整或无效。请使用完整的 Launcher VI 安装包重新安装。",
    L".NET 修复未完成。请检查安装目录是否可写，或使用完整的 Launcher VI 安装包重新安装。",
    L"Launcher VI 无法使用本地运行时启动。请使用完整的 Launcher VI 安装包重新安装。",
    L"Launcher VI 启动入口无法运行。"};
constexpr Text zh_tw{
    L"缺少必要的 .NET 執行階段檔案。是否允許執行套件內的修復工具？修復可能連上網際網路下載必要檔案。選擇「否」將結束，不執行修復。",
    L"Launcher VI 安裝不完整或無效。請使用完整的 Launcher VI 安裝套件重新安裝。",
    L".NET 修復未完成。請檢查安裝目錄是否可寫入，或使用完整的 Launcher VI 安裝套件重新安裝。",
    L"Launcher VI 無法使用本機執行階段啟動。請使用完整的 Launcher VI 安裝套件重新安裝。",
    L"Launcher VI 啟動入口無法執行。"};
constexpr Text ja{
    L"必要な .NET ランタイム ファイルがありません。同梱の修復ツールを実行しますか？修復時に必要なファイルをインターネットからダウンロードする場合があります。"
    L"「いいえ」を選ぶと、修復せずに終了します。",
    L"Launcher VI のインストールが不完全か無効です。完全な Launcher VI パッケージから再インストールしてください。",
    L".NET の修復が完了しませんでした。インストール先に書き込めることを確認するか、完全な Launcher VI パッケージから再インストールしてください。",
    L"Launcher VI をローカル ランタイムで起動できませんでした。完全な Launcher VI パッケージから再インストールしてください。",
    L"Launcher VI の起動処理を開始できませんでした。"};

const Text& local_text() noexcept {
    const LANGID id = GetUserDefaultUILanguage();
    switch (PRIMARYLANGID(id)) {
        case LANG_JAPANESE: return ja;
        case LANG_CHINESE:
            switch (SUBLANGID(id)) {
                case SUBLANG_CHINESE_TRADITIONAL:
                case SUBLANG_CHINESE_HONGKONG:
                case SUBLANG_CHINESE_MACAU: return zh_tw;
                default: return zh_cn;
            }
        default: return en;
    }
}

struct FileHandle {
    HANDLE value;
    ~FileHandle() { if (value != INVALID_HANDLE_VALUE) CloseHandle(value); }
};

enum class FileState { present, missing, invalid };

FileState file_state(const std::wstring& path) {
    WIN32_FILE_ATTRIBUTE_DATA data{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data)) {
        const DWORD error = GetLastError();
        return (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND)
                   ? FileState::missing : FileState::invalid;
    }
    if ((data.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
        (data.nFileSizeHigh == 0 && data.nFileSizeLow == 0)) return FileState::invalid;
    return FileState::present;
}

bool ascii_digit(char c) { return c >= '0' && c <= '9'; }
char ascii_lower(char c) { return c >= 'A' && c <= 'Z' ? static_cast<char>(c + ('a' - 'A')) : c; }
bool ascii_alnum(char c) { return ascii_digit(c) || (ascii_lower(c) >= 'a' && ascii_lower(c) <= 'z'); }
bool ascii_hex(char c) { return ascii_digit(c) || (ascii_lower(c) >= 'a' && ascii_lower(c) <= 'f'); }

bool valid_runtime_name(const std::string& lower) {
    if (lower.size() > 255 || !ascii_alnum(lower.front()) ||
        !std::all_of(lower.begin(), lower.end(), [](char c) {
            return ascii_alnum(c) || c == '.' || c == '_' || c == '-';
        })) return false;
    // The runtime payload consists of DLLs and, optionally, the runtime dump helper.
    if (!(lower == "createdump.exe" || (lower.size() > 4 && lower.compare(lower.size() - 4, 4, ".dll") == 0)))
        return false;
    const auto stem = lower.substr(0, lower.find('.'));
    if (stem == "con" || stem == "prn" || stem == "aux" || stem == "nul" ||
        (stem.size() == 4 && (stem.compare(0, 3, "com") == 0 || stem.compare(0, 3, "lpt") == 0) &&
         ascii_digit(stem.back()))) return false;
    // Never treat the launcher, updater, or the Windows App SDK's known file families as .NET.
    for (const std::string_view prefix : {"launchervi", "microsoft.ui.", "microsoft.windows.", "microsoft.windowsappruntime", "windowsappruntime"}) {
        if (lower.compare(0, prefix.size(), prefix) == 0) return false;
    }
    return lower != "winrt.runtime.dll";
}

struct Check {
    Exit code = ready;
    std::wstring details;
};

Check check_package(const std::wstring& root) {
    for (const auto name : app_files) {
        if (file_state(root + name) != FileState::present)
            return {invalid_package, std::wstring(L"application-file: ") + name};
    }
    const auto manifest = root + manifest_name;
    if (file_state(manifest) != FileState::present) return {invalid_package, L"manifest: missing or invalid"};
    FileHandle file{CreateFileW(manifest.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                               OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr)};
    LARGE_INTEGER size{};
    if (file.value == INVALID_HANDLE_VALUE || !GetFileSizeEx(file.value, &size) ||
        size.QuadPart <= 0 || size.QuadPart > manifest_limit)
        return {invalid_package, L"manifest: unreadable or too large"};
    std::string bytes(static_cast<size_t>(size.QuadPart), '\0');
    DWORD read = 0;
    if (!ReadFile(file.value, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr) || read != bytes.size())
        return {invalid_package, L"manifest: unreadable"};

    std::set<std::string> names;
    Check result;
    size_t pos = bytes.compare(0, 3, "\xef\xbb\xbf") == 0 ? 3 : 0;
    for (size_t line_no = 1; pos < bytes.size(); ++line_no) {
        const auto newline = bytes.find('\n', pos);
        std::string_view line(bytes.data() + pos, (newline == std::string::npos ? bytes.size() : newline) - pos);
        if (!line.empty() && line.back() == '\r' && newline != std::string::npos) line.remove_suffix(1);
        pos = newline == std::string::npos ? bytes.size() : newline + 1;
        const auto bad_line = [line_no] {
            return Check{invalid_package, L"manifest: invalid row " + std::to_wstring(line_no)};
        };
        if (line.size() <= 66 || line[64] != ' ' || line[65] != ' ' ||
            !std::all_of(line.begin(), line.begin() + 64, ascii_hex)) return bad_line();
        const auto name = line.substr(66);
        std::string lower(name);
        std::transform(lower.begin(), lower.end(), lower.begin(), ascii_lower);
        if (!valid_runtime_name(lower) || !names.insert(lower).second) return bad_line();
        const std::wstring wide_name(name.begin(), name.end());
        const auto state = file_state(root + wide_name);
        if (state == FileState::invalid) return {invalid_package, L"runtime-file: inaccessible or invalid: " + wide_name};
        if (state == FileState::missing) {
            result.code = missing_runtime;
            result.details += L"missing-runtime-file: " + wide_name + L"\r\n";
        }
    }
    for (const auto name : core_files) {
        if (names.count(name) == 0) {
            const std::string_view entry(name);
            return {invalid_package, L"manifest: required entry absent: " + std::wstring(entry.begin(), entry.end())};
        }
    }
    return result;
}

std::wstring module_path() {
    std::wstring path(path_limit, L'\0');
    const DWORD count = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (!count || count >= path.size()) return {};
    path.resize(count);
    return path;
}

void write_probe(const Check& check) {
    const auto out = GetStdHandle(STD_OUTPUT_HANDLE);
    if (out == nullptr || out == INVALID_HANDLE_VALUE) return;
    const auto status = L"runtime-probe: " + std::to_wstring(check.code) + L"\r\n";
    const auto message = status + check.details + (check.details.empty() || check.details.back() == L'\n' ? L"" : L"\r\n");
    if (GetFileType(out) == FILE_TYPE_CHAR) {
        DWORD written;
        WriteConsoleW(out, message.data(), static_cast<DWORD>(message.size()), &written, nullptr);
        return;
    }
    const int length = WideCharToMultiByte(CP_UTF8, 0, message.data(), static_cast<int>(message.size()),
                                           nullptr, 0, nullptr, nullptr);
    if (length <= 0) return;
    std::string utf8(static_cast<size_t>(length), '\0');
    WideCharToMultiByte(CP_UTF8, 0, message.data(), static_cast<int>(message.size()), utf8.data(), length, nullptr, nullptr);
    DWORD written;
    WriteFile(out, utf8.data(), static_cast<DWORD>(utf8.size()), &written, nullptr);
}

int show_error(Exit code, const wchar_t* caption, const std::wstring& details = {}) {
    auto message = std::wstring(caption);
    if (!details.empty()) {
        constexpr size_t dialog_detail_limit = 420;
        message += L"\n\n" + details.substr(0, dialog_detail_limit);
        if (details.size() > dialog_detail_limit) message += L"…";
    }
    MessageBoxW(nullptr, message.c_str(), L"Launcher VI", MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
    return code;
}

std::wstring status_detail(const wchar_t* name, DWORD value) {
    wchar_t details[96]{};
    std::swprintf(details, std::size(details), L"%ls: 0x%08lX", name, static_cast<unsigned long>(value));
    return details;
}

std::wstring run_repair(const std::wstring& root, const std::wstring& exe) {
    // Escape the directory's final backslash before the closing quote so the
    // Windows argv parser preserves it, including for a volume root like G:\.
    auto command = L"\"" + exe + L"\" --install-dir \"" + root + (root.back() == L'\\' ? L"\\\"" : L"\"");
    STARTUPINFOW start{};
    start.cb = sizeof(start);
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(exe.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NEW_CONSOLE,
                        nullptr, root.c_str(), &start, &process))
        return status_detail(L"CreateProcessW", GetLastError());
    CloseHandle(process.hThread);
    FileHandle child{process.hProcess};
    if (WaitForSingleObject(child.value, INFINITE) != WAIT_OBJECT_0)
        return status_detail(L"WaitForSingleObject", GetLastError());
    DWORD exit_code = 0;
    if (!GetExitCodeProcess(child.value, &exit_code)) return status_detail(L"GetExitCodeProcess", GetLastError());
    return exit_code ? status_detail(L"Runtime repair exit code", exit_code) : std::wstring{};
}

using HostMain = int32_t(__cdecl*)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);
using ErrorWriter = void(__cdecl*)(const wchar_t*);
using SetErrorWriter = ErrorWriter(__cdecl*)(ErrorWriter);

// GetProcAddress returns an untyped function pointer. Copy the Win64 pointer representation
// into the published ABI's type without a cast-function-type warning on MinGW.
template<class Fn> Fn export_address(HMODULE module, const char* name) {
    const auto address = GetProcAddress(module, name);
    Fn function = nullptr;
    static_assert(sizeof(address) == sizeof(function));
    if (address) std::memcpy(&function, &address, sizeof(function));
    return function;
}

// hostfxr's error writer is thread-local. Do not treat a nonzero managed exit code as a startup error.
thread_local wchar_t host_error[1024]{};
void __cdecl record_host_error(const wchar_t* message) {
    if (!message || !*message || *host_error) return;
    std::wcsncpy(host_error, message, std::size(host_error) - 1);
}

int start_managed(int argc, const wchar_t** argv, const std::wstring& exe, const std::wstring& root, bool unattended) {
    const auto fxr = LoadLibraryExW((root + L"hostfxr.dll").c_str(), nullptr, dll_search);
    if (!fxr) {
        if (unattended) return host_load_failed;
        return show_error(host_load_failed, local_text().launch, status_detail(L"LoadLibraryExW(hostfxr.dll)", GetLastError()));
    }
    const auto main = export_address<HostMain>(fxr, "hostfxr_main_startupinfo");
    if (!main) {
        const auto detail = status_detail(L"GetProcAddress(hostfxr_main_startupinfo)", GetLastError());
        FreeLibrary(fxr);
        return unattended ? host_load_failed : show_error(host_load_failed, local_text().launch, detail);
    }
    const auto app = root + app_name;
    const auto set_writer = export_address<SetErrorWriter>(fxr, "hostfxr_set_error_writer");
    const auto old_writer = set_writer ? set_writer(record_host_error) : nullptr;
    const int code = main(argc, argv, exe.c_str(), root.c_str(), app.c_str());
    if (set_writer) set_writer(old_writer);
    if (!unattended && code != 0 && *host_error) {
        show_error(host_load_failed, local_text().launch,
                   status_detail(L"hostfxr", static_cast<DWORD>(code)) + L"\n" + host_error);
    }
    // Leave hostfxr mapped until the process exits, as the CLR ran in this process.
    return code;
}

int run(int argc, const wchar_t** argv, bool probe, bool unattended) {
    const auto exe = module_path();
    const auto sep = exe.find_last_of(L"\\/");
    if (sep == std::wstring::npos) {
        if (probe) write_probe({internal_error, L"GetModuleFileNameW"});
        else if (!unattended) show_error(internal_error, local_text().internal);
        return internal_error;
    }
    const auto root = exe.substr(0, sep + 1);
    const auto check = check_package(root);
    if (probe) {
        write_probe(check);
        return check.code;
    }
    if (unattended && check.code != ready) return check.code;
    if (check.code == invalid_package) return show_error(invalid_package, local_text().package, check.details);
    if (check.code == missing_runtime) {
        const auto helper = root + repair_name;
        if (file_state(helper) != FileState::present)
            return show_error(invalid_package, local_text().package, std::wstring(L"repair-helper: ") + repair_name);
        if (MessageBoxW(nullptr, local_text().consent, L"Launcher VI",
                        MB_YESNO | MB_DEFBUTTON2 | MB_ICONWARNING | MB_SETFOREGROUND) != IDYES) return cancelled;
        const auto error = run_repair(root, helper);
        if (!error.empty()) return show_error(repair_failed, local_text().repair, error);
        const auto after = check_package(root);
        if (after.code != ready) return show_error(repair_failed, local_text().repair, after.details);
    }
    return start_managed(argc, argv, exe, root, unattended);
}
} // namespace

int wmain(int argc, const wchar_t* argv[]) {
    const bool probe = argc == 2 && std::wcscmp(argv[1], L"--probe-runtime") == 0;
    const bool unattended = argc >= 2 && std::wcscmp(argv[1], update_health_flag) == 0;
    try {
        return run(argc, argv, probe, unattended);
    } catch (...) {
        if (!probe && !unattended) MessageBoxW(nullptr, local_text().internal, L"Launcher VI", MB_OK | MB_ICONERROR | MB_SETFOREGROUND);
        return internal_error;
    }
}
