// Fil de travail d'une instance verrouillée (section 5.3) : lecture initiale du volume,
// rappel IAudioEndpointVolumeCallback de repli, gain de secours, cache de processus et
// fichier d'état (section 6.6). Seul endroit de la DLL qui appelle MMDevAPI.
#pragma once

#include <windows.h>
#include <mmdeviceapi.h>
#include <cstdint>

namespace ov {

class VolumeShared;

struct WorkerParams
{
    VolumeShared* shared = nullptr;     // référence ajoutée par StartVolumeWorker
    IMMDevice* endpoint = nullptr;      // peut être nul (résolu par l'ID si connu)
    const wchar_t* endpointId = L"";    // "{0.0.0.00000000}.{guid}" ou vide
    const wchar_t* endpointGuid = L"";  // "{guid}" en minuscules ou vide (pas de fichier d'état)
    uint32_t initStruct = 0;
    uint32_t instanceId = 0;            // numéro d'instance dans le journal de diagnostic
    FILETIME loadedUtc = {};            // premier LockForProcess de l'instance
    ULONGLONG lockTick = 0;             // GetTickCount64 au premier LockForProcess
};

// Démarre le fil. Il garde sa propre référence sur le module, sur l'état partagé et sur
// la sortie, et s'arrête quand shared->stopEvent est signalé. *thread reçoit le handle
// (à fermer par l'appelant).
HRESULT StartVolumeWorker(const WorkerParams& params, HANDLE* thread);

} // namespace ov
