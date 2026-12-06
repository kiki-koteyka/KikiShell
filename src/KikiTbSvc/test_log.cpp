#include <windows.h>
#include <cstdio>
int wmain(int argc, wchar_t* argv[]) {
    HANDLE h = CreateFileW(L"C:\KikiShell\test_log.txt", GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) {
        const char* m = "test_log ran\n";
        DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
        CloseHandle(h);
    }
    return 0;
}
