// Faux objets Core Audio du banc (section 13.1 du document de conception).
// Ils sont appelés depuis le fil du test, le fil de travail de l'APO et le fil
// des notifications : tout état modifiable est protégé (SRWLOCK ou atomiques).
#include "Fakes.h"

#include <cstdarg>
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <new>

namespace bench {

std::atomic<long> g_liveFakes{ 0 };

// ---------------------------------------------------------------------------
// FakeEndpointVolume
// ---------------------------------------------------------------------------
FakeEndpointVolume::FakeEndpointVolume() { ++g_liveFakes; }

FakeEndpointVolume::~FakeEndpointVolume()
{
    if (m_callback) m_callback->Release();
    --g_liveFakes;
}

void FakeEndpointVolume::Set(float masterDb, float scalar, bool muted)
{
    AcquireSRWLockExclusive(&m_lock);
    m_masterDb = masterDb;
    m_scalar = scalar;
    m_muted = muted;
    ReleaseSRWLockExclusive(&m_lock);
}

void FakeEndpointVolume::SetRange(float minDb, float maxDb, float incDb)
{
    AcquireSRWLockExclusive(&m_lock);
    m_minDb = minDb;
    m_maxDb = maxDb;
    m_incDb = incDb;
    ReleaseSRWLockExclusive(&m_lock);
}

void FakeEndpointVolume::SetFailGetters(bool fail)
{
    AcquireSRWLockExclusive(&m_lock);
    m_failGetters = fail;
    ReleaseSRWLockExclusive(&m_lock);
}

void FakeEndpointVolume::SetFailRegister(bool fail)
{
    AcquireSRWLockExclusive(&m_lock);
    m_failRegister = fail;
    ReleaseSRWLockExclusive(&m_lock);
}

IAudioEndpointVolumeCallback* FakeEndpointVolume::GetCallback()
{
    AcquireSRWLockShared(&m_lock);
    IAudioEndpointVolumeCallback* cb = m_callback;
    if (cb) cb->AddRef();
    ReleaseSRWLockShared(&m_lock);
    return cb;
}

STDMETHODIMP FakeEndpointVolume::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioEndpointVolume)) {
        *ppv = static_cast<IAudioEndpointVolume*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) FakeEndpointVolume::AddRef() { return ++m_ref; }

STDMETHODIMP_(ULONG) FakeEndpointVolume::Release()
{
    ULONG r = --m_ref;
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP FakeEndpointVolume::RegisterControlChangeNotify(IAudioEndpointVolumeCallback* pNotify)
{
    ++m_registerCalls;
    if (!pNotify) return E_POINTER;
    AcquireSRWLockExclusive(&m_lock);
    HRESULT hr = S_OK;
    if (m_failRegister) {
        hr = E_FAIL;
    } else {
        pNotify->AddRef();
        IAudioEndpointVolumeCallback* old = m_callback;
        m_callback = pNotify;
        if (old) old->Release();
    }
    ReleaseSRWLockExclusive(&m_lock);
    return hr;
}

STDMETHODIMP FakeEndpointVolume::UnregisterControlChangeNotify(IAudioEndpointVolumeCallback* pNotify)
{
    ++m_unregisterCalls;
    if (!pNotify) return E_POINTER;
    IAudioEndpointVolumeCallback* toRelease = nullptr;
    AcquireSRWLockExclusive(&m_lock);
    if (m_callback == pNotify) {
        toRelease = m_callback;
        m_callback = nullptr;
    }
    ReleaseSRWLockExclusive(&m_lock);
    // Libération hors verrou : le destructeur du rappel peut rappeler le faux objet.
    if (toRelease) toRelease->Release();
    return S_OK;
}

STDMETHODIMP FakeEndpointVolume::GetChannelCount(UINT* pnChannelCount)
{
    if (!pnChannelCount) return E_POINTER;
    *pnChannelCount = 2;
    return S_OK;
}

STDMETHODIMP FakeEndpointVolume::SetMasterVolumeLevel(float, LPCGUID) { return E_NOTIMPL; }
STDMETHODIMP FakeEndpointVolume::SetMasterVolumeLevelScalar(float, LPCGUID) { return E_NOTIMPL; }

STDMETHODIMP FakeEndpointVolume::GetMasterVolumeLevel(float* pfLevelDB)
{
    ++m_getLevelCalls;
    if (!pfLevelDB) return E_POINTER;
    AcquireSRWLockShared(&m_lock);
    HRESULT hr = m_failGetters ? E_FAIL : S_OK;
    if (SUCCEEDED(hr)) *pfLevelDB = m_masterDb;
    ReleaseSRWLockShared(&m_lock);
    return hr;
}

STDMETHODIMP FakeEndpointVolume::GetMasterVolumeLevelScalar(float* pfLevel)
{
    if (!pfLevel) return E_POINTER;
    AcquireSRWLockShared(&m_lock);
    HRESULT hr = m_failGetters ? E_FAIL : S_OK;
    if (SUCCEEDED(hr)) *pfLevel = m_scalar;
    ReleaseSRWLockShared(&m_lock);
    return hr;
}

STDMETHODIMP FakeEndpointVolume::SetChannelVolumeLevel(UINT, float, LPCGUID) { return E_NOTIMPL; }
STDMETHODIMP FakeEndpointVolume::SetChannelVolumeLevelScalar(UINT, float, LPCGUID) { return E_NOTIMPL; }

STDMETHODIMP FakeEndpointVolume::GetChannelVolumeLevel(UINT nChannel, float* pfLevelDB)
{
    if (!pfLevelDB) return E_POINTER;
    if (nChannel >= 2) return E_INVALIDARG;
    // Balance neutre : volumes par canal égaux au maître.
    return GetMasterVolumeLevel(pfLevelDB);
}

STDMETHODIMP FakeEndpointVolume::GetChannelVolumeLevelScalar(UINT nChannel, float* pfLevel)
{
    if (!pfLevel) return E_POINTER;
    if (nChannel >= 2) return E_INVALIDARG;
    return GetMasterVolumeLevelScalar(pfLevel);
}

STDMETHODIMP FakeEndpointVolume::SetMute(BOOL, LPCGUID) { return E_NOTIMPL; }

STDMETHODIMP FakeEndpointVolume::GetMute(BOOL* pbMute)
{
    if (!pbMute) return E_POINTER;
    AcquireSRWLockShared(&m_lock);
    HRESULT hr = m_failGetters ? E_FAIL : S_OK;
    if (SUCCEEDED(hr)) *pbMute = m_muted ? TRUE : FALSE;
    ReleaseSRWLockShared(&m_lock);
    return hr;
}

STDMETHODIMP FakeEndpointVolume::GetVolumeStepInfo(UINT* pnStep, UINT* pnStepCount)
{
    if (!pnStep || !pnStepCount) return E_POINTER;
    *pnStep = 0;
    *pnStepCount = 65;
    return S_OK;
}

STDMETHODIMP FakeEndpointVolume::VolumeStepUp(LPCGUID) { return E_NOTIMPL; }
STDMETHODIMP FakeEndpointVolume::VolumeStepDown(LPCGUID) { return E_NOTIMPL; }

STDMETHODIMP FakeEndpointVolume::QueryHardwareSupport(DWORD* pdwHardwareSupportMask)
{
    if (!pdwHardwareSupportMask) return E_POINTER;
    *pdwHardwareSupportMask = 0x3; // volume et sourdine matériels, comme l'adaptateur réel
    return S_OK;
}

STDMETHODIMP FakeEndpointVolume::GetVolumeRange(float* pflVolumeMindB, float* pflVolumeMaxdB,
                                                float* pflVolumeIncrementdB)
{
    if (!pflVolumeMindB || !pflVolumeMaxdB || !pflVolumeIncrementdB) return E_POINTER;
    AcquireSRWLockShared(&m_lock);
    HRESULT hr = m_failGetters ? E_FAIL : S_OK;
    if (SUCCEEDED(hr)) {
        *pflVolumeMindB = m_minDb;
        *pflVolumeMaxdB = m_maxDb;
        *pflVolumeIncrementdB = m_incDb;
    }
    ReleaseSRWLockShared(&m_lock);
    return hr;
}

// ---------------------------------------------------------------------------
// FakeMMDevice
// ---------------------------------------------------------------------------
FakeMMDevice::FakeMMDevice(const wchar_t* id, FakeEndpointVolume* volume)
    : m_id(id), m_volume(volume), m_activateHr(volume ? S_OK : E_FAIL)
{
    if (m_volume) m_volume->AddRef();
    ++g_liveFakes;
}

FakeMMDevice::~FakeMMDevice()
{
    if (m_volume) m_volume->Release();
    --g_liveFakes;
}

void FakeMMDevice::SetActivateResult(HRESULT hr) { m_activateHr = hr; }

STDMETHODIMP FakeMMDevice::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMMDevice)) {
        *ppv = static_cast<IMMDevice*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) FakeMMDevice::AddRef() { return ++m_ref; }

STDMETHODIMP_(ULONG) FakeMMDevice::Release()
{
    ULONG r = --m_ref;
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP FakeMMDevice::Activate(REFIID iid, DWORD, PROPVARIANT*, void** ppInterface)
{
    ++m_activateCalls;
    if (!ppInterface) return E_POINTER;
    *ppInterface = nullptr;
    HANDLE gate = m_activateGate.load();
    if (gate) WaitForSingleObject(gate, INFINITE);
    HRESULT hr = m_activateHr.load();
    if (FAILED(hr)) return hr;
    if (iid == __uuidof(IAudioEndpointVolume) && m_volume) {
        m_volume->AddRef();
        *ppInterface = static_cast<IAudioEndpointVolume*>(m_volume);
        return S_OK;
    }
    return E_NOINTERFACE;
}

STDMETHODIMP FakeMMDevice::OpenPropertyStore(DWORD, IPropertyStore** ppProperties)
{
    if (ppProperties) *ppProperties = nullptr;
    return E_NOTIMPL;
}

STDMETHODIMP FakeMMDevice::GetId(LPWSTR* ppstrId)
{
    if (!ppstrId) return E_POINTER;
    size_t bytes = (m_id.size() + 1) * sizeof(wchar_t);
    auto* p = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!p) return E_OUTOFMEMORY;
    memcpy(p, m_id.c_str(), bytes);
    *ppstrId = p;
    return S_OK;
}

STDMETHODIMP FakeMMDevice::GetState(DWORD* pdwState)
{
    if (!pdwState) return E_POINTER;
    *pdwState = DEVICE_STATE_ACTIVE;
    return S_OK;
}

// ---------------------------------------------------------------------------
// FakeMMDeviceCollection
// ---------------------------------------------------------------------------
FakeMMDeviceCollection::FakeMMDeviceCollection() { ++g_liveFakes; }

FakeMMDeviceCollection::~FakeMMDeviceCollection()
{
    for (IMMDevice* d : m_devices) d->Release();
    --g_liveFakes;
}

void FakeMMDeviceCollection::Add(IMMDevice* device)
{
    device->AddRef();
    m_devices.push_back(device);
}

STDMETHODIMP FakeMMDeviceCollection::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IMMDeviceCollection)) {
        *ppv = static_cast<IMMDeviceCollection*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) FakeMMDeviceCollection::AddRef() { return ++m_ref; }

STDMETHODIMP_(ULONG) FakeMMDeviceCollection::Release()
{
    ULONG r = --m_ref;
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP FakeMMDeviceCollection::GetCount(UINT* pcDevices)
{
    if (!pcDevices) return E_POINTER;
    *pcDevices = static_cast<UINT>(m_devices.size());
    return S_OK;
}

STDMETHODIMP FakeMMDeviceCollection::Item(UINT nDevice, IMMDevice** ppDevice)
{
    if (!ppDevice) return E_POINTER;
    *ppDevice = nullptr;
    if (nDevice >= m_devices.size()) return E_INVALIDARG;
    m_devices[nDevice]->AddRef();
    *ppDevice = m_devices[nDevice];
    return S_OK;
}

// ---------------------------------------------------------------------------
// FakeAudioMediaType
// ---------------------------------------------------------------------------
FakeAudioMediaType::FakeAudioMediaType(SampleKind kind, UINT32 channels, UINT32 sampleRate) : m_kind(kind)
{
    ++g_liveFakes;
    WAVEFORMATEX& f = m_wfx.Format;
    if (kind == SampleKind::Compressed) {
        // AC-3 sur S/PDIF : format compressé typique d'une sortie optique.
        f.wFormatTag = 0x0092; // WAVE_FORMAT_DOLBY_AC3_SPDIF
        f.nChannels = 2;
        f.nSamplesPerSec = sampleRate;
        f.wBitsPerSample = 16;
        f.nBlockAlign = 4;
        f.nAvgBytesPerSec = sampleRate * 4;
        f.cbSize = 0;
        return;
    }
    WORD bits = 32;
    GUID sub = kSubtypeIeeeFloat;
    if (kind == SampleKind::Int16) {
        bits = 16;
        sub = kSubtypePcm;
    } else if (kind == SampleKind::Float64) {
        bits = 64;
    }
    f.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    f.nChannels = static_cast<WORD>(channels);
    f.nSamplesPerSec = sampleRate;
    f.wBitsPerSample = bits;
    f.nBlockAlign = static_cast<WORD>(channels * (bits / 8));
    f.nAvgBytesPerSec = sampleRate * f.nBlockAlign;
    f.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
    m_wfx.Samples.wValidBitsPerSample = bits;
    m_wfx.dwChannelMask = (channels >= 1 && channels <= 18) ? ((1u << channels) - 1u) : 0u;
    m_wfx.SubFormat = sub;
}

FakeAudioMediaType::~FakeAudioMediaType() { --g_liveFakes; }

STDMETHODIMP FakeAudioMediaType::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioMediaType)) {
        *ppv = static_cast<IAudioMediaType*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) FakeAudioMediaType::AddRef() { return ++m_ref; }

STDMETHODIMP_(ULONG) FakeAudioMediaType::Release()
{
    ULONG r = --m_ref;
    if (r == 0) delete this;
    return r;
}

STDMETHODIMP FakeAudioMediaType::IsCompressedFormat(BOOL* pfCompressed)
{
    if (!pfCompressed) return E_POINTER;
    *pfCompressed = (m_kind == SampleKind::Compressed) ? TRUE : FALSE;
    return S_OK;
}

STDMETHODIMP FakeAudioMediaType::IsEqual(IAudioMediaType* pIAudioType, DWORD* pdwFlags)
{
    if (!pIAudioType || !pdwFlags) return E_POINTER;
    *pdwFlags = 0;
    const WAVEFORMATEX* other = pIAudioType->GetAudioFormat();
    if (!other) return S_OK;
    const WAVEFORMATEX* mine = &m_wfx.Format;
    if (other->wFormatTag == mine->wFormatTag) *pdwFlags |= AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES;
    size_t sizeMine = sizeof(WAVEFORMATEX) + mine->cbSize;
    size_t sizeOther = sizeof(WAVEFORMATEX) + other->cbSize;
    if (sizeMine == sizeOther && memcmp(mine, other, sizeMine) == 0) {
        *pdwFlags |= AUDIOMEDIATYPE_EQUAL_FORMAT_DATA | AUDIOMEDIATYPE_EQUAL_FORMAT_USER_DATA;
    }
    return S_OK;
}

const WAVEFORMATEX* STDMETHODCALLTYPE FakeAudioMediaType::GetAudioFormat() { return &m_wfx.Format; }

STDMETHODIMP FakeAudioMediaType::GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* p)
{
    if (!p) return E_POINTER;
    if (m_kind == SampleKind::Compressed) return E_FAIL;
    p->guidFormatType = m_wfx.SubFormat;
    p->dwSamplesPerFrame = m_wfx.Format.nChannels;
    p->dwBytesPerSampleContainer = m_wfx.Format.wBitsPerSample / 8u;
    p->dwValidBitsPerSample = m_wfx.Samples.wValidBitsPerSample;
    p->fFramesPerSecond = static_cast<FLOAT>(m_wfx.Format.nSamplesPerSec);
    p->dwChannelMask = m_wfx.dwChannelMask;
    return S_OK;
}

ComPtr<FakeAudioMediaType> MakeFormat(SampleKind kind, UINT32 channels, UINT32 sampleRate)
{
    ComPtr<FakeAudioMediaType> p;
    p.Attach(new FakeAudioMediaType(kind, channels, sampleRate));
    return p;
}

// ---------------------------------------------------------------------------
// Notifications fabriquées
// ---------------------------------------------------------------------------
namespace {

size_t Data1Size(UINT channels)
{
    return offsetof(AUDIO_VOLUME_NOTIFICATION_DATA, afChannelVolumes) + sizeof(float) * (channels ? channels : 1);
}

size_t Data2Size(UINT channels)
{
    return offsetof(AUDIO_VOLUME_NOTIFICATION_DATA2, channelVolumesInDb) + sizeof(float) * (channels ? channels : 1);
}

void FillData1(AUDIO_VOLUME_NOTIFICATION_DATA* d, bool muted, float scalar, UINT channels)
{
    d->guidEventContext = GUID_NULL;
    d->bMuted = muted ? TRUE : FALSE;
    d->fMasterVolume = scalar;
    d->nChannels = channels;
    // Balance neutre : volume par canal (scalaire) = 1.
    for (UINT c = 0; c < channels; ++c) d->afChannelVolumes[c] = 1.0f;
}

} // namespace

VolumeNotification VolumeNotification::MakeV2(IMMDevice* endpoint, bool muted, float scalar, float masterDb,
                                               float maxDb, UINT channels)
{
    VolumeNotification n;
    n.m_data1.assign((Data1Size(channels) + 7) / 8, 0);
    n.m_data2.assign((Data2Size(channels) + 7) / 8, 0);
    auto* d1 = reinterpret_cast<AUDIO_VOLUME_NOTIFICATION_DATA*>(n.m_data1.data());
    auto* d2 = reinterpret_cast<AUDIO_VOLUME_NOTIFICATION_DATA2*>(n.m_data2.data());
    FillData1(d1, muted, scalar, channels);
    d2->notificationData = d1;
    d2->masterVolumeInDb = masterDb;
    d2->volumeMinInDb = -64.0f;
    d2->volumeMaxInDb = maxDb;
    d2->volumeIncrementInDb = 1.0f;
    d2->step = 0;
    d2->stepCount = 65;
    // Volumes par canal absolus égaux au maître (balance neutre).
    for (UINT c = 0; c < channels; ++c) d2->channelVolumesInDb[c] = masterDb;
    n.m_notification.type = APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2;
    n.m_notification.audioEndpointVolumeChange2.endpoint = endpoint;
    n.m_notification.audioEndpointVolumeChange2.volume = d2;
    return n;
}

VolumeNotification VolumeNotification::MakeV1(IMMDevice* endpoint, bool muted, float scalar, UINT channels)
{
    VolumeNotification n;
    n.m_data1.assign((Data1Size(channels) + 7) / 8, 0);
    auto* d1 = reinterpret_cast<AUDIO_VOLUME_NOTIFICATION_DATA*>(n.m_data1.data());
    FillData1(d1, muted, scalar, channels);
    n.m_notification.type = APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME;
    n.m_notification.audioEndpointVolumeChange.endpoint = endpoint;
    n.m_notification.audioEndpointVolumeChange.volume = d1;
    return n;
}

CallbackData::CallbackData(bool muted, float scalar, UINT channels)
{
    m_data.assign((Data1Size(channels) + 7) / 8, 0);
    FillData1(Get(), muted, scalar, channels);
}

// ---------------------------------------------------------------------------
// Utilitaires
// ---------------------------------------------------------------------------
void TestContext::Fail(const char* format, ...)
{
    char buf[1024];
    va_list args;
    va_start(args, format);
    vsnprintf(buf, sizeof(buf), format, args);
    va_end(args);
    if (m_failures == 0) m_first = buf;
    ++m_failures;
}

void TestContext::Info(const char* format, ...)
{
    char buf[1024];
    va_list args;
    va_start(args, format);
    vsnprintf(buf, sizeof(buf), format, args);
    va_end(args);
    m_infos.emplace_back(buf);
}

std::string Narrow(const std::wstring& s)
{
    if (s.empty()) return std::string();
    int n = WideCharToMultiByte(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<size_t>(n), '\0');
    WideCharToMultiByte(CP_UTF8, 0, s.c_str(), static_cast<int>(s.size()), &out[0], n, nullptr, nullptr);
    return out;
}

std::string HrText(HRESULT hr)
{
    char buf[16];
    snprintf(buf, sizeof(buf), "0x%08X", static_cast<unsigned>(hr));
    return buf;
}

} // namespace bench
