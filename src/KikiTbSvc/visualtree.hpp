#pragma once
#include <xamlOM.h>
#include <wrl/implements.h>
#include <wrl/client.h>
#include <unordered_set>

namespace KikiTb {

// Следит за visual tree панели: DesktopWindowXamlSource, TaskbarFrame,
// Rectangle BackgroundFill/BackgroundStroke. Callback приходит на UI-поток.
    class VisualTreeWatcher final :
        public Microsoft::WRL::RuntimeClass<
        Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
        IVisualTreeServiceCallback2> {
    public:
        VisualTreeWatcher(Microsoft::WRL::ComPtr<IXamlDiagnostics> diagnostics, HANDLE readyEvent);

        HRESULT STDMETHODCALLTYPE OnVisualTreeChange(
            ParentChildRelation relation, VisualElement element, VisualMutationType mutation) override;
        HRESULT STDMETHODCALLTYPE OnElementStateChanged(
            InstanceHandle, VisualElementState, LPCWSTR) override { return S_OK; }

    private:
        // Поднимается от элемента вверх, ища предка с именем name.
        bool FindAncestor(InstanceHandle start, const wchar_t* name, InstanceHandle* found);

        Microsoft::WRL::ComPtr<IXamlDiagnostics> m_diagnostics;
        HANDLE m_ready;
        std::unordered_set<InstanceHandle> m_sources; // sources без привязки к панели
    };
}
