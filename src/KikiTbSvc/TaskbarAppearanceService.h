#pragma once
#include "KikiTbSvc.h"
#include <wrl/implements.h>
#include <wrl/client.h>
#include <windows.h>

namespace KikiTb {

class TaskbarAppearanceService :
    public Microsoft::WRL::RuntimeClass<
        Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
        ITaskbarAppearanceService,
        IVersionedApi>
{
public:
    TaskbarAppearanceService();
    ~TaskbarAppearanceService();

    // IVersionedApi
    HRESULT STDMETHODCALLTYPE GetVersion(DWORD* apiVersion) noexcept override;

    // ITaskbarAppearanceService
    HRESULT STDMETHODCALLTYPE SetTaskbarAppearance(HWND taskbar, int brush, UINT color) override;
    HRESULT STDMETHODCALLTYPE SetTaskbarBlur(HWND taskbar, UINT color, FLOAT blurAmount) override;
    HRESULT STDMETHODCALLTYPE ReturnTaskbarToDefaultAppearance(HWND taskbar) override;
    HRESULT STDMETHODCALLTYPE SetTaskbarBorderVisibility(HWND taskbar, BOOL visible) override;
    HRESULT STDMETHODCALLTYPE RestoreAllTaskbarsToDefault() override;
    HRESULT STDMETHODCALLTYPE RestoreAllTaskbarsToDefaultWhenProcessDies(DWORD pid) override;

    static void InstallProxyStub();
    static void UninstallProxyStub();

private:
    DWORD m_RegisterCookie;
    static DWORD s_ProxyStubRegistrationCookie;
};

} // namespace KikiTb