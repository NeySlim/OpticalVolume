// IAudioMediaType interne et validation des formats (section 6.4).
// audiomediatypecrt.lib (CreateAudioMediaTypeFromUncompressedAudioFormat) dépend d'ATL,
// absent : on fournit notre propre implémentation minimale sur un WAVEFORMATEXTENSIBLE.
#pragma once

#include <windows.h>
#include <mmreg.h>
#include <audiomediatype.h>
#include <atomic>

namespace ov {

class AudioMediaType final : public IAudioMediaType
{
public:
    // Crée un format float32 (conteneur 4 octets, 32 bits valides). Sans exception.
    static HRESULT CreateFloat32(UINT32 channels, UINT32 framesPerSecond, DWORD channelMask,
                                 IAudioMediaType** result);

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IAudioMediaType
    STDMETHODIMP IsCompressedFormat(BOOL* pfCompressed) override;
    STDMETHODIMP IsEqual(IAudioMediaType* pIAudioType, DWORD* pdwFlags) override;
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override;
    STDMETHODIMP GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* pUncompressedAudioFormat) override;

private:
    AudioMediaType();
    ~AudioMediaType();
    AudioMediaType(const AudioMediaType&) = delete;
    AudioMediaType& operator=(const AudioMediaType&) = delete;

    std::atomic<ULONG> m_ref{ 1 };
    WAVEFORMATEXTENSIBLE m_format = {};
};

// Lit le format non compressé ; false si compressé, illisible ou pointeur nul.
bool ReadUncompressedFormat(IAudioMediaType* type, UNCOMPRESSEDAUDIOFORMAT* format);
// Canaux (1..4096) et fréquence (10..384000 Hz) dans les bornes du moteur.
bool IsWithinEngineLimits(const UNCOMPRESSEDAUDIOFORMAT& format);
// Float32 : sous-type IEEE_FLOAT, conteneur 4 octets, 32 bits valides.
bool IsFloat32(const UNCOMPRESSEDAUDIOFORMAT& format);
// Fréquence arrondie à l'entier.
UINT32 FramesPerSecond(const UNCOMPRESSEDAUDIOFORMAT& format);

// Description en clair d'un format pour le journal (étiquette ou sous-type, canaux,
// fréquence, bits, masque). Hors temps réel.
void DescribeMediaType(IAudioMediaType* type, wchar_t* text, size_t chars);

// Implémentation commune de IsInputFormatSupported / IsOutputFormatSupported.
HRESULT CheckFormatSupported(IAudioMediaType* opposite, IAudioMediaType* requested,
                             IAudioMediaType** supported);

} // namespace ov
