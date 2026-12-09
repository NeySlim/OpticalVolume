#include "AudioMediaType.h"

#include <audioenginebaseapo.h>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <new>

#include "Trace.h"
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
    // dwValidBitsPerSample = 0 : non renseigné (WAVE_FORMAT_IEEE_FLOAT sans extension,
    // selon l'implémentation d'IAudioMediaType) ; pour un flottant 4 octets, c'est 32.
    return format.guidFormatType == kSubtypeIeeeFloat &&
           format.dwBytesPerSampleContainer == 4 &&
           (format.dwValidBitsPerSample == 32 || format.dwValidBitsPerSample == 0);
}

UINT32 FramesPerSecond(const UNCOMPRESSEDAUDIOFORMAT& format)
{
    return static_cast<UINT32>(format.fFramesPerSecond + 0.5f);
}

// ---------------------------------------------------------------------------
// Description en clair pour le journal de diagnostic

namespace {

constexpr GUID kSubtypePcm =
    { 0x00000001, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };

// Copie protégée du format renvoyé par GetAudioFormat (mémoire appartenant à Windows) :
// une structure plus courte qu'annoncé ne doit jamais faire tomber audiodg.
bool CopyWaveFormat(const WAVEFORMATEX* source, WAVEFORMATEXTENSIBLE* copy)
{
    __try
    {
        std::memset(copy, 0, sizeof(*copy));
        // Un PCMWAVEFORMAT n'a pas de champ cbSize : 16 octets seulement.
        std::memcpy(copy, source, sizeof(WAVEFORMATEX) - sizeof(WORD));
        if (source->wFormatTag != WAVE_FORMAT_PCM)
        {
            copy->Format.cbSize = source->cbSize;
            if (source->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
                source->cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX))
            {
                std::memcpy(copy, source, sizeof(WAVEFORMATEXTENSIBLE));
            }
        }
        return true;
    }
    __except (EXCEPTION_EXECUTE_HANDLER)
    {
        return false;
    }
}

const wchar_t* SubtypeName(const GUID& subtype)
{
    if (subtype == kSubtypeIeeeFloat) return L"IEEE_FLOAT";
    if (subtype == kSubtypePcm) return L"PCM";
    return nullptr;
}

} // namespace

void DescribeMediaType(IAudioMediaType* type, wchar_t* text, size_t chars)
{
    if (!text || chars == 0) return;
    text[0] = L'\0';
    if (!type)
    {
        wcsncpy_s(text, chars, L"(nul)", _TRUNCATE);
        return;
    }

    BOOL compressed = FALSE;
    const HRESULT hrCompressed = type->IsCompressedFormat(&compressed);
    wchar_t compressedText[48] = {};
    if (FAILED(hrCompressed))
        _snwprintf_s(compressedText, _TRUNCATE, L", IsCompressedFormat 0x%08X", static_cast<unsigned int>(hrCompressed));
    else if (compressed)
        wcsncpy_s(compressedText, L", compressé", _TRUNCATE);

    WAVEFORMATEXTENSIBLE f;
    const WAVEFORMATEX* wfx = type->GetAudioFormat();
    if (wfx && CopyWaveFormat(wfx, &f))
    {
        wchar_t tag[64] = {};
        wchar_t extra[64] = {};
        switch (f.Format.wFormatTag)
        {
        case WAVE_FORMAT_PCM: wcsncpy_s(tag, L"PCM", _TRUNCATE); break;
        case WAVE_FORMAT_IEEE_FLOAT: wcsncpy_s(tag, L"IEEE_FLOAT", _TRUNCATE); break;
        case WAVE_FORMAT_DOLBY_AC3_SPDIF: wcsncpy_s(tag, L"DOLBY_AC3_SPDIF", _TRUNCATE); break;
        case WAVE_FORMAT_EXTENSIBLE:
            if (f.Format.cbSize >= sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX))
            {
                const wchar_t* name = SubtypeName(f.SubFormat);
                if (name)
                {
                    _snwprintf_s(tag, _TRUNCATE, L"EXTENSIBLE/%s", name);
                }
                else
                {
                    wchar_t guid[40] = {};
                    trace::FormatGuid(f.SubFormat, guid, ARRAYSIZE(guid));
                    _snwprintf_s(tag, _TRUNCATE, L"EXTENSIBLE/%s", guid);
                }
                _snwprintf_s(extra, _TRUNCATE, L" (valides %u), masque 0x%lX", f.Samples.wValidBitsPerSample,
                             f.dwChannelMask);
            }
            else
            {
                _snwprintf_s(tag, _TRUNCATE, L"EXTENSIBLE (cbSize %u trop petit)", f.Format.cbSize);
            }
            break;
        default: _snwprintf_s(tag, _TRUNCATE, L"tag 0x%04X", f.Format.wFormatTag); break;
        }
        _snwprintf_s(text, chars, _TRUNCATE, L"%s, %u can., %lu Hz, %u bits%s, bloc %u%s", tag, f.Format.nChannels,
                     f.Format.nSamplesPerSec, f.Format.wBitsPerSample, extra, f.Format.nBlockAlign, compressedText);
        return;
    }

    // Sans WAVEFORMATEX : description par le format non compressé.
    UNCOMPRESSEDAUDIOFORMAT u = {};
    const HRESULT hr = type->GetUncompressedAudioFormat(&u);
    if (FAILED(hr))
    {
        _snwprintf_s(text, chars, _TRUNCATE, L"illisible (GetAudioFormat nul, GetUncompressedAudioFormat 0x%08X%s)",
                     static_cast<unsigned int>(hr), compressedText);
        return;
    }
    wchar_t guid[40] = {};
    const wchar_t* name = SubtypeName(u.guidFormatType);
    if (!name)
    {
        trace::FormatGuid(u.guidFormatType, guid, ARRAYSIZE(guid));
        name = guid;
    }
    _snwprintf_s(text, chars, _TRUNCATE, L"%s, %lu can., %.0f Hz, conteneur %lu octets, %lu bits valides, masque 0x%lX%s",
                 name, u.dwSamplesPerFrame, static_cast<double>(u.fFramesPerSecond), u.dwBytesPerSampleContainer,
                 u.dwValidBitsPerSample, u.dwChannelMask, compressedText);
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
