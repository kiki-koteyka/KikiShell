#include <windows.h>
#include <cstdio>
int wmain(int, wchar_t**) {
    HANDLE h = CreateFileW(L"C:\KikiShell\test_simple.log", GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h != INVALID_HANDLE_VALUE) {
        const char* m = "test_simple ran
";
        DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
        CloseHandle(h);
    }
    return 0;
}
