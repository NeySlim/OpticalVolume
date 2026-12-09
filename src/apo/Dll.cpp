// Points d'entrée de la DLL (section 12.3) : DllMain, DllGetClassObject, DllCanUnloadNow.
// Pas de DllRegisterServer : l'enregistrement est fait par l'appli (section 8.2).

#include <windows.h>
#include <new>

#include "ClassFactory.h"
#include "OpticalVolumeShared.h"
#include "Trace.h"
#include "VolumeShared.h"

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    // Pas de DisableThreadLibraryCalls : la CRT statique a besoin des notifications de fil.
    if (reason == DLL_PROCESS_ATTACH)
    {
        ov::InitTimingsFromEnvironment();
        // Variables d'environnement seulement : le journal s'ouvre au premier appel COM.
        ov::trace::InitFromEnvironment(instance);
    }
    else if (reason == DLL_PROCESS_DETACH)
    {
        // reserved non nul : le processus se termine, on ne touche à rien.
        ov::trace::ShutdownFromDllMain(reserved != nullptr);
    }
    return TRUE;
}

_Check_return_ STDAPI DllGetClassObject(_In_ REFCLSID rclsid, _In_ REFIID riid, _Outptr_ LPVOID FAR* ppv)
{
    HRESULT hr = S_OK;
    if (!ppv)
    {
        hr = E_POINTER;
    }
    else
    {
        *ppv = nullptr;
        if (rclsid != CLSID_OpticalVolumeApo)
        {
            hr = CLASS_E_CLASSNOTAVAILABLE;
        }
        else
        {
            ov::ClassFactory* factory = new (std::nothrow) ov::ClassFactory();
            if (!factory)
            {
                hr = E_OUTOFMEMORY;
            }
            else
            {
                hr = factory->QueryInterface(riid, ppv);
                factory->Release();
            }
        }
    }

    if (ov::trace::Enabled())
    {
        wchar_t clsid[40] = {};
        ov::trace::FormatGuid(rclsid, clsid, ARRAYSIZE(clsid));
        wchar_t iid[64] = {};
        ov::trace::DescribeIid(riid, iid, ARRAYSIZE(iid));
        ov::trace::LineHr(hr, L"DllGetClassObject(CLSID %s, IID %s)", clsid, iid);
    }
    return hr;
}

// S_OK seulement si aucun objet, aucun verrou de fabrique et aucun fil de travail vivant.
__control_entrypoint(DllExport) STDAPI DllCanUnloadNow()
{
    const long objects = ov::g_objectCount.load();
    const long locks = ov::g_lockCount.load();
    const long workers = ov::g_workerCount.load();
    const HRESULT hr = (objects == 0 && locks == 0 && workers == 0) ? S_OK : S_FALSE;
    ov::trace::LineHr(hr, L"DllCanUnloadNow (objets %ld, verrous %ld, fils %ld)", objects, locks, workers);
    return hr;
}
