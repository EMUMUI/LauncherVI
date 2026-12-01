#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdio>
#include <cwchar>
#include <initializer_list>

namespace {
struct Copy {
    HANDLE update;
    DWORD error = ERROR_SUCCESS;
};

BOOL CALLBACK copy_language(HMODULE source, LPCWSTR type, LPCWSTR name, WORD language, LONG_PTR param) {
    auto& copy = *reinterpret_cast<Copy*>(param);
    const auto resource = FindResourceExW(source, type, name, language);
    if (resource) {
        const auto size = SizeofResource(source, resource);
        const auto loaded = LoadResource(source, resource);
        const auto data = loaded ? LockResource(loaded) : nullptr;
        if (size && data && UpdateResourceW(copy.update, type, name, language, data, size)) return TRUE;
    }
    copy.error = GetLastError();
    if (!copy.error) copy.error = ERROR_INVALID_DATA;
    return FALSE;
}

BOOL CALLBACK copy_name(HMODULE source, LPCWSTR type, LPWSTR name, LONG_PTR param) {
    return EnumResourceLanguagesW(source, type, name, copy_language, param);
}
} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc != 3) return 2;
    // Read resources only. Never execute code from the original apphost.
    const auto source = LoadLibraryExW(argv[1], nullptr,
                                      LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
    if (!source) {
        std::fwprintf(stderr, L"Could not open original apphost resources: %lu\n", GetLastError());
        return 1;
    }
    Copy copy{BeginUpdateResourceW(argv[2], TRUE)};
    if (!copy.update) {
        std::fwprintf(stderr, L"Could not open staged host resources for update: %lu\n", GetLastError());
        FreeLibrary(source);
        return 1;
    }
    // RT_ICON, RT_GROUP_ICON, RT_VERSION, RT_MANIFEST. Copy every ID and language byte-for-byte.
    for (const WORD id : {3, 14, 16, 24}) {
        if (!EnumResourceNamesW(source, MAKEINTRESOURCEW(id), copy_name, reinterpret_cast<LONG_PTR>(&copy))) {
            if (!copy.error) copy.error = GetLastError();
            if (!copy.error) copy.error = ERROR_INVALID_DATA;
            std::fwprintf(stderr, L"Could not copy resource type %u: %lu\n", static_cast<unsigned>(id), copy.error);
            break;
        }
    }
    const BOOL committed = EndUpdateResourceW(copy.update, copy.error != ERROR_SUCCESS);
    if (!committed) std::fwprintf(stderr, L"Could not finish resource update: %lu\n", GetLastError());
    FreeLibrary(source);
    return copy.error || !committed ? 1 : 0;
}
