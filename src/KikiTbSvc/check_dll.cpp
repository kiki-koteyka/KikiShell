#include <windows.h>
int wmain() {
    HMODULE h = LoadLibraryW(L"C:/Windows/System32/Windows.UI.Xaml.dll");
    HANDLE f = CreateFileW(L"C:/KikiShell/check_result.txt", 0x40000000, 0, 0, 2, 0x80, 0);
    if (f != INVALID_HANDLE_VALUE && h) {
        FARPROC addr = GetProcAddress(h, "InitializeXamlDiagnosticsEx");
        if (addr) {
            const char* msg = "FOUND\n";
            DWORD w = 0;
            WriteFile(f, msg, 6, &w, 0);
        } else {
            const char* msg = "NOT FOUND\n";
            DWORD w = 0;
            WriteFile(f, msg, 10, &w, 0);
        }
        CloseHandle(f);
        FreeLibrary(h);
    }
    return 0;
}
