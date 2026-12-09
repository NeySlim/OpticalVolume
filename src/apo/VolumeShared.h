// État partagé entre l'objet APO, son fil de travail et le rappel de volume (section 5.5),
// délais effectifs (section 12.2) et cache de gain par sortie (section 5.3).
#pragma once

#include <windows.h>
#include <atomic>
#include <cstdint>

#include "OpticalVolumeShared.h"

namespace ov {

// Origine de la dernière valeur de volume publiée (clé volumeSource du fichier d'état).
enum class VolumeSource : uint32_t
{
    None = 0,
    Notification2 = 1,
    Notification1 = 2,
    InitialRead = 3,
    Callback = 4,
    Fallback = 5,
};

const char* VolumeSourceName(VolumeSource source);

// Délais réellement appliqués : ceux de OpticalVolumeShared.h, divisés par 10 si
// OPTICALVOLUME_FAST_TIMERS=1 au chargement de la DLL (banc de test uniquement).
struct Timings
{
    DWORD initialWaitMs;
    DWORD callbackFallbackMs;
    DWORD fallbackGainDelayMs;
    DWORD statusMinIntervalMs;
    DWORD cacheMaxAgeMs;
};

void InitTimingsFromEnvironment(); // appelée une fois depuis DllMain
const Timings& GetTimings();

// Compteurs du module, consultés par DllCanUnloadNow.
extern std::atomic<long> g_objectCount; // objets COM vivants (APO, fabriques, rappels, types de média)
extern std::atomic<long> g_lockCount;   // IClassFactory::LockServer
extern std::atomic<long> g_workerCount; // fils de travail vivants

// Journal hors temps réel : OutputDebugStringW("[OpticalVolume] <contexte> : 0x........").
void LogError(const wchar_t* context, HRESULT hr);

static_assert(std::atomic<float>::is_always_lock_free, "std::atomic<float> doit être sans verrou");
static_assert(std::atomic<uint32_t>::is_always_lock_free, "std::atomic<uint32_t> doit être sans verrou");

// Objet compté par références. Toutes les écritures sont atomiques et sans attente :
// il peut être modifié depuis le fil de notification, le fil de travail et le rappel,
// et lu depuis APOProcess (memory_order_relaxed).
class VolumeShared
{
public:
    // Création sans exception ; nullptr si mémoire ou événements indisponibles.
    static VolumeShared* Create();

    void AddRef();
    void Release();

    // Publication d'une valeur réelle (dB connus) : gain calculé par ComputeTargetGain.
    void Publish(bool muted, float scalar, float masterDb, float maxDb, VolumeSource source);
    // Publication immédiate du silence (sourdine ou curseur à 0 %) sans connaître les dB.
    void PublishZero(bool muted, float scalar, VolumeSource source);
    // Gain de secours (-30 dB), seulement si aucune valeur n'a jamais été obtenue. Si
    // l'instance a été amorcée par le cache, le plus faible des deux gains est retenu.
    // Appelée par le fil de travail et par le temporisateur de repli (idempotente).
    void PublishFallbackIfNothing();
    // Gain de départ repris du cache de processus (ne compte pas comme valeur reçue).
    void SeedFromCache(float gain);

    // Demande au fil de travail de relire les dB via IAudioEndpointVolume.
    void RequestRead(VolumeSource source);
    VolumeSource TakeReadRequest();

    void NoteError(HRESULT hr);
    void Wake();

    // Gain cible linéaire 0..1, lu par APOProcess.
    std::atomic<float> targetGain{ 0.0f };
    // 0 = aucune valeur, 1 = valeur réelle, 2 = gain de secours.
    std::atomic<uint32_t> known{ 0 };
    std::atomic<uint32_t> seededFromCache{ 0 };

    // Diagnostic (cohérence entre champs non requise).
    std::atomic<float> masterDb;
    std::atomic<float> maxDb;
    std::atomic<float> scalar;
    std::atomic<uint32_t> muted{ 0 };
    std::atomic<uint32_t> source{ static_cast<uint32_t>(VolumeSource::None) };
    std::atomic<uint32_t> notificationsReceived{ 0 };
    std::atomic<uint32_t> callbackRegistered{ 0 };
    std::atomic<int32_t> lastError{ 0 };
    std::atomic<uint32_t> sampleRate{ 0 };
    std::atomic<uint32_t> channels{ 0 };
    std::atomic<uint32_t> locked{ 0 };

    HANDLE wakeEvent = nullptr; // auto-réinitialisé
    HANDLE stopEvent = nullptr; // réinitialisation manuelle

private:
    VolumeShared();
    ~VolumeShared();
    VolumeShared(const VolumeShared&) = delete;
    VolumeShared& operator=(const VolumeShared&) = delete;

    void StoreRealGain(float gain);

    std::atomic<long> m_ref{ 1 };
    std::atomic<float> m_lastRealGain{ 0.0f };
    std::atomic<float> m_seedGain{ 0.0f };
    std::atomic<uint32_t> m_pendingRead{ static_cast<uint32_t>(VolumeSource::None) };
};

// Cache de processus : dernier gain publié par ID de sortie (16 entrées, SRWLOCK), horodaté
// à chaque écriture. Une entrée plus vieille que maxAgeMs est ignorée : sans instance vivante,
// personne ne la tient à jour. Jamais utilisé depuis APOProcess.
bool GainCacheLookup(const wchar_t* endpointId, float* gain, DWORD maxAgeMs);
void GainCacheStore(const wchar_t* endpointId, float gain);

} // namespace ov
