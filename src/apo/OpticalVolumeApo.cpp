#include "OpticalVolumeApo.h"

#include <cmath>
#include <cstring>
#include <cwchar>
#include <new>

#include "AudioMediaType.h"
#include "OpticalVolumeShared.h"
#include "ProductKey.h"
#include "Trace.h"
#include "VolumeShared.h"
#include "VolumeWorker.h"

namespace ov {

namespace {

// Préfixe des ID de sortie de rendu : "{0.0.0.00000000}.{guid}".
constexpr wchar_t kRenderIdPrefix[] = L"{0.0.0.";
constexpr size_t kRenderIdPrefixLength = ARRAYSIZE(kRenderIdPrefix) - 1;

// Notifications et éléments de collection consignés au plus (journal borné).
constexpr uint32_t kMaxTracedNotifications = 10;
constexpr UINT kMaxTracedCollectionItems = 8;

// Numéro d'instance pour le journal.
std::atomic<uint32_t> g_instanceSeq{ 0 };

// Gain cible ramené dans [0, 1] (NaN -> 0). Pur calcul, utilisable en temps réel.
inline float ClampGain(float gain)
{
    if (!(gain >= 0.0f)) return 0.0f;
    if (gain > 1.0f) return 1.0f;
    return gain;
}

// Gain linéaire en dB pour le journal (-999 = silence).
double GainDb(float gain)
{
    return gain > 0.0f ? 20.0 * log10(static_cast<double>(gain)) : -999.0;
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

const wchar_t* NotificationTypeName(APO_NOTIFICATION_TYPE type)
{
    switch (type)
    {
    case APO_NOTIFICATION_TYPE_NONE: return L"NONE";
    case APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME: return L"ENDPOINT_VOLUME";
    case APO_NOTIFICATION_TYPE_ENDPOINT_PROPERTY_CHANGE: return L"ENDPOINT_PROPERTY_CHANGE";
    case APO_NOTIFICATION_TYPE_SYSTEM_EFFECTS_PROPERTY_CHANGE: return L"SYSTEM_EFFECTS_PROPERTY_CHANGE";
    case APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2: return L"ENDPOINT_VOLUME2";
    default: return L"?";
    }
}

// Liste les éléments de la collection (journal uniquement ; GetId est déjà utilisé par
// SelectEndpoint, aucune activation).
void TraceCollection(uint32_t id, IMMDeviceCollection* collection)
{
    if (!trace::Enabled()) return;
    if (!collection)
    {
        trace::Line(L"#%u Initialize : pDeviceCollection nul", id);
        return;
    }
    UINT count = 0;
    const HRESULT hr = collection->GetCount(&count);
    trace::LineHr(hr, L"#%u Initialize : collection, %u élément(s)", id, count);
    if (FAILED(hr)) return;
    for (UINT i = 0; i < count && i < kMaxTracedCollectionItems; ++i)
    {
        IMMDevice* device = nullptr;
        const HRESULT hrItem = collection->Item(i, &device);
        LPWSTR deviceId = nullptr;
        HRESULT hrId = E_POINTER;
        if (SUCCEEDED(hrItem) && device) hrId = device->GetId(&deviceId);
        trace::LineHr(SUCCEEDED(hrItem) ? hrId : hrItem, L"#%u Initialize : collection[%u] = %s", id, i,
                      (SUCCEEDED(hrId) && deviceId) ? deviceId : L"(ID illisible)");
        CoTaskMemFree(deviceId);
        if (device) device->Release();
    }
}

} // namespace

// ---------------------------------------------------------------------------
// Création, durée de vie

OpticalVolumeApo::OpticalVolumeApo(IUnknown* outer)
    : m_outer(outer ? outer : static_cast<IUnknown*>(&m_inner)), m_aggregated(outer != nullptr)
{
    g_objectCount.fetch_add(1);
    m_id = g_instanceSeq.fetch_add(1) + 1;
}

OpticalVolumeApo::~OpticalVolumeApo()
{
    if (trace::Enabled())
    {
        trace::Line(L"#%u destructeur (%s, initialisée %d, découverte %d, déjà verrouillée %d, verrouillée %d, fil %d)",
                    m_id, m_aggregated ? L"agrégé" : L"non agrégé", m_initialized ? 1 : 0, m_discoveryOnly ? 1 : 0, m_everLocked ? 1 : 0,
                    m_locked.load() ? 1 : 0, m_workerThread ? 1 : 0);
        if (m_shared) TraceProcessStats(L"destructeur");
    }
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

HRESULT OpticalVolumeApo::Create(IUnknown* outer, REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    // Règle COM : en agrégation, seul l'IUnknown interne peut être rendu à l'externe.
    if (outer && riid != __uuidof(IUnknown)) return CLASS_E_NOAGGREGATION;

    OpticalVolumeApo* apo = new (std::nothrow) OpticalVolumeApo(outer);
    if (!apo) return E_OUTOFMEMORY;
    trace::Line(L"#%u objet créé (%s)", apo->m_id, outer ? L"agrégé" : L"non agrégé");
    apo->m_shared = VolumeShared::Create();
    if (!apo->m_shared)
    {
        trace::LineHr(E_OUTOFMEMORY, L"#%u VolumeShared::Create", apo->m_id);
        apo->m_inner.Release();
        return E_OUTOFMEMORY;
    }
    // Toujours via le non délégant : ne touche jamais au compteur de l'externe.
    const HRESULT hr = apo->m_inner.QueryInterface(riid, ppv);
    apo->m_inner.Release();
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

// Rappel du temporisateur de repli : écritures atomiques seulement, jamais bloquant
// (le journal, s'il écrit, est hors temps réel et borné).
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
// Journal

void OpticalVolumeApo::NoteProcessIgnored(uint32_t reason)
{
    if (m_shared->processIgnored.fetch_add(1, std::memory_order_relaxed) == 0)
        m_shared->processIgnoredReason.store(reason, std::memory_order_relaxed);
}

void OpticalVolumeApo::TraceProcessStats(const wchar_t* when)
{
    if (!trace::Enabled() || !m_shared) return;
    const VolumeShared& s = *m_shared;
    trace::Line(L"#%u %s : APOProcess %u appel(s) traité(s) dont %u silencieux, %u ignoré(s) (1re raison : %s), "
                L"1er tampon drapeaux %u trames %u ; gain cible %.1f dB, source %hs, notifications %u",
                m_id, when, s.processCalls.load(), s.processSilentCalls.load(), s.processIgnored.load(),
                ProcessIgnoredReasonName(s.processIgnoredReason.load()), s.firstBufferFlags.load(),
                s.firstBufferFrames.load(), GainDb(s.targetGain.load()),
                VolumeSourceName(static_cast<VolumeSource>(s.source.load())), s.notificationsReceived.load());
}

void OpticalVolumeApo::TraceFormatQuery(const wchar_t* method, IAudioMediaType* opposite, IAudioMediaType* requested,
                                        IAudioMediaType** supported, HRESULT hr)
{
    if (!trace::Enabled()) return;
    wchar_t req[200] = {};
    DescribeMediaType(requested, req, ARRAYSIZE(req));
    wchar_t opp[200] = {};
    DescribeMediaType(opposite, opp, ARRAYSIZE(opp));
    wchar_t result[220] = {};
    // *supported n'est lu que si nous l'avons écrit (S_OK / S_FALSE) : sinon il peut
    // contenir n'importe quoi venant de l'appelant.
    if (hr == S_OK && supported)
    {
        wcsncpy_s(result, L"accepté tel quel", _TRUNCATE);
    }
    else if (hr == S_FALSE && supported)
    {
        wchar_t suggestion[200] = {};
        DescribeMediaType(*supported, suggestion, ARRAYSIZE(suggestion));
        _snwprintf_s(result, _TRUNCATE, L"suggestion %s", suggestion);
    }
    else
    {
        wcsncpy_s(result, L"refusé", _TRUNCATE);
    }
    trace::LineHr(hr, L"#%u %s : demandé [%s] ; opposé [%s] ; %s", m_id, method, req, opp, result);
}

void OpticalVolumeApo::TraceConnections(const wchar_t* side, UINT32 count, APO_CONNECTION_DESCRIPTOR** connections)
{
    if (!trace::Enabled()) return;
    if (!connections)
    {
        trace::Line(L"#%u LockForProcess : %u connexion(s) %s, tableau nul", m_id, count, side);
        return;
    }
    for (UINT32 i = 0; i < count && i < 4; ++i)
    {
        const APO_CONNECTION_DESCRIPTOR* c = connections[i];
        if (!c)
        {
            trace::Line(L"#%u LockForProcess : %s[%u] nulle", m_id, side, i);
            continue;
        }
        wchar_t format[200] = {};
        DescribeMediaType(c->pFormat, format, ARRAYSIZE(format));
        trace::Line(L"#%u LockForProcess : %s[%u] type %d, tampon %s, u32MaxFrameCount %u, signature %s, format [%s]",
                    m_id, side, i, static_cast<int>(c->Type), c->pBuffer ? L"non nul" : L"nul", c->u32MaxFrameCount,
                    c->u32Signature == APO_CONNECTION_DESCRIPTOR_SIGNATURE ? L"ok" : L"inattendue", format);
    }
}

// ---------------------------------------------------------------------------
// IUnknown

// IUnknown non délégant : vraie table d'interfaces et vrai compteur.
STDMETHODIMP OpticalVolumeApo::NonDelegatingUnknown::QueryInterface(REFIID riid, void** ppv)
{
    OpticalVolumeApo* const self = m_owner;
    HRESULT hr = S_OK;
    if (!ppv)
    {
        hr = E_POINTER;
    }
    else
    {
        *ppv = nullptr;
        // IID_IUnknown rend le non délégant lui-même, jamais une interface de l'APO.
        if (riid == __uuidof(IUnknown))
            *ppv = static_cast<IUnknown*>(this);
        else if (riid == __uuidof(IAudioProcessingObject))
            *ppv = static_cast<IAudioProcessingObject*>(self);
        else if (riid == __uuidof(IAudioProcessingObjectRT))
            *ppv = static_cast<IAudioProcessingObjectRT*>(self);
        else if (riid == __uuidof(IAudioProcessingObjectConfiguration))
            *ppv = static_cast<IAudioProcessingObjectConfiguration*>(self);
        else if (riid == __uuidof(IAudioSystemEffects))
            *ppv = static_cast<IAudioSystemEffects*>(static_cast<IAudioSystemEffects3*>(self));
        else if (riid == __uuidof(IAudioSystemEffects2))
            *ppv = static_cast<IAudioSystemEffects2*>(static_cast<IAudioSystemEffects3*>(self));
        else if (riid == __uuidof(IAudioSystemEffects3))
            *ppv = static_cast<IAudioSystemEffects3*>(self);
        else if (riid == __uuidof(IAudioProcessingObjectNotifications))
            *ppv = static_cast<IAudioProcessingObjectNotifications*>(
                static_cast<IAudioProcessingObjectNotifications2*>(self));
        else if (riid == __uuidof(IAudioProcessingObjectNotifications2))
            *ppv = static_cast<IAudioProcessingObjectNotifications2*>(self);
        else
            hr = E_NOINTERFACE;
        // AddRef sur l'interface rendue (règle COM) : pour une interface de l'APO, il
        // délègue à m_outer, donc au compteur de l'externe en agrégation.
        if (SUCCEEDED(hr)) static_cast<IUnknown*>(*ppv)->AddRef();
    }

    if (trace::Enabled())
    {
        wchar_t iid[64] = {};
        trace::DescribeIid(riid, iid, ARRAYSIZE(iid));
        trace::LineHr(hr, L"#%u QueryInterface(%s)%s", self->m_id, iid, FAILED(hr) ? L" REFUSÉE" : L"");
    }
    return hr;
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::NonDelegatingUnknown::AddRef()
{
    return m_owner->m_ref.fetch_add(1) + 1;
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::NonDelegatingUnknown::Release()
{
    const ULONG count = m_owner->m_ref.fetch_sub(1) - 1;
    if (count == 0)
    {
        // Incrément artificiel : un AddRef/Release ré-entrant pendant la destruction
        // ne peut pas déclencher un second delete.
        m_owner->m_ref.store(1);
        delete m_owner;
    }
    return count;
}

// IUnknown délégant, partagé par toutes les interfaces héritées de l'APO. Aucun
// composant interne (fil de travail, temporisateur, VolumeShared) ne tient de
// référence sur l'APO : ils ne tiennent que VolumeShared, donc aucun cycle avec
// l'externe en agrégation.
STDMETHODIMP OpticalVolumeApo::QueryInterface(REFIID riid, void** ppv)
{
    return m_outer->QueryInterface(riid, ppv);
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::AddRef()
{
    return m_outer->AddRef();
}

STDMETHODIMP_(ULONG) OpticalVolumeApo::Release()
{
    return m_outer->Release();
}

// ---------------------------------------------------------------------------
// IAudioProcessingObject

STDMETHODIMP OpticalVolumeApo::Reset()
{
    AcquireSRWLockExclusive(&m_lock);
    m_gain = m_rampTarget;
    m_rampRemaining = 0;
    ReleaseSRWLockExclusive(&m_lock);
    trace::LineHr(S_OK, L"#%u Reset", m_id);
    return S_OK;
}

STDMETHODIMP OpticalVolumeApo::GetLatency(HNSTIME* pTime)
{
    HRESULT hr = S_OK;
    if (!pTime) hr = E_POINTER;
    else *pTime = 0;
    trace::LineHr(hr, L"#%u GetLatency (0)", m_id);
    return hr;
}

STDMETHODIMP OpticalVolumeApo::GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps)
{
    if (!ppRegProps)
    {
        trace::LineHr(E_POINTER, L"#%u GetRegistrationProperties", m_id);
        return E_POINTER;
    }
    *ppRegProps = nullptr;

    // Valeurs identiques aux clés écrites par l'appli (section 8.2).
    APO_REG_PROPERTIES* props = static_cast<APO_REG_PROPERTIES*>(CoTaskMemAlloc(sizeof(APO_REG_PROPERTIES)));
    if (!props)
    {
        trace::LineHr(E_OUTOFMEMORY, L"#%u GetRegistrationProperties", m_id);
        return E_OUTOFMEMORY;
    }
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
    trace::LineHr(S_OK, L"#%u GetRegistrationProperties (drapeaux 0x%lX, 1 entrée, 1 sortie)", m_id, kApoFlags);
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
        const HRESULT hr = endpointProperties->GetValue(PKEY_AudioEndpoint_GUID, &value);
        trace::LineHr(hr, L"#%u Initialize : PKEY_AudioEndpoint_GUID (type %u)", m_id, static_cast<unsigned>(value.vt));
        if (SUCCEEDED(hr) && value.vt == VT_LPWSTR && value.pwszVal)
        {
            SetEndpointFromGuid(value.pwszVal);
        }
        PropVariantClear(&value);
    }
}

// Tailles acceptées (révision 3, tolérance) :
// - pbyData nul : seulement avec une taille nulle (banc de test, aucune structure) ;
// - taille < APOInitBaseStruct : acceptée, aucune structure exploitée ;
// - sinon le CLSID est vérifié, puis : v2 ou v1 exactes, ou toute taille >= v3 (préfixe
//   v3 : Windows plus récent que le SDK peut agrandir la structure) ; une autre taille
//   est acceptée sans exploiter la structure (pas de lecture de pointeurs incertains).
STDMETHODIMP OpticalVolumeApo::Initialize(UINT32 cbDataSize, BYTE* pbyData)
{
    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;
    const wchar_t* recognized = L"aucune";
    UINT32 declaredSize = 0;
    CLSID clsid = GUID_NULL;
    bool hasBase = false;
    IPropertyStore* endpointProperties = nullptr;
    IPropertyStore* effectsProperties = nullptr;
    IServiceProvider* serviceProvider = nullptr;
    IMMDeviceCollection* collection = nullptr;
    BOOL discovery = FALSE;
    GUID mode = GUID_NULL;
    bool hasMode = false;
    UINT softwareIoDevice = 0;
    UINT softwareIoConnector = 0;

    if (m_initialized)
    {
        hr = APOERR_ALREADY_INITIALIZED;
    }
    else if (pbyData == nullptr)
    {
        if (cbDataSize == 0) m_initStruct = 0; // banc de test : aucune structure
        else hr = E_INVALIDARG;
    }
    else if (cbDataSize < sizeof(APOInitBaseStruct))
    {
        m_initStruct = 0;
        recognized = L"aucune (taille inférieure à APOInitBaseStruct)";
    }
    else
    {
        // Copies locales : pbyData n'a pas de garantie d'alignement.
        APOInitBaseStruct base = {};
        std::memcpy(&base, pbyData, sizeof(base));
        hasBase = true;
        declaredSize = base.cbSize;
        clsid = base.clsid;

        if (base.clsid != CLSID_OpticalVolumeApo)
        {
            hr = APOERR_INVALID_APO_CLSID;
        }
        else if (cbDataSize == sizeof(APOInitSystemEffects2))
        {
            APOInitSystemEffects2 init;
            std::memcpy(&init, pbyData, sizeof(init));
            endpointProperties = init.pAPOEndpointProperties;
            effectsProperties = init.pAPOSystemEffectsProperties;
            collection = init.pDeviceCollection;
            discovery = init.InitializeForDiscoveryOnly;
            mode = init.AudioProcessingMode;
            hasMode = true;
            softwareIoDevice = init.nSoftwareIoDeviceInCollection;
            softwareIoConnector = init.nSoftwareIoConnectorIndex;
            m_initStruct = 2;
            recognized = L"v2";
        }
        else if (cbDataSize == sizeof(APOInitSystemEffects))
        {
            APOInitSystemEffects init;
            std::memcpy(&init, pbyData, sizeof(init));
            endpointProperties = init.pAPOEndpointProperties;
            effectsProperties = init.pAPOSystemEffectsProperties;
            collection = init.pDeviceCollection;
            m_initStruct = 1;
            recognized = L"v1";
        }
        else if (cbDataSize >= sizeof(APOInitSystemEffects3))
        {
            // Exactement v3, ou structure plus grande dont le début est une v3.
            APOInitSystemEffects3 init;
            std::memcpy(&init, pbyData, sizeof(init));
            endpointProperties = init.pAPOEndpointProperties;
            serviceProvider = init.pServiceProvider;
            collection = init.pDeviceCollection;
            discovery = init.InitializeForDiscoveryOnly;
            mode = init.AudioProcessingMode;
            hasMode = true;
            softwareIoDevice = init.nSoftwareIoDeviceInCollection;
            softwareIoConnector = init.nSoftwareIoConnectorIndex;
            m_initStruct = 3;
            recognized = cbDataSize == sizeof(APOInitSystemEffects3) ? L"v3" : L"v3 (préfixe d'une structure plus grande)";
        }
        else
        {
            m_initStruct = 0;
            recognized = L"aucune (taille non reconnue, structure ignorée)";
        }

        if (SUCCEEDED(hr))
        {
            m_discoveryOnly = discovery != FALSE;
            if (m_initStruct != 0 && trace::Enabled()) TraceCollection(m_id, collection);
            // Instance de découverte : ni sortie, ni fil, ni notifications, ni fichier d'état.
            if (!m_discoveryOnly) SelectEndpoint(collection, endpointProperties);
        }
        else
        {
            m_initStruct = 0;
        }
    }

    if (SUCCEEDED(hr)) m_initialized = true;
    const uint32_t initStruct = m_initStruct;
    const bool hasDevice = m_endpoint != nullptr;
    wchar_t endpointId[kIdChars];
    wcscpy_s(endpointId, m_endpointId);
    ReleaseSRWLockExclusive(&m_lock);

    if (trace::Enabled())
    {
        wchar_t clsidText[40] = {};
        trace::FormatGuid(clsid, clsidText, ARRAYSIZE(clsidText));
        wchar_t modeText[48] = {};
        if (hasMode) trace::DescribeProcessingMode(mode, modeText, ARRAYSIZE(modeText));
        else wcsncpy_s(modeText, L"(absent)", _TRUNCATE);
        trace::Line(L"#%u Initialize : cbDataSize %u (attendu v1 %u, v2 %u, v3 %u ; base %u), pbyData %s, "
                    L"APOInit.cbSize %u, CLSID %s",
                    m_id, cbDataSize, static_cast<unsigned>(sizeof(APOInitSystemEffects)),
                    static_cast<unsigned>(sizeof(APOInitSystemEffects2)),
                    static_cast<unsigned>(sizeof(APOInitSystemEffects3)),
                    static_cast<unsigned>(sizeof(APOInitBaseStruct)), pbyData ? L"non nul" : L"nul",
                    hasBase ? declaredSize : 0, hasBase ? clsidText : L"(absent)");
        trace::LineHr(hr,
                      L"#%u Initialize : structure %s (initStruct %u), découverte %d, mode %s, logiciel %u/%u, "
                      L"propriétés sortie %s, propriétés effets %s, fournisseur de services %s ; sortie retenue %s%s",
                      m_id, recognized, initStruct, discovery ? 1 : 0, modeText, softwareIoDevice, softwareIoConnector,
                      endpointProperties ? L"oui" : L"non", effectsProperties ? L"oui" : L"non",
                      serviceProvider ? L"oui" : L"non", endpointId[0] ? endpointId : L"(aucune)",
                      hasDevice ? L" (IMMDevice)" : L"");
    }
    return hr;
}

STDMETHODIMP OpticalVolumeApo::IsInputFormatSupported(IAudioMediaType* pOppositeFormat,
                                                      IAudioMediaType* pRequestedInputFormat,
                                                      IAudioMediaType** ppSupportedInputFormat)
{
    const HRESULT hr = CheckFormatSupported(pOppositeFormat, pRequestedInputFormat, ppSupportedInputFormat);
    TraceFormatQuery(L"IsInputFormatSupported", pOppositeFormat, pRequestedInputFormat, ppSupportedInputFormat, hr);
    return hr;
}

STDMETHODIMP OpticalVolumeApo::IsOutputFormatSupported(IAudioMediaType* pOppositeFormat,
                                                       IAudioMediaType* pRequestedOutputFormat,
                                                       IAudioMediaType** ppSupportedOutputFormat)
{
    const HRESULT hr = CheckFormatSupported(pOppositeFormat, pRequestedOutputFormat, ppSupportedOutputFormat);
    TraceFormatQuery(L"IsOutputFormatSupported", pOppositeFormat, pRequestedOutputFormat, ppSupportedOutputFormat, hr);
    return hr;
}

STDMETHODIMP OpticalVolumeApo::GetInputChannelCount(UINT32* pu32ChannelCount)
{
    if (!pu32ChannelCount)
    {
        trace::LineHr(E_POINTER, L"#%u GetInputChannelCount", m_id);
        return E_POINTER;
    }
    AcquireSRWLockShared(&m_lock);
    const bool locked = m_locked.load();
    const UINT32 channels = m_channels;
    ReleaseSRWLockShared(&m_lock);
    const HRESULT hr = locked ? S_OK : APOERR_NOT_INITIALIZED;
    if (locked) *pu32ChannelCount = channels;
    trace::LineHr(hr, L"#%u GetInputChannelCount (%u canaux, verrouillé %d)", m_id, channels, locked ? 1 : 0);
    return hr;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObjectRT
//
// Temps réel strict (section 6.3) : ni allocation, ni verrou, ni appel système, ni COM,
// ni journal. Seulement des lectures et écritures atomiques, de l'arithmétique et
// memcpy/memset sur les tampons du moteur.

void STDMETHODCALLTYPE OpticalVolumeApo::APOProcess(UINT32 u32NumInputConnections,
                                                    APO_CONNECTION_PROPERTY** ppInputConnections,
                                                    UINT32 u32NumOutputConnections,
                                                    APO_CONNECTION_PROPERTY** ppOutputConnections)
{
    // 1. Conditions d'entrée (chaque refus est compté pour le diagnostic).
    if (!m_locked.load(std::memory_order_acquire))
    {
        NoteProcessIgnored(kIgnoredNotLocked);
        return;
    }
    if (u32NumInputConnections != 1 || u32NumOutputConnections != 1)
    {
        NoteProcessIgnored(kIgnoredConnectionCount);
        return;
    }
    if (!ppInputConnections || !ppOutputConnections)
    {
        NoteProcessIgnored(kIgnoredNullConnection);
        return;
    }
    APO_CONNECTION_PROPERTY* in = ppInputConnections[0];
    APO_CONNECTION_PROPERTY* out = ppOutputConnections[0];
    if (!in || !out)
    {
        NoteProcessIgnored(kIgnoredNullConnection);
        return;
    }
    const float* src = reinterpret_cast<const float*>(in->pBuffer);
    float* dst = reinterpret_cast<float*>(out->pBuffer);
    if (!src || !dst)
    {
        NoteProcessIgnored(kIgnoredNullBuffer);
        return;
    }
    // Diagnostic : premier tampon et nombre d'appels, relus hors temps réel.
    if (m_shared->processCalls.fetch_add(1, std::memory_order_relaxed) == 0)
    {
        m_shared->firstBufferFlags.store(static_cast<uint32_t>(in->u32BufferFlags), std::memory_order_relaxed);
        m_shared->firstBufferFrames.store(in->u32ValidFrameCount, std::memory_order_relaxed);
    }

    // 2. Nombre de trames borné par le maximum annoncé au verrouillage.
    const UINT32 frames = in->u32ValidFrameCount < m_maxFrames ? in->u32ValidFrameCount : m_maxFrames;
    const float target = ClampGain(m_shared->targetGain.load(std::memory_order_relaxed));

    // 3. Tampon silencieux : on propage le drapeau sans écrire, la rampe saute à la cible.
    if (in->u32BufferFlags == BUFFER_SILENT)
    {
        m_shared->processSilentCalls.fetch_add(1, std::memory_order_relaxed);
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
    if (trace::Enabled())
    {
        trace::Line(L"#%u LockForProcess : %u entrée(s), %u sortie(s)", m_id, u32NumInputConnections,
                    u32NumOutputConnections);
        TraceConnections(L"entrée", u32NumInputConnections, ppInputConnections);
        TraceConnections(L"sortie", u32NumOutputConnections, ppOutputConnections);
    }

    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;
    UNCOMPRESSEDAUDIOFORMAT inFormat = {};
    UNCOMPRESSEDAUDIOFORMAT outFormat = {};
    const APO_CONNECTION_DESCRIPTOR* in = nullptr;
    const APO_CONNECTION_DESCRIPTOR* out = nullptr;
    const wchar_t* refusal = L"";
    HRESULT hrWorker = S_FALSE; // S_FALSE : fil non démarré par cet appel
    bool seeded = false;
    bool relock = false;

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
        if (!ReadUncompressedFormat(in->pFormat, &inFormat) || !ReadUncompressedFormat(out->pFormat, &outFormat))
            refusal = L"format illisible ou compressé";
        else if (!IsWithinEngineLimits(inFormat) || !IsWithinEngineLimits(outFormat))
            refusal = L"canaux ou fréquence hors bornes";
        else if (!IsFloat32(inFormat) || !IsFloat32(outFormat))
            refusal = L"format non float32";
        else if (inFormat.dwSamplesPerFrame != outFormat.dwSamplesPerFrame)
            refusal = L"canaux différents entre entrée et sortie";
        else if (FramesPerSecond(inFormat) != FramesPerSecond(outFormat))
            refusal = L"fréquences différentes entre entrée et sortie";
        if (refusal[0] != L'\0') hr = APOERR_INVALID_CONNECTION_FORMAT;
    }

    if (SUCCEEDED(hr))
    {
        m_channels = inFormat.dwSamplesPerFrame;
        m_sampleRate = FramesPerSecond(inFormat);
        // u32MaxFrameCount nul d'un côté : l'autre fait foi. Nul des deux côtés : pas de
        // borne propre, le moteur garantit u32ValidFrameCount <= taille de ses tampons.
        UINT32 inMax = in->u32MaxFrameCount;
        UINT32 outMax = out->u32MaxFrameCount;
        if (inMax == 0) inMax = outMax;
        if (outMax == 0) outMax = inMax;
        m_maxFrames = inMax < outMax ? inMax : outMax;
        if (m_maxFrames == 0) m_maxFrames = 0xFFFFFFFFu;
        const float rampFrames = static_cast<float>(m_sampleRate) * kRampMs / 1000.0f + 0.5f;
        m_rampFrames = rampFrames >= 1.0f ? static_cast<UINT32>(rampFrames) : 1;

        if (!m_everLocked)
        {
            m_everLocked = true;
            // Plafond lu ici, hors temps réel, avant le fil de travail et avant le gain de
            // départ : une notification de volume, reçue avant ou juste après le verrouillage,
            // ne publie jamais une cible sans plafond. Le fil surveille ensuite la clé.
            if (!m_discoveryOnly && m_endpointGuid[0] != L'\0')
                m_shared->SetCeiling(ReadCeilingTenths(m_endpointGuid));
            // Jamais de démarrage à plein volume : silence, ou dernier gain connu de la sortie
            // s'il est récent (reconstruction du graphe) ; sinon le volume a pu changer.
            float cached = 0.0f;
            if (!m_discoveryOnly && GainCacheLookup(m_endpointId, &cached, GetTimings().cacheMaxAgeMs))
                m_shared->SeedFromCache(cached);
            seeded = m_shared->seededFromCache.load() != 0;
            m_gain = seeded ? ClampGain(m_shared->targetGain.load()) : 0.0f;

            if (!m_discoveryOnly && !m_workerStarted)
            {
                m_workerStarted = true;
                WorkerParams params;
                params.shared = m_shared;
                params.endpoint = m_endpoint;
                params.endpointId = m_endpointId;
                params.endpointGuid = m_endpointGuid;
                params.initStruct = m_initStruct;
                params.instanceId = m_id;
                GetSystemTimeAsFileTime(&params.loadedUtc);
                params.lockTick = GetTickCount64();
                hrWorker = StartVolumeWorker(params, &m_workerThread);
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
            relock = true;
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

    const UINT32 channels = m_channels;
    const UINT32 sampleRate = m_sampleRate;
    const UINT32 maxFrames = m_maxFrames;
    const UINT32 rampFramesValue = m_rampFrames;
    const bool discoveryOnly = m_discoveryOnly;
    const float startGain = m_gain;
    ReleaseSRWLockExclusive(&m_lock);

    if (trace::Enabled())
    {
        if (SUCCEEDED(hr))
        {
            trace::LineHr(hr,
                          L"#%u LockForProcess : verrouillé, %u canaux, %u Hz, max %u trames, rampe %u trames, "
                          L"gain de départ %.1f dB%s%s%s",
                          m_id, channels, sampleRate, maxFrames, rampFramesValue, GainDb(startGain),
                          seeded ? L" (cache)" : L"", discoveryOnly ? L", instance de découverte (pas de fil)" : L"",
                          relock ? L", reverrouillage : relecture demandée" : L"");
            if (hrWorker != S_FALSE) trace::LineHr(hrWorker, L"#%u LockForProcess : démarrage du fil de travail", m_id);
        }
        else
        {
            trace::LineHr(hr, L"#%u LockForProcess refusé%s%s", m_id, refusal[0] ? L" : " : L"", refusal);
        }
    }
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
    trace::LineHr(hr, L"#%u UnlockForProcess", m_id);
    if (SUCCEEDED(hr)) TraceProcessStats(L"UnlockForProcess");
    return hr;
}

// ---------------------------------------------------------------------------
// IAudioSystemEffects2 / IAudioSystemEffects3 : aucun effet contrôlable en v1.

STDMETHODIMP OpticalVolumeApo::GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event)
{
    HRESULT hr = S_OK;
    if (!ppEffectsIds || !pcEffects)
    {
        hr = E_POINTER;
    }
    else
    {
        // L'événement n'est pas conservé.
        *ppEffectsIds = nullptr;
        *pcEffects = 0;
    }
    trace::LineHr(hr, L"#%u GetEffectsList (0 effet, événement %s)", m_id, Event ? L"non nul" : L"nul");
    return hr;
}

STDMETHODIMP OpticalVolumeApo::GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT** effects, UINT* numEffects,
                                                                HANDLE event)
{
    HRESULT hr = S_OK;
    if (!effects || !numEffects)
    {
        hr = E_POINTER;
    }
    else
    {
        *effects = nullptr;
        *numEffects = 0;
    }
    trace::LineHr(hr, L"#%u GetControllableSystemEffectsList (0 effet, événement %s)", m_id,
                  event ? L"non nul" : L"nul");
    return hr;
}

STDMETHODIMP OpticalVolumeApo::SetAudioSystemEffectState(GUID effectId, AUDIO_SYSTEMEFFECT_STATE state)
{
    // Aucun effet contrôlable n'est annoncé : un identifiant reçu ici est inconnu.
    if (trace::Enabled())
    {
        wchar_t effect[40] = {};
        trace::FormatGuid(effectId, effect, ARRAYSIZE(effect));
        trace::LineHr(E_INVALIDARG, L"#%u SetAudioSystemEffectState(%s, état %d)", m_id, effect,
                      static_cast<int>(state));
    }
    return E_INVALIDARG;
}

// ---------------------------------------------------------------------------
// IAudioProcessingObjectNotifications / IAudioProcessingObjectNotifications2

STDMETHODIMP OpticalVolumeApo::GetApoNotificationRegistrationInfo(APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                                  DWORD* count)
{
    trace::Line(L"#%u GetApoNotificationRegistrationInfo (v1)", m_id);
    return GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE_SYSTEM_EFFECTS_PROPERTY_CHANGE,
                                               apoNotifications, count);
}

STDMETHODIMP OpticalVolumeApo::GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE maxApoNotificationTypeSupported,
                                                                   APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                                   DWORD* count)
{
    if (!apoNotifications || !count)
    {
        trace::LineHr(E_POINTER, L"#%u GetApoNotificationRegistrationInfo2", m_id);
        return E_POINTER;
    }
    *apoNotifications = nullptr;
    *count = 0;

    AcquireSRWLockShared(&m_lock);
    HRESULT hr = S_OK;
    APO_NOTIFICATION_TYPE registered = APO_NOTIFICATION_TYPE_NONE;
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
            registered = descriptor->type;
            *apoNotifications = descriptor;
            *count = 1;
        }
    }
    const bool discoveryOnly = m_discoveryOnly;
    const bool hasDevice = m_endpoint != nullptr;
    ReleaseSRWLockShared(&m_lock);

    if (trace::Enabled())
    {
        if (registered != APO_NOTIFICATION_TYPE_NONE)
            trace::LineHr(hr, L"#%u GetApoNotificationRegistrationInfo2(type max %d) : 1 descripteur %s sur %s", m_id,
                          static_cast<int>(maxApoNotificationTypeSupported), NotificationTypeName(registered),
                          m_endpointId);
        else
            trace::LineHr(hr, L"#%u GetApoNotificationRegistrationInfo2(type max %d) : 0 descripteur (%s)", m_id,
                          static_cast<int>(maxApoNotificationTypeSupported),
                          discoveryOnly ? L"instance de découverte" : (hasDevice ? L"échec" : L"aucun IMMDevice"));
    }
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
// seulement des écritures atomiques et un réveil du fil de travail. Les premières
// notifications sont consignées (journal borné).
void STDMETHODCALLTYPE OpticalVolumeApo::HandleNotification(APO_NOTIFICATION* apoNotification)
{
    const bool traceThis = trace::Enabled() &&
                           m_shared->tracedNotifications.fetch_add(1) < kMaxTracedNotifications;
    if (!apoNotification || !m_endpoint || m_discoveryOnly)
    {
        if (traceThis)
            trace::Line(L"#%u HandleNotification ignorée (notification %s, sortie %s, découverte %d)", m_id,
                        apoNotification ? L"non nulle" : L"nulle", m_endpoint ? L"connue" : L"inconnue",
                        m_discoveryOnly ? 1 : 0);
        return;
    }

    VolumeNotification n = {};
    if (!ExtractVolumeNotification(apoNotification, &n))
    {
        if (traceThis)
            trace::Line(L"#%u HandleNotification ignorée (type %d %s ou données illisibles)", m_id,
                        static_cast<int>(n.type), NotificationTypeName(n.type));
        return;
    }
    if (!IsOurEndpoint(n.endpoint))
    {
        if (traceThis)
            trace::Line(L"#%u HandleNotification %s ignorée : autre sortie", m_id, NotificationTypeName(n.type));
        return;
    }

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
    if (traceThis)
        trace::Line(L"#%u HandleNotification %s : sourdine %d, scalaire %.4f, maître %.2f dB, max %.2f dB -> gain cible "
                    L"%.1f dB",
                    m_id, NotificationTypeName(n.type), n.muted ? 1 : 0, static_cast<double>(n.scalar),
                    static_cast<double>(n.masterDb), static_cast<double>(n.maxDb),
                    GainDb(m_shared->targetGain.load()));
}

} // namespace ov
