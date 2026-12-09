// Points d'entrée de la DLL (section 12.3) : DllMain, DllGetClassObject, DllCanUnloadNow.
// Pas de DllRegisterServer : l'enregistrement est fait par l'appli (section 8.2).

#include <windows.h>
#include <new>

#include "ClassFactory.h"
#include "OpticalVolumeShared.h"
#include "VolumeShared.h"

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    UNREFERENCED_PARAMETER(instance);
    UNREFERENCED_PARAMETER(reserved);
    // Pas de DisableThreadLibraryCalls : la CRT statique a besoin des notifications de fil.
    if (reason == DLL_PROCESS_ATTACH)
    {
        ov::InitTimingsFromEnvironment();
    }
    return TRUE;
}

_Check_return_ STDAPI DllGetClassObject(_In_ REFCLSID rclsid, _In_ REFIID riid, _Outptr_ LPVOID FAR* ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (rclsid != CLSID_OpticalVolumeApo) return CLASS_E_CLASSNOTAVAILABLE;

    ov::ClassFactory* factory = new (std::nothrow) ov::ClassFactory();
    if (!factory) return E_OUTOFMEMORY;
    const HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}

// S_OK seulement si aucun objet, aucun verrou de fabrique et aucun fil de travail vivant.
__control_entrypoint(DllExport) STDAPI DllCanUnloadNow()
{
    return (ov::g_objectCount.load() == 0 && ov::g_lockCount.load() == 0 && ov::g_workerCount.load() == 0)
               ? S_OK
               : S_FALSE;
}
