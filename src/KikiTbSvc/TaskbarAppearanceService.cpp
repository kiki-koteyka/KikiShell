#include "TaskbarAppearanceService.h"
#include "service.hpp"
#include "guids.h"
#include <objbase.h>
#include <rpcproxy.h>

extern "C" HRESULT DLLGETCLASSOBJECT_ENTRY(REFCLSID, REFIID, LPVOID*);

#ifndef PROXY_CLSID_IS
#define PROXY_CLSID_IS { 0xe8721a60, 0x3798, 0x448f, { 0xa0, 0x1b, 0xdc, 0x4a, 0xf6, 0x5a, 0x78, 0x0b } }
#endif

namespace KikiTb {

DWORD TaskbarAppearanceService::s_ProxyStubRegistrationCookie = 0;

TaskbarAppearanceService::TaskbarAppearanceService() : m_RegisterCookie(0) {
    FILE* f = fopen("C:\\KikiShell\\com.log", "a");
    if (f) {
        fprintf(f, "TaskbarAppearanceService constructor called\n");
        fflush(f);

        // Install proxy/stub for cross-process marshaling (like TTB).
        InstallProxyStub();

        // Register active object with STRONG reference.
        HRESULT hr = RegisterActiveObject(static_cast<ITaskbarAppearanceService*>(this),
            CLSID_TaskbarAppearanceService, ACTIVEOBJECT_STRONG, &m_RegisterCookie);
        fprintf(f, "RegisterActiveObject hr=0x%08X cookie=%lu\n", (unsigned)hr, m_RegisterCookie);
        fflush(f);
        fclose(f);
    }
}

TaskbarAppearanceService::~TaskbarAppearanceService() {
    if (m_RegisterCookie) {
        RevokeActiveObject(m_RegisterCookie, nullptr);
    }
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::GetVersion(DWORD* apiVersion) noexcept {
    if (apiVersion) *apiVersion = 4; // TAP_API_VERSION
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::SetTaskbarAppearance(HWND taskbar, int brush, UINT color) {
    AppearanceService::Instance().ApplyAll(brush, color);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::SetTaskbarBlur(HWND taskbar, UINT color, FLOAT blurAmount) {
    AppearanceService::Instance().ApplyBlur(blurAmount, color);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::ReturnTaskbarToDefaultAppearance(HWND taskbar) {
    AppearanceService::Instance().RestoreAll();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::SetTaskbarBorderVisibility(HWND taskbar, BOOL visible) {
    AppearanceService::Instance().SetBorderVisibility(visible != FALSE);
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::RestoreAllTaskbarsToDefault() {
    AppearanceService::Instance().RestoreAll();
    return S_OK;
}

HRESULT STDMETHODCALLTYPE TaskbarAppearanceService::RestoreAllTaskbarsToDefaultWhenProcessDies(DWORD pid) {
    return S_OK;
}

void TaskbarAppearanceService::InstallProxyStub() {
    if (s_ProxyStubRegistrationCookie) return;

    static const CLSID proxyClsid = PROXY_CLSID_IS;
    IUnknown* proxyStub = nullptr;
    HRESULT hr = DLLGETCLASSOBJECT_ENTRY(proxyClsid, IID_IUnknown, reinterpret_cast<void**>(&proxyStub));
    if (FAILED(hr)) {
        FILE* f = fopen("C:\\KikiShell\\com.log", "a");
        if (f) { fprintf(f, "DLLGETCLASSOBJECT_ENTRY failed hr=0x%08X\n", (unsigned)hr); fclose(f); }
        return;
    }

    hr = CoRegisterClassObject(proxyClsid, proxyStub, CLSCTX_INPROC_SERVER, REGCLS_MULTIPLEUSE, &s_ProxyStubRegistrationCookie);
    if (FAILED(hr)) {
        FILE* f = fopen("C:\\KikiShell\\com.log", "a");
        if (f) { fprintf(f, "CoRegisterClassObject failed hr=0x%08X\n", (unsigned)hr); fclose(f); }
        if (proxyStub) proxyStub->Release();
        return;
    }

    hr = CoRegisterPSClsid(IID_ITaskbarAppearanceService, proxyClsid);
    if (FAILED(hr)) {
        FILE* f = fopen("C:\\KikiShell\\com.log", "a");
        if (f) { fprintf(f, "CoRegisterPSClsid(ITaskbarAppearanceService) failed hr=0x%08X\n", (unsigned)hr); fclose(f); }
    }
    hr = CoRegisterPSClsid(IID_IVersionedApi, proxyClsid);
    if (FAILED(hr)) {
        FILE* f = fopen("C:\\KikiShell\\com.log", "a");
        if (f) { fprintf(f, "CoRegisterPSClsid(IVersionedApi) failed hr=0x%08X\n", (unsigned)hr); fclose(f); }
    }

    if (proxyStub) proxyStub->Release();
}

void TaskbarAppearanceService::UninstallProxyStub() {
    if (s_ProxyStubRegistrationCookie) {
        CoRevokeClassObject(s_ProxyStubRegistrationCookie);
        s_ProxyStubRegistrationCookie = 0;
    }
}

} // namespace KikiTb