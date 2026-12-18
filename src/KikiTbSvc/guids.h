#pragma once
#include <guiddef.h>
#include <cstdint>

// Константы KikiTB. GUID'ы и имена сгенерированы для этого проекта (guids.json),
// не взяты из TranslucentTB. Кредит «вдохновлено TranslucentTB» — THIRD_PARTY_NOTICES.md.
namespace KikiTb {
    // CLSID TAP-site: XAML Diagnostics создаёт компонент по нему через DllGetClassObject.
    inline constexpr GUID TapSiteId =
        { 0xa2c00bd6, 0x6f6e, 0x42bb, { 0xa2, 0xa7, 0x58, 0xfe, 0xf3, 0x0c, 0xd2, 0x61 } };

    // Маркер payload в explorer: DLL работает только если инжектор его положил.
    inline constexpr GUID PayloadId =
        { 0x7c3e5a1f, 0x2b8d, 0x4f6a, { 0x9c, 0x1e, 0x5d, 0x8a, 0x3f, 0x6b, 0x2e, 0x91 } };

    inline constexpr wchar_t ReadyEvent[] = L"KIKITBAP_READY_EF3CE536_2";
    inline constexpr wchar_t SharedName[] = L"Local\\KikiTbShared2";
    inline constexpr wchar_t CmdEvent[] = L"Local\\KikiTbCmd2";
    inline constexpr wchar_t DoneEvent[] = L"Local\\KikiTbDone2";
    inline constexpr wchar_t ConnectionPrefix[] = L"VisualDiagConnection";

    // Команды shared-memory канала.
    inline constexpr uint32_t CommandMagic = 0x4B544232; // 'KTB2'
    inline constexpr uint32_t CmdApply = 1;
    inline constexpr uint32_t CmdRestore = 2;
    inline constexpr uint32_t CmdBorder = 3;
    inline constexpr uint32_t CmdStats = 4;
    // Канал данных статов: приложение пишет проценты, поток в explorer читает сам.
    inline constexpr wchar_t StatsName[] = L"Local\\KikiTbStats2";

#pragma pack(push, 8)
    struct SharedCommand {
        uint32_t magic;
        uint32_t command;   // CmdApply | CmdRestore
        int32_t brush;      // 0 = solid, 1 = acrylic
        int32_t color;      // ABGR
        uint32_t clientPid;
        int32_t result;     // HRESULT
        int32_t blurRadiusX10;  // blur radius * 10 (e.g., 9.0 -> 90)
        uint32_t requestId; // echo: клиент принимает Done только при совпадении (K-01)
    };
#pragma pack(pop)
}
