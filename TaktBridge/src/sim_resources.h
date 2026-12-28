// sim_resources.h - the texts of the closed dialog list read from the string resources of a Mosaic.exe
// image: in the Bridge from the running process, in the unit tests from the file loaded as data. windows.h first.
#pragma once
#include "sim_logic.h"

namespace sim {

// Exact language only: FindResourceExW with a specific language id.
inline bool ReadStringResource(HMODULE module, unsigned id, unsigned short langId, std::wstring& out) {
    HRSRC res = FindResourceExW(module, MAKEINTRESOURCEW(6) /* RT_STRING */, MAKEINTRESOURCEW(id / 16 + 1), langId);
    HGLOBAL mem = res ? LoadResource(module, res) : nullptr;
    const void* data = mem ? LockResource(mem) : nullptr;
    return data && StringFromBlock((const unsigned char*)data, SizeofResource(module, res), id, out);
}

inline std::vector<DialogTexts> LoadDialogTexts(HMODULE module, const Language* languages, size_t count) {
    return LoadDialogTexts(languages, count, [module](unsigned id, unsigned short langId, std::wstring& out) {
        return ReadStringResource(module, id, langId, out);
    });
}

inline std::vector<DialogTexts> LoadDialogTexts(HMODULE module) {
    return LoadDialogTexts(module, kSupportedLanguages, sizeof(kSupportedLanguages) / sizeof(kSupportedLanguages[0]));
}

// D3 and D4: the module is IECMan.dll (loaded in Mosaic, or loaded as a data file by the unit tests).
inline std::vector<OnlineTexts> LoadOnlineTexts(HMODULE module) {
    return LoadOnlineTexts(kSupportedLanguages, sizeof(kSupportedLanguages) / sizeof(kSupportedLanguages[0]),
                           [module](unsigned id, unsigned short langId, std::wstring& out) {
                               return ReadStringResource(module, id, langId, out);
                           });
}

// The compile window "Překlad": the module is Mosaic.exe.
inline std::vector<CompilerTexts> LoadCompilerTexts(HMODULE module) {
    return LoadCompilerTexts(kSupportedLanguages, sizeof(kSupportedLanguages) / sizeof(kSupportedLanguages[0]),
                             [module](unsigned id, unsigned short langId, std::wstring& out) {
                                 return ReadStringResource(module, id, langId, out);
                             });
}

}  // namespace sim
