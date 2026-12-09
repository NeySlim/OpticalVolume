// Objet APO OpticalVolume (sections 5, 6 et 12.4) : effet de point de terminaison (EFX)
// qui multiplie le signal par le gain du curseur de volume Windows.
#pragma once

#include <windows.h>
#include <mmdeviceapi.h>
#include <audioenginebaseapo.h>
#include <audioengineextensionapo.h>
#include <atomic>
#include <cstdint>

namespace ov {

class VolumeShared;

class OpticalVolumeApo final
    : public IAudioProcessingObject
    , public IAudioProcessingObjectRT
    , public IAudioProcessingObjectConfiguration
    , public IAudioSystemEffects3
    , public IAudioProcessingObjectNotifications2
{
public:
    // Création par la fabrique ; sans exception. *ppv reçoit l'interface demandée.
    // outer non nul : création en agrégation (riid doit être IID_IUnknown, sinon
    // CLASS_E_NOAGGREGATION) ; *ppv reçoit alors l'IUnknown interne non délégant.
    static HRESULT Create(IUnknown* outer, REFIID riid, void** ppv);

    // IUnknown délégant : toutes les interfaces héritées renvoient vers m_outer
    // (l'objet externe si agrégé, sinon notre IUnknown non délégant).
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IAudioProcessingObject
    STDMETHODIMP Reset() override;
    STDMETHODIMP GetLatency(HNSTIME* pTime) override;
    STDMETHODIMP GetRegistrationProperties(APO_REG_PROPERTIES** ppRegProps) override;
    STDMETHODIMP Initialize(UINT32 cbDataSize, BYTE* pbyData) override;
    STDMETHODIMP IsInputFormatSupported(IAudioMediaType* pOppositeFormat, IAudioMediaType* pRequestedInputFormat,
                                        IAudioMediaType** ppSupportedInputFormat) override;
    STDMETHODIMP IsOutputFormatSupported(IAudioMediaType* pOppositeFormat, IAudioMediaType* pRequestedOutputFormat,
                                         IAudioMediaType** ppSupportedOutputFormat) override;
    STDMETHODIMP GetInputChannelCount(UINT32* pu32ChannelCount) override;

    // IAudioProcessingObjectRT (fil temps réel : voir section 6.3)
    void STDMETHODCALLTYPE APOProcess(UINT32 u32NumInputConnections, APO_CONNECTION_PROPERTY** ppInputConnections,
                                      UINT32 u32NumOutputConnections,
                                      APO_CONNECTION_PROPERTY** ppOutputConnections) override;
    UINT32 STDMETHODCALLTYPE CalcInputFrames(UINT32 u32OutputFrameCount) override;
    UINT32 STDMETHODCALLTYPE CalcOutputFrames(UINT32 u32InputFrameCount) override;

    // IAudioProcessingObjectConfiguration
    STDMETHODIMP LockForProcess(UINT32 u32NumInputConnections, APO_CONNECTION_DESCRIPTOR** ppInputConnections,
                                UINT32 u32NumOutputConnections,
                                APO_CONNECTION_DESCRIPTOR** ppOutputConnections) override;
    STDMETHODIMP UnlockForProcess() override;

    // IAudioSystemEffects2 / IAudioSystemEffects3
    STDMETHODIMP GetEffectsList(LPGUID* ppEffectsIds, UINT* pcEffects, HANDLE Event) override;
    STDMETHODIMP GetControllableSystemEffectsList(AUDIO_SYSTEMEFFECT** effects, UINT* numEffects,
                                                  HANDLE event) override;
    STDMETHODIMP SetAudioSystemEffectState(GUID effectId, AUDIO_SYSTEMEFFECT_STATE state) override;

    // IAudioProcessingObjectNotifications / IAudioProcessingObjectNotifications2
    STDMETHODIMP GetApoNotificationRegistrationInfo(APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                    DWORD* count) override;
    void STDMETHODCALLTYPE HandleNotification(APO_NOTIFICATION* apoNotification) override;
    STDMETHODIMP GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE maxApoNotificationTypeSupported,
                                                     APO_NOTIFICATION_DESCRIPTOR** apoNotifications,
                                                     DWORD* count) override;

private:
    static constexpr size_t kIdChars = 128;
    static constexpr size_t kGuidChars = 40;

    // IUnknown interne « non délégant » : porte le vrai compteur et la vraie table
    // d'interfaces. C'est l'identité de l'objet hors agrégation ; en agrégation, seul
    // l'externe le détient et pilote ainsi la durée de vie.
    class NonDelegatingUnknown final : public IUnknown
    {
    public:
        explicit NonDelegatingUnknown(OpticalVolumeApo* owner) : m_owner(owner) {}
        STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
        STDMETHODIMP_(ULONG) AddRef() override;
        STDMETHODIMP_(ULONG) Release() override;

    private:
        OpticalVolumeApo* m_owner;
    };

    explicit OpticalVolumeApo(IUnknown* outer);
    ~OpticalVolumeApo();
    OpticalVolumeApo(const OpticalVolumeApo&) = delete;
    OpticalVolumeApo& operator=(const OpticalVolumeApo&) = delete;

    void SetEndpoint(IMMDevice* device, const wchar_t* id);
    void SetEndpointFromGuid(const wchar_t* guid);
    void SelectEndpoint(IMMDeviceCollection* collection, IPropertyStore* endpointProperties);
    bool IsOurEndpoint(IMMDevice* device) const;
    void StopWorker();
    void StartFallbackTimer();
    void StopFallbackTimer();

    // Temps réel : compte un appel d'APOProcess sans effet (atomiques seulement).
    void NoteProcessIgnored(uint32_t reason);
    // Journal (hors temps réel).
    void TraceProcessStats(const wchar_t* when);
    void TraceFormatQuery(const wchar_t* method, IAudioMediaType* opposite, IAudioMediaType* requested,
                          IAudioMediaType** supported, HRESULT hr);
    void TraceConnections(const wchar_t* side, UINT32 count, APO_CONNECTION_DESCRIPTOR** connections);

    std::atomic<ULONG> m_ref{ 1 };       // compteur du non délégant
    NonDelegatingUnknown m_inner{ this };
    IUnknown* m_outer = nullptr;         // non AddRef'é : externe si agrégé, sinon &m_inner
    bool m_aggregated = false;
    uint32_t m_id = 0;                  // numéro d'instance dans le journal (#1, #2...)
    SRWLOCK m_lock = SRWLOCK_INIT;       // méthodes non temps réel uniquement
    VolumeShared* m_shared = nullptr;    // jamais nul après Create

    // Fixés par Initialize, immuables ensuite.
    bool m_initialized = false;
    bool m_discoveryOnly = false;
    uint32_t m_initStruct = 0;
    IMMDevice* m_endpoint = nullptr;
    wchar_t m_endpointId[kIdChars] = {};
    wchar_t m_endpointGuid[kGuidChars] = {};

    // Fil de travail.
    HANDLE m_workerThread = nullptr;
    // Échéance du gain de secours, hors du fil de travail (qui peut rester bloqué dans un
    // appel MMDevAPI) : temporisateur du pool de fils, à tir unique.
    PTP_TIMER m_fallbackTimer = nullptr;
    bool m_workerStarted = false;
    bool m_everLocked = false;

    // Format verrouillé et état de la rampe (lus et écrits par APOProcess).
    std::atomic<bool> m_locked{ false };
    UINT32 m_channels = 0;
    UINT32 m_sampleRate = 0;
    UINT32 m_maxFrames = 0;
    UINT32 m_rampFrames = 1;
    float m_gain = 0.0f;
    float m_rampTarget = 0.0f;
    float m_rampStep = 0.0f;
    UINT32 m_rampRemaining = 0;
};

} // namespace ov
