#include "VolumeWorker.h"

#include <endpointvolume.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <new>

#include "ProductKey.h"
#include "Trace.h"
#include "VolumeShared.h"

namespace ov {

namespace {

constexpr size_t kIdChars = 128;
constexpr size_t kGuidChars = 40;
constexpr size_t kBodyChars = 2048;              // modulePath peut atteindre 3 × MAX_PATH octets
constexpr size_t kModulePathBytes = MAX_PATH * 3 + 1;
constexpr size_t kKeyPathChars = 600;

// Journal de diagnostic : nombre d'événements consignés au plus, et points de bilan du
// traitement après le verrouillage (délais réels, non divisés par OPTICALVOLUME_FAST_TIMERS).
constexpr uint32_t kMaxTracedCallbacks = 5;
constexpr uint32_t kMaxTracedReads = 12;
constexpr ULONGLONG kTraceCheckpoint1Ms = 2000;
constexpr ULONGLONG kTraceCheckpoint2Ms = 15000;

// ---------------------------------------------------------------------------
// Rappel de repli IAudioEndpointVolumeCallback (section 5.3, étape 3).
// OnNotify ne rappelle jamais IAudioEndpointVolume : il publie le silence si besoin et
// réveille le fil de travail, qui relit les dB.

class VolumeCallback final : public IAudioEndpointVolumeCallback
{
public:
    explicit VolumeCallback(VolumeShared* shared) : m_shared(shared)
    {
        m_shared->AddRef();
        g_objectCount.fetch_add(1);
    }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioEndpointVolumeCallback))
        {
            *ppv = static_cast<IAudioEndpointVolumeCallback*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    STDMETHODIMP_(ULONG) AddRef() override
    {
        return m_ref.fetch_add(1) + 1;
    }

    STDMETHODIMP_(ULONG) Release() override
    {
        const ULONG count = m_ref.fetch_sub(1) - 1;
        if (count == 0) delete this;
        return count;
    }

    STDMETHODIMP OnNotify(PAUDIO_VOLUME_NOTIFICATION_DATA data) override
    {
        bool muted = false;
        float scalar = 1.0f;
        const bool readable = ReadNotification(data, &muted, &scalar);
        // Premiers rappels consignés seulement (journal borné ; fil non temps réel).
        if (trace::Enabled() && m_shared->tracedCallbacks.fetch_add(1) < kMaxTracedCallbacks)
        {
            if (readable)
                trace::Line(L"rappel OnNotify : sourdine %d, scalaire %.4f", muted ? 1 : 0, static_cast<double>(scalar));
            else
                trace::Line(L"rappel OnNotify : données illisibles");
        }
        if (!readable) return S_OK;
        if (muted || !(scalar >= kScalarZero))
        {
            m_shared->PublishZero(muted, scalar, VolumeSource::Callback);
        }
        m_shared->RequestRead(VolumeSource::Callback);
        return S_OK;
    }

private:
    ~VolumeCallback()
    {
        m_shared->Release();
        g_objectCount.fetch_sub(1);
    }

    // Lecture protégée des données fournies par Windows : une donnée invalide ne doit
    // jamais faire tomber audiodg.
    static bool ReadNotification(PAUDIO_VOLUME_NOTIFICATION_DATA data, bool* muted, float* scalar)
    {
        if (!data) return false;
        __try
        {
            *muted = data->bMuted != FALSE;
            *scalar = data->fMasterVolume;
            return true;
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            return false;
        }
    }

    std::atomic<ULONG> m_ref{ 1 };
    VolumeShared* m_shared;
};

// ---------------------------------------------------------------------------
// Contexte du fil

struct WorkerContext
{
    VolumeShared* shared = nullptr;
    IMMDevice* endpoint = nullptr;
    wchar_t endpointId[kIdChars] = {};
    wchar_t endpointGuid[kGuidChars] = {};
    uint32_t initStruct = 0;
    uint32_t instanceId = 0;
    FILETIME loadedUtc = {};
    ULONGLONG lockTick = 0;
    HMODULE module = nullptr;
};

void FormatUtc(const FILETIME& time, char* text, size_t size)
{
    SYSTEMTIME st = {};
    if (!FileTimeToSystemTime(&time, &st))
    {
        strcpy_s(text, size, "1601-01-01T00:00:00Z");
        return;
    }
    // _snprintf_s + _TRUNCATE partout : sprintf_s termine le processus si le tampon est trop petit.
    if (_snprintf_s(text, size, _TRUNCATE, "%04u-%02u-%02uT%02u:%02u:%02uZ", st.wYear, st.wMonth, st.wDay,
                    st.wHour, st.wMinute, st.wSecond) < 0)
    {
        strcpy_s(text, size, "1601-01-01T00:00:00Z");
    }
}

// Au-delà de cette amplitude, une valeur en dB ou un scalaire n'a plus de sens : écrite
// comme infinie, ce qui borne aussi la longueur du texte.
constexpr float kFormatMaxMagnitude = 1e6f;

void FormatFloat(float value, int decimals, char* text, size_t size)
{
    if (std::isnan(value))
    {
        strcpy_s(text, size, "nan");
        return;
    }
    if (std::isinf(value) || value >= kFormatMaxMagnitude || value <= -kFormatMaxMagnitude)
    {
        strcpy_s(text, size, value < 0.0f ? "-inf" : "inf");
        return;
    }
    if (value == 0.0f) value = 0.0f; // évite "-0.0"
    if (_snprintf_s(text, size, _TRUNCATE, "%.*f", decimals, static_cast<double>(value)) < 0)
    {
        strcpy_s(text, size, "nan");
    }
}

// Copie ASCII d'une chaîne large (les ID de sortie sont en ASCII ; le reste devient '?').
void ToAscii(const wchar_t* source, char* text, size_t size)
{
    size_t i = 0;
    for (; source[i] != L'\0' && i + 1 < size; ++i)
    {
        const wchar_t c = source[i];
        text[i] = (c >= 0x20 && c < 0x7f) ? static_cast<char>(c) : '?';
    }
    text[i] = '\0';
}

// ---------------------------------------------------------------------------
// Fil de travail

class Worker
{
public:
    explicit Worker(WorkerContext& ctx) : m_ctx(ctx), m_shared(*ctx.shared)
    {
        InitStatusPaths();
        InitModulePath();
        // Événement de RegNotifyChangeKeyValue (auto-réinitialisé). Sans lui, le plafond
        // est relu à chaque nouvel essai au lieu d'être surveillé.
        m_ceilingEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!m_ceilingEvent) LogError(L"CreateEventW (plafond)", HRESULT_FROM_WIN32(GetLastError()));
    }

    ~Worker()
    {
        CloseCeiling();
    }

    Worker(const Worker&) = delete;
    Worker& operator=(const Worker&) = delete;

    void Run()
    {
        const Timings& timings = GetTimings();
        const ULONGLONG t0 = m_ctx.lockTick;
        // Plafond déjà lu par LockForProcess avant le démarrage du fil ; ici la clé est ouverte
        // et surveillée, et un changement survenu entre-temps est appliqué.
        RefreshCeiling(GetTickCount64());

        const HANDLE handles[3] = { m_shared.stopEvent, m_shared.wakeEvent, m_ceilingEvent };
        const DWORD handleCount = m_ceilingEvent ? 3 : 2;

        // Instance amorcée par le cache : le gain de départ n'est pas confirmé, lecture
        // immédiate au lieu d'attendre une notification.
        const ULONGLONG initialAt = t0 + (m_shared.seededFromCache.load() != 0 ? 0 : timings.initialWaitMs);
        const ULONGLONG callbackAt = t0 + timings.callbackFallbackMs;
        const ULONGLONG fallbackAt = t0 + timings.fallbackGainDelayMs;

        bool initialDone = false;
        bool callbackDone = false;
        bool fallbackDone = false;

        // Bilans du traitement pour le journal (seulement s'il est actif).
        const bool tracing = trace::Enabled();
        const ULONGLONG checkpoint1At = t0 + kTraceCheckpoint1Ms;
        const ULONGLONG checkpoint2At = t0 + kTraceCheckpoint2Ms;
        bool checkpoint1Done = !tracing;
        bool checkpoint2Done = !tracing;

        if (tracing)
        {
            trace::Line(L"#%u fil de travail démarré : sortie %s (IMMDevice %s), fichier d'état %s, amorcé par le cache %d",
                        m_ctx.instanceId, m_ctx.endpointId[0] ? m_ctx.endpointId : L"(inconnue)",
                        m_ctx.endpoint ? L"fourni" : L"à obtenir par l'ID",
                        m_statusEnabled ? m_statusPath : L"(désactivé : GUID de sortie inconnu)",
                        m_shared.seededFromCache.load() != 0 ? 1 : 0);
        }

        bool ceilingSignaled = false;
        for (;;)
        {
            const ULONGLONG now = GetTickCount64();

            // Plafond : changement signalé par le registre, ou nouvel essai d'ouverture.
            if (ceilingSignaled || (m_ceilingRetryAt != 0 && now >= m_ceilingRetryAt))
            {
                ceilingSignaled = false;
                RefreshCeiling(now);
            }

            // 1-2. Pas de notification dans le délai initial : lecture directe.
            if (!initialDone && now >= initialAt)
            {
                initialDone = true;
                if (m_shared.known.load() != 1) ReadAndPublish(VolumeSource::InitialRead);
            }
            // 3. Toujours aucune notification : rappel de repli, puis relecture, car un
            // changement survenu avant l'enregistrement ne serait jamais signalé. Sans
            // rappel, la lecture initiale est retentée si aucune valeur réelle n'est connue.
            if (!callbackDone && now >= callbackAt)
            {
                callbackDone = true;
                const uint32_t notifications = m_shared.notificationsReceived.load();
                const bool registered = notifications == 0 && RegisterCallback();
                trace::Line(L"#%u fil : échéance du rappel de repli, %u notification(s) reçue(s), rappel %s",
                            m_ctx.instanceId, notifications,
                            registered ? L"enregistré" : (notifications ? L"inutile" : L"non enregistré"));
                if (registered) ReadAndPublish(VolumeSource::Callback);
                else if (m_shared.known.load() != 1) ReadAndPublish(VolumeSource::InitialRead);
            }
            // 4. Aucune valeur réelle : dernier essai de lecture, puis gain de secours (aussi
            // publié par le temporisateur de l'APO si ce fil est bloqué dans un appel).
            if (!fallbackDone && now >= fallbackAt)
            {
                fallbackDone = true;
                if (m_shared.known.load() != 1) ReadAndPublish(VolumeSource::InitialRead);
                m_shared.PublishFallbackIfNothing();
            }
            // Relecture demandée par une notification VOLUME (v1) ou par le rappel.
            const VolumeSource request = m_shared.TakeReadRequest();
            if (request != VolumeSource::None) ReadAndPublish(request);

            UpdateCache();
            const bool statusPending = UpdateStatusFile(now, timings.statusMinIntervalMs);

            if (!checkpoint1Done && now >= checkpoint1At)
            {
                checkpoint1Done = true;
                TraceStats(L"bilan à 2 s");
            }
            if (!checkpoint2Done && now >= checkpoint2At)
            {
                checkpoint2Done = true;
                TraceStats(L"bilan à 15 s");
            }

            // Prochaine échéance.
            ULONGLONG next = ~0ull;
            if (!initialDone) next = Min(next, initialAt);
            if (!callbackDone) next = Min(next, callbackAt);
            if (!fallbackDone) next = Min(next, fallbackAt);
            if (!checkpoint1Done) next = Min(next, checkpoint1At);
            if (!checkpoint2Done) next = Min(next, checkpoint2At);
            if (statusPending) next = Min(next, m_lastWriteTick + timings.statusMinIntervalMs);
            if (m_ceilingRetryAt != 0) next = Min(next, m_ceilingRetryAt);

            DWORD timeout = INFINITE;
            if (next != ~0ull)
            {
                const ULONGLONG nowAgain = GetTickCount64();
                const ULONGLONG wait = next > nowAgain ? next - nowAgain : 0;
                timeout = static_cast<DWORD>(wait > 0x7fffffffull ? 0x7fffffffull : wait);
            }

            const DWORD result = WaitForMultipleObjects(handleCount, handles, FALSE, timeout);
            if (result == WAIT_OBJECT_0) break;          // arrêt demandé
            if (result == WAIT_OBJECT_0 + 2) ceilingSignaled = true;
            if (result == WAIT_FAILED)
            {
                m_shared.NoteError(HRESULT_FROM_WIN32(GetLastError()));
                // Ne pas tourner à vide si l'attente échoue : on vérifie l'arrêt et on sort.
                if (WaitForSingleObject(m_shared.stopEvent, 100) != WAIT_TIMEOUT) break;
            }
        }

        // Arrêt (destruction de l'instance) : plus rien ne traite le son. Le fichier d'état
        // reçoit une dernière écriture sans intervalle minimal, pour ne pas rester à locked=1
        // ni perdre une écriture différée ; le cache reçoit un horodatage frais.
        m_shared.locked.store(0);
        if (m_ctx.endpointId[0] != L'\0' && m_shared.known.load() == 1)
        {
            GainCacheStore(m_ctx.endpointId, m_shared.targetGain.load());
        }
        UpdateStatusFile(GetTickCount64(), 0);
        TraceStats(L"arrêt du fil de travail");
    }

    // Libère tous les objets COM (avant CoUninitialize), la clé et l'événement du plafond.
    void Cleanup()
    {
        CloseCeiling();
        if (m_callback)
        {
            if (m_volume) m_volume->UnregisterControlChangeNotify(m_callback);
            m_callback->Release();
            m_callback = nullptr;
            m_shared.callbackRegistered.store(0);
        }
        if (m_volume)
        {
            m_volume->Release();
            m_volume = nullptr;
        }
        if (m_ctx.endpoint)
        {
            m_ctx.endpoint->Release();
            m_ctx.endpoint = nullptr;
        }
    }

private:
    static ULONGLONG Min(ULONGLONG a, ULONGLONG b) { return a < b ? a : b; }

    static double GainDb(float gain)
    {
        return gain > 0.0f ? 20.0 * log10(static_cast<double>(gain)) : -999.0;
    }

    void Fail(const wchar_t* context, HRESULT hr)
    {
        m_shared.NoteError(hr);
        LogError(context, hr);
    }

    // Bilan pour le journal : ce que le temps réel a vu (atomiques) et l'état du volume.
    void TraceStats(const wchar_t* when)
    {
        if (!trace::Enabled()) return;
        trace::Line(L"#%u fil, %s : APOProcess %u appel(s) traité(s) dont %u silencieux, %u ignoré(s) (1re raison : %s), "
                    L"1er tampon drapeaux %u trames %u ; gain cible %.1f dB, source %hs, notifications %u, rappel %u, "
                    L"dernière erreur 0x%08X",
                    m_ctx.instanceId, when, m_shared.processCalls.load(), m_shared.processSilentCalls.load(),
                    m_shared.processIgnored.load(), ProcessIgnoredReasonName(m_shared.processIgnoredReason.load()),
                    m_shared.firstBufferFlags.load(), m_shared.firstBufferFrames.load(),
                    GainDb(m_shared.targetGain.load()),
                    VolumeSourceName(static_cast<VolumeSource>(m_shared.source.load())),
                    m_shared.notificationsReceived.load(), m_shared.callbackRegistered.load(),
                    static_cast<unsigned int>(m_shared.lastError.load()));
    }

    // Obtient IAudioEndpointVolume sur la sortie (une fois réussi, l'objet est gardé).
    bool EnsureVolume()
    {
        if (m_volume) return true;

        if (!m_ctx.endpoint)
        {
            if (m_ctx.endpointId[0] == L'\0') return false;
            IMMDeviceEnumerator* enumerator = nullptr;
            HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                          __uuidof(IMMDeviceEnumerator), reinterpret_cast<void**>(&enumerator));
            if (FAILED(hr) || !enumerator)
            {
                Fail(L"CoCreateInstance(MMDeviceEnumerator)", FAILED(hr) ? hr : E_POINTER);
                return false;
            }
            IMMDevice* device = nullptr;
            hr = enumerator->GetDevice(m_ctx.endpointId, &device);
            enumerator->Release();
            if (FAILED(hr) || !device)
            {
                Fail(L"IMMDeviceEnumerator::GetDevice", FAILED(hr) ? hr : E_POINTER);
                return false;
            }
            m_ctx.endpoint = device;
            trace::Line(L"#%u fil : IMMDevice obtenu par IMMDeviceEnumerator::GetDevice", m_ctx.instanceId);
        }

        IAudioEndpointVolume* volume = nullptr;
        const HRESULT hr = m_ctx.endpoint->Activate(__uuidof(IAudioEndpointVolume), CLSCTX_ALL, nullptr,
                                                    reinterpret_cast<void**>(&volume));
        if (FAILED(hr) || !volume)
        {
            Fail(L"IMMDevice::Activate(IAudioEndpointVolume)", FAILED(hr) ? hr : E_POINTER);
            return false;
        }
        m_volume = volume;
        trace::LineHr(hr, L"#%u fil : IMMDevice::Activate(IAudioEndpointVolume)", m_ctx.instanceId);
        return true;
    }

    void ReadAndPublish(VolumeSource source)
    {
        // Relevé avant les appels : si une notification APO arrive pendant la lecture, sa
        // valeur est plus récente et la nôtre n'est pas publiée. Les notifications VOLUME
        // (v1) et le rappel redemandent de toute façon une lecture.
        const uint32_t notificationsBefore = m_shared.notificationsReceived.load();
        if (!EnsureVolume()) return;

        float masterDb = 0.0f;
        HRESULT hr = m_volume->GetMasterVolumeLevel(&masterDb);
        if (FAILED(hr))
        {
            Fail(L"IAudioEndpointVolume::GetMasterVolumeLevel", hr);
            return;
        }
        float scalar = 1.0f;
        hr = m_volume->GetMasterVolumeLevelScalar(&scalar);
        if (FAILED(hr))
        {
            Fail(L"IAudioEndpointVolume::GetMasterVolumeLevelScalar", hr);
            scalar = 1.0f; // inconnu : le gain dépend alors des seuls dB
        }
        BOOL muted = FALSE;
        hr = m_volume->GetMute(&muted);
        if (FAILED(hr))
        {
            Fail(L"IAudioEndpointVolume::GetMute", hr);
            muted = FALSE;
        }
        float minDb = 0.0f;
        float maxDb = 0.0f;
        float stepDb = 0.0f;
        hr = m_volume->GetVolumeRange(&minDb, &maxDb, &stepDb);
        if (FAILED(hr))
        {
            Fail(L"IAudioEndpointVolume::GetVolumeRange", hr);
            maxDb = NAN; // ComputeTargetGain prend alors 0 dB comme maximum
        }
        const bool superseded = m_shared.notificationsReceived.load() != notificationsBefore;
        if (!superseded) m_shared.Publish(muted != FALSE, scalar, masterDb, maxDb, source);
        if (trace::Enabled() && m_tracedReads < kMaxTracedReads)
        {
            ++m_tracedReads;
            // Appels réussis (un échec est consigné par Fail avec son HRESULT).
            trace::Line(L"#%u fil : lecture du volume (%hs) réussie : maître %.2f dB, scalaire %.4f, sourdine %d, "
                        L"max %.2f dB -> %s, gain cible %.1f dB",
                        m_ctx.instanceId, VolumeSourceName(source), static_cast<double>(masterDb),
                        static_cast<double>(scalar), muted ? 1 : 0, static_cast<double>(maxDb),
                        superseded ? L"non publiée (notification plus récente)" : L"publiée",
                        GainDb(m_shared.targetGain.load()));
        }
    }

    // Renvoie true si le rappel vient d'être enregistré.
    bool RegisterCallback()
    {
        if (m_callback || !EnsureVolume()) return false;
        VolumeCallback* callback = new (std::nothrow) VolumeCallback(&m_shared);
        if (!callback)
        {
            Fail(L"VolumeCallback", E_OUTOFMEMORY);
            return false;
        }
        const HRESULT hr = m_volume->RegisterControlChangeNotify(callback);
        if (FAILED(hr))
        {
            Fail(L"IAudioEndpointVolume::RegisterControlChangeNotify", hr);
            callback->Release();
            return false;
        }
        m_callback = callback;
        m_shared.callbackRegistered.store(1);
        trace::LineHr(hr, L"#%u fil : IAudioEndpointVolume::RegisterControlChangeNotify", m_ctx.instanceId);
        return true;
    }

    // Mémorise le dernier gain réel de la sortie pour les instances suivantes.
    void UpdateCache()
    {
        if (m_ctx.endpointId[0] == L'\0' || m_shared.known.load() != 1) return;
        const float gain = m_shared.targetGain.load();
        if (m_cacheValid && gain == m_cachedGain) return;
        GainCacheStore(m_ctx.endpointId, gain);
        m_cachedGain = gain;
        m_cacheValid = true;
    }

    // --- Plafond (DESIGN-V2 § 11.1) ----------------------------------------

    // Ouvre Settings\{guid} si besoin, arme la notification, lit CeilingTenthsDb et publie.
    // Clé absente ou illisible : plafond 0 et nouvel essai après ceilingRetryMs. Rien ici ne
    // peut bloquer : appels de registre locaux, notification asynchrone.
    void RefreshCeiling(ULONGLONG now)
    {
        m_ceilingRetryAt = 0;
        if (m_ctx.endpointGuid[0] == L'\0') return; // sortie inconnue : pas de clé, plafond 0

        const ULONGLONG retryAt = now + GetTimings().ceilingRetryMs;
        LONG result = ERROR_SUCCESS;
        if (!m_ceilingKey)
        {
            HKEY key = nullptr;
            result = OpenSettingsKey(m_ctx.endpointGuid, KEY_QUERY_VALUE | KEY_NOTIFY, &key, m_ceilingKeyPath,
                                     ARRAYSIZE(m_ceilingKeyPath));
            if (result != ERROR_SUCCESS)
            {
                ApplyCeiling(0, result, kCeilingKeyMissing);
                m_ceilingRetryAt = retryAt;
                return;
            }
            m_ceilingKey = key;
        }

        // Armée avant la lecture : un changement fait pendant la lecture n'est pas perdu.
        bool watching = false;
        if (m_ceilingEvent)
        {
            result = RegNotifyChangeKeyValue(m_ceilingKey, FALSE,
                                             REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                                             m_ceilingEvent, TRUE);
            watching = result == ERROR_SUCCESS;
            if (!watching && result != m_ceilingNotifyError)
            {
                m_ceilingNotifyError = result;
                trace::LineHr(HRESULT_FROM_WIN32(result), L"#%u fil : RegNotifyChangeKeyValue(%s)",
                              m_ctx.instanceId, m_ceilingKeyPath);
            }
        }

        DWORD tenths = 0;
        result = ReadStrictDword(m_ceilingKey, kCeilingValue, &tenths);
        CeilingState state = kCeilingSet;
        if (result == ERROR_SUCCESS && tenths > kCeilingMaxTenthsDb)
        {
            state = kCeilingInvalid;
            result = ERROR_INVALID_DATA;
        }
        else if (result == ERROR_FILE_NOT_FOUND)
        {
            state = kCeilingValueMissing; // valeur absente : 0, cas normal
        }
        else if (result == ERROR_INVALID_DATATYPE)
        {
            state = kCeilingInvalid;
        }
        else if (result != ERROR_SUCCESS)
        {
            // Clé supprimée ou devenue illisible : refermée, rouverte au prochain essai.
            state = kCeilingKeyMissing;
            RegCloseKey(m_ceilingKey);
            m_ceilingKey = nullptr;
            watching = false;
        }
        ApplyCeiling(state == kCeilingSet ? tenths : 0, result, state);
        if (!watching) m_ceilingRetryAt = retryAt;
    }

    enum CeilingState
    {
        kCeilingSet,          // valeur valide
        kCeilingValueMissing, // clé présente, valeur absente
        kCeilingInvalid,      // type, taille ou bornes incorrects
        kCeilingKeyMissing,   // clé absente ou illisible
    };

    // Publie le plafond (et le gain cible) s'il change ; journal à chaque changement d'état.
    void ApplyCeiling(DWORD tenths, LONG result, CeilingState state)
    {
        if (!m_ceilingApplied || tenths != m_shared.ceilingTenthsDb.load())
        {
            m_shared.SetCeiling(tenths);
        }
        const bool changed = !m_ceilingApplied || tenths != m_ceilingTraced || state != m_ceilingState ||
                             result != m_ceilingResult;
        m_ceilingApplied = true;
        m_ceilingTraced = tenths;
        m_ceilingState = state;
        m_ceilingResult = result;
        if (!changed || !trace::Enabled()) return;

        const wchar_t* path = m_ceilingKeyPath[0] ? m_ceilingKeyPath : L"(clé produit)";
        switch (state)
        {
        case kCeilingSet:
            trace::Line(L"#%u fil : plafond -%lu.%lu dB (%s dans %s), gain cible %.1f dB", m_ctx.instanceId,
                        tenths / 10, tenths % 10, kCeilingValue, path, GainDb(m_shared.targetGain.load()));
            break;
        case kCeilingValueMissing:
            trace::Line(L"#%u fil : plafond 0 dB (%s absente de %s)", m_ctx.instanceId, kCeilingValue, path);
            break;
        case kCeilingInvalid:
            trace::Line(L"#%u fil : plafond 0 dB : %s invalide dans %s (REG_DWORD de 0 à %lu attendu, erreur %ld)",
                        m_ctx.instanceId, kCeilingValue, path, kCeilingMaxTenthsDb, result);
            break;
        default:
            trace::Line(L"#%u fil : plafond 0 dB : %s inaccessible (erreur %ld), nouvel essai dans %lu ms",
                        m_ctx.instanceId, path, result, GetTimings().ceilingRetryMs);
            break;
        }
    }

    // Ferme la clé (ce qui annule la notification en attente) puis l'événement. Idempotente.
    void CloseCeiling()
    {
        if (m_ceilingKey)
        {
            RegCloseKey(m_ceilingKey);
            m_ceilingKey = nullptr;
        }
        if (m_ceilingEvent)
        {
            CloseHandle(m_ceilingEvent);
            m_ceilingEvent = nullptr;
        }
    }

    // --- Fichier d'état ---------------------------------------------------

    // Chemin de la DLL chargée (GetModuleFileNameW, hors DllMain), en UTF-8 pour le fichier
    // d'état : identique, pour un chemin ASCII, à la valeur ModulePath du registre.
    void InitModulePath()
    {
        strcpy_s(m_modulePath, "?");
        wchar_t path[MAX_PATH] = {};
        const DWORD len = m_ctx.module ? GetModuleFileNameW(m_ctx.module, path, MAX_PATH) : 0;
        if (len == 0 || len >= MAX_PATH) return;
        const int bytes = WideCharToMultiByte(CP_UTF8, 0, path, -1, m_modulePath, static_cast<int>(sizeof(m_modulePath)),
                                              nullptr, nullptr);
        if (bytes <= 0) strcpy_s(m_modulePath, "?");
    }

    void InitStatusPaths()
    {
        if (m_ctx.endpointGuid[0] == L'\0') return;

        // Un chemin trop long désactive le fichier au lieu de terminer le processus.
        wchar_t dir[MAX_PATH] = {};
        if (!GetStatusDirectory(dir, MAX_PATH)) return;

        if (_snwprintf_s(m_statusPath, _TRUNCATE, L"%s\\%s.txt", dir, m_ctx.endpointGuid) < 0 ||
            _snwprintf_s(m_statusTmpPath, _TRUNCATE, L"%s\\%s.tmp", dir, m_ctx.endpointGuid) < 0)
        {
            m_statusPath[0] = L'\0';
            m_statusTmpPath[0] = L'\0';
            return;
        }
        m_statusEnabled = true;
    }

    // Clés de 6.6 sauf updatedUtc, qui est ajoutée à l'écriture.
    void BuildStatusBody(char* body, size_t size)
    {
        char loaded[32];
        FormatUtc(m_ctx.loadedUtc, loaded, sizeof(loaded));
        char endpointId[kIdChars];
        ToAscii(m_ctx.endpointId, endpointId, sizeof(endpointId));
        char masterDb[32];
        FormatFloat(m_shared.masterDb.load(), 1, masterDb, sizeof(masterDb));
        char maxDb[32];
        FormatFloat(m_shared.maxDb.load(), 1, maxDb, sizeof(maxDb));
        char scalar[32];
        FormatFloat(m_shared.scalar.load(), 4, scalar, sizeof(scalar));
        const float gain = m_shared.targetGain.load();
        char gainDb[32];
        FormatFloat(gain > 0.0f ? 20.0f * log10f(gain) : -INFINITY, 1, gainDb, sizeof(gainDb));
        // Plafond en dB, une décimale : "0.0" sans plafond, sinon "-6.0" (dixièmes exacts).
        const uint32_t tenths = m_shared.ceilingTenthsDb.load();
        char ceilingDb[32];
        _snprintf_s(ceilingDb, _TRUNCATE, "%s%u.%u", tenths ? "-" : "", tenths / 10, tenths % 10);

        const int written = _snprintf_s(body, size, _TRUNCATE,
            "format=1\r\n"
            "pid=%lu\r\n"
            "loadedUtc=%s\r\n"
            "initStruct=%u\r\n"
            "endpointId=%s\r\n"
            "volumeSource=%s\r\n"
            "notificationsReceived=%u\r\n"
            "callbackRegistered=%u\r\n"
            "masterDb=%s\r\n"
            "maxDb=%s\r\n"
            "scalar=%s\r\n"
            "muted=%u\r\n"
            "targetGainDb=%s\r\n"
            "ceilingDb=%s\r\n"
            "sampleRate=%u\r\n"
            "channels=%u\r\n"
            "locked=%u\r\n"
            "lastError=0x%08X\r\n"
            "modulePath=%s\r\n"
            "moduleVersion=%s\r\n",
            GetCurrentProcessId(), loaded, m_ctx.initStruct, endpointId,
            VolumeSourceName(static_cast<VolumeSource>(m_shared.source.load())),
            m_shared.notificationsReceived.load(), m_shared.callbackRegistered.load(),
            masterDb, maxDb, scalar, m_shared.muted.load(), gainDb, ceilingDb,
            m_shared.sampleRate.load(), m_shared.channels.load(), m_shared.locked.load(),
            static_cast<unsigned int>(m_shared.lastError.load()), m_modulePath, kVersionString);
        if (written < 0) body[0] = '\0';
    }

    // Écrit le fichier si une valeur a changé et si l'intervalle minimal est écoulé.
    // Renvoie true si une écriture reste en attente (intervalle pas encore écoulé).
    bool UpdateStatusFile(ULONGLONG now, DWORD minIntervalMs)
    {
        if (!m_statusEnabled) return false;

        char body[kBodyChars];
        BuildStatusBody(body, sizeof(body));
        if (m_hasWritten && strcmp(body, m_lastBody) == 0) return false;
        if (m_hasWritten && now - m_lastWriteTick < minIntervalMs) return true;

        FILETIME nowUtc = {};
        GetSystemTimeAsFileTime(&nowUtc);
        char updated[32];
        FormatUtc(nowUtc, updated, sizeof(updated));
        char content[kBodyChars + 64];
        const int length = _snprintf_s(content, _TRUNCATE, "%supdatedUtc=%s\r\n", body, updated);

        // Mémorisé même en cas d'échec : on ne réessaie qu'au prochain changement.
        strcpy_s(m_lastBody, body);
        m_hasWritten = true;
        m_lastWriteTick = now;

        if (length > 0) WriteStatus(content, static_cast<DWORD>(length));
        return false;
    }

    void WriteStatus(const char* content, DWORD length)
    {
        HANDLE file = CreateFileW(m_statusTmpPath, GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                                  FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE)
        {
            StatusFail(L"fichier d'état (création)");
            return;
        }
        DWORD written = 0;
        const BOOL ok = WriteFile(file, content, length, &written, nullptr) && written == length;
        const DWORD writeError = ok ? ERROR_SUCCESS : GetLastError();
        CloseHandle(file);
        if (!ok)
        {
            SetLastError(writeError == ERROR_SUCCESS ? ERROR_WRITE_FAULT : writeError);
            StatusFail(L"fichier d'état (écriture)");
            DeleteFileW(m_statusTmpPath);
            return;
        }
        if (!MoveFileExW(m_statusTmpPath, m_statusPath, MOVEFILE_REPLACE_EXISTING))
        {
            StatusFail(L"fichier d'état (remplacement)");
            DeleteFileW(m_statusTmpPath);
            return;
        }
        if (!m_statusWrittenOnce)
        {
            m_statusWrittenOnce = true;
            trace::Line(L"#%u fil : fichier d'état écrit : %s", m_ctx.instanceId, m_statusPath);
        }
    }

    // Erreur d'écriture : notée, et envoyée au débogueur et au journal une seule fois par
    // code distinct, avec le chemin.
    void StatusFail(const wchar_t* context)
    {
        const HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
        m_shared.NoteError(hr);
        if (hr != m_lastStatusError)
        {
            wchar_t text[64 + MAX_PATH];
            _snwprintf_s(text, _TRUNCATE, L"#%u %s %s", m_ctx.instanceId, context, m_statusTmpPath);
            LogError(text, hr);
            m_lastStatusError = hr;
        }
    }

    WorkerContext& m_ctx;
    VolumeShared& m_shared;
    IAudioEndpointVolume* m_volume = nullptr;
    VolumeCallback* m_callback = nullptr;

    bool m_cacheValid = false;
    float m_cachedGain = 0.0f;

    bool m_statusEnabled = false;
    wchar_t m_statusPath[MAX_PATH] = {};
    wchar_t m_statusTmpPath[MAX_PATH] = {};
    char m_lastBody[kBodyChars] = {};
    bool m_hasWritten = false;
    bool m_statusWrittenOnce = false;
    ULONGLONG m_lastWriteTick = 0;
    HRESULT m_lastStatusError = S_OK;
    uint32_t m_tracedReads = 0;
    char m_modulePath[kModulePathBytes] = {};

    // Plafond : clé Settings\{guid} ouverte (ou nulle), événement de notification, échéance
    // du prochain essai (0 = aucun), dernier état publié et consigné.
    HKEY m_ceilingKey = nullptr;
    HANDLE m_ceilingEvent = nullptr;
    ULONGLONG m_ceilingRetryAt = 0;
    wchar_t m_ceilingKeyPath[kKeyPathChars] = {};
    bool m_ceilingApplied = false;
    DWORD m_ceilingTraced = 0;
    CeilingState m_ceilingState = kCeilingValueMissing;
    LONG m_ceilingResult = ERROR_SUCCESS;
    LONG m_ceilingNotifyError = ERROR_SUCCESS;
};

void RunWorker(WorkerContext& ctx)
{
    const HRESULT hrCo = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hrCo))
    {
        ctx.shared->NoteError(hrCo);
        LogError(L"CoInitializeEx", hrCo);
    }
    else
    {
        trace::LineHr(hrCo, L"#%u fil : CoInitializeEx(MTA)", ctx.instanceId);
    }
    {
        Worker worker(ctx);
        worker.Run();
        worker.Cleanup();
    }
    if (SUCCEEDED(hrCo)) CoUninitialize();
}

DWORD WINAPI WorkerThreadProc(void* param)
{
    WorkerContext* ctx = static_cast<WorkerContext*>(param);
    const HMODULE module = ctx->module;
    RunWorker(*ctx); // libère aussi ctx->endpoint, avant CoUninitialize
    ctx->shared->Release();
    delete ctx;
    g_workerCount.fetch_sub(1);
    // Rend la référence prise sur le module : la DLL n'est jamais déchargée sous ce fil.
    FreeLibraryAndExitThread(module, 0);
}

} // namespace

HRESULT StartVolumeWorker(const WorkerParams& params, HANDLE* thread)
{
    if (!thread || !params.shared) return E_POINTER;
    *thread = nullptr;

    WorkerContext* ctx = new (std::nothrow) WorkerContext();
    if (!ctx) return E_OUTOFMEMORY;

    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                            reinterpret_cast<LPCWSTR>(&WorkerThreadProc), &ctx->module))
    {
        const HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
        delete ctx;
        return FAILED(hr) ? hr : E_FAIL;
    }

    ctx->shared = params.shared;
    ctx->shared->AddRef();
    ctx->endpoint = params.endpoint;
    if (ctx->endpoint) ctx->endpoint->AddRef();
    wcsncpy_s(ctx->endpointId, params.endpointId ? params.endpointId : L"", _TRUNCATE);
    wcsncpy_s(ctx->endpointGuid, params.endpointGuid ? params.endpointGuid : L"", _TRUNCATE);
    ctx->initStruct = params.initStruct;
    ctx->instanceId = params.instanceId;
    ctx->loadedUtc = params.loadedUtc;
    ctx->lockTick = params.lockTick;

    g_workerCount.fetch_add(1);
    HANDLE handle = CreateThread(nullptr, 0, WorkerThreadProc, ctx, 0, nullptr);
    if (!handle)
    {
        const HRESULT hr = HRESULT_FROM_WIN32(GetLastError());
        g_workerCount.fetch_sub(1);
        if (ctx->endpoint) ctx->endpoint->Release();
        ctx->shared->Release();
        FreeLibrary(ctx->module);
        delete ctx;
        return FAILED(hr) ? hr : E_FAIL;
    }
    *thread = handle;
    return S_OK;
}

} // namespace ov
