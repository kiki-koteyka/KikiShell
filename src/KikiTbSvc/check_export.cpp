#include <windows.h>
#include <stdio.h>
int wmain() {
    HMODULE h = LoadLibraryW(L"C:\Windows\System32\Windows.UI.Xaml.dll");
    printf("handle=%p\n", h);
    if (h) {
        FARPROC addr = GetProcAddress(h, "InitializeXamlDiagnosticsEx");
        printf("addr=%p\n", addr);
        wchar_t buf[260];
        DWORD ret = GetModuleFileNameW(h, buf, 260);
        printf("GetModuleFileNameW ret=%lu err=%lu\n", ret, GetLastError());
        if (ret > 0) printf("path=%ls\n", buf);
        FreeLibrary(h);
    }
    return 0;
}
