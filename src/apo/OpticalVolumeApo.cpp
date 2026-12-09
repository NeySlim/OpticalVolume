#include "OpticalVolumeApo.h"

#include <cstring>
#include <cwchar>
#include <new>

#include "AudioMediaType.h"
#include "OpticalVolumeShared.h"
#include "VolumeShared.h"
#include "VolumeWorker.h"

namespace ov {

namespace {

// Préfixe des ID de sortie de rendu : "{0.0.0.00000000}.{guid}".
constexpr wchar_t kRenderIdPrefix[] = L"{0.0.0.";
constexpr size_t kRenderIdPrefixLength = ARRAYSIZE(kRenderIdPrefix) - 1;

// Gain cible ramené dans [0, 1] (NaN -> 0). Pur calcul, utilisable en temps réel.
inline float ClampGain(float gain)
{
    if (!(gain >= 0.0f)) return 0.0f;
    if (gain > 1.0f) return 1.0f;
    return gain;
}

// Gain constant sur un bloc d'échantillons, avec chemins rapides (section 6.3, étape 5).
inline void ApplyConstantGain(const float* src, float* dst, size_t samples, float gain)
{
    if (samples == 0) return;
    if (gain == 1.0f)
    {
        if (src != dst) std::memcpy(dst, src, samples * sizeof(float));
    }
    else if (gain == 0.0f)
    {
        std::memset(dst, 0, samples * sizeof(float));
    }
    else
    {
        for (size_t i = 0; i < samples; ++i) dst[i] = src[i] * gain;
    }
}

// Contenu d'une notification de volume, extrait sous protection SEH : des données
// invalides venant de Windows ne doivent jamais faire tomber audiodg.
struct VolumeNotification
{
    APO_NOTIFICATION_TYPE type;
    IMMDevice* endpoint;
    bool muted;
    float scalar;
    float masterDb;
    float maxDb;
};

bool ExtractVolumeNotification(const APO_NOTIFICATION* notification, VolumeNotification* out)
{
    __try
    {
        out->type = notification->type;
        if (out->type == APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2)
        {
            const AUDIO_VOLUME_NOTIFICATION_DATA2* data = notification->audioEndpointVolumeChange2.volume;
            if (!data || !data->notificationData) return false;
            out->endpoint = notification->audioEndpointVolumeChange2.endpoint;
            out->muted = data->notificationData->bMuted != FALSE;
            out->scalar = data->notificationData->fMasterVolume;
            out->masterDb = data->masterVolumeInDb;
            out->maxDb = data->volumeMaxInDb;
            return true;
        }
        if (out->type == APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME)
        {
            const AUDIO_VOLUME_NOTIFICATION_DATA* data = notification->audioEndpointVolumeChange.volume;
            if (!data) return false;
            out->endpoint = notification->audioEndpointVolumeChange.endpoint;
            out->muted = data->bMuted != FALSE;
            out->scalar = data->fMasterVolume;
            out->masterDb = 0.0f;
            out->maxDb = 0.0f;
            return true;
        }
        return false;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

} // namespace

// ---------------------------------------------------------------------------
// Création, durée de vie

OpticalVolumeApo::OpticalVolumeApo()
{
    g_objectCount.fetch_add(1);
}

OpticalVolumeApo::~OpticalVolumeApo()
{
    // Aucun appel MMDevAPI ici (section 5.4) : seulement l'arrêt du fil et des Release.
    StopFallbackTimer();
    StopWorker();
    if (m_endpoint)
    {
        m_endpoint->Release();
        m_endpoint = nullptr;
    }
    if (m_shared)
    {
        m_shared->locked.store(0);
        m_shared->Release();
        m_shared = nullptr;
    }
    g_objectCount.fetch_sub(1);
}

HRESULT OpticalVolumeApo::Create(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;

    OpticalVolumeApo* apo = new (std::nothrow) OpticalVolumeApo();
    if (!apo) return E_OUTOFMEMORY;
    apo->m_shared = VolumeShared::Create();
    if (!apo->m_shared)
    {
        apo->Release();
        return E_OUTOFMEMORY;
    }
    const HRESULT hr = apo->QueryInterface(riid, ppv);
    apo->Release();
    return hr;
}

void OpticalVolumeApo::StopWorker()
{
    if (!m_workerThread) return;
    SetEvent(m_shared->stopEvent);
    // Attente bornée : au-delà, le fil est abandonné ; il garde ses propres références
    // (module, état partagé, sortie), donc rien n'est libéré sous lui.
    if (WaitForSingleObject(m_workerThread, kWorkerStopTimeoutMs) != WAIT_OBJECT_0)
    {
        LogError(L"arrêt du fil de travail (délai dépassé)", HRESULT_FROM_WIN32(ERROR_TIMEOUT));
    }
    CloseHandle(m_workerThread);
    m_workerThread = nullptr;
}

namespace {

// Rappel du temporisateur de repli : écritures atomiques seulement, jamais bloquant.
void CALLBACK FallbackTimerProc(PTP_CALLBACK_INSTANCE instance, PVOID context, PTP_TIMER timer)
{
    UNREFERENCED_PARAMETER(instance);
    UNREFERENCED_PARAMETER(timer);
    static_cast<VolumeShared*>(context)->PublishFallbackIfNothing();
}

} // namespace

// Arme le gain de secours à FALLBACK_GAIN_DELAY_MS du verrouillage, indépendamment du fil
// de travail. En cas d'échec, le fil de travail publie encore le repli à la même échéance.
void OpticalVolumeApo::StartFallbackTimer()
{
    // m_shared vit jusqu'à la fin du destructeur, qui attend les rappels en cours :
    // aucune référence supplémentaire n'est nécessaire.
    m_fallbackTimer = CreateThreadpoolTimer(FallbackTimerProc, m_shared, nullptr);
    if (!m_fallbackTimer)
    {
        LogError(L"CreateThreadpoolTimer", HRESULT_FROM_WIN32(GetLastError()));
        return;
    }
    ULARGE_INTEGER due;
    due.QuadPart = static_cast<ULONGLONG>(-static_cast<LONGLONG>(GetTimings().fallbackGainDelayMs) * 10000LL);
    FILETIME dueTime;
    dueTime.dwLowDateTime = due.LowPart;
    dueTime.dwHighDateTime = due.HighPart;
    SetThreadpoolTimer(m_fallbackTimer, &dueTime, 0, 0); // délai relatif, tir unique
}

void OpticalVolumeApo::StopFallbackTimer()
{
    if (!m_fallbackTimer) return;
    SetThreadpoolTimer(m_fallbackTimer, nullptr, 0, 0);
    // Attente bornée en pratique : le rappel ne fait que des écritures atomiques.
    WaitForThreadpoolTimerCallbacks(m_fallbackTimer, TRUE);
    CloseThreadpoolTimer(m_fallbackTimer);
    m_fallbackTimer = nullptr;
}

// ---------------------------------------------------------------------------
// IUnknown

STDMETHODIMP OpticalVolumeApo::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;

    if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioProcessingObject))
        *ppv = static_cast<IAudioProcessingObject*>(this);
    else if (riid == __uuidof(IAudioProcessingObjectRT))
        *ppv = static_cast<IAudioProcessingObjectRT*>(this);
    else if (riid == __uuidof(IAudioProcessingObjectConfiguration))
        *ppv = static_cast<IAudioProcessingObjectConfiguration*>(this);
    else if (riid == __uuidof(IAudioSystemEffects))
        *ppv = static_cast<IAudioSystemEffects*>(static_cast<IAudioSystemEffects3*>(this));
    else if (riid == __uuidof(IAudioSystemEffects2))
        *ppv = static_cast<IAudioSystemEffects2*>(static_cast<IAudioSystemEffects3*>(this));
    else if (riid == __uuidof(IAudioSystemEffects3))
        *ppv = static_cast<IAudioSystemEffects3*>(this);
    else if (riid == __uuidof(IAudioProcessingObjectNotifications))
        *ppv = static_cast<IAudioProcessingObjectNotifications*>(
            static_cast<IAudioProcessingObjectNotifications2*>(this));
    else if (riid == __uuidof(IAudioProcessingObjectNotifications2))
        *ppv = static_cast<IAudioProcessingObjectNotifications2*>(this);
    else
        return E_NOINTERFACE;

    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::AddRef()
{
    return m_ref.fetch_add(1) + 1;
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::Release()
{
    const ULONG count = m_ref.fetch_sub(1) - 1;
    if (count == 0) delete this;
    return count;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObject

STDMETHODIMP OpticalVolumeApo::Reset()
{
    AcquireSRWLockExclusive(&m_lock);
    m_gain = m_rampTarget;
    m_rampRemaining = 0;
    ReleaseSRWLockExclusive(&m_lock);
    return S_OK;
}

STDMETHODIMP OpticalVolumeApo::GetLatency(HNSTIME* pTime)
{
    if (!pTime) return E_POINTER;
    *pTime = 0;
    return S_OK;
}

STDMETHODIMP OpticalVolumeApo::GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps)
{
    if (!ppRegProps) return E_POINTER;
    *ppRegProps = nullptr;

    // Valeurs identiques aux clés écrites par l'appli (section 8.2).
    APO_REG_PROPERTIES* props = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES)));
    if (!props) return E_OUTOFMEMORY;
    std::memset(props, 0, sizeof(*props));
    props->clsid = CLSID_OpticalVolumeApo;
    props->Flags = static_cast<APO_FLAG>(kApoFlags);
    wcscpy_s(props->szFriendlyName, kFriendlyName);
    wcscpy_s(props->szCopyrightInfo, L"OpticalVolume");
    props->u32MajorVersion = kVersionMajor;
    props->u32MinorVersion = kVersionMinor;
    props->u32MinInputConnections = 1;
    props->u32MaxInputConnections = 1;
    props->u32MinOutputConnections = 1;
    props->u32MaxOutputConnections = 1;
    props->u32MaxInstances = 0xFFFFFFFF;
    props->u32NumAPOInterfaces = 1;
    props->iidAPOInterfaceList[0] = __uuidof(IAudioProcessingObject);
    *ppRegProps = props;
    return S_OK;
}

void OpticalVolumeApo::SetEndpoint(IMMDevice* device, const wchar_t* id)
{
    if (m_endpoint) m_endpoint->Release();
    m_endpoint = device;
    if (m_endpoint) m_endpoint->AddRef();

    m_endpointId[0] = L'\0';
    m_endpointGuid[0] = L'\0';
    if (!id || wcsnlen(id, kIdChars) >= kIdChars) return; // ID inconnu ou trop long : pas de cache ni de fichier
    wcscpy_s(m_endpointId, id);

    // endpointGuid = dernière accolade de l'ID, en minuscules (nom du fichier d'état).
    const wchar_t* brace = wcsrchr(m_endpointId, L'{');
    if (brace && wcsnlen(brace, kGuidChars) < kGuidChars)
    {
        wcscpy_s(m_endpointGuid, brace);
        _wcslwr_s(m_endpointGuid);
    }
}

void OpticalVolumeApo::SetEndpointFromGuid(const wchar_t* guid)
{
    // Pas d'IMMDevice : le fil de travail l'obtiendra par IMMDeviceEnumerator::GetDevice.
    // _TRUNCATE : une valeur trop longue est refusée (-1) au lieu de terminer audiodg.
    wchar_t id[kIdChars];
    if (!guid || _snwprintf_s(id, _TRUNCATE, L"{0.0.0.00000000}.%s", guid) < 0) return;
    SetEndpoint(nullptr, id);
}

// Choix de la sortie (section 5.1) : premier élément "{0.0.0.", sinon le dernier, sinon
// PKEY_AudioEndpoint_GUID. Aucune activation ni autre appel système bloquant ici.
void OpticalVolumeApo::SelectEndpoint(IMMDeviceCollection* collection, IPropertyStore* endpointProperties)
{
    UINT count = 0;
    if (collection && SUCCEEDED(collection->GetCount(&count)) && count > 0)
    {
        IMMDevice* last = nullptr;
        LPWSTR lastId = nullptr;
        for (UINT i = 0; i < count; ++i)
        {
            IMMDevice* device = nullptr;
            if (FAILED(collection->Item(i, &device)) || !device) continue;
            LPWSTR id = nullptr;
            if (FAILED(device->GetId(&id))) id = nullptr;
            if (id && wcsncmp(id, kRenderIdPrefix, kRenderIdPrefixLength) == 0)
            {
                SetEndpoint(device, id);
                CoTaskMemFree(id);
                device->Release();
                if (last) last->Release();
                CoTaskMemFree(lastId);
                return;
            }
            if (last) last->Release();
            CoTaskMemFree(lastId);
            last = device;
            lastId = id;
        }
        if (last)
        {
            SetEndpoint(last, lastId);
            last->Release();
            CoTaskMemFree(lastId);
            return;
        }
    }

    if (endpointProperties)
    {
        PROPVARIANT value;
        PropVariantInit(&value);
        if (SUCCEEDED(endpointProperties->GetValue(PKEY_AudioEndpoint_GUID, &value)) &&
            value.vt == VT_LPWSTR && value.pwszVal)
        {
            SetEndpointFromGuid(value.pwszVal);
        }
        PropVariantClear(&value);
    }
}

STDMETHODIMP OpticalVolumeApo::Initialize(UINT32 cbDataSize, BYTE* pbyData)
{
    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;

    if (m_initialized)
    {
        hr = APOERR_ALREADY_INITIALIZED;
    }
    else if (cbDataSize == 0 && pbyData == nullptr)
    {
        m_initStruct = 0; // banc de test : aucune structure
    }
    else if (pbyData == nullptr)
    {
        hr = E_INVALIDARG;
    }
    else
    {
        // Copie locale : pbyData n'a pas de garantie d'alignement.
        APOInitBaseStruct base = {};
        IPropertyStore* endpointProperties = nullptr;
        IMMDeviceCollection* collection = nullptr;
        BOOL discovery = FALSE;

        if (cbDataSize == sizeof(APOInitSystemEffects3))
        {
            APOInitSystemEffects3 init;
            std::memcpy(&init, pbyData, sizeof(init));
            base = init.APOInit;
            endpointProperties = init.pAPOEndpointProperties;
            collection = init.pDeviceCollection;
            discovery = init.InitializeForDiscoveryOnly;
            m_initStruct = 3;
        }
        else if (cbDataSize == sizeof(APOInitSystemEffects2))
        {
            APOInitSystemEffects2 init;
            std::memcpy(&init, pbyData, sizeof(init));
            base = init.APOInit;
            endpointProperties = init.pAPOEndpointProperties;
            collection = init.pDeviceCollection;
            discovery = init.InitializeForDiscoveryOnly;
            m_initStruct = 2;
        }
        else if (cbDataSize == sizeof(APOInitSystemEffects))
        {
            APOInitSystemEffects init;
            std::memcpy(&init, pbyData, sizeof(init));
            base = init.APOInit;
            endpointProperties = init.pAPOEndpointProperties;
            collection = init.pDeviceCollection;
            m_initStruct = 1;
        }
        else
        {
            hr = E_INVALIDARG;
        }

        if (SUCCEEDED(hr) && base.clsid != CLSID_OpticalVolumeApo)
        {
            hr = APOERR_INVALID_APO_CLSID;
        }
        if (SUCCEEDED(hr))
        {
            m_discoveryOnly = discovery != FALSE;
            // Instance de découverte : ni sortie, ni fil, ni notifications, ni fichier d'état.
            if (!m_discoveryOnly) SelectEndpoint(collection, endpointProperties);
        }
        else
        {
            m_initStruct = 0;
        }
    }

    if (SUCCEEDED(hr)) m_initialized = true;
    ReleaseSRWLockExclusive(&m_lock);
    return hr;
}

STDMETHODIMP OpticalVolumeApo::IsInputFormatSupported(IAudioMediaType* pOppositeFormat,
                                                      IAudioMediaType* pRequestedInputFormat,
                                                      IAudioMediaType** ppSupportedInputFormat)
{
    return CheckFormatSupported(pOppositeFormat, pRequestedInputFormat, ppSupportedInputFormat);
}

STDMETHODIMP OpticalVolumeApo::IsOutputFormatSupported(IAudioMediaType* pOppositeFormat,
                                                       IAudioMediaType* pRequestedOutputFormat,
                                                       IAudioMediaType** ppSupportedOutputFormat)
{
    return CheckFormatSupported(pOppositeFormat, pRequestedOutputFormat, ppSupportedOutputFormat);
}

STDMETHODIMP OpticalVolumeApo::GetInputChannelCount(UINT32* pu32ChannelCount)
{
    if (!pu32ChannelCount) return E_POINTER;
    AcquireSRWLockShared(&m_lock);
    const bool locked = m_locked.load();
    const UINT32 channels = m_channels;
    ReleaseSRWLockShared(&m_lock);
    if (!locked) return APOERR_NOT_INITIALIZED;
    *pu32ChannelCount = channels;
    return S_OK;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObjectRT
//
// Temps réel strict (section 6.3) : ni allocation, ni verrou, ni appel système, ni COM,
// ni journal. Seulement des lectures atomiques, de l'arithmétique et memcpy/memset sur
// les tampons du moteur.

void STDMETHODCALLTYPE OpticalVolumeApo::APOProcess(UINT32 u32NumInputConnections,
                                                    APO_CONNECTION_PROPERTY** ppInputConnections,
                                                    UINT32 u32NumOutputConnections,
                                                    APO_CONNECTION_PROPERTY** ppOutputConnections)
{
    // 1. Conditions d'entrée.
    if (!m_locked.load(std::memory_order_acquire)) return;
    if (u32NumInputConnections != 1 || u32NumOutputConnections != 1) return;
    if (!ppInputConnections || !ppOutputConnections) return;
    APO_CONNECTION_PROPERTY* in = ppInputConnections[0];
    APO_CONNECTION_PROPERTY* out = ppOutputConnections[0];
    if (!in || !out) return;
    const float* src = reinterpret_cast<const float*>(in->pBuffer);
    float* dst = reinterpret_cast<float*>(out->pBuffer);
    if (!src || !dst) return;

    // 2. Nombre de trames borné par le maximum annoncé au verrouillage.
    const UINT32 frames = in->u32ValidFrameCount < m_maxFrames ? in->u32ValidFrameCount : m_maxFrames;
    const float target = ClampGain(m_shared->targetGain.load(std::memory_order_relaxed));

    // 3. Tampon silencieux : on propage le drapeau sans écrire, la rampe saute à la cible.
    if (in->u32BufferFlags == BUFFER_SILENT)
    {
        out->u32BufferFlags = BUFFER_SILENT;
        out->u32ValidFrameCount = frames;
        m_gain = target;
        m_rampTarget = target;
        m_rampRemaining = 0;
        return;
    }

    // 4. BUFFER_INVALID est traité comme valide.
    // 5. Nouvelle cible : rampe linéaire depuis le gain courant.
    if (target != m_rampTarget)
    {
        m_rampTarget = target;
        m_rampStep = (target - m_gain) / static_cast<float>(m_rampFrames);
        m_rampRemaining = m_rampFrames;
    }

    const UINT32 channels = m_channels;
    UINT32 frame = 0;
    for (; frame < frames && m_rampRemaining > 0; ++frame)
    {
        m_gain += m_rampStep;
        if (--m_rampRemaining == 0) m_gain = m_rampTarget;
        const float gain = m_gain;
        const size_t offset = static_cast<size_t>(frame) * channels;
        for (UINT32 c = 0; c < channels; ++c) dst[offset + c] = src[offset + c] * gain;
    }
    if (frame < frames)
    {
        const size_t offset = static_cast<size_t>(frame) * channels;
        ApplyConstantGain(src + offset, dst + offset, static_cast<size_t>(frames - frame) * channels, m_gain);
    }

    // 6. Sortie.
    out->u32ValidFrameCount = frames;
    out->u32BufferFlags = BUFFER_VALID;
}

UINT32 STDMETHODCALLTYPE OpticalVolumeApo::CalcInputFrames(UINT32 u32OutputFrameCount)
{
    return u32OutputFrameCount;
}

UINT32 STDMETHODCALLTYPE OpticalVolumeApo::CalcOutputFrames(UINT32 u32InputFrameCount)
{
    return u32InputFrameCount;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObjectConfiguration

STDMETHODIMP OpticalVolumeApo::LockForProcess(UINT32 u32NumInputConnections,
                                              APO_CONNECTION_DESCRIPTOR** ppInputConnections,
                                              UINT32 u32NumOutputConnections,
                                              APO_CONNECTION_DESCRIPTOR** ppOutputConnections)
{
    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;
    UNCOMPRESSEDAUDIOFORMAT inFormat = {};
    UNCOMPRESSEDAUDIOFORMAT outFormat = {};
    const APO_CONNECTION_DESCRIPTOR* in = nullptr;
    const APO_CONNECTION_DESCRIPTOR* out = nullptr;

    if (m_locked.load())
    {
        hr = APOERR_APO_LOCKED;
    }
    else if (u32NumInputConnections != 1 || u32NumOutputConnections != 1)
    {
        hr = APOERR_NUM_CONNECTIONS_INVALID;
    }
    else if (!ppInputConnections || !ppOutputConnections || !ppInputConnections[0] || !ppOutputConnections[0])
    {
        hr = E_POINTER;
    }
    else if (!m_initialized)
    {
        hr = APOERR_NOT_INITIALIZED;
    }
    else
    {
        in = ppInputConnections[0];
        out = ppOutputConnections[0];
        if (!ReadUncompressedFormat(in->pFormat, &inFormat) || !ReadUncompressedFormat(out->pFormat, &outFormat) ||
            !IsWithinEngineLimits(inFormat) || !IsWithinEngineLimits(outFormat) ||
            !IsFloat32(inFormat) || !IsFloat32(outFormat) ||
            inFormat.dwSamplesPerFrame != outFormat.dwSamplesPerFrame ||
            FramesPerSecond(inFormat) != FramesPerSecond(outFormat))
        {
            hr = APOERR_INVALID_CONNECTION_FORMAT;
        }
    }

    if (SUCCEEDED(hr))
    {
        m_channels = inFormat.dwSamplesPerFrame;
        m_sampleRate = FramesPerSecond(inFormat);
        m_maxFrames = in->u32MaxFrameCount < out->u32MaxFrameCount ? in->u32MaxFrameCount : out->u32MaxFrameCount;
        const float rampFrames = static_cast<float>(m_sampleRate) * kRampMs / 1000.0f + 0.5f;
        m_rampFrames = rampFrames >= 1.0f ? static_cast<UINT32>(rampFrames) : 1;

        if (!m_everLocked)
        {
            m_everLocked = true;
            // Jamais de démarrage à plein volume : silence, ou dernier gain connu de la sortie
            // s'il est récent (reconstruction du graphe) ; sinon le volume a pu changer.
            float cached = 0.0f;
            if (!m_discoveryOnly && GainCacheLookup(m_endpointId, &cached, GetTimings().cacheMaxAgeMs))
                m_shared->SeedFromCache(cached);
            m_gain = m_shared->seededFromCache.load() != 0 ? ClampGain(m_shared->targetGain.load()) : 0.0f;

            if (!m_discoveryOnly && !m_workerStarted)
            {
                m_workerStarted = true;
                WorkerParams params;
                params.shared = m_shared;
                params.endpoint = m_endpoint;
                params.endpointId = m_endpointId;
                params.endpointGuid = m_endpointGuid;
                params.initStruct = m_initStruct;
                GetSystemTimeAsFileTime(&params.loadedUtc);
                params.lockTick = GetTickCount64();
                const HRESULT hrWorker = StartVolumeWorker(params, &m_workerThread);
                if (FAILED(hrWorker))
                {
                    // Sans fil, aucune source de volume : atténuation de secours plutôt que silence.
                    m_shared->NoteError(hrWorker);
                    LogError(L"démarrage du fil de travail", hrWorker);
                    m_shared->PublishFallbackIfNothing();
                }
                else
                {
                    StartFallbackTimer();
                }
            }
        }
        else if (m_workerThread)
        {
            // Nouveau verrouillage de la même instance : Windows ne livre pas de notification
            // à une instance déverrouillée, le volume a pu changer entre-temps. Relecture.
            m_shared->RequestRead(VolumeSource::InitialRead);
        }
        // Une rampe interrompue reprend du gain courant vers la cible au prochain APOProcess.
        m_rampTarget = m_gain;
        m_rampStep = 0.0f;
        m_rampRemaining = 0;

        m_shared->sampleRate.store(m_sampleRate);
        m_shared->channels.store(m_channels);
        m_shared->locked.store(1);
        m_locked.store(true, std::memory_order_release);
        m_shared->Wake();
    }

    ReleaseSRWLockExclusive(&m_lock);
    return hr;
}

STDMETHODIMP OpticalVolumeApo::UnlockForProcess()
{
    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;
    if (!m_locked.load())
    {
        hr = APOERR_ALREADY_UNLOCKED;
    }
    else
    {
        m_locked.store(false, std::memory_order_release);
        m_shared->locked.store(0);
        // Rafraîchit l'horodatage du cache : une instance créée juste après (reconstruction
        // du graphe) repart de ce gain. Seulement une valeur réelle, jamais le repli.
        if (!m_discoveryOnly && m_shared->known.load() == 1)
            GainCacheStore(m_endpointId, ClampGain(m_shared->targetGain.load()));
        m_shared->Wake();
    }
    ReleaseSRWLockExclusive(&m_lock);
    return hr;
}

// ---------------------------------------------------------------------------
// IAudioSystemEffects2 / IAudioSystemEffects3 : aucun effet contrôlable en v1.

STDMETHODIMP OpticalVolumeApo::GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event)
{
    UNREFERENCED_PARAMETER(Event); // l'événement n'est pas conservé
    if (!ppEffectsIds || !pcEffects) return E_POINTER;
    *ppEffectsIds = nullptr;
    *pcEffects = 0;
    return S_OK;
}

STDMETHODIMP OpticalVolumeApo::GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT** effects, UINT* numEffects,
                                                                HANDLE event)
{
    UNREFERENCED_PARAMETER(event);
    if (!effects || !numEffects) return E_POINTER;
    *effects = nullptr;
    *numEffects = 0;
    return S_OK;
}

STDMETHODIMP OpticalVolumeApo::SetAudioSystemEffectState(GUID effectId, AUDIO_SYSTEMEFFECT_STATE state)
{
    UNREFERENCED_PARAMETER(effectId);
    UNREFERENCED_PARAMETER(state);
    return E_INVALIDARG;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObjectNotifications / IAudioProcessingObjectNotifications2

STDMETHODIMP OpticalVolumeApo::GetApoNotificationRegistrationInfo(APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                                  DWORD* count)
{
    return GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE_SYSTEM_EFFECTS_PROPERTY_CHANGE,
                                               apoNotifications, count);
}

STDMETHODIMP OpticalVolumeApo::GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE maxApoNotificationTypeSupported,
                                                                   APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                                   DWORD* count)
{
    if (!apoNotifications || !count) return E_POINTER;
    *apoNotifications = nullptr;
    *count = 0;

    AcquireSRWLockShared(&m_lock);
    HRESULT hr = S_OK;
    // Sortie inconnue ou instance de découverte : aucun descripteur, mais pas d'échec.
    if (m_endpoint && !m_discoveryOnly)
    {
        APO_NOTIFICATION_DESCRIPTOR* descriptor =
            static_cast<APO_NOTIFICATION_DESCRIPTOR*>(CoTaskMemAlloc(sizeof(APO_NOTIFICATION_DESCRIPTOR)));
        if (!descriptor)
        {
            hr = E_OUTOFMEMORY;
        }
        else
        {
            std::memset(descriptor, 0, sizeof(*descriptor));
            descriptor->type = maxApoNotificationTypeSupported >= APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2
                                   ? APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2
                                   : APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME;
            descriptor->audioEndpointVolume.device = m_endpoint;
            m_endpoint->AddRef();
            *apoNotifications = descriptor;
            *count = 1;
        }
    }
    ReleaseSRWLockShared(&m_lock);
    return hr;
}

// Vrai si la notification concerne notre sortie : même objet, ou même ID (sans casse).
// m_endpoint et m_endpointId sont immuables après Initialize : lecture sans verrou.
bool OpticalVolumeApo::IsOurEndpoint(IMMDevice* device) const
{
    if (!device) return false;
    if (device == m_endpoint) return true;
    if (m_endpointId[0] == L'\0') return false;
    LPWSTR id = nullptr;
    if (FAILED(device->GetId(&id)) || !id) return false;
    const bool same = _wcsicmp(id, m_endpointId) == 0;
    CoTaskMemFree(id);
    return same;
}

// Fil de notification (sérialisé, non temps réel) : jamais d'attente ni de verrou ;
// seulement des écritures atomiques et un réveil du fil de travail.
void STDMETHODCALLTYPE OpticalVolumeApo::HandleNotification(APO_NOTIFICATION* apoNotification)
{
    if (!apoNotification || !m_endpoint || m_discoveryOnly) return;

    VolumeNotification n = {};
    if (!ExtractVolumeNotification(apoNotification, &n)) return;
    if (!IsOurEndpoint(n.endpoint)) return;

    // Compteur incrémenté avant la publication : une lecture du fil de travail en cours
    // le voit changer et renonce à publier une valeur plus ancienne (VolumeWorker).
    m_shared->notificationsReceived.fetch_add(1);
    if (n.type == APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2)
    {
        m_shared->Publish(n.muted, n.scalar, n.masterDb, n.maxDb, VolumeSource::Notification2);
        m_shared->Wake(); // cache et fichier d'état
    }
    else
    {
        // ENDPOINT_VOLUME ne donne pas les dB : silence immédiat si besoin, puis relecture
        // dans tous les cas (comme le rappel de repli), pour qu'une lecture commencée avant
        // la sourdine ne laisse pas le dernier mot à une valeur périmée.
        if (n.muted || !(n.scalar >= kScalarZero))
        {
            m_shared->PublishZero(n.muted, n.scalar, VolumeSource::Notification1);
        }
        m_shared->RequestRead(VolumeSource::Notification1);
    }
}

} // namespace ov
