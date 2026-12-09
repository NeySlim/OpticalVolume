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
    DWORD ceilingRetryMs;
};

void InitTimingsFromEnvironment(); // appelée une fois depuis DllMain
const Timings& GetTimings();

// Compteurs du module, consultés par DllCanUnloadNow.
extern std::atomic<long> g_objectCount; // objets COM vivants (APO, fabriques, rappels, types de média)
extern std::atomic<long> g_lockCount;   // IClassFactory::LockServer
extern std::atomic<long> g_workerCount; // fils de travail vivants

// Journal hors temps réel : OutputDebugStringW("[OpticalVolume] <contexte> : 0x........"),
// et la même ligne dans le journal de diagnostic (Trace.h).
void LogError(const wchar_t* context, HRESULT hr);

// Dossier du fichier d'état et du fichier de trace : OPTICALVOLUME_STATUS_DIR si définie,
// sinon %ProgramData%\OpticalVolume\Etat. Sans séparateur final. false si trop long.
bool GetStatusDirectory(wchar_t* dir, size_t chars);

// Raisons pour lesquelles APOProcess n'a rien traité (diagnostic, premier cas retenu).
enum ProcessIgnoredReason : uint32_t
{
    kIgnoredNone = 0,
    kIgnoredNotLocked = 1,
    kIgnoredConnectionCount = 2,
    kIgnoredNullConnection = 3,
    kIgnoredNullBuffer = 4,
};
const wchar_t* ProcessIgnoredReasonName(uint32_t reason);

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
    // Plafond de la sortie (DESIGN-V2 § 11.1) en dixièmes de dB d'atténuation, déjà validé
    // (0 à kCeilingMaxTenthsDb ; toute autre valeur est ramenée à 0). Republie aussitôt le
    // gain cible. Appelée hors temps réel : par le premier LockForProcess, avant le démarrage
    // du fil de travail, puis par le fil de travail.
    void SetCeiling(uint32_t tenthsDb);

    // Demande au fil de travail de relire les dB via IAudioEndpointVolume.
    void RequestRead(VolumeSource source);
    VolumeSource TakeReadRequest();

    void NoteError(HRESULT hr);
    void Wake();

    // Gain cible linéaire 0..1, lu par APOProcess. Plafond compris (§ 11.1) : seul ce champ
    // est lu par le temps réel, qui suit la cible avec la rampe habituelle.
    std::atomic<float> targetGain{ 0.0f };
    // Plafond : gain linéaire 10^(-X/20) multiplié au moment de publier, et sa valeur en
    // dixièmes de dB (fichier d'état). 1.0 / 0 avant le premier LockForProcess.
    std::atomic<float> ceilingGain{ 1.0f };
    std::atomic<uint32_t> ceilingTenthsDb{ 0 };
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

    // Diagnostic d'APOProcess : seules écritures faites depuis le temps réel (atomiques,
    // relaxed, sans attente). Consignées hors temps réel par le fil de travail,
    // UnlockForProcess et le destructeur.
    std::atomic<uint32_t> processCalls{ 0 };        // appels qui ont traité un tampon
    std::atomic<uint32_t> processSilentCalls{ 0 };  // dont tampons BUFFER_SILENT
    std::atomic<uint32_t> processIgnored{ 0 };      // appels sans effet (voir ProcessIgnoredReason)
    std::atomic<uint32_t> processIgnoredReason{ kIgnoredNone }; // raison du premier appel ignoré
    std::atomic<uint32_t> firstBufferFlags{ 0 };    // drapeaux du premier tampon traité
    std::atomic<uint32_t> firstBufferFrames{ 0 };   // u32ValidFrameCount du premier tampon traité

    // Nombre de notifications et de rappels déjà consignés dans le journal (bornés).
    std::atomic<uint32_t> tracedNotifications{ 0 };
    std::atomic<uint32_t> tracedCallbacks{ 0 };

    HANDLE wakeEvent = nullptr; // auto-réinitialisé
    HANDLE stopEvent = nullptr; // réinitialisation manuelle

private:
    VolumeShared();
    ~VolumeShared();
    VolumeShared(const VolumeShared&) = delete;
    VolumeShared& operator=(const VolumeShared&) = delete;

    void StoreRealGain(float gain);
    // Recalcule targetGain à partir de known, du dernier gain réel (ou du secours) et du
    // plafond, puis vérifie que rien n'a changé entre-temps (sinon recommence, nombre
    // d'essais borné). Sans verrou : appelable depuis le fil de notification.
    void RefreshTarget();

    std::atomic<long> m_ref{ 1 };
    std::atomic<float> m_lastRealGain{ 0.0f };   // gain réel sans plafond
    std::atomic<float> m_fallbackLimit{ 1.0f };  // borne du secours (gain amorcé par le cache)
    std::atomic<float> m_seedGain{ 0.0f };
    std::atomic<uint32_t> m_pendingRead{ static_cast<uint32_t>(VolumeSource::None) };
};

// Cache de processus : dernier gain publié par ID de sortie (16 entrées, SRWLOCK), horodaté
// à chaque écriture. Une entrée plus vieille que maxAgeMs est ignorée : sans instance vivante,
// personne ne la tient à jour. Jamais utilisé depuis APOProcess.
bool GainCacheLookup(const wchar_t* endpointId, float* gain, DWORD maxAgeMs);
void GainCacheStore(const wchar_t* endpointId, float gain);

} // namespace ov
