#pragma once
#include <ocidl.h>
#include <xamlOM.h>
#include <winrt/base.h>
#include <wil/resource.h>
#include "guids.h"

namespace KikiTb {

// TAP-site: XAML Diagnostics создаёт его по TapSiteId и передаёт
// IXamlDiagnostics через IObjectWithSite::SetSite.
struct TAPSite : winrt::implements<TAPSite, IObjectWithSite, winrt::non_agile> {
    HRESULT STDMETHODCALLTYPE SetSite(IUnknown* site) override;
    HRESULT STDMETHODCALLTYPE GetSite(REFIID riid, void** ppvSite) noexcept override { return E_NOTIMPL; }

    static wil::unique_event_nothrow GetReadyEvent();
    static DWORD WINAPI Install(void* parameter);
};

// Устанавливает TAP в текущий процесс (вызывается потоком из DllMain).
HRESULT InstallTAP();

} // namespace KikiTb