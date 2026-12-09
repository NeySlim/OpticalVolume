// Banc de test OvTestBench : faux objets Core Audio et contexte commun aux tests.
// Le banc n'inclut de la DLL que OpticalVolumeShared.h : tout le reste passe par COM.
#pragma once

#include <windows.h>
#include <objbase.h>

// Les en-têtes du SDK émettent C4201 (structures sans nom) en /W4.
#pragma warning(push)
#pragma warning(disable : 4201)
#include <mmdeviceapi.h>
#include <endpointvolume.h>
#include <audiomediatype.h>
#include <audioenginebaseapo.h>
#include <audioengineextensionapo.h>
#pragma warning(pop)

#include <wrl/client.h>

#include <atomic>
#include <cstdint>
#include <string>
#include <vector>

#include "OpticalVolumeShared.h"

using Microsoft::WRL::ComPtr;

namespace bench {

// ---------------------------------------------------------------------------
// Constantes (sections 12.1 et 13.1 du document de conception)
// ---------------------------------------------------------------------------

// ID complet de la fausse sortie du banc ; le fichier d'état porte son GUID.
inline constexpr wchar_t kBenchEndpointId[] = L"{0.0.0.00000000}.{aef9835f-d797-4686-954e-a6b63a855e75}";
inline constexpr wchar_t kBenchEndpointGuid[] = L"{aef9835f-d797-4686-954e-a6b63a855e75}";

// Sous-types KSDATAFORMAT recopiés ici pour ne pas dépendre de initguid.h.
inline constexpr GUID kSubtypeIeeeFloat = { 0x00000003, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };
inline constexpr GUID kSubtypePcm = { 0x00000001, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };
inline constexpr GUID kSubtypeAc3Spdif = { 0x00000092, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71 } };

// Nombre d'objets factices vivants (tous types confondus) : sert à détecter les fuites.
extern std::atomic<long> g_liveFakes;

// ---------------------------------------------------------------------------
// FakeEndpointVolume : IAudioEndpointVolume réglable, utilisable depuis plusieurs fils
// ---------------------------------------------------------------------------
class FakeEndpointVolume final : public IAudioEndpointVolume {
public:
    FakeEndpointVolume();

    // Réglages (appelés par les tests)
    void Set(float masterDb, float scalar, bool muted);
    void SetRange(float minDb, float maxDb, float incDb);
    void SetFailGetters(bool fail);
    void SetFailRegister(bool fail);

    // Observations
    long GetLevelCalls() const { return m_getLevelCalls.load(); }
    long RegisterCalls() const { return m_registerCalls.load(); }
    long UnregisterCalls() const { return m_unregisterCalls.load(); }
    // Rappel actuellement enregistré, avec AddRef (nullptr si aucun).
    IAudioEndpointVolumeCallback* GetCallback();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IAudioEndpointVolume
    STDMETHODIMP RegisterControlChangeNotify(IAudioEndpointVolumeCallback* pNotify) override;
    STDMETHODIMP UnregisterControlChangeNotify(IAudioEndpointVolumeCallback* pNotify) override;
    STDMETHODIMP GetChannelCount(UINT* pnChannelCount) override;
    STDMETHODIMP SetMasterVolumeLevel(float fLevelDB, LPCGUID pguidEventContext) override;
    STDMETHODIMP SetMasterVolumeLevelScalar(float fLevel, LPCGUID pguidEventContext) override;
    STDMETHODIMP GetMasterVolumeLevel(float* pfLevelDB) override;
    STDMETHODIMP GetMasterVolumeLevelScalar(float* pfLevel) override;
    STDMETHODIMP SetChannelVolumeLevel(UINT nChannel, float fLevelDB, LPCGUID pguidEventContext) override;
    STDMETHODIMP SetChannelVolumeLevelScalar(UINT nChannel, float fLevel, LPCGUID pguidEventContext) override;
    STDMETHODIMP GetChannelVolumeLevel(UINT nChannel, float* pfLevelDB) override;
    STDMETHODIMP GetChannelVolumeLevelScalar(UINT nChannel, float* pfLevel) override;
    STDMETHODIMP SetMute(BOOL bMute, LPCGUID pguidEventContext) override;
    STDMETHODIMP GetMute(BOOL* pbMute) override;
    STDMETHODIMP GetVolumeStepInfo(UINT* pnStep, UINT* pnStepCount) override;
    STDMETHODIMP VolumeStepUp(LPCGUID pguidEventContext) override;
    STDMETHODIMP VolumeStepDown(LPCGUID pguidEventContext) override;
    STDMETHODIMP QueryHardwareSupport(DWORD* pdwHardwareSupportMask) override;
    STDMETHODIMP GetVolumeRange(float* pflVolumeMindB, float* pflVolumeMaxdB, float* pflVolumeIncrementdB) override;

private:
    ~FakeEndpointVolume();

    std::atomic<ULONG> m_ref{ 1 };
    mutable SRWLOCK m_lock = SRWLOCK_INIT;
    float m_masterDb = 0.0f;
    float m_scalar = 1.0f;
    bool m_muted = false;
    float m_minDb = -64.0f;
    float m_maxDb = 0.0f;
    float m_incDb = 1.0f;
    bool m_failGetters = false;
    bool m_failRegister = false;
    IAudioEndpointVolumeCallback* m_callback = nullptr;
    std::atomic<long> m_getLevelCalls{ 0 };
    std::atomic<long> m_registerCalls{ 0 };
    std::atomic<long> m_unregisterCalls{ 0 };
};

// ---------------------------------------------------------------------------
// FakeMMDevice : GetId renvoie l'ID choisi, Activate renvoie le faux volume ou une erreur
// ---------------------------------------------------------------------------
class FakeMMDevice final : public IMMDevice {
public:
    // volume peut être nul : Activate échoue alors avec activateHr (E_FAIL par défaut).
    FakeMMDevice(const wchar_t* id, FakeEndpointVolume* volume);

    void SetActivateResult(HRESULT hr);
    // gate non nul : Activate attend que cet événement soit signalé (appel système bloqué).
    void SetActivateGate(HANDLE gate) { m_activateGate = gate; }
    long ActivateCalls() const { return m_activateCalls.load(); }
    ULONG RefCount() const { return m_ref.load(); }
    const std::wstring& Id() const { return m_id; }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMMDevice
    STDMETHODIMP Activate(REFIID iid, DWORD dwClsCtx, PROPVARIANT* pActivationParams, void** ppInterface) override;
    STDMETHODIMP OpenPropertyStore(DWORD stgmAccess, IPropertyStore** ppProperties) override;
    STDMETHODIMP GetId(LPWSTR* ppstrId) override;
    STDMETHODIMP GetState(DWORD* pdwState) override;

private:
    ~FakeMMDevice();

    std::atomic<ULONG> m_ref{ 1 };
    std::wstring m_id;
    FakeEndpointVolume* m_volume; // référence détenue
    std::atomic<HRESULT> m_activateHr;
    std::atomic<long> m_activateCalls{ 0 };
    std::atomic<HANDLE> m_activateGate{ nullptr };
};

// ---------------------------------------------------------------------------
// FakeMMDeviceCollection : liste ordonnée de périphériques
// ---------------------------------------------------------------------------
class FakeMMDeviceCollection final : public IMMDeviceCollection {
public:
    FakeMMDeviceCollection();
    void Add(IMMDevice* device);

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;
    STDMETHODIMP GetCount(UINT* pcDevices) override;
    STDMETHODIMP Item(UINT nDevice, IMMDevice** ppDevice) override;

private:
    ~FakeMMDeviceCollection();

    std::atomic<ULONG> m_ref{ 1 };
    std::vector<IMMDevice*> m_devices; // références détenues
};

// ---------------------------------------------------------------------------
// FakeAudioMediaType : formats float32, int16, float64 ou compressé
// ---------------------------------------------------------------------------
enum class SampleKind { Float32, Int16, Float64, Compressed };

class FakeAudioMediaType final : public IAudioMediaType {
public:
    FakeAudioMediaType(SampleKind kind, UINT32 channels, UINT32 sampleRate);

    ULONG RefCount() const { return m_ref.load(); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;
    STDMETHODIMP IsCompressedFormat(BOOL* pfCompressed) override;
    STDMETHODIMP IsEqual(IAudioMediaType* pIAudioType, DWORD* pdwFlags) override;
    const WAVEFORMATEX* STDMETHODCALLTYPE GetAudioFormat() override;
    STDMETHODIMP GetUncompressedAudioFormat(UNCOMPRESSEDAUDIOFORMAT* pUncompressedAudioFormat) override;

private:
    ~FakeAudioMediaType();

    std::atomic<ULONG> m_ref{ 1 };
    SampleKind m_kind;
    WAVEFORMATEXTENSIBLE m_wfx{};
};

// Crée un format (référence initiale transférée au ComPtr).
ComPtr<FakeAudioMediaType> MakeFormat(SampleKind kind, UINT32 channels, UINT32 sampleRate);

// ---------------------------------------------------------------------------
// Notifications APO_NOTIFICATION fabriquées (structures à taille variable allouées
// à la bonne taille pour le nombre de canaux)
// ---------------------------------------------------------------------------
class VolumeNotification {
public:
    // ENDPOINT_VOLUME2 : AUDIO_VOLUME_NOTIFICATION_DATA2 complet.
    static VolumeNotification MakeV2(IMMDevice* endpoint, bool muted, float scalar, float masterDb,
                                     float maxDb, UINT channels = 2);
    // ENDPOINT_VOLUME : AUDIO_VOLUME_NOTIFICATION_DATA seul (pas de dB).
    static VolumeNotification MakeV1(IMMDevice* endpoint, bool muted, float scalar, UINT channels = 2);

    APO_NOTIFICATION* Get() { return &m_notification; }

    // Les pointeurs internes visent le tas des vecteurs : un déplacement les laisse valides.
    VolumeNotification(VolumeNotification&&) noexcept = default;
    VolumeNotification& operator=(VolumeNotification&&) = delete;
    VolumeNotification(const VolumeNotification&) = delete;
    VolumeNotification& operator=(const VolumeNotification&) = delete;
    ~VolumeNotification() = default;

private:
    VolumeNotification() = default;

    APO_NOTIFICATION m_notification{};
    std::vector<uint64_t> m_data1; // AUDIO_VOLUME_NOTIFICATION_DATA (stockage aligné)
    std::vector<uint64_t> m_data2; // AUDIO_VOLUME_NOTIFICATION_DATA2
};

// Données d'un OnNotify de repli (IAudioEndpointVolumeCallback).
class CallbackData {
public:
    CallbackData(bool muted, float scalar, UINT channels = 2);
    AUDIO_VOLUME_NOTIFICATION_DATA* Get() { return reinterpret_cast<AUDIO_VOLUME_NOTIFICATION_DATA*>(m_data.data()); }

private:
    std::vector<uint64_t> m_data;
};

// ---------------------------------------------------------------------------
// Contexte du banc (partagé entre Bench.cpp et Tests.cpp)
// ---------------------------------------------------------------------------
using PfnDllGetClassObject = HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, LPVOID*);
using PfnDllCanUnloadNow = HRESULT(STDAPICALLTYPE*)();

struct BenchDll {
    std::wstring path;
    HMODULE module = nullptr;
    PfnDllGetClassObject getClassObject = nullptr;
    PfnDllCanUnloadNow canUnloadNow = nullptr;
    ComPtr<IClassFactory> factory;
    std::wstring statusDir; // dossier temporaire du banc (OPTICALVOLUME_STATUS_DIR)
    // Clé produit simulée du banc, relative à HKCU (OPTICALVOLUME_REGKEY) :
    // Software\OpticalVolumeSimulation\Banc-<pid>\HKLM\SOFTWARE\OpticalVolume.
    std::wstring regKey;
    std::wstring regRoot;   // Software\OpticalVolumeSimulation\Banc-<pid>, supprimée à la fin
};

extern BenchDll g_dll;

// Charge la DLL et obtient la fabrique si ce n'est pas déjà fait. Message d'erreur en sortie.
bool EnsureDllLoaded(std::string& error);

// Résultat d'un test : premier échec retenu, les suivants comptés.
class TestContext {
public:
    void Fail(const char* format, ...);
    void Info(const char* format, ...);
    bool Failed() const { return m_failures > 0; }
    const std::string& FirstFailure() const { return m_first; }
    int FailureCount() const { return m_failures; }
    const std::vector<std::string>& Infos() const { return m_infos; }

private:
    int m_failures = 0;
    std::string m_first;
    std::vector<std::string> m_infos;
};

struct TestEntry {
    const char* id;   // "T07"
    const char* name; // libellé du document
    void (*run)(TestContext&);
};

// Table des tests (Tests.cpp), dans l'ordre d'exécution.
const TestEntry* GetTests(size_t* count);

// Conversions utilitaires
std::string Narrow(const std::wstring& s);
std::string HrText(HRESULT hr);

} // namespace bench
