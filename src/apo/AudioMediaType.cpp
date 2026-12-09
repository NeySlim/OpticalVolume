#include "AudioMediaType.h"

#include <audioenginebaseapo.h>
#include <cstring>
#include <new>

#include "VolumeShared.h"

namespace ov {

namespace {

// KSDATAFORMAT_SUBTYPE_IEEE_FLOAT {00000003-0000-0010-8000-00AA00389B71}, recopié ici pour
// ne pas dépendre de ksmedia.h.
constexpr GUID kSubtypeIeeeFloat =
    { 0x00000003, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };

// Taille utile d'un WAVEFORMATEX (en-tête + octets supplémentaires). Un format PCM peut
// être un PCMWAVEFORMAT sans champ cbSize : on ne compare alors que les 16 premiers octets.
size_t FormatBytes(const WAVEFORMATEX* format)
{
    if (format->wFormatTag == WAVE_FORMAT_PCM) return sizeof(WAVEFORMATEX) - sizeof(WORD);
    return sizeof(WAVEFORMATEX) + format->cbSize;
}

} // namespace

AudioMediaType::AudioMediaType()
{
    g_objectCount.fetch_add(1);
}

AudioMediaType::~AudioMediaType()
{
    g_objectCount.fetch_sub(1);
}

HRESULT AudioMediaType::CreateFloat32(UINT32 channels, UINT32 framesPerSecond, DWORD channelMask,
                                      IAudioMediaType** result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    if (channels < AUDIO_MIN_CHANNELS || channels > AUDIO_MAX_CHANNELS) return E_INVALIDARG;

    AudioMediaType* type = new (std::nothrow) AudioMediaType();
    if (!type) return E_OUTOFMEMORY;

    WAVEFORMATEXTENSIBLE& f = type->m_format;
    f.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    f.Format.nChannels = static_cast<WORD>(channels);
    f.Format.nSamplesPerSec = framesPerSecond;
    f.Format.nBlockAlign = static_cast<WORD>(channels * sizeof(float));
    f.Format.nAvgBytesPerSec = framesPerSecond * f.Format.nBlockAlign;
    f.Format.wBitsPerSample = 32;
    f.Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
    f.Samples.wValidBitsPerSample = 32;
    f.dwChannelMask = channelMask;
    f.SubFormat = kSubtypeIeeeFloat;

    *result = type;
    return S_OK;
}

STDMETHODIMP AudioMediaType::QueryInterface(REFIID riid, void** ppv)
{
    if (!ppv) return E_POINTER;
    if (riid == __uuidof(IUnknown) || riid == __uuidof(IAudioMediaType))
    {
        *ppv = static_cast<IAudioMediaType*>(this);
        AddRef();
        return S_OK;
    }
    *ppv = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) AudioMediaType::AddRef()
{
    return m_ref.fetch_add(1) + 1;
}

STDMETHODIMP_(ULONG) AudioMediaType::Release()
{
    const ULONG count = m_ref.fetch_sub(1) - 1;
    if (count == 0) delete this;
    return count;
}

STDMETHODIMP AudioMediaType::IsCompressedFormat(BOOL* pfCompressed)
{
    if (!pfCompressed) return E_POINTER;
    *pfCompressed = FALSE;
    return S_OK;
}

STDMETHODIMP AudioMediaType::IsEqual(IAudioMediaType* pIAudioType, DWORD* pdwFlags)
{
    if (!pIAudioType || !pdwFlags) return E_POINTER;
    *pdwFlags = 0;

    const WAVEFORMATEX* other = pIAudioType->GetAudioFormat();
    if (!other) return S_OK;
    const WAVEFORMATEX* mine = &m_format.Format;

    // Même type : même étiquette et, pour EXTENSIBLE, même sous-type.
    bool sameType = other->wFormatTag == mine->wFormatTag;
    if (sameType && other->wFormatTag == WAVE_FORMAT_EXTENSIBLE)
    {
        sameType = other->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX) &&
                   reinterpret_cast<const WAVEFORMATEXTENSIBLE*>(other)->SubFormat == m_format.SubFormat;
    }
    if (sameType) *pdwFlags |= AUDIOMEDIATYPE_EQUAL_FORMAT_TYPES;

    // Mêmes données : octet pour octet sur toute la structure.
    const size_t otherBytes = FormatBytes(other);
    if (sameType && otherBytes == FormatBytes(mine) && std::memcmp(other, mine, otherBytes) == 0)
    {
        *pdwFlags |= AUDIOMEDIATYPE_EQUAL_FORMAT_DATA;
    }
    return S_OK;
}

const WAVEFORMATEX* STDMETHODCALLTYPE AudioMediaType::GetAudioFormat()
{
    return &m_format.Format;
}

STDMETHODIMP AudioMediaType::GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* pUncompressedAudioFormat)
{
    if (!pUncompressedAudioFormat) return E_POINTER;
    pUncompressedAudioFormat->guidFormatType = m_format.SubFormat;
    pUncompressedAudioFormat->dwSamplesPerFrame = m_format.Format.nChannels;
    pUncompressedAudioFormat->dwBytesPerSampleContainer = m_format.Format.wBitsPerSample / 8;
    pUncompressedAudioFormat->dwValidBitsPerSample = m_format.Samples.wValidBitsPerSample;
    pUncompressedAudioFormat->fFramesPerSecond = static_cast<FLOAT>(m_format.Format.nSamplesPerSec);
    pUncompressedAudioFormat->dwChannelMask = m_format.dwChannelMask;
    return S_OK;
}

// ---------------------------------------------------------------------------
// Validation

bool ReadUncompressedFormat(IAudioMediaType* type, UNCOMPRESSEDAUDIOFORMAT* format)
{
    if (!type || !format) return false;
    BOOL compressed = TRUE;
    if (FAILED(type->IsCompressedFormat(&compressed)) || compressed) return false;
    *format = {};
    return SUCCEEDED(type->GetUncompressedAudioFormat(format));
}

bool IsWithinEngineLimits(const UNCOMPRESSEDAUDIOFORMAT& format)
{
    return format.dwSamplesPerFrame >= AUDIO_MIN_CHANNELS &&
           format.dwSamplesPerFrame <= AUDIO_MAX_CHANNELS &&
           format.fFramesPerSecond >= static_cast<FLOAT>(AUDIO_MIN_FRAMERATE) &&
           format.fFramesPerSecond <= static_cast<FLOAT>(AUDIO_MAX_FRAMERATE); // faux pour NaN
}

bool IsFloat32(const UNCOMPRESSEDAUDIOFORMAT& format)
{
    return format.guidFormatType == kSubtypeIeeeFloat &&
           format.dwBytesPerSampleContainer == 4 &&
           format.dwValidBitsPerSample == 32;
}

UINT32 FramesPerSecond(const UNCOMPRESSEDAUDIOFORMAT& format)
{
    return static_cast<UINT32>(format.fFramesPerSecond + 0.5f);
}

HRESULT CheckFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
                             IAudioMediaType** supported)
{
    if (!requested || !supported) return E_POINTER;

    UNCOMPRESSEDAUDIOFORMAT req = {};
    if (!ReadUncompressedFormat(requested, &req) || !IsWithinEngineLimits(req))
    {
        return APOERR_FORMAT_NOT_SUPPORTED; // *supported laissé intact
    }

    // Le format opposé n'est pris en compte que s'il est lisible et dans les bornes.
    UNCOMPRESSEDAUDIOFORMAT opp = {};
    const bool hasOpposite = opposite && ReadUncompressedFormat(opposite, &opp) && IsWithinEngineLimits(opp);

    const bool matchesOpposite = !hasOpposite ||
        (opp.dwSamplesPerFrame == req.dwSamplesPerFrame && FramesPerSecond(opp) == FramesPerSecond(req));

    if (IsFloat32(req) && matchesOpposite)
    {
        requested->AddRef();
        *supported = requested;
        return S_OK;
    }

    // Suggestion float32 : canaux et fréquence de l'opposé s'il est donné, sinon de la demande.
    const UNCOMPRESSEDAUDIOFORMAT& model = hasOpposite ? opp : req;
    IAudioMediaType* suggestion = nullptr;
    const HRESULT hr = AudioMediaType::CreateFloat32(model.dwSamplesPerFrame, FramesPerSecond(model),
                                                     model.dwChannelMask, &suggestion);
    if (FAILED(hr)) return hr;
    *supported = suggestion;
    return S_FALSE;
}

} // namespace ov
