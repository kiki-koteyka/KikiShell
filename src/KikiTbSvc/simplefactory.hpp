#pragma once
#include <unknwn.h>
#include <winrt/base.h>

namespace KikiTb {

template<class T>
struct SimpleFactory : winrt::implements<SimpleFactory<T>, IClassFactory> {
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID riid, void** target) override {
        if (!target) return E_POINTER;
        *target = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto instance = winrt::make<T>();
        return instance.as(riid, target);
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL) noexcept override { return S_OK; }
};

} // namespace KikiTb