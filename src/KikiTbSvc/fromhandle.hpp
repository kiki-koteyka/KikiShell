#pragma once
#include <xamlOM.h>
#include <wrl/client.h>
#include <winrt/base.h>

namespace KikiTb {

// Handle → winrt-объект через IXamlDiagnostics (QI по guid_of, как принято в C++/WinRT).
    template <typename T>
    T FromHandle(IXamlDiagnostics* diagnostics, InstanceHandle handle) {
        Microsoft::WRL::ComPtr<IInspectable> inspectable;
        winrt::check_hresult(diagnostics->GetIInspectableFromHandle(handle, &inspectable));
        T value = nullptr;
        winrt::check_hresult(inspectable->QueryInterface(winrt::guid_of<T>(), winrt::put_abi(value)));
        return value;
    }

// winrt-объект → handle.
    inline InstanceHandle ToHandle(IXamlDiagnostics* diagnostics, ::IInspectable* inspectable) {
        InstanceHandle handle = 0;
        winrt::check_hresult(diagnostics->GetHandleFromIInspectable(inspectable, &handle));
        return handle;
    }
}
