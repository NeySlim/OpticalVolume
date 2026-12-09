// Cas de test T01 à T26 (section 13.2 du document de conception), puis T27 à T32 :
// non-régression des défauts relevés à la relecture du module ; T33 et T34 (révision 3) :
// structure d'initialisation agrandie et journal de diagnostic. T36 à T38 (v2, DESIGN-V2
// § 8.1 et § 11.1) : TraceLevel, modulePath/moduleVersion, plafond de volume par sortie.
// Oracle indépendant : les attendus viennent du document (sections 5, 6 et 12),
// pas du code de la DLL.
#include "Fakes.h"

#include <tlhelp32.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <cwctype>
#include <limits>
#include <map>
#include <set>
#include <sstream>
#include <thread>

namespace bench {
namespace {

// ===========================================================================
// Oracle et outils numériques
// ===========================================================================

// Réimplémentation de ComputeTargetGain d'après la section 6.1 (non liée à la DLL).
float OracleGain(bool muted, float scalar, float masterDb, float maxDb)
{
    if (muted) return 0.0f;
    if (!(scalar >= ov::kScalarZero)) return 0.0f;
    float db = masterDb - (std::isfinite(maxDb) ? maxDb : 0.0f);
    if (!std::isfinite(db)) return 0.0f;
    if (db > 0.0f) db = 0.0f;
    if (db <= ov::kSilenceDb) return 0.0f;
    return powf(10.0f, db / 20.0f);
}

float DbGain(float db) { return OracleGain(false, 1.0f, db, 0.0f); }

UINT32 RampFrames(UINT32 sampleRate)
{
    UINT32 n = static_cast<UINT32>(static_cast<float>(sampleRate) * ov::kRampMs / 1000.0f + 0.5f);
    return n < 1 ? 1 : n;
}

// Tolérance flottante 1e-6 relative (13.1), avec un plancher absolu pour le zéro.
bool Near(float expected, float got)
{
    if (expected == got) return true;
    if (std::isnan(expected) || std::isnan(got)) return false;
    float d = fabsf(expected - got);
    float m = (std::max)(fabsf(expected), fabsf(got));
    return d <= 1e-6f * m || d <= 1e-9f;
}

double NowMs()
{
    static LARGE_INTEGER freq = [] {
        LARGE_INTEGER f;
        QueryPerformanceFrequency(&f);
        return f;
    }();
    LARGE_INTEGER c;
    QueryPerformanceCounter(&c);
    return static_cast<double>(c.QuadPart) * 1000.0 / static_cast<double>(freq.QuadPart);
}

// Générateur pseudo-aléatoire déterministe (xorshift32).
struct Rng {
    uint32_t s;
    explicit Rng(uint32_t seed) : s(seed ? seed : 1u) {}
    uint32_t Next()
    {
        s ^= s << 13;
        s ^= s >> 17;
        s ^= s << 5;
        return s;
    }
    float Uniform01() { return static_cast<float>(Next() >> 8) / 16777216.0f; }
    float Signed() { return Uniform01() * 2.0f - 1.0f; }
};

// ID de sortie distinct par test : le cache de gain de la DLL (5.3) est indexé par ID,
// une sortie neuve démarre donc toujours au silence.
std::wstring EndpointId(unsigned n)
{
    wchar_t buf[96];
    swprintf_s(buf, L"{0.0.0.00000000}.{aef9835f-d797-4686-954e-a6b63a85%04x}", n & 0xFFFFu);
    return buf;
}

// ===========================================================================
// Appels protégés : une exception SEH dans la DLL devient un échec de test
// au lieu d'arrêter le banc. Aucune variable C++ à détruire dans ces fonctions.
// ===========================================================================
DWORD SehProcess(IAudioProcessingObjectRT* rt, UINT32 nIn, APO_CONNECTION_PROPERTY** in, UINT32 nOut,
                 APO_CONNECTION_PROPERTY** out)
{
    __try {
        rt->APOProcess(nIn, in, nOut, out);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return GetExceptionCode();
    }
    return 0;
}

DWORD SehNotify(IAudioProcessingObjectNotifications* n, APO_NOTIFICATION* p)
{
    __try {
        n->HandleNotification(p);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return GetExceptionCode();
    }
    return 0;
}

DWORD SehOnNotify(IAudioEndpointVolumeCallback* cb, AUDIO_VOLUME_NOTIFICATION_DATA* d, HRESULT* hr)
{
    __try {
        *hr = cb->OnNotify(d);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return GetExceptionCode();
    }
    return 0;
}

DWORD SehFreeLibrary(HMODULE m)
{
    __try {
        FreeLibrary(m);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return GetExceptionCode();
    }
    return 0;
}

// ===========================================================================
// Mise en place : faux points de terminaison, instances APO
// ===========================================================================
struct Endpoint {
    ComPtr<FakeEndpointVolume> volume;
    ComPtr<FakeMMDevice> topology;
    ComPtr<FakeMMDevice> wave;
    ComPtr<FakeMMDevice> device; // la sortie de rendu
    ComPtr<FakeMMDeviceCollection> collection; // [topologie, onde, sortie]
};

ComPtr<FakeMMDevice> MakeDevice(const std::wstring& id, FakeEndpointVolume* volume)
{
    ComPtr<FakeMMDevice> d;
    d.Attach(new FakeMMDevice(id.c_str(), volume));
    return d;
}

// activateOk = false : Activate(IAudioEndpointVolume) échoue (E_FAIL).
Endpoint MakeEndpoint(const std::wstring& id, bool activateOk)
{
    Endpoint e;
    e.volume.Attach(new FakeEndpointVolume());
    e.topology = MakeDevice(L"{2}.\\\\?\\usb#vid_08bb&pid_29c3&mi_00#bench#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\\erendertopo", nullptr);
    e.wave = MakeDevice(L"{2}.\\\\?\\usb#vid_08bb&pid_29c3&mi_00#bench#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\\ewave", nullptr);
    e.device = MakeDevice(id, e.volume.Get());
    if (!activateOk) e.device->SetActivateResult(E_FAIL);
    e.collection.Attach(new FakeMMDeviceCollection());
    e.collection->Add(e.topology.Get());
    e.collection->Add(e.wave.Get());
    e.collection->Add(e.device.Get());
    return e;
}

struct Apo {
    ComPtr<IAudioProcessingObject> apo;
    ComPtr<IAudioProcessingObjectRT> rt;
    ComPtr<IAudioProcessingObjectConfiguration> cfg;
    ComPtr<IAudioProcessingObjectNotifications2> notif;
    ComPtr<IAudioSystemEffects3> fx3;
};

bool CreateApo(TestContext& t, Apo& a)
{
    std::string err;
    if (!EnsureDllLoaded(err)) {
        t.Fail("DLL non chargée : %s", err.c_str());
        return false;
    }
    HRESULT hr = g_dll.factory->CreateInstance(nullptr, __uuidof(IAudioProcessingObject),
                                               reinterpret_cast<void**>(a.apo.GetAddressOf()));
    if (FAILED(hr) || !a.apo) {
        t.Fail("CreateInstance : %s", HrText(hr).c_str());
        return false;
    }
    if (FAILED(a.apo.As(&a.rt)) || FAILED(a.apo.As(&a.cfg)) || FAILED(a.apo.As(&a.notif)) ||
        FAILED(a.apo.As(&a.fx3))) {
        t.Fail("interface manquante sur l'objet APO");
        return false;
    }
    return true;
}

HRESULT InitV3(Apo& a, IMMDeviceCollection* collection, BOOL discovery = FALSE,
               const CLSID& clsid = CLSID_OpticalVolumeApo)
{
    APOInitSystemEffects3 init{};
    init.APOInit.cbSize = sizeof(init);
    init.APOInit.clsid = clsid;
    init.pDeviceCollection = collection;
    init.nSoftwareIoDeviceInCollection = 0;
    init.nSoftwareIoConnectorIndex = 0;
    init.AudioProcessingMode = { 0xC18E2F7E, 0x933D, 0x4965, { 0xB7, 0xD1, 0x1E, 0xEF, 0x22, 0x8D, 0x2A, 0xF3 } };
    init.InitializeForDiscoveryOnly = discovery;
    return a.apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init));
}

HRESULT InitV2(Apo& a, IMMDeviceCollection* collection, const CLSID& clsid = CLSID_OpticalVolumeApo)
{
    APOInitSystemEffects2 init{};
    init.APOInit.cbSize = sizeof(init);
    init.APOInit.clsid = clsid;
    init.pDeviceCollection = collection;
    init.AudioProcessingMode = { 0xC18E2F7E, 0x933D, 0x4965, { 0xB7, 0xD1, 0x1E, 0xEF, 0x22, 0x8D, 0x2A, 0xF3 } };
    init.InitializeForDiscoveryOnly = FALSE;
    return a.apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init));
}

HRESULT InitV1(Apo& a, IMMDeviceCollection* collection)
{
    APOInitSystemEffects init{};
    init.APOInit.cbSize = sizeof(init);
    init.APOInit.clsid = CLSID_OpticalVolumeApo;
    init.pDeviceCollection = collection;
    return a.apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init));
}

// Tampon factice passé dans les descripteurs de connexion (jamais lu par le banc).
float g_scratch[4800 * 8 + 1024];

HRESULT LockWith(IAudioProcessingObjectConfiguration* cfg, IAudioMediaType* const* ins, UINT32 nIn,
                 IAudioMediaType* const* outs, UINT32 nOut, UINT32 maxFrames)
{
    APO_CONNECTION_DESCRIPTOR din[4]{}, dout[4]{};
    APO_CONNECTION_DESCRIPTOR* pin[4]{};
    APO_CONNECTION_DESCRIPTOR* pout[4]{};
    for (UINT32 i = 0; i < nIn && i < 4; ++i) {
        din[i].Type = APO_CONNECTION_BUFFER_TYPE_EXTERNAL;
        din[i].pBuffer = reinterpret_cast<UINT_PTR>(g_scratch);
        din[i].u32MaxFrameCount = maxFrames;
        din[i].pFormat = ins[i];
        din[i].u32Signature = APO_CONNECTION_DESCRIPTOR_SIGNATURE;
        pin[i] = &din[i];
    }
    for (UINT32 i = 0; i < nOut && i < 4; ++i) {
        dout[i].Type = APO_CONNECTION_BUFFER_TYPE_EXTERNAL;
        dout[i].pBuffer = reinterpret_cast<UINT_PTR>(g_scratch);
        dout[i].u32MaxFrameCount = maxFrames;
        dout[i].pFormat = outs[i];
        dout[i].u32Signature = APO_CONNECTION_DESCRIPTOR_SIGNATURE;
        pout[i] = &dout[i];
    }
    return cfg->LockForProcess(nIn, pin, nOut, pout);
}

// Envoie une notification à l'APO ; une exception devient un échec.
void Notify(TestContext& t, Apo& a, VolumeNotification& n)
{
    DWORD code = SehNotify(a.notif.Get(), n.Get());
    if (code) t.Fail("exception 0x%08X dans HandleNotification", static_cast<unsigned>(code));
}

// ===========================================================================
// Processor : verrouille une instance et lui fait traiter des tampons
// ===========================================================================
constexpr UINT32 kGuardFrames = 64;
constexpr float kSentinel = 777.0f;

class Processor {
public:
    Processor(Apo& apo, UINT32 channels, UINT32 sampleRate, UINT32 maxFrameCount)
        : m_apo(apo), ch(channels), rate(sampleRate), maxFrames(maxFrameCount), rampFrames(RampFrames(sampleRate)),
          in(static_cast<size_t>(maxFrameCount + kGuardFrames) * channels, 0.0f),
          out(static_cast<size_t>(maxFrameCount + kGuardFrames) * channels, 0.0f)
    {
    }

    ~Processor()
    {
        if (m_locked) m_apo.cfg->UnlockForProcess();
    }

    HRESULT Lock()
    {
        auto f = MakeFormat(SampleKind::Float32, ch, rate);
        IAudioMediaType* fmt = f.Get();
        HRESULT hr = LockWith(m_apo.cfg.Get(), &fmt, 1, &fmt, 1, maxFrames);
        if (SUCCEEDED(hr)) m_locked = true;
        return hr;
    }

    HRESULT Unlock()
    {
        m_locked = false;
        return m_apo.cfg->UnlockForProcess();
    }

    // Appel brut d'APOProcess. inPlace : entrée et sortie partagent `out`.
    DWORD Call(UINT32 frames, APO_BUFFER_FLAGS inFlags, bool inPlace, APO_CONNECTION_PROPERTY* outState = nullptr)
    {
        APO_CONNECTION_PROPERTY ip{}, op{};
        ip.pBuffer = reinterpret_cast<UINT_PTR>(inPlace ? out.data() : in.data());
        ip.u32ValidFrameCount = frames;
        ip.u32BufferFlags = inFlags;
        ip.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE;
        op.pBuffer = reinterpret_cast<UINT_PTR>(out.data());
        op.u32ValidFrameCount = 0;
        op.u32BufferFlags = BUFFER_INVALID;
        op.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE;
        APO_CONNECTION_PROPERTY* pin = &ip;
        APO_CONNECTION_PROPERTY* pout = inPlace ? &ip : &op;
        DWORD code = SehProcess(m_apo.rt.Get(), 1, &pin, 1, &pout);
        if (outState) *outState = *pout;
        return code;
    }

    // Traite `frames` trames d'entrée constante, hors place ; vérifie l'état de sortie.
    bool RunConst(TestContext& t, UINT32 frames, float value = 1.0f)
    {
        std::fill(in.begin(), in.begin() + static_cast<size_t>(frames) * ch, value);
        return Finish(t, frames, false);
    }

    // Traite `frames` trames de bruit déterministe ; inPlace : copie l'entrée dans `out` avant l'appel.
    bool RunRandom(TestContext& t, UINT32 frames, Rng& rng, bool inPlace = false)
    {
        for (size_t i = 0; i < static_cast<size_t>(frames) * ch; ++i) in[i] = rng.Signed();
        if (inPlace) std::copy(in.begin(), in.begin() + static_cast<size_t>(frames) * ch, out.begin());
        return Finish(t, frames, inPlace);
    }

    // Vérifie out = in × gain sur les `frames` dernières trames traitées.
    bool CheckScaled(TestContext& t, UINT32 frames, float gain, const char* label)
    {
        for (UINT32 f = 0; f < frames; ++f) {
            for (UINT32 c = 0; c < ch; ++c) {
                size_t i = static_cast<size_t>(f) * ch + c;
                float expected = in[i] * gain;
                if (!Near(expected, out[i])) {
                    t.Fail("%s : attendu %.6f, obtenu %.6f (trame %llu, canal %u)", label, expected, out[i],
                           static_cast<unsigned long long>(m_lastStart + f), c);
                    return false;
                }
            }
        }
        return true;
    }

    // Vérifie une sortie constante sur les `frames` dernières trames traitées.
    bool CheckConst(TestContext& t, UINT32 frames, float expected, const char* label)
    {
        for (UINT32 f = 0; f < frames; ++f) {
            for (UINT32 c = 0; c < ch; ++c) {
                float v = out[static_cast<size_t>(f) * ch + c];
                if (!Near(expected, v)) {
                    t.Fail("%s : attendu %.6f, obtenu %.6f (trame %llu, canal %u)", label, expected, v,
                           static_cast<unsigned long long>(m_lastStart + f), c);
                    return false;
                }
            }
        }
        return true;
    }

    bool AllConst(UINT32 frames, float expected) const
    {
        for (size_t i = 0; i < static_cast<size_t>(frames) * ch; ++i)
            if (!Near(expected, out[i])) return false;
        return true;
    }

    // Traite au moins une rampe complète sans attendre, puis vérifie un tampon constant
    // (pour les valeurs publiées de façon synchrone par HandleNotification ou OnNotify).
    bool Settle(TestContext& t, float expected, const char* label)
    {
        UINT32 chunk = (std::min)(maxFrames, 480u);
        UINT32 done = 0;
        while (done < rampFrames) {
            if (!RunConst(t, chunk)) return false;
            done += chunk;
        }
        if (!RunConst(t, chunk)) return false;
        return CheckConst(t, chunk, expected, label);
    }

    // Traite des tampons (avec de courtes pauses) jusqu'à obtenir un tampon entier égal
    // à `expected`, pour les valeurs publiées par le fil de travail.
    bool WaitFor(TestContext& t, float expected, double timeoutMs, double* elapsedMs, float* last = nullptr)
    {
        UINT32 chunk = (std::min)(maxFrames, 480u);
        double t0 = NowMs();
        for (;;) {
            if (!RunConst(t, chunk)) return false;
            double el = NowMs() - t0;
            if (last) *last = out[static_cast<size_t>(chunk - 1) * ch];
            if (AllConst(chunk, expected)) {
                if (elapsedMs) *elapsedMs = el;
                return true;
            }
            if (el > timeoutMs) {
                if (elapsedMs) *elapsedMs = el;
                return false;
            }
            Sleep(1);
        }
    }

    Apo& m_apo;
    UINT32 ch, rate, maxFrames, rampFrames;
    std::vector<float> in, out;
    unsigned long long framesDone = 0;
    unsigned long long m_lastStart = 0;

private:
    bool Finish(TestContext& t, UINT32 frames, bool inPlace)
    {
        APO_CONNECTION_PROPERTY st{};
        m_lastStart = framesDone;
        DWORD code = Call(frames, BUFFER_VALID, inPlace, &st);
        framesDone += frames;
        if (code) {
            t.Fail("exception 0x%08X dans APOProcess", static_cast<unsigned>(code));
            return false;
        }
        if (st.u32BufferFlags != BUFFER_VALID || st.u32ValidFrameCount != frames) {
            t.Fail("sortie : drapeaux %u et %u trames, attendu BUFFER_VALID et %u trames",
                   static_cast<unsigned>(st.u32BufferFlags), st.u32ValidFrameCount, frames);
            return false;
        }
        return true;
    }

    bool m_locked = false;
};

// Rend un message court pour un HRESULT attendu.
bool ExpectHr(TestContext& t, const char* what, HRESULT expected, HRESULT got)
{
    if (expected == got) return true;
    t.Fail("%s : attendu %s, obtenu %s", what, HrText(expected).c_str(), HrText(got).c_str());
    return false;
}

std::wstring DeviceId(IMMDevice* d)
{
    LPWSTR p = nullptr;
    std::wstring s;
    if (d && SUCCEEDED(d->GetId(&p)) && p) {
        s = p;
        CoTaskMemFree(p);
    }
    return s;
}

// Interroge GetApoNotificationRegistrationInfo2 et renvoie l'ID de la sortie déclarée.
bool RegisteredDevice(TestContext& t, Apo& a, APO_NOTIFICATION_TYPE maxType, std::wstring* id,
                      APO_NOTIFICATION_TYPE* type)
{
    APO_NOTIFICATION_DESCRIPTOR* desc = nullptr;
    DWORD count = 0;
    HRESULT hr = a.notif->GetApoNotificationRegistrationInfo2(maxType, &desc, &count);
    if (FAILED(hr) || count != 1 || !desc) {
        t.Fail("GetApoNotificationRegistrationInfo2 : %s, %lu descripteur(s)", HrText(hr).c_str(), count);
        if (desc) CoTaskMemFree(desc);
        return false;
    }
    if (type) *type = desc[0].type;
    IMMDevice* d = desc[0].audioEndpointVolume.device;
    if (id) *id = DeviceId(d);
    if (d) d->Release();
    CoTaskMemFree(desc);
    return true;
}

// ===========================================================================
// Comptage des fils (T21) : fils du processus dont l'adresse de départ est dans la DLL
// ===========================================================================
using PfnNtQueryInformationThread = LONG(NTAPI*)(HANDLE, ULONG, PVOID, ULONG, PULONG);

std::map<DWORD, uintptr_t> SnapshotThreads()
{
    std::map<DWORD, uintptr_t> result;
    auto ntq = reinterpret_cast<PfnNtQueryInformationThread>(
        GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "NtQueryInformationThread"));
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    if (snap == INVALID_HANDLE_VALUE) return result;
    THREADENTRY32 te{};
    te.dwSize = sizeof(te);
    DWORD pid = GetCurrentProcessId();
    for (BOOL ok = Thread32First(snap, &te); ok; ok = Thread32Next(snap, &te)) {
        if (te.th32OwnerProcessID != pid) continue;
        uintptr_t start = 0;
        HANDLE h = OpenThread(THREAD_QUERY_INFORMATION, FALSE, te.th32ThreadID);
        if (h) {
            if (ntq) ntq(h, 9 /* ThreadQuerySetWin32StartAddress */, &start, sizeof(start), nullptr);
            CloseHandle(h);
        }
        result[te.th32ThreadID] = start;
    }
    CloseHandle(snap);
    return result;
}

bool InDll(uintptr_t address)
{
    if (!g_dll.module || !address) return false;
    auto base = reinterpret_cast<uintptr_t>(g_dll.module);
    auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + static_cast<uintptr_t>(dos->e_lfanew));
    return address >= base && address < base + nt->OptionalHeader.SizeOfImage;
}

int NewDllThreads(const std::map<DWORD, uintptr_t>& before, int* newTotal)
{
    auto after = SnapshotThreads();
    int inDll = 0, total = 0;
    for (const auto& kv : after) {
        if (before.count(kv.first)) continue;
        ++total;
        if (InDll(kv.second)) ++inDll;
    }
    if (newTotal) *newTotal = total;
    return inDll;
}

// ===========================================================================
// T01 Chargement, fabrique, création, QueryInterface
// ===========================================================================
void T01(TestContext& t)
{
    std::string err;
    if (!EnsureDllLoaded(err)) {
        t.Fail("chargement : %s", err.c_str());
        return;
    }
    // Fabrique : CLSID inconnu refusé (12.3).
    {
        const CLSID other = { 0x12345678, 0x1234, 0x1234, { 1, 2, 3, 4, 5, 6, 7, 8 } };
        void* p = nullptr;
        HRESULT hr = g_dll.getClassObject(other, __uuidof(IClassFactory), &p);
        ExpectHr(t, "DllGetClassObject(CLSID inconnu)", CLASS_E_CLASSNOTAVAILABLE, hr);
        if (p) static_cast<IUnknown*>(p)->Release();
    }

    ComPtr<IUnknown> unk;
    HRESULT hr = g_dll.factory->CreateInstance(nullptr, __uuidof(IUnknown), reinterpret_cast<void**>(unk.GetAddressOf()));
    if (FAILED(hr) || !unk) {
        t.Fail("CreateInstance(IUnknown) : %s", HrText(hr).c_str());
        return;
    }

    struct Itf {
        IID iid;
        const char* name;
    };
    const Itf accepted[] = {
        { __uuidof(IUnknown), "IUnknown" },
        { __uuidof(IAudioProcessingObject), "IAudioProcessingObject" },
        { __uuidof(IAudioProcessingObjectRT), "IAudioProcessingObjectRT" },
        { __uuidof(IAudioProcessingObjectConfiguration), "IAudioProcessingObjectConfiguration" },
        { __uuidof(IAudioSystemEffects), "IAudioSystemEffects" },
        { __uuidof(IAudioSystemEffects2), "IAudioSystemEffects2" },
        { __uuidof(IAudioSystemEffects3), "IAudioSystemEffects3" },
        { __uuidof(IAudioProcessingObjectNotifications), "IAudioProcessingObjectNotifications" },
        { __uuidof(IAudioProcessingObjectNotifications2), "IAudioProcessingObjectNotifications2" },
    };
    for (const Itf& i : accepted) {
        IUnknown* p = nullptr;
        hr = unk->QueryInterface(i.iid, reinterpret_cast<void**>(&p));
        if (FAILED(hr) || !p) {
            t.Fail("QueryInterface(%s) : %s", i.name, HrText(hr).c_str());
            continue;
        }
        // Identité COM : IUnknown obtenu depuis chaque interface = le même objet.
        IUnknown* id = nullptr;
        if (SUCCEEDED(p->QueryInterface(__uuidof(IUnknown), reinterpret_cast<void**>(&id))) && id) {
            if (id != unk.Get()) t.Fail("identité COM rompue via %s", i.name);
            id->Release();
        }
        p->Release();
    }

    const Itf refused[] = {
        { __uuidof(IAudioProcessingObjectVBR), "IAudioProcessingObjectVBR" },
        { __uuidof(IAudioSystemEffectsCustomFormats), "IAudioSystemEffectsCustomFormats" },
        { __uuidof(IDispatch), "IDispatch" },
        { __uuidof(IClassFactory), "IClassFactory" },
    };
    for (const Itf& i : refused) {
        IUnknown* p = reinterpret_cast<IUnknown*>(static_cast<uintptr_t>(1));
        hr = unk->QueryInterface(i.iid, reinterpret_cast<void**>(&p));
        if (hr != E_NOINTERFACE) t.Fail("QueryInterface(%s) : attendu E_NOINTERFACE, obtenu %s", i.name, HrText(hr).c_str());
        if (SUCCEEDED(hr) && p) p->Release();
        else if (p != nullptr) t.Fail("QueryInterface(%s) : pointeur de sortie non remis à nul", i.name);
    }

    // Agrégation avec une interface autre que IUnknown : refusée (règle COM). Le cas
    // accepté (IID_IUnknown) est couvert par T35.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x0101), false);
        IUnknown* p = nullptr;
        hr = g_dll.factory->CreateInstance(e.device.Get(), __uuidof(IAudioProcessingObject),
                                           reinterpret_cast<void**>(&p));
        ExpectHr(t, "CreateInstance agrégé (IAudioProcessingObject)", CLASS_E_NOAGGREGATION, hr);
        if (p) {
            if (SUCCEEDED(hr)) p->Release();
            else t.Fail("CreateInstance agrégé : pointeur de sortie non nul");
        }
    }
}

// ===========================================================================
// T02 GetRegistrationProperties
// ===========================================================================
void T02(TestContext& t)
{
    Apo a;
    if (!CreateApo(t, a)) return;
    APO_REG_PROPERTIES* p = nullptr;
    HRESULT hr = a.apo->GetRegistrationProperties(&p);
    if (FAILED(hr) || !p) {
        t.Fail("GetRegistrationProperties : %s", HrText(hr).c_str());
        return;
    }
    if (p->clsid != CLSID_OpticalVolumeApo) t.Fail("clsid différent de CLSID_OpticalVolumeApo");
    if (static_cast<DWORD>(p->Flags) != ov::kApoFlags) t.Fail("Flags : attendu 0xF, obtenu 0x%X", static_cast<unsigned>(p->Flags));
    if (wcscmp(p->szFriendlyName, ov::kFriendlyName) != 0)
        t.Fail("szFriendlyName : attendu \"OpticalVolume\", obtenu \"%s\"", Narrow(p->szFriendlyName).c_str());
    if (wcscmp(p->szCopyrightInfo, L"OpticalVolume") != 0)
        t.Fail("szCopyrightInfo : attendu \"OpticalVolume\", obtenu \"%s\"", Narrow(p->szCopyrightInfo).c_str());
    if (p->u32MajorVersion != ov::kVersionMajor || p->u32MinorVersion != ov::kVersionMinor)
        t.Fail("version : attendu 1.0, obtenu %u.%u", p->u32MajorVersion, p->u32MinorVersion);
    if (p->u32MinInputConnections != 1 || p->u32MaxInputConnections != 1 || p->u32MinOutputConnections != 1 ||
        p->u32MaxOutputConnections != 1)
        t.Fail("connexions : attendu 1/1/1/1, obtenu %u/%u/%u/%u", p->u32MinInputConnections, p->u32MaxInputConnections,
               p->u32MinOutputConnections, p->u32MaxOutputConnections);
    if (p->u32MaxInstances != 0xFFFFFFFFu) t.Fail("MaxInstances : attendu 0xFFFFFFFF, obtenu 0x%X", p->u32MaxInstances);
    if (p->u32NumAPOInterfaces != 1) t.Fail("NumAPOInterfaces : attendu 1, obtenu %u", p->u32NumAPOInterfaces);
    else if (p->iidAPOInterfaceList[0] != __uuidof(IAudioProcessingObject))
        t.Fail("iidAPOInterfaceList[0] différent de IAudioProcessingObject");

    // Mémoire allouée par l'allocateur COM de tâche (libérable par CoTaskMemFree).
    ComPtr<IMalloc> malloc;
    if (SUCCEEDED(CoGetMalloc(1, &malloc)) && malloc) {
        int owned = malloc->DidAlloc(p);
        if (owned == 0) t.Fail("structure non allouée par CoTaskMemAlloc (IMalloc::DidAlloc = 0)");
        if (owned < 0) t.Info("IMalloc::DidAlloc indéterminé ; libération par CoTaskMemFree sans erreur");
    }
    CoTaskMemFree(p);
}

// ===========================================================================
// T03 Initialize
// ===========================================================================
void T03(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x0301), false);
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize v3 [topologie, onde, sortie]", S_OK, InitV3(a, e.collection.Get()));
        ExpectHr(t, "2e Initialize", APOERR_ALREADY_INITIALIZED, InitV3(a, e.collection.Get()));
    }
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize v2", S_OK, InitV2(a, e.collection.Get()));
    }
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize v1", S_OK, InitV1(a, e.collection.Get()));
    }
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize(0, nullptr)", S_OK, a.apo->Initialize(0, nullptr));
        ExpectHr(t, "2e Initialize après (0, nullptr)", APOERR_ALREADY_INITIALIZED, a.apo->Initialize(0, nullptr));
    }
    const CLSID wrong = { 0xEC1CC9CE, 0xFAED, 0x4822, { 0x82, 0x8A, 0x82, 0xA8, 0x1A, 0x6F, 0x01, 0x8F } };
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize v3 mauvais CLSID", APOERR_INVALID_APO_CLSID, InitV3(a, e.collection.Get(), FALSE, wrong));
    }
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "Initialize v2 mauvais CLSID", APOERR_INVALID_APO_CLSID, InitV2(a, e.collection.Get(), wrong));
    }
    {
        // Tailles non reconnues (révision 3) : acceptées, car Windows peut être plus récent
        // que le SDK. Seuls un pointeur nul avec une taille non nulle et un mauvais CLSID
        // sont refusés. Tampon de zéros : aucun pointeur à suivre.
        alignas(8) BYTE buf[256]{};
        auto* base = reinterpret_cast<APOInitBaseStruct*>(buf);
        base->clsid = CLSID_OpticalVolumeApo;
        // Attention : sizeof(v3) + 8 == sizeof(v2).
        const UINT32 sizes[] = { 7, static_cast<UINT32>(sizeof(APOInitBaseStruct)),
                                 static_cast<UINT32>(sizeof(APOInitSystemEffects) + 8),
                                 static_cast<UINT32>(sizeof(APOInitSystemEffects2) + 8) };
        for (UINT32 s : sizes) {
            if (s == sizeof(APOInitSystemEffects) || s == sizeof(APOInitSystemEffects2) || s == sizeof(APOInitSystemEffects3))
                continue;
            Apo a;
            if (!CreateApo(t, a)) return;
            base->cbSize = s;
            HRESULT hr = a.apo->Initialize(s, buf);
            if (hr != S_OK) t.Fail("Initialize(taille %u) : attendu S_OK (taille tolérée), obtenu %s", s, HrText(hr).c_str());
            ExpectHr(t, "2e Initialize après taille tolérée", APOERR_ALREADY_INITIALIZED, a.apo->Initialize(s, buf));
        }
        // Mauvais CLSID avec une taille non reconnue : toujours refusé.
        {
            Apo a;
            if (!CreateApo(t, a)) return;
            base->clsid = wrong;
            const UINT32 s = static_cast<UINT32>(sizeof(APOInitSystemEffects2) + 8);
            base->cbSize = s;
            ExpectHr(t, "Initialize taille non reconnue, mauvais CLSID", APOERR_INVALID_APO_CLSID, a.apo->Initialize(s, buf));
            base->clsid = CLSID_OpticalVolumeApo;
        }
        // Pointeur nul avec une taille non nulle : E_INVALIDARG.
        {
            Apo a;
            if (!CreateApo(t, a)) return;
            ExpectHr(t, "Initialize(taille v3, nullptr)", E_INVALIDARG,
                     a.apo->Initialize(static_cast<UINT32>(sizeof(APOInitSystemEffects3)), nullptr));
        }
    }
}

// ===========================================================================
// T04 Choix de la sortie dans la collection
// ===========================================================================
void T04(TestContext& t)
{
    // Cas 1 : la sortie {0.0.0.…} en tête de liste.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x0401), false);
        ComPtr<FakeMMDeviceCollection> c;
        c.Attach(new FakeMMDeviceCollection());
        c->Add(e.device.Get());
        c->Add(e.topology.Get());
        c->Add(e.wave.Get());
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize [sortie, topologie, onde]", S_OK, InitV3(a, c.Get()))) return;
        std::wstring id;
        if (RegisteredDevice(t, a, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &id, nullptr) && _wcsicmp(id.c_str(), e.device->Id().c_str()) != 0)
            t.Fail("[sortie, topologie, onde] : sortie retenue \"%s\"", Narrow(id).c_str());
    }
    // Cas 2 : la sortie au milieu.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x0402), false);
        ComPtr<FakeMMDeviceCollection> c;
        c.Attach(new FakeMMDeviceCollection());
        c->Add(e.topology.Get());
        c->Add(e.device.Get());
        c->Add(e.wave.Get());
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize [topologie, sortie, onde]", S_OK, InitV3(a, c.Get()))) return;
        std::wstring id;
        if (RegisteredDevice(t, a, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &id, nullptr) && _wcsicmp(id.c_str(), e.device->Id().c_str()) != 0)
            t.Fail("[topologie, sortie, onde] : sortie retenue \"%s\"", Narrow(id).c_str());
    }
    // Cas 3 : aucun ID {0.0.0.…} : le dernier élément.
    {
        ComPtr<FakeMMDevice> d1 = MakeDevice(L"{2}.\\\\?\\bench#premier", nullptr);
        ComPtr<FakeMMDevice> d2 = MakeDevice(L"{2}.\\\\?\\bench#deuxieme", nullptr);
        ComPtr<FakeMMDevice> d3 = MakeDevice(L"{2}.\\\\?\\bench#dernier", nullptr);
        ComPtr<FakeMMDeviceCollection> c;
        c.Attach(new FakeMMDeviceCollection());
        c->Add(d1.Get());
        c->Add(d2.Get());
        c->Add(d3.Get());
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize sans ID {0.0.0.}", S_OK, InitV3(a, c.Get()))) return;
        std::wstring id;
        if (RegisteredDevice(t, a, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &id, nullptr) && id != d3->Id())
            t.Fail("sans ID {0.0.0.} : attendu le dernier élément, obtenu \"%s\"", Narrow(id).c_str());
    }
}

// ===========================================================================
// T05 Formats d'entrée/sortie
// ===========================================================================
using FormatQuery = HRESULT (STDMETHODCALLTYPE IAudioProcessingObject::*)(IAudioMediaType*, IAudioMediaType*, IAudioMediaType**);

bool CheckSuggestion(TestContext& t, const char* label, IAudioMediaType* s, UINT32 ch, UINT32 rate)
{
    if (!s) {
        t.Fail("%s : aucune suggestion", label);
        return false;
    }
    BOOL compressed = TRUE;
    UNCOMPRESSEDAUDIOFORMAT u{};
    if (FAILED(s->IsCompressedFormat(&compressed)) || compressed || FAILED(s->GetUncompressedAudioFormat(&u))) {
        t.Fail("%s : suggestion illisible ou compressée", label);
        return false;
    }
    if (u.guidFormatType != kSubtypeIeeeFloat || u.dwBytesPerSampleContainer != 4 || u.dwValidBitsPerSample != 32 ||
        u.dwSamplesPerFrame != ch || u.fFramesPerSecond != static_cast<float>(rate)) {
        t.Fail("%s : suggestion %s %u octets %u bits %u canaux %.0f Hz, attendu float32 %u canaux %u Hz", label,
               u.guidFormatType == kSubtypeIeeeFloat ? "float" : "non-float", u.dwBytesPerSampleContainer,
               u.dwValidBitsPerSample, u.dwSamplesPerFrame, u.fFramesPerSecond, ch, rate);
        return false;
    }
    const WAVEFORMATEX* w = s->GetAudioFormat();
    if (!w || w->nChannels != ch || w->nSamplesPerSec != rate) {
        t.Fail("%s : WAVEFORMATEX de la suggestion incohérent", label);
        return false;
    }
    return true;
}

void CheckFormats(TestContext& t, Apo& a, FormatQuery q, const char* side)
{
    IAudioProcessingObject* apo = a.apo.Get();
    char label[160];

    // float32 conforme : S_OK et même pointeur, référence ajoutée.
    const UINT32 channels[] = { 1, 2, 6, 8 };
    const UINT32 rates[] = { 44100, 48000, 96000, 192000, 384000 };
    for (UINT32 ch : channels) {
        for (UINT32 rate : rates) {
            auto req = MakeFormat(SampleKind::Float32, ch, rate);
            ULONG before = req->RefCount();
            IAudioMediaType* sup = nullptr;
            HRESULT hr = (apo->*q)(nullptr, req.Get(), &sup);
            snprintf(label, sizeof(label), "%s float32 %u canaux %u Hz", side, ch, rate);
            if (hr != S_OK) t.Fail("%s : attendu S_OK, obtenu %s", label, HrText(hr).c_str());
            else if (sup != req.Get()) t.Fail("%s : pointeur différent de la demande", label);
            else if (req->RefCount() != before + 1) t.Fail("%s : référence non ajoutée", label);
            if (sup) sup->Release();
        }
    }
    // Avec un opposé identique (objet distinct) : S_OK.
    {
        auto req = MakeFormat(SampleKind::Float32, 2, 48000);
        auto opp = MakeFormat(SampleKind::Float32, 2, 48000);
        IAudioMediaType* sup = nullptr;
        HRESULT hr = (apo->*q)(opp.Get(), req.Get(), &sup);
        snprintf(label, sizeof(label), "%s float32 avec opposé identique", side);
        if (hr != S_OK || sup != req.Get()) t.Fail("%s : attendu S_OK et même pointeur, obtenu %s", label, HrText(hr).c_str());
        if (sup) sup->Release();
    }
    // int16 et float64 : S_FALSE et suggestion float32 mêmes canaux et fréquence.
    const SampleKind others[] = { SampleKind::Int16, SampleKind::Float64 };
    for (SampleKind k : others) {
        auto req = MakeFormat(k, 6, 96000);
        IAudioMediaType* sup = nullptr;
        HRESULT hr = (apo->*q)(nullptr, req.Get(), &sup);
        snprintf(label, sizeof(label), "%s %s 6 canaux 96000 Hz", side, k == SampleKind::Int16 ? "int16" : "float64");
        if (hr != S_FALSE) t.Fail("%s : attendu S_FALSE, obtenu %s", label, HrText(hr).c_str());
        else CheckSuggestion(t, label, sup, 6, 96000);
        if (sup) sup->Release();
    }
    // Opposé différent : suggestion = canaux et fréquence de l'opposé.
    {
        struct Case { SampleKind k; UINT32 ch, rate, oppCh, oppRate; };
        const Case cases[] = { { SampleKind::Float32, 2, 44100, 2, 48000 },
                               { SampleKind::Float32, 2, 48000, 6, 48000 },
                               { SampleKind::Int16, 2, 44100, 8, 96000 } };
        for (const Case& c : cases) {
            auto req = MakeFormat(c.k, c.ch, c.rate);
            auto opp = MakeFormat(SampleKind::Float32, c.oppCh, c.oppRate);
            IAudioMediaType* sup = nullptr;
            HRESULT hr = (apo->*q)(opp.Get(), req.Get(), &sup);
            snprintf(label, sizeof(label), "%s demande %u canaux %u Hz, opposé %u canaux %u Hz", side, c.ch, c.rate, c.oppCh, c.oppRate);
            if (hr != S_FALSE) t.Fail("%s : attendu S_FALSE, obtenu %s", label, HrText(hr).c_str());
            else CheckSuggestion(t, label, sup, c.oppCh, c.oppRate);
            if (sup) sup->Release();
        }
    }
    // Compressé ou hors bornes : APOERR_FORMAT_NOT_SUPPORTED, sortie intacte.
    {
        struct Case { SampleKind k; UINT32 ch, rate; const char* name; };
        const Case cases[] = { { SampleKind::Compressed, 2, 48000, "compressé (AC-3 S/PDIF)" },
                               { SampleKind::Float32, 4097, 48000, "float32 4097 canaux" },
                               { SampleKind::Float32, 2, 384001, "float32 384001 Hz" },
                               { SampleKind::Float32, 2, 5, "float32 5 Hz" } };
        for (const Case& c : cases) {
            auto req = MakeFormat(c.k, c.ch, c.rate);
            auto sentinel = MakeFormat(SampleKind::Float32, 1, 8000);
            ULONG before = sentinel->RefCount();
            IAudioMediaType* sup = sentinel.Get();
            HRESULT hr = (apo->*q)(nullptr, req.Get(), &sup);
            snprintf(label, sizeof(label), "%s %s", side, c.name);
            if (hr != APOERR_FORMAT_NOT_SUPPORTED)
                t.Fail("%s : attendu APOERR_FORMAT_NOT_SUPPORTED, obtenu %s", label, HrText(hr).c_str());
            if (sup != sentinel.Get() || sentinel->RefCount() != before) {
                t.Fail("%s : pointeur de sortie modifié", label);
                if (sup && sup != sentinel.Get() && SUCCEEDED(hr)) sup->Release();
            }
        }
    }
    // Pointeurs nuls : E_POINTER.
    {
        auto req = MakeFormat(SampleKind::Float32, 2, 48000);
        IAudioMediaType* sup = nullptr;
        HRESULT hr = (apo->*q)(nullptr, nullptr, &sup);
        snprintf(label, sizeof(label), "%s demande nulle", side);
        ExpectHr(t, label, E_POINTER, hr);
        if (sup && SUCCEEDED(hr)) sup->Release();
        hr = (apo->*q)(nullptr, req.Get(), nullptr);
        snprintf(label, sizeof(label), "%s sortie nulle", side);
        ExpectHr(t, label, E_POINTER, hr);
    }
}

void T05(TestContext& t)
{
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize(0, nullptr)", S_OK, a.apo->Initialize(0, nullptr))) return;
    CheckFormats(t, a, &IAudioProcessingObject::IsInputFormatSupported, "entrée");
    CheckFormats(t, a, &IAudioProcessingObject::IsOutputFormatSupported, "sortie");
}

// ===========================================================================
// T06 LockForProcess / UnlockForProcess
// ===========================================================================
void T06(TestContext& t)
{
    auto f2 = MakeFormat(SampleKind::Float32, 2, 48000);
    auto f1 = MakeFormat(SampleKind::Float32, 1, 48000);
    auto f2r = MakeFormat(SampleKind::Float32, 2, 44100);
    auto i16 = MakeFormat(SampleKind::Int16, 2, 48000);
    IAudioMediaType* p2 = f2.Get();
    IAudioMediaType* p1 = f1.Get();
    IAudioMediaType* p2r = f2r.Get();
    IAudioMediaType* pi16 = i16.Get();
    IAudioMediaType* two[2] = { p2, p2 };

    // Avant Initialize.
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        ExpectHr(t, "LockForProcess avant Initialize", APOERR_NOT_INITIALIZED, LockWith(a.cfg.Get(), &p2, 1, &p2, 1, 480));
    }

    Endpoint e = MakeEndpoint(EndpointId(0x0601), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize v3", S_OK, InitV3(a, e.collection.Get()))) return;

    UINT32 n = 0;
    ExpectHr(t, "GetInputChannelCount avant verrouillage", APOERR_NOT_INITIALIZED, a.apo->GetInputChannelCount(&n));
    ExpectHr(t, "UnlockForProcess sans verrou", APOERR_ALREADY_UNLOCKED, a.cfg->UnlockForProcess());
    ExpectHr(t, "entrée 2 canaux, sortie 1 canal", APOERR_INVALID_CONNECTION_FORMAT, LockWith(a.cfg.Get(), &p2, 1, &p1, 1, 480));
    ExpectHr(t, "entrée 48000 Hz, sortie 44100 Hz", APOERR_INVALID_CONNECTION_FORMAT, LockWith(a.cfg.Get(), &p2, 1, &p2r, 1, 480));
    ExpectHr(t, "int16 en entrée et sortie", APOERR_INVALID_CONNECTION_FORMAT, LockWith(a.cfg.Get(), &pi16, 1, &pi16, 1, 480));
    ExpectHr(t, "2 entrées", APOERR_NUM_CONNECTIONS_INVALID, LockWith(a.cfg.Get(), two, 2, &p2, 1, 480));
    ExpectHr(t, "2 sorties", APOERR_NUM_CONNECTIONS_INVALID, LockWith(a.cfg.Get(), &p2, 1, two, 2, 480));
    ExpectHr(t, "0 entrée", APOERR_NUM_CONNECTIONS_INVALID, LockWith(a.cfg.Get(), &p2, 0, &p2, 1, 480));

    if (!ExpectHr(t, "LockForProcess valide", S_OK, LockWith(a.cfg.Get(), &p2, 1, &p2, 1, 480))) return;
    HRESULT hr = a.apo->GetInputChannelCount(&n);
    if (hr != S_OK || n != 2) t.Fail("GetInputChannelCount verrouillé : %s, %u canaux (attendu 2)", HrText(hr).c_str(), n);
    ExpectHr(t, "double verrou", APOERR_APO_LOCKED, LockWith(a.cfg.Get(), &p2, 1, &p2, 1, 480));
    ExpectHr(t, "UnlockForProcess", S_OK, a.cfg->UnlockForProcess());
    ExpectHr(t, "2e UnlockForProcess", APOERR_ALREADY_UNLOCKED, a.cfg->UnlockForProcess());
    ExpectHr(t, "nouveau verrou après déverrouillage", S_OK, LockWith(a.cfg.Get(), &p1, 1, &p1, 1, 960));
    hr = a.apo->GetInputChannelCount(&n);
    if (hr != S_OK || n != 1) t.Fail("GetInputChannelCount après reverrouillage : %s, %u canaux (attendu 1)", HrText(hr).c_str(), n);
    ExpectHr(t, "UnlockForProcess final", S_OK, a.cfg->UnlockForProcess());
}

// ===========================================================================
// T07 Notification initiale VOLUME2 (-20 dB, max 0)
// ===========================================================================
void T07(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x0701), false); // seule source : la notification
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.1f, -20.0f, 0.0f);
    Notify(t, a, n);
    const float g = DbGain(-20.0f);

    // Premier tampon : fondu d'entrée depuis le silence, jamais de départ à plein volume.
    if (!p.RunConst(t, 480)) return;
    float first = p.out[0];
    float maxFirst = g / static_cast<float>(p.rampFrames) * 1.01f;
    if (!(first >= 0.0f && first <= maxFirst))
        t.Fail("1re trame : attendu au plus %.6f (fondu depuis 0), obtenu %.6f (trame 0, canal 0)", maxFirst, first);

    // Après la rampe : sortie = entrée × 0.1 (signal quelconque).
    UINT32 done = 480;
    while (done < p.rampFrames) {
        if (!p.RunConst(t, 480)) return;
        done += 480;
    }
    Rng rng(7);
    for (int i = 0; i < 4; ++i) {
        if (!p.RunRandom(t, 480, rng)) return;
        if (!p.CheckScaled(t, 480, g, "sortie = entrée × 0.1")) return;
    }
}

// ===========================================================================
// T08 Rampe
// ===========================================================================
// Analyse une rampe de g0 vers g1 sur le canal 0 du tampon ; vérifie aussi l'égalité des canaux.
void CheckRamp(TestContext& t, Processor& p, UINT32 frames, float g0, float g1, const char* label)
{
    const UINT32 N = p.rampFrames;
    const float step = (g1 - g0) / static_cast<float>(N);
    // ε : erreur d'arrondi cumulée de N additions en float (1 ulp relatif ≈ 1.2e-7 par pas).
    const float eps = static_cast<float>(N) * 1.2e-7f * (std::max)(fabsf(g0), fabsf(g1)) + 1e-6f;
    const float maxJump = fabsf(g1 - g0) / static_cast<float>(N) + eps;
    float prev = g0;
    for (UINT32 k = 0; k < frames; ++k) {
        float y = p.out[static_cast<size_t>(k) * p.ch];
        for (UINT32 c = 1; c < p.ch; ++c) {
            if (p.out[static_cast<size_t>(k) * p.ch + c] != y) {
                t.Fail("%s : canaux différents (trame %u, canal %u)", label, k, c);
                return;
            }
        }
        if (fabsf(y - prev) > maxJump) {
            t.Fail("%s : saut %.7f > %.7f (trame %u)", label, fabsf(y - prev), maxJump, k);
            return;
        }
        if ((g1 < g0 && y > prev + 1e-7f) || (g1 > g0 && y < prev - 1e-7f)) {
            t.Fail("%s : non monotone (trame %u : %.7f après %.7f)", label, k, y, prev);
            return;
        }
        if (k + 1 < N) {
            float lin = g0 + static_cast<float>(k + 1) * step;
            if (fabsf(y - lin) > eps) {
                t.Fail("%s : non linéaire, attendu %.6f, obtenu %.6f (trame %u)", label, lin, y, k);
                return;
            }
            if (k + 2 == N && Near(g1, y) && fabsf(step) > 1e-5f) {
                t.Fail("%s : cible atteinte avant la trame %u", label, N);
                return;
            }
        } else if (!Near(g1, y)) {
            t.Fail("%s : attendu %.6f, obtenu %.6f (trame %u, canal 0) ; cible attendue exactement à la trame %u",
                   label, g1, y, k, N);
            return;
        }
        prev = y;
    }
}

void T08(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x0801), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 4800);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    const UINT32 N = p.rampFrames;
    if (N != 1440) t.Info("rampe calculée par le banc : %u trames", N);

    // Palier g0 = -6 dB.
    const float g0 = DbGain(-6.0f), g1 = DbGain(-20.0f), g2 = DbGain(-3.0f), g3 = DbGain(-40.0f);
    auto n0 = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -6.0f, 0.0f);
    Notify(t, a, n0);
    if (!p.Settle(t, g0, "palier -6 dB")) return;

    // Descente g0 → g1 dans un seul tampon de 2N trames.
    auto n1 = VolumeNotification::MakeV2(e.device.Get(), false, 0.1f, -20.0f, 0.0f);
    Notify(t, a, n1);
    if (!p.RunConst(t, 2 * N)) return;
    CheckRamp(t, p, 2 * N, g0, g1, "rampe -6 → -20 dB");
    if (t.Failed()) return;

    // Montée g1 → g2 interrompue à mi-course, puis nouvelle cible g3.
    auto n2 = VolumeNotification::MakeV2(e.device.Get(), false, 0.7f, -3.0f, 0.0f);
    Notify(t, a, n2);
    const UINT32 half = N / 2;
    if (!p.RunConst(t, half)) return;
    CheckRamp(t, p, half, g1, g2, "rampe -20 → -3 dB (première moitié)");
    if (t.Failed()) return;
    const float gcur = p.out[static_cast<size_t>(half - 1) * p.ch];

    auto n3 = VolumeNotification::MakeV2(e.device.Get(), false, 0.01f, -40.0f, 0.0f);
    Notify(t, a, n3);
    if (!p.RunConst(t, 2 * N)) return;
    // La nouvelle rampe repart du gain courant (pas de saut) et atteint g3 en N trames.
    CheckRamp(t, p, 2 * N, gcur, g3, "nouvelle cible en cours de rampe");
}

// ===========================================================================
// T09 Silence avant toute valeur
// ===========================================================================
void T09(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x0901), false); // Activate en échec
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    double t0 = NowMs();
    for (int i = 0; i < 5; ++i) {
        if (!p.RunConst(t, 480)) return;
        if (!p.CheckConst(t, 480, 0.0f, "premiers tampons")) return;
    }
    // Toujours le silence après la fin de l'attente initiale (25 ms) et avant le gain de secours (300 ms).
    double wait = 100.0 - (NowMs() - t0);
    if (wait > 0) Sleep(static_cast<DWORD>(wait));
    if (!p.RunConst(t, 480)) return;
    p.CheckConst(t, 480, 0.0f, "après 100 ms sans valeur");
}

// ===========================================================================
// T10 Sourdine
// ===========================================================================
void T10(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1001), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    auto n1 = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
    Notify(t, a, n1);
    if (!p.Settle(t, DbGain(-10.0f), "-10 dB")) return;
    auto n2 = VolumeNotification::MakeV2(e.device.Get(), true, 0.5f, -10.0f, 0.0f);
    Notify(t, a, n2);
    if (!p.Settle(t, 0.0f, "sourdine")) return;
    auto n3 = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
    Notify(t, a, n3);
    p.Settle(t, DbGain(-10.0f), "sourdine levée");
}

// ===========================================================================
// T11 Curseur à 0 % non muet
// ===========================================================================
void T11(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1101), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    auto n1 = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
    Notify(t, a, n1);
    if (!p.Settle(t, DbGain(-10.0f), "-10 dB")) return;
    auto n2 = VolumeNotification::MakeV2(e.device.Get(), false, 0.0f, -64.0f, 0.0f);
    Notify(t, a, n2);
    if (!p.Settle(t, 0.0f, "scalaire 0, -64 dB")) return;
    auto n3 = VolumeNotification::MakeV2(e.device.Get(), false, 0.01f, -63.0f, 0.0f);
    Notify(t, a, n3);
    if (!p.Settle(t, OracleGain(false, 0.01f, -63.0f, 0.0f), "scalaire 0.01, -63 dB")) return;
    auto n4 = VolumeNotification::MakeV2(e.device.Get(), false, 0.004f, -63.5f, 0.0f);
    Notify(t, a, n4);
    p.Settle(t, 0.0f, "scalaire 0.004");
}

// ===========================================================================
// T12 Bornes dB
// ===========================================================================
void T12(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1201), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    const float nan = std::numeric_limits<float>::quiet_NaN();
    const float inf = std::numeric_limits<float>::infinity();
    struct Case { float master, max; const char* label; };
    const Case cases[] = {
        { 6.0f, 6.0f, "master +6 / max +6" },
        { 0.0f, 6.0f, "master 0 / max +6" },
        { -130.0f, 0.0f, "master -130" },
        { -20.0f, 0.0f, "master -20" },
        { nan, 0.0f, "master NaN" },
        { -20.0f, nan, "max NaN" },
        { -inf, 0.0f, "master -inf" },
        { 3.0f, 0.0f, "master +3 / max 0" },
        { -119.0f, 0.0f, "master -119" },
        { -120.0f, 0.0f, "master -120" },
    };
    for (const Case& c : cases) {
        auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, c.master, c.max);
        Notify(t, a, n);
        if (!p.Settle(t, OracleGain(false, 0.5f, c.master, c.max), c.label)) return;
    }
    // Repères explicites du document.
    if (!Near(1.0f, OracleGain(false, 0.5f, 6.0f, 6.0f)) || !Near(0.501187f, OracleGain(false, 0.5f, 0.0f, 6.0f)) ||
        OracleGain(false, 0.5f, -130.0f, 0.0f) != 0.0f || OracleGain(false, 0.5f, nan, 0.0f) != 0.0f)
        t.Fail("oracle du banc incohérent avec 6.1");
}

// ===========================================================================
// T13 Notification d'une autre sortie
// ===========================================================================
void T13(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1301), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    auto n1 = VolumeNotification::MakeV2(e.device.Get(), false, 0.1f, -20.0f, 0.0f);
    Notify(t, a, n1);
    if (!p.Settle(t, DbGain(-20.0f), "propre sortie -20 dB")) return;

    // Autre sortie : ignorée.
    ComPtr<FakeMMDevice> other = MakeDevice(EndpointId(0x1302), nullptr);
    auto n2 = VolumeNotification::MakeV2(other.Get(), false, 1.0f, 0.0f, 0.0f);
    Notify(t, a, n2);
    auto n2b = VolumeNotification::MakeV1(other.Get(), true, 0.0f);
    Notify(t, a, n2b);
    if (!p.Settle(t, DbGain(-20.0f), "après notification d'une autre sortie")) return;

    // Notifications invalides : ignorées sans plantage.
    {
        DWORD code = SehNotify(a.notif.Get(), nullptr);
        if (code) t.Fail("HandleNotification(nullptr) : exception 0x%08X", static_cast<unsigned>(code));
        auto bad = VolumeNotification::MakeV2(e.device.Get(), false, 1.0f, 0.0f, 0.0f);
        bad.Get()->audioEndpointVolumeChange2.volume = nullptr;
        Notify(t, a, bad);
        auto wrongType = VolumeNotification::MakeV2(e.device.Get(), false, 1.0f, 0.0f, 0.0f);
        wrongType.Get()->type = APO_NOTIFICATION_TYPE_ENDPOINT_PROPERTY_CHANGE;
        wrongType.Get()->audioEndpointPropertyChange.endpoint = e.device.Get();
        wrongType.Get()->audioEndpointPropertyChange.propertyStore = nullptr;
        Notify(t, a, wrongType);
        if (!p.Settle(t, DbGain(-20.0f), "après notifications invalides")) return;
    }

    // Même ID en majuscules : comparaison sans casse, acceptée.
    std::wstring upper = e.device->Id();
    for (auto& ch : upper) ch = static_cast<wchar_t>(towupper(ch));
    ComPtr<FakeMMDevice> same = MakeDevice(upper, nullptr);
    auto n3 = VolumeNotification::MakeV2(same.Get(), false, 0.5f, -6.0f, 0.0f);
    Notify(t, a, n3);
    p.Settle(t, DbGain(-6.0f), "même sortie, ID en majuscules");
}

// ===========================================================================
// T14 Notification VOLUME (v1)
// ===========================================================================
void T14(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1401), true);
    e.volume->Set(-12.0f, 0.5f, false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    // Lecture initiale de repli (25 ms en délais rapides) pour partir d'un gain connu.
    double el = 0;
    if (!p.WaitFor(t, DbGain(-12.0f), 1000, &el)) {
        t.Fail("gain initial -12 dB non obtenu en %.0f ms", el);
        return;
    }

    // Non muet : le fil relit les dB sur le faux IAudioEndpointVolume.
    e.volume->Set(-6.0f, 0.6f, false);
    long calls = e.volume->GetLevelCalls();
    auto n1 = VolumeNotification::MakeV1(e.device.Get(), false, 0.6f);
    Notify(t, a, n1);
    float last = 0;
    if (!p.WaitFor(t, DbGain(-6.0f), 1000, &el, &last)) {
        t.Fail("VOLUME non muet : attendu %.6f, obtenu %.6f après %.0f ms", DbGain(-6.0f), last, el);
        return;
    }
    if (e.volume->GetLevelCalls() <= calls) t.Fail("GetMasterVolumeLevel non appelé après la notification VOLUME");
    t.Info("VOLUME non muet : gain relu en %.1f ms", el);

    // Sourdine : 0 immédiatement (sans attendre le fil).
    e.volume->Set(-6.0f, 0.6f, true);
    auto n2 = VolumeNotification::MakeV1(e.device.Get(), true, 0.6f);
    Notify(t, a, n2);
    if (!p.Settle(t, 0.0f, "VOLUME en sourdine (immédiat)")) return;

    // Curseur à 0 % : 0 immédiatement.
    e.volume->Set(-6.0f, 0.6f, false);
    auto n3 = VolumeNotification::MakeV1(e.device.Get(), false, 0.6f);
    Notify(t, a, n3);
    if (!p.WaitFor(t, DbGain(-6.0f), 1000, &el, &last)) {
        t.Fail("sourdine levée : attendu %.6f, obtenu %.6f", DbGain(-6.0f), last);
        return;
    }
    e.volume->Set(-64.0f, 0.0f, false);
    auto n4 = VolumeNotification::MakeV1(e.device.Get(), false, 0.0f);
    Notify(t, a, n4);
    p.Settle(t, 0.0f, "VOLUME scalaire 0 (immédiat)");
}

// ===========================================================================
// T15 Lecture initiale de repli
// ===========================================================================
void T15(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1501), true);
    e.volume->Set(-12.0f, 0.5f, false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    double el = 0;
    float last = 0;
    if (!p.WaitFor(t, DbGain(-12.0f), 1000, &el, &last)) {
        t.Fail("attendu %.6f, obtenu %.6f après %.0f ms", DbGain(-12.0f), last, el);
        return;
    }
    if (e.device->ActivateCalls() == 0) t.Fail("Activate jamais appelé");
    if (e.volume->GetLevelCalls() == 0) t.Fail("GetMasterVolumeLevel jamais appelé");
    t.Info("gain -12 dB obtenu %.1f ms après le verrouillage (attendu ~25 ms + rampe)", el);
}

// ===========================================================================
// T16 Rappel de repli
// ===========================================================================
void T16(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1601), true);
    e.volume->Set(-20.0f, 0.3f, false);
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        double t0 = NowMs();

        // Attente de l'enregistrement du rappel (~200 ms en délais rapides).
        ComPtr<IAudioEndpointVolumeCallback> cb;
        while (!cb && NowMs() - t0 < 2000) {
            cb.Attach(e.volume->GetCallback());
            if (!cb) {
                p.RunConst(t, 480);
                Sleep(5);
            }
        }
        double regMs = NowMs() - t0;
        if (!cb) {
            t.Fail("aucun rappel enregistré après %.0f ms", regMs);
            return;
        }
        t.Info("rappel enregistré %.0f ms après le verrouillage (attendu ~200 ms)", regMs);
        if (regMs < 150) t.Fail("rappel enregistré trop tôt (%.0f ms, attendu ~200 ms)", regMs);

        // Changement à -6 dB signalé par OnNotify : le fil relit les dB.
        e.volume->Set(-6.0f, 0.6f, false);
        CallbackData d(false, 0.6f);
        HRESULT hr = S_OK;
        DWORD code = SehOnNotify(cb.Get(), d.Get(), &hr);
        if (code) {
            t.Fail("exception 0x%08X dans OnNotify", static_cast<unsigned>(code));
            return;
        }
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, DbGain(-6.0f), 1000, &el, &last)) {
            t.Fail("après OnNotify : attendu %.6f, obtenu %.6f", DbGain(-6.0f), last);
            return;
        }
        // Sourdine par le rappel : 0 immédiatement.
        e.volume->Set(-6.0f, 0.6f, true);
        CallbackData m(true, 0.6f);
        code = SehOnNotify(cb.Get(), m.Get(), &hr);
        if (code) {
            t.Fail("exception 0x%08X dans OnNotify (sourdine)", static_cast<unsigned>(code));
            return;
        }
        if (!p.Settle(t, 0.0f, "OnNotify en sourdine (immédiat)")) return;
    }
    // À l'arrêt du fil, le rappel doit être désenregistré.
    double t1 = NowMs();
    while (e.volume->UnregisterCalls() == 0 && NowMs() - t1 < 3000) Sleep(10);
    if (e.volume->UnregisterCalls() == 0) t.Fail("UnregisterControlChangeNotify non appelé après libération de l'APO");
}

// ===========================================================================
// T17 Gain de secours
// ===========================================================================
void T17(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1701), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    const float g = DbGain(ov::kFallbackGainDb);
    double el = 0;
    float last = 0;
    if (!p.WaitFor(t, g, 3000, &el, &last)) {
        t.Fail("attendu %.6f (-30 dB), obtenu %.6f après %.0f ms", g, last, el);
        return;
    }
    t.Info("gain de secours -30 dB atteint %.0f ms après le verrouillage (attendu ~300 ms + rampe)", el);
    if (el < 200) t.Fail("gain de secours publié trop tôt (%.0f ms, attendu ~300 ms)", el);
}

// ===========================================================================
// T18 Tampon BUFFER_SILENT
// ===========================================================================
void T18(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x1801), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.1f, -20.0f, 0.0f);
    Notify(t, a, n);

    std::fill(p.in.begin(), p.in.end(), 0.0f);
    std::fill(p.out.begin(), p.out.end(), kSentinel);
    APO_CONNECTION_PROPERTY st{};
    DWORD code = p.Call(300, BUFFER_SILENT, false, &st);
    if (code) {
        t.Fail("exception 0x%08X dans APOProcess", static_cast<unsigned>(code));
        return;
    }
    if (st.u32BufferFlags != BUFFER_SILENT) t.Fail("drapeau de sortie : attendu BUFFER_SILENT, obtenu %u", static_cast<unsigned>(st.u32BufferFlags));
    if (st.u32ValidFrameCount != 300) t.Fail("trames de sortie : attendu 300, obtenu %u", st.u32ValidFrameCount);
    for (size_t i = 0; i < p.out.size(); ++i) {
        if (p.out[i] != kSentinel) {
            t.Fail("écriture dans le tampon de sortie (échantillon %zu)", i);
            break;
        }
    }
    // Après un tampon silencieux, le gain est directement la cible (pas de rampe).
    if (!p.RunConst(t, 480)) return;
    p.CheckConst(t, 480, DbGain(-20.0f), "tampon valide après BUFFER_SILENT (sans rampe)");
}

// ===========================================================================
// T19 En place / hors place
// ===========================================================================
void T19(TestContext& t)
{
    Endpoint ea = MakeEndpoint(EndpointId(0x1901), false);
    Endpoint eb = MakeEndpoint(EndpointId(0x1902), false);
    Apo a, b;
    if (!CreateApo(t, a) || !CreateApo(t, b)) return;
    if (!ExpectHr(t, "Initialize A", S_OK, InitV3(a, ea.collection.Get()))) return;
    if (!ExpectHr(t, "Initialize B", S_OK, InitV3(b, eb.collection.Get()))) return;
    Processor pa(a, 2, 48000, 480), pb(b, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess A", S_OK, pa.Lock())) return;
    if (!ExpectHr(t, "LockForProcess B", S_OK, pb.Lock())) return;

    struct Step { int buffer; bool muted; float db; };
    const Step steps[] = { { 0, false, -6.0f }, { 3, false, -20.0f }, { 8, false, 0.0f },
                           { 14, true, 0.0f }, { 20, false, -10.0f } };
    Rng ra(19), rb(19);
    size_t next = 0;
    for (int buf = 0; buf < 26; ++buf) {
        while (next < sizeof(steps) / sizeof(steps[0]) && steps[next].buffer == buf) {
            auto na = VolumeNotification::MakeV2(ea.device.Get(), steps[next].muted, 0.5f, steps[next].db, 0.0f);
            auto nb = VolumeNotification::MakeV2(eb.device.Get(), steps[next].muted, 0.5f, steps[next].db, 0.0f);
            Notify(t, a, na);
            Notify(t, b, nb);
            ++next;
        }
        if (!pa.RunRandom(t, 480, ra, true)) return;
        if (!pb.RunRandom(t, 480, rb, false)) return;
        for (size_t i = 0; i < static_cast<size_t>(480) * 2; ++i) {
            if (!Near(pb.out[i], pa.out[i])) {
                t.Fail("tampon %d : hors place %.7f, en place %.7f (trame %zu, canal %zu)", buf, pb.out[i], pa.out[i],
                       i / 2, i % 2);
                return;
            }
        }
    }
}

// ===========================================================================
// T20 Robustesse APOProcess
// ===========================================================================
bool OutUntouched(const std::vector<float>& v)
{
    for (float x : v)
        if (x != kSentinel) return false;
    return true;
}

void T20(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2001), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.1f, -20.0f, 0.0f);
    Notify(t, a, n);
    if (!p.Settle(t, DbGain(-20.0f), "mise en place")) return;

    std::fill(p.in.begin(), p.in.end(), 1.0f);
    const size_t validSamples = static_cast<size_t>(480) * 2;

    // 0 trame.
    {
        std::fill(p.out.begin(), p.out.end(), kSentinel);
        APO_CONNECTION_PROPERTY st{};
        DWORD code = p.Call(0, BUFFER_VALID, false, &st);
        if (code) t.Fail("0 trame : exception 0x%08X", static_cast<unsigned>(code));
        else if (!OutUntouched(p.out)) t.Fail("0 trame : tampon de sortie modifié");
        else if (st.u32ValidFrameCount != 0) t.Fail("0 trame : %u trames annoncées en sortie", st.u32ValidFrameCount);
    }
    // u32ValidFrameCount > maximum : borné à 480, zone de garde intacte.
    {
        std::fill(p.out.begin(), p.out.end(), kSentinel);
        APO_CONNECTION_PROPERTY st{};
        DWORD code = p.Call(100000, BUFFER_VALID, false, &st);
        if (code) t.Fail("trames > maximum : exception 0x%08X", static_cast<unsigned>(code));
        else {
            if (st.u32ValidFrameCount > 480) t.Fail("trames > maximum : %u trames annoncées (max 480)", st.u32ValidFrameCount);
            for (size_t i = validSamples; i < p.out.size(); ++i) {
                if (p.out[i] != kSentinel) {
                    t.Fail("trames > maximum : écriture au-delà de u32MaxFrameCount (échantillon %zu)", i);
                    break;
                }
            }
        }
    }

    // Pointeurs nuls et nombres de connexions invalides : rien n'est écrit.
    auto expectNothing = [&](const char* label, UINT32 nIn, APO_CONNECTION_PROPERTY** pin, UINT32 nOut,
                             APO_CONNECTION_PROPERTY** pout) {
        std::fill(p.out.begin(), p.out.end(), kSentinel);
        DWORD code = SehProcess(a.rt.Get(), nIn, pin, nOut, pout);
        if (code) t.Fail("%s : exception 0x%08X", label, static_cast<unsigned>(code));
        else if (!OutUntouched(p.out)) t.Fail("%s : tampon de sortie modifié", label);
    };
    APO_CONNECTION_PROPERTY ip{}, op{};
    auto reset = [&] {
        ip.pBuffer = reinterpret_cast<UINT_PTR>(p.in.data());
        ip.u32ValidFrameCount = 480;
        ip.u32BufferFlags = BUFFER_VALID;
        ip.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE;
        op.pBuffer = reinterpret_cast<UINT_PTR>(p.out.data());
        op.u32ValidFrameCount = 0;
        op.u32BufferFlags = BUFFER_INVALID;
        op.u32Signature = APO_CONNECTION_PROPERTY_SIGNATURE;
    };
    APO_CONNECTION_PROPERTY* pin = &ip;
    APO_CONNECTION_PROPERTY* pout = &op;
    APO_CONNECTION_PROPERTY* nullIn = nullptr;
    APO_CONNECTION_PROPERTY* twoIn[2] = { &ip, &ip };
    reset();
    expectNothing("tableau d'entrées nul", 1, nullptr, 1, &pout);
    reset();
    expectNothing("tableau de sorties nul", 1, &pin, 1, nullptr);
    reset();
    expectNothing("entrée nulle", 1, &nullIn, 1, &pout);
    reset();
    expectNothing("sortie nulle (entrée intacte)", 1, &pin, 1, &nullIn);
    reset();
    ip.pBuffer = 0;
    expectNothing("pBuffer d'entrée nul", 1, &pin, 1, &pout);
    reset();
    expectNothing("0 connexion d'entrée", 0, &pin, 1, &pout);
    reset();
    expectNothing("2 connexions d'entrée", 2, twoIn, 1, &pout);
    reset();
    expectNothing("0 connexion de sortie", 1, &pin, 0, &pout);
    reset();
    op.pBuffer = 0;
    {
        DWORD code = SehProcess(a.rt.Get(), 1, &pin, 1, &pout);
        if (code) t.Fail("pBuffer de sortie nul : exception 0x%08X", static_cast<unsigned>(code));
    }

    // Après déverrouillage : rien n'est écrit.
    p.Unlock();
    reset();
    expectNothing("après UnlockForProcess", 1, &pin, 1, &pout);

    // Instance jamais verrouillée.
    {
        Apo b;
        if (!CreateApo(t, b)) return;
        InitV3(b, e.collection.Get());
        reset();
        std::fill(p.out.begin(), p.out.end(), kSentinel);
        DWORD code = SehProcess(b.rt.Get(), 1, &pin, 1, &pout);
        if (code) t.Fail("non verrouillé : exception 0x%08X", static_cast<unsigned>(code));
        else if (!OutUntouched(p.out)) t.Fail("non verrouillé : tampon de sortie modifié");
    }
    // Instance non initialisée.
    {
        Apo b;
        if (!CreateApo(t, b)) return;
        reset();
        std::fill(p.out.begin(), p.out.end(), kSentinel);
        DWORD code = SehProcess(b.rt.Get(), 1, &pin, 1, &pout);
        if (code) t.Fail("non initialisé : exception 0x%08X", static_cast<unsigned>(code));
        else if (!OutUntouched(p.out)) t.Fail("non initialisé : tampon de sortie modifié");
    }
}

// ===========================================================================
// T21 Instance de découverte
// ===========================================================================
void T21(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2101), true);
    e.volume->Set(-12.0f, 0.5f, false);
    std::string err;
    if (!EnsureDllLoaded(err)) {
        t.Fail("DLL non chargée : %s", err.c_str());
        return;
    }
    auto before = SnapshotThreads();
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize v3 découverte", S_OK, InitV3(a, e.collection.Get(), TRUE))) return;
        Processor p(a, 2, 48000, 480);
        HRESULT hrLock = p.Lock();
        t.Info("LockForProcess sur l'instance de découverte : %s", HrText(hrLock).c_str());
        if (SUCCEEDED(hrLock)) p.RunConst(t, 480);
        Sleep(100);

        int newTotal = 0;
        int dllThreads = NewDllThreads(before, &newTotal);
        if (dllThreads != 0) t.Fail("%d fil(s) créé(s) par la DLL pour une instance de découverte", dllThreads);
        t.Info("fils nouveaux du processus : %d (dont DLL : %d)", newTotal, dllThreads);

        LPGUID ids = reinterpret_cast<LPGUID>(static_cast<uintptr_t>(1));
        UINT count = 99;
        HRESULT hr = a.fx3->GetEffectsList(&ids, &count, nullptr);
        if (hr != S_OK || count != 0 || ids != nullptr)
            t.Fail("GetEffectsList : %s, %u effet(s)", HrText(hr).c_str(), count);

        AUDIO_SYSTEMEFFECT* effects = reinterpret_cast<AUDIO_SYSTEMEFFECT*>(static_cast<uintptr_t>(1));
        count = 99;
        hr = a.fx3->GetControllableSystemEffectsList(&effects, &count, nullptr);
        if (hr != S_OK || count != 0 || effects != nullptr)
            t.Fail("GetControllableSystemEffectsList : %s, %u effet(s)", HrText(hr).c_str(), count);

        APO_NOTIFICATION_DESCRIPTOR* desc = reinterpret_cast<APO_NOTIFICATION_DESCRIPTOR*>(static_cast<uintptr_t>(1));
        DWORD dcount = 99;
        hr = a.notif->GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &desc, &dcount);
        if (hr != S_OK || dcount != 0 || desc != nullptr)
            t.Fail("GetApoNotificationRegistrationInfo2 : %s, %lu descripteur(s)", HrText(hr).c_str(), dcount);
    }

    // Contrôle de la méthode : une instance normale verrouillée crée bien un fil dans la DLL.
    {
        Endpoint e2 = MakeEndpoint(EndpointId(0x2102), false);
        auto before2 = SnapshotThreads();
        Apo a;
        if (!CreateApo(t, a)) return;
        if (SUCCEEDED(InitV3(a, e2.collection.Get()))) {
            Processor p(a, 2, 48000, 480);
            if (SUCCEEDED(p.Lock())) {
                Sleep(50);
                int n = NewDllThreads(before2, nullptr);
                if (n == 0) t.Info("contrôle : aucun fil DLL détecté pour une instance normale (méthode de comptage non validée)");
            }
        }
    }
}

// ===========================================================================
// T22 Enregistrement des notifications
// ===========================================================================
void T22(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2201), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;

    // Sans verrouillage : aucun fil de travail, le compteur de références est stable.
    const ULONG refBase = e.device->RefCount();
    struct Case { int which; APO_NOTIFICATION_TYPE max; APO_NOTIFICATION_TYPE expected; const char* label; };
    const Case cases[] = {
        { 2, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, "Info2(max=VOLUME2)" },
        { 2, APO_NOTIFICATION_TYPE_AUDIO_ENVIRONMENT_STATE_CHANGE, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, "Info2(max=7)" },
        { 2, APO_NOTIFICATION_TYPE_SYSTEM_EFFECTS_PROPERTY_CHANGE, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME, "Info2(max=SYSTEM_EFFECTS_PROPERTY_CHANGE)" },
        { 1, APO_NOTIFICATION_TYPE_NONE, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME, "Info" },
    };
    for (const Case& c : cases) {
        APO_NOTIFICATION_DESCRIPTOR* desc = nullptr;
        DWORD count = 0;
        HRESULT hr = c.which == 2 ? a.notif->GetApoNotificationRegistrationInfo2(c.max, &desc, &count)
                                  : a.notif->GetApoNotificationRegistrationInfo(&desc, &count);
        if (hr != S_OK || count != 1 || !desc) {
            t.Fail("%s : %s, %lu descripteur(s), attendu S_OK et 1", c.label, HrText(hr).c_str(), count);
            if (desc) CoTaskMemFree(desc);
            continue;
        }
        if (desc[0].type != c.expected)
            t.Fail("%s : type %d, attendu %d", c.label, static_cast<int>(desc[0].type), static_cast<int>(c.expected));
        IMMDevice* d = desc[0].audioEndpointVolume.device;
        if (d != e.device.Get()) {
            if (_wcsicmp(DeviceId(d).c_str(), e.device->Id().c_str()) != 0)
                t.Fail("%s : device n'est pas la sortie", c.label);
        } else if (e.device->RefCount() != refBase + 1) {
            t.Fail("%s : référence non ajoutée sur device (%lu au lieu de %lu)", c.label, e.device->RefCount(), refBase + 1);
        }
        if (d) d->Release();
        CoTaskMemFree(desc);
        if (e.device->RefCount() != refBase)
            t.Fail("%s : compteur de références de la sortie %lu après libération, attendu %lu", c.label,
                   e.device->RefCount(), refBase);
    }

    // Instance sans sortie connue (Initialize(0, nullptr)) : S_OK, 0 descripteur.
    Apo b;
    if (!CreateApo(t, b)) return;
    if (!ExpectHr(t, "Initialize(0, nullptr)", S_OK, b.apo->Initialize(0, nullptr))) return;
    APO_NOTIFICATION_DESCRIPTOR* desc = nullptr;
    DWORD count = 7;
    HRESULT hr = b.notif->GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &desc, &count);
    if (hr != S_OK || count != 0 || desc != nullptr)
        t.Fail("sans sortie : %s, %lu descripteur(s), attendu S_OK et 0", HrText(hr).c_str(), count);
}

// ===========================================================================
// T23 Fichier d'état
// ===========================================================================
bool ReadStatusFile(const std::wstring& path, std::string& content)
{
    for (int attempt = 0; attempt < 5; ++attempt) {
        HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                               nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            char buf[8192];
            DWORD read = 0;
            BOOL ok = ReadFile(h, buf, sizeof(buf), &read, nullptr);
            CloseHandle(h);
            if (ok) {
                content.assign(buf, read);
                return true;
            }
        }
        Sleep(10);
    }
    return false;
}

bool IsUtcStamp(const std::string& s)
{
    // aaaa-mm-jjThh:mm:ssZ
    if (s.size() != 20) return false;
    const char* pat = "dddd-dd-ddTdd:dd:ddZ";
    for (size_t i = 0; i < 20; ++i) {
        if (pat[i] == 'd') {
            if (s[i] < '0' || s[i] > '9') return false;
        } else if (s[i] != pat[i]) {
            return false;
        }
    }
    return true;
}

void T23(TestContext& t)
{
    std::wstring path = g_dll.statusDir + L"\\" + kBenchEndpointGuid + L".txt";
    DeleteFileW(path.c_str());

    Endpoint e = MakeEndpoint(kBenchEndpointId, false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.45f, -20.0f, 0.0f);
    Notify(t, a, n);

    std::string content;
    double t0 = NowMs();
    bool found = false;
    while (NowMs() - t0 < 3000) {
        p.RunConst(t, 480);
        if (ReadStatusFile(path, content) && content.find("volumeSource=notification2") != std::string::npos) {
            found = true;
            break;
        }
        Sleep(20);
    }
    if (!found) {
        if (content.empty()) t.Fail("fichier %s absent après 3 s", Narrow(path).c_str());
        else t.Fail("fichier présent mais sans volumeSource=notification2 après 3 s");
        return;
    }
    t.Info("fichier d'état écrit %.0f ms après la notification", NowMs() - t0);

    // ASCII pur, fins de ligne CRLF.
    for (size_t i = 0; i < content.size(); ++i) {
        unsigned char c = static_cast<unsigned char>(content[i]);
        if (c >= 0x80) {
            t.Fail("caractère non ASCII à l'octet %zu", i);
            break;
        }
        if (c == '\n' && (i == 0 || content[i - 1] != '\r')) {
            t.Fail("fin de ligne sans CR à l'octet %zu", i);
            break;
        }
    }
    std::map<std::string, std::string> kv;
    std::istringstream ss(content);
    std::string line;
    while (std::getline(ss, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.empty()) continue;
        size_t eq = line.find('=');
        if (eq == std::string::npos) {
            t.Fail("ligne sans '=' : \"%s\"", line.c_str());
            continue;
        }
        kv[line.substr(0, eq)] = line.substr(eq + 1);
    }
    const char* keys[] = { "format", "pid", "loadedUtc", "updatedUtc", "initStruct", "endpointId", "volumeSource",
                           "notificationsReceived", "callbackRegistered", "masterDb", "maxDb", "scalar", "muted",
                           "targetGainDb", "sampleRate", "channels", "locked", "lastError" };
    for (const char* k : keys)
        if (!kv.count(k)) t.Fail("clé absente : %s", k);
    if (t.Failed()) return;

    auto expectEq = [&](const char* k, const std::string& v) {
        if (kv[k] != v) t.Fail("%s=%s, attendu %s", k, kv[k].c_str(), v.c_str());
    };
    expectEq("format", "1");
    expectEq("pid", std::to_string(GetCurrentProcessId()));
    expectEq("initStruct", "3");
    expectEq("volumeSource", "notification2");
    expectEq("muted", "0");
    expectEq("sampleRate", "48000");
    expectEq("channels", "2");
    expectEq("locked", "1");
    if (_stricmp(kv["endpointId"].c_str(), Narrow(kBenchEndpointId).c_str()) != 0)
        t.Fail("endpointId=%s, attendu %s", kv["endpointId"].c_str(), Narrow(kBenchEndpointId).c_str());
    if (!IsUtcStamp(kv["loadedUtc"])) t.Fail("loadedUtc mal formé : %s", kv["loadedUtc"].c_str());
    if (!IsUtcStamp(kv["updatedUtc"])) t.Fail("updatedUtc mal formé : %s", kv["updatedUtc"].c_str());
    if (atol(kv["notificationsReceived"].c_str()) < 1) t.Fail("notificationsReceived=%s, attendu au moins 1", kv["notificationsReceived"].c_str());
    if (fabs(atof(kv["masterDb"].c_str()) + 20.0) > 0.05) t.Fail("masterDb=%s, attendu -20.0", kv["masterDb"].c_str());
    if (fabs(atof(kv["maxDb"].c_str())) > 0.05) t.Fail("maxDb=%s, attendu 0.0", kv["maxDb"].c_str());
    if (fabs(atof(kv["scalar"].c_str()) - 0.45) > 0.001) t.Fail("scalar=%s, attendu 0.4500", kv["scalar"].c_str());
    if (fabs(atof(kv["targetGainDb"].c_str()) + 20.0) > 0.05) t.Fail("targetGainDb=%s, attendu -20.0", kv["targetGainDb"].c_str());
    const std::string& le = kv["lastError"];
    if (le.size() != 10 || le.compare(0, 2, "0x") != 0) t.Fail("lastError mal formé : %s", le.c_str());
}

// ===========================================================================
// T24 Notifications concurrentes
// ===========================================================================
void T24(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2401), true);
    e.volume->Set(-10.0f, 0.5f, false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;

    std::atomic<bool> done{ false };
    std::atomic<DWORD> notifyException{ 0 };
    std::thread sender([&] {
        Rng rng(24);
        const float nan = std::numeric_limits<float>::quiet_NaN();
        for (int i = 0; i < 10000; ++i) {
            bool muted = (rng.Next() % 7) == 0;
            float scalar = rng.Uniform01();
            if (i % 5 == 0) {
                auto n = VolumeNotification::MakeV1(e.device.Get(), muted, scalar);
                DWORD c = SehNotify(a.notif.Get(), n.Get());
                if (c) notifyException = c;
            } else {
                float master = -80.0f + rng.Uniform01() * 90.0f;
                if (i % 97 == 0) master = nan;
                float maxDb = (rng.Next() & 1) ? 0.0f : 6.0f;
                auto n = VolumeNotification::MakeV2(e.device.Get(), muted, scalar, master, maxDb);
                DWORD c = SehNotify(a.notif.Get(), n.Get());
                if (c) notifyException = c;
            }
        }
        done = true;
    });

    unsigned long long calls = 0;
    bool bad = false;
    while (!done.load() || calls < 50) {
        if (!p.RunConst(t, 480)) {
            bad = true;
            break;
        }
        ++calls;
        for (size_t i = 0; i < static_cast<size_t>(480) * 2; ++i) {
            float v = p.out[i];
            if (!(v >= -1e-6f && v <= 1.0f + 1e-6f)) {
                t.Fail("valeur hors [0,1] : %.7f (trame %llu, canal %zu)", v, p.m_lastStart + i / 2, i % 2);
                bad = true;
                break;
            }
        }
        if (bad) break;
    }
    sender.join();
    if (notifyException) t.Fail("exception 0x%08X dans HandleNotification", static_cast<unsigned>(notifyException.load()));
    t.Info("%llu appels d'APOProcess pendant 10 000 notifications", calls);
}

// ===========================================================================
// T25 Déchargement
// ===========================================================================
void T25(TestContext& t)
{
    // Une instance complète (fil de travail, rappel) pour que le test ait du sens seul.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2501), true);
        e.volume->Set(-10.0f, 0.5f, false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
        Notify(t, a, n);
        p.Settle(t, DbGain(-10.0f), "avant libération");
    }
    g_dll.factory.Reset();

    double t0 = NowMs();
    HRESULT hr = S_FALSE;
    while (NowMs() - t0 < 3000) {
        hr = g_dll.canUnloadNow();
        if (hr == S_OK) break;
        Sleep(10);
    }
    double el = NowMs() - t0;
    if (hr != S_OK) {
        t.Fail("DllCanUnloadNow : %s après %.0f ms, attendu S_OK en moins de 3 s", HrText(hr).c_str(), el);
        return; // DLL conservée : la décharger avec un fil vivant planterait le banc.
    }
    t.Info("DllCanUnloadNow = S_OK après %.0f ms", el);
    DWORD code = SehFreeLibrary(g_dll.module);
    if (code) t.Fail("exception 0x%08X dans FreeLibrary", static_cast<unsigned>(code));
    g_dll.module = nullptr;
    g_dll.getClassObject = nullptr;
    g_dll.canUnloadNow = nullptr;
    Sleep(50);
    long live = g_liveFakes.load();
    if (live != 0) t.Info("objets factices encore vivants après déchargement : %ld (références non rendues)", live);
}

// ===========================================================================
// T26 Performance (informatif)
// ===========================================================================
void T26(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2601), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 8, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -6.0f, 0.0f);
    Notify(t, a, n);
    if (!p.Settle(t, DbGain(-6.0f), "mise en place")) return;

    Rng rng(26);
    for (auto& v : p.in) v = rng.Signed();
    const int calls = 1000; // 1000 × 480 trames = 10 s à 48 kHz
    double best = 1e9;
    for (int pass = 0; pass < 3; ++pass) {
        double t0 = NowMs();
        for (int i = 0; i < calls; ++i) {
            if (p.Call(480, BUFFER_VALID, false)) {
                t.Fail("exception dans APOProcess");
                return;
            }
        }
        best = (std::min)(best, NowMs() - t0);
    }
    // Le dernier tampon chronométré doit être correct (le chrono ne mesure pas un appel à vide).
    p.m_lastStart = 0;
    p.CheckScaled(t, 480, DbGain(-6.0f), "dernier tampon chronométré");
    t.Info("10 s de 8 canaux à 48 kHz traitées en %.2f ms (meilleur de 3 passes, limite indicative 50 ms)%s", best,
           best > 50.0 ? " : AU-DESSUS DE LA LIMITE" : "");
}

// ===========================================================================
// Tests de non-régression ajoutés après relecture (T27 à T32)
// ===========================================================================

// Valeur d'une clé du fichier d'état ("" si absente).
std::string StatusValue(const std::string& content, const char* key)
{
    std::istringstream ss(content);
    std::string line;
    const std::string prefix = std::string(key) + "=";
    while (std::getline(ss, line)) {
        if (!line.empty() && line.back() == '\r') line.pop_back();
        if (line.compare(0, prefix.size(), prefix) == 0) return line.substr(prefix.size());
    }
    return std::string();
}

std::wstring StatusPathFor(unsigned n)
{
    std::wstring id = EndpointId(n);
    std::wstring guid = id.substr(id.rfind(L'{'));
    for (auto& c : guid) c = static_cast<wchar_t>(towlower(c));
    return g_dll.statusDir + L"\\" + guid + L".txt";
}

// Instance verrouillée qui reçoit une notification VOLUME2, puis est entièrement libérée
// (déverrouillage puis destruction) : le cache de processus garde son gain.
bool RunAndReleaseInstance(TestContext& t, Endpoint& e, float masterDb, float scalar)
{
    Apo a;
    if (!CreateApo(t, a)) return false;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return false;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return false;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, scalar, masterDb, 0.0f);
    Notify(t, a, n);
    return p.Settle(t, DbGain(masterDb), "première instance");
}

// T27 Cache de gain : entrée récente utilisée, entrée périmée ignorée, gain amorcé
// jamais confirmé plafonné au gain de secours.
void T27(TestContext& t)
{
    const DWORD maxAge = ov::kCacheMaxAgeMs / 10; // délais rapides du banc

    // 1. Reconstruction immédiate : départ direct au gain mémorisé (-6 dB).
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2701), true);
        e.volume->Set(-6.0f, 0.6f, false);
        if (!RunAndReleaseInstance(t, e, -6.0f, 0.6f)) return;
        Apo b;
        if (!CreateApo(t, b)) return;
        if (!ExpectHr(t, "Initialize (2e instance)", S_OK, InitV3(b, e.collection.Get()))) return;
        Processor p(b, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess (2e instance)", S_OK, p.Lock())) return;
        if (!p.RunConst(t, 480)) return;
        if (!p.AllConst(480, DbGain(-6.0f)))
            t.Fail("cache récent : premier tampon attendu à %.6f, obtenu %.6f", DbGain(-6.0f), p.out[0]);
    }

    // 2. Entrée plus vieille que l'âge maximal, volume baissé entre-temps : silence au départ.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2702), true);
        e.volume->Set(0.0f, 1.0f, false);
        if (!RunAndReleaseInstance(t, e, 0.0f, 1.0f)) return;
        Sleep(maxAge * 2);
        e.volume->Set(-30.0f, 0.05f, false);
        Apo b;
        if (!CreateApo(t, b)) return;
        if (!ExpectHr(t, "Initialize (2e instance)", S_OK, InitV3(b, e.collection.Get()))) return;
        Processor p(b, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess (2e instance)", S_OK, p.Lock())) return;
        if (!p.RunConst(t, 480)) return;
        if (!p.AllConst(480, 0.0f)) {
            t.Fail("cache périmé : premier tampon attendu silencieux, obtenu %.6f", p.out[0]);
            return;
        }
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, DbGain(-30.0f), 1000, &el, &last))
            t.Fail("cache périmé : -30 dB attendu (%.6f), obtenu %.6f après %.0f ms", DbGain(-30.0f), last, el);
    }

    // 3. Gain amorcé (0 dB) jamais confirmé (ni notification ni IAudioEndpointVolume) :
    //    ramené au gain de secours à l'échéance.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2703), false);
        if (!RunAndReleaseInstance(t, e, 0.0f, 1.0f)) return;
        Apo b;
        if (!CreateApo(t, b)) return;
        if (!ExpectHr(t, "Initialize (2e instance)", S_OK, InitV3(b, e.collection.Get()))) return;
        Processor p(b, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess (2e instance)", S_OK, p.Lock())) return;
        const float g = DbGain(ov::kFallbackGainDb);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, g, 3000, &el, &last))
            t.Fail("gain amorcé non confirmé : attendu %.6f (-30 dB), obtenu %.6f après %.0f ms", g, last, el);
    }
}

// T28 Mode de repli : relecture après l'enregistrement du rappel, nouvel essai de la
// lecture initiale en échec.
void T28(TestContext& t)
{
    // 1. Changement entre la lecture initiale et l'enregistrement du rappel.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2801), true);
        e.volume->Set(-10.0f, 0.4f, false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, DbGain(-10.0f), 1000, &el, &last)) {
            t.Fail("lecture initiale : attendu %.6f, obtenu %.6f", DbGain(-10.0f), last);
            return;
        }
        if (e.volume->RegisterCalls() != 0) t.Info("rappel déjà enregistré : scénario non couvert");
        e.volume->Set(-30.0f, 0.05f, false); // aucun OnNotify : changement non signalé
        if (!p.WaitFor(t, DbGain(-30.0f), 2000, &el, &last))
            t.Fail("après enregistrement du rappel : attendu %.6f, obtenu %.6f", DbGain(-30.0f), last);
    }

    // 2. Activate en échec à la lecture initiale, puis disponible : valeur réelle, pas le repli.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x2802), false);
        e.volume->Set(-12.0f, 0.5f, false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        double t0 = NowMs();
        while (e.device->ActivateCalls() == 0 && NowMs() - t0 < 1000) {
            p.RunConst(t, 480);
            Sleep(2);
        }
        if (e.device->ActivateCalls() == 0) {
            t.Fail("Activate jamais appelé");
            return;
        }
        e.device->SetActivateResult(S_OK);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, DbGain(-12.0f), 2000, &el, &last))
            t.Fail("lecture retentée : attendu %.6f, obtenu %.6f après %.0f ms", DbGain(-12.0f), last, el);
    }
}

// T29 Nouveau verrouillage de la même instance : le volume est relu.
void T29(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x2901), true);
    e.volume->Set(0.0f, 1.0f, false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 1.0f, 0.0f, 0.0f);
    Notify(t, a, n);
    if (!p.Settle(t, 1.0f, "avant déverrouillage")) return;

    if (!ExpectHr(t, "UnlockForProcess", S_OK, p.Unlock())) return;
    e.volume->Set(-20.0f, 0.1f, false); // aucune notification vers une instance déverrouillée
    if (!ExpectHr(t, "LockForProcess (2e)", S_OK, p.Lock())) return;
    double el = 0;
    float last = 0;
    if (!p.WaitFor(t, DbGain(-20.0f), 1000, &el, &last))
        t.Fail("après reverrouillage : attendu %.6f, obtenu %.6f après %.0f ms", DbGain(-20.0f), last, el);
    else
        t.Info("volume relu %.1f ms après le reverrouillage", el);
}

// T30 Valeur extrême mais finie dans une notification : le fichier d'état est écrit sans
// arrêter le processus.
void T30(TestContext& t)
{
    const std::wstring path = StatusPathFor(0x3001);
    DeleteFileW(path.c_str());
    Endpoint e = MakeEndpoint(EndpointId(0x3001), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -std::numeric_limits<float>::max(),
                                             std::numeric_limits<float>::max());
    Notify(t, a, n);
    if (!p.Settle(t, 0.0f, "dB extrêmes")) return;

    std::string content;
    double t0 = NowMs();
    while (NowMs() - t0 < 3000) {
        if (ReadStatusFile(path, content) && StatusValue(content, "volumeSource") == "notification2") break;
        p.RunConst(t, 480);
        Sleep(20);
    }
    if (StatusValue(content, "volumeSource") != "notification2") {
        t.Fail("fichier d'état sans volumeSource=notification2 après 3 s");
        return;
    }
    if (StatusValue(content, "masterDb") != "-inf") t.Fail("masterDb=%s, attendu -inf", StatusValue(content, "masterDb").c_str());
    if (StatusValue(content, "maxDb") != "inf") t.Fail("maxDb=%s, attendu inf", StatusValue(content, "maxDb").c_str());
}

// T31 Fichier d'état à l'arrêt : dernière valeur écrite et locked=0, même si l'arrêt suit
// de près un changement (écriture différée par l'intervalle minimal).
void T31(TestContext& t)
{
    const std::wstring path = StatusPathFor(0x3101);
    DeleteFileW(path.c_str());
    Endpoint e = MakeEndpoint(EndpointId(0x3101), false);
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto n1 = VolumeNotification::MakeV2(e.device.Get(), false, 0.2f, -20.0f, 0.0f);
        Notify(t, a, n1);
        std::string content;
        double t0 = NowMs();
        while (NowMs() - t0 < 3000) {
            if (ReadStatusFile(path, content) && StatusValue(content, "masterDb") == "-20.0") break;
            Sleep(5);
        }
        if (StatusValue(content, "masterDb") != "-20.0") {
            t.Fail("première écriture (-20 dB) absente après 3 s");
            return;
        }
        // Changement aussitôt suivi de la libération : l'écriture est encore différée.
        auto n2 = VolumeNotification::MakeV2(e.device.Get(), false, 0.4f, -10.0f, 0.0f);
        Notify(t, a, n2);
    } // UnlockForProcess puis destruction de l'instance

    std::string content;
    double t0 = NowMs();
    while (NowMs() - t0 < 3000) {
        if (ReadStatusFile(path, content) && StatusValue(content, "locked") == "0") break;
        Sleep(10);
    }
    if (StatusValue(content, "locked") != "0") t.Fail("locked=%s après destruction, attendu 0", StatusValue(content, "locked").c_str());
    if (StatusValue(content, "masterDb") != "-10.0")
        t.Fail("masterDb=%s après destruction, attendu -10.0 (dernière valeur)", StatusValue(content, "masterDb").c_str());
}

// T32 Gain de secours publié même si le fil de travail reste bloqué dans un appel système.
void T32(TestContext& t)
{
    HANDLE gate = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!gate) {
        t.Fail("CreateEvent");
        return;
    }
    {
        Endpoint e = MakeEndpoint(EndpointId(0x3201), true);
        e.device->SetActivateGate(gate);
        Apo a;
        if (!CreateApo(t, a)) {
            SetEvent(gate);
            CloseHandle(gate);
            return;
        }
        Processor p(a, 2, 48000, 480);
        // Débloque le faux Activate avant la libération de l'instance.
        struct Release {
            FakeMMDevice* d;
            HANDLE h;
            ~Release()
            {
                d->SetActivateGate(nullptr);
                SetEvent(h);
            }
        } release{ e.device.Get(), gate };
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        const float g = DbGain(ov::kFallbackGainDb);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, g, 3000, &el, &last)) {
            t.Fail("fil bloqué : attendu %.6f (-30 dB), obtenu %.6f après %.0f ms", g, last, el);
        } else {
            if (e.device->ActivateCalls() == 0) t.Info("Activate pas encore appelé : scénario non couvert");
            t.Info("gain de secours atteint %.0f ms après le verrouillage, fil bloqué", el);
            if (el < 200) t.Fail("gain de secours publié trop tôt (%.0f ms, attendu ~300 ms)", el);
        }
    }
    CloseHandle(gate);
}

// ===========================================================================
// T33 Initialize : structure v3 agrandie de 16 octets (Windows plus récent que le SDK)
// ===========================================================================
struct GrownInitV3 {
    APOInitSystemEffects3 v3;
    BYTE extra[16];
};
static_assert(sizeof(GrownInitV3) == sizeof(APOInitSystemEffects3) + 16, "v3 agrandie de 16 octets");
static_assert(sizeof(GrownInitV3) != sizeof(APOInitSystemEffects2), "taille distincte de v2");

HRESULT InitGrownV3(Apo& a, IMMDeviceCollection* collection, BOOL discovery, const CLSID& clsid = CLSID_OpticalVolumeApo)
{
    GrownInitV3 init{};
    init.v3.APOInit.cbSize = sizeof(init);
    init.v3.APOInit.clsid = clsid;
    init.v3.pDeviceCollection = collection;
    init.v3.AudioProcessingMode = { 0xC18E2F7E, 0x933D, 0x4965, { 0xB7, 0xD1, 0x1E, 0xEF, 0x22, 0x8D, 0x2A, 0xF3 } };
    init.v3.InitializeForDiscoveryOnly = discovery;
    std::memset(init.extra, 0xCC, sizeof(init.extra)); // champs inconnus : jamais lus
    return a.apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init));
}

void T33(TestContext& t)
{
    Endpoint e = MakeEndpoint(EndpointId(0x3301), false);
    const std::wstring path = StatusPathFor(0x3301);
    DeleteFileW(path.c_str());

    // Instance normale : acceptée comme une v3, sortie retenue, volume appliqué.
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize v3 + 16 octets", S_OK, InitGrownV3(a, e.collection.Get(), FALSE))) return;
        std::wstring id;
        if (RegisteredDevice(t, a, APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &id, nullptr) &&
            _wcsicmp(id.c_str(), e.device->Id().c_str()) != 0)
            t.Fail("v3 agrandie : sortie retenue \"%s\"", Narrow(id).c_str());
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.3f, -15.0f, 0.0f);
        Notify(t, a, n);
        p.Settle(t, DbGain(-15.0f), "v3 agrandie, -15 dB");

        std::string content;
        double t0 = NowMs();
        while (NowMs() - t0 < 3000) {
            if (ReadStatusFile(path, content) && !StatusValue(content, "initStruct").empty()) break;
            Sleep(10);
        }
        if (StatusValue(content, "initStruct") != "3")
            t.Fail("fichier d'état : initStruct=%s, attendu 3", StatusValue(content, "initStruct").c_str());
    }
    // Instance de découverte : le drapeau est lu dans le préfixe v3.
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize v3 + 16 octets, découverte", S_OK, InitGrownV3(a, e.collection.Get(), TRUE))) return;
        APO_NOTIFICATION_DESCRIPTOR* desc = nullptr;
        DWORD count = 7;
        HRESULT hr = a.notif->GetApoNotificationRegistrationInfo2(APO_NOTIFICATION_TYPE_ENDPOINT_VOLUME2, &desc, &count);
        if (hr != S_OK || count != 0 || desc != nullptr) {
            t.Fail("découverte (v3 agrandie) : %s, %lu descripteur(s), attendu S_OK et 0", HrText(hr).c_str(), count);
            if (desc) {
                if (desc[0].audioEndpointVolume.device) desc[0].audioEndpointVolume.device->Release();
                CoTaskMemFree(desc);
            }
        }
    }
    // Mauvais CLSID : refusé, même avec une taille agrandie.
    {
        Apo a;
        if (!CreateApo(t, a)) return;
        const CLSID wrong = { 0xEC1CC9CE, 0xFAED, 0x4822, { 0x82, 0x8A, 0x82, 0xA8, 0x1A, 0x6F, 0x01, 0x8F } };
        ExpectHr(t, "Initialize v3 + 16 octets, mauvais CLSID", APOERR_INVALID_APO_CLSID,
                 InitGrownV3(a, e.collection.Get(), FALSE, wrong));
    }
}

// ===========================================================================
// T34 Journal de diagnostic : fichier trace-<pid>.log, événements, répétitions, plafond
// ===========================================================================

// Copie de la DLL chargée avec le journal actif : module distinct, donc variables globales
// et lecture d'OPTICALVOLUME_TRACE propres ; la DLL testée par les autres cas n'est pas touchée.
// La copie lit TraceLevel sous la clé produit simulée du banc (OPTICALVOLUME_REGKEY), sans
// TraceLevel : seule la variable décide dans T34.
struct TracedDll {
    std::wstring path;
    HMODULE module = nullptr;
    PfnDllGetClassObject getClassObject = nullptr;
    PfnDllCanUnloadNow canUnloadNow = nullptr;
    ComPtr<IClassFactory> factory;
};

bool LoadTracedCopy(TestContext& t, const wchar_t* name, const wchar_t* traceValue, TracedDll& d)
{
    d.path = g_dll.statusDir + L"\\" + name;
    if (!CopyFileW(g_dll.path.c_str(), d.path.c_str(), FALSE)) {
        t.Fail("copie de la DLL vers %s : erreur %lu", Narrow(d.path).c_str(), GetLastError());
        return false;
    }
    // Lue par DllMain de la copie ; nullptr : variable absente (TraceLevel décide, T36).
    SetEnvironmentVariableW(ov::kTraceEnv, traceValue);
    d.module = LoadLibraryExW(d.path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    const DWORD loadError = GetLastError();
    SetEnvironmentVariableW(ov::kTraceEnv, L"0");
    if (!d.module) {
        t.Fail("LoadLibrary %s : erreur %lu", Narrow(d.path).c_str(), loadError);
        return false;
    }
    d.getClassObject = reinterpret_cast<PfnDllGetClassObject>(GetProcAddress(d.module, "DllGetClassObject"));
    d.canUnloadNow = reinterpret_cast<PfnDllCanUnloadNow>(GetProcAddress(d.module, "DllCanUnloadNow"));
    if (!d.getClassObject || !d.canUnloadNow) {
        t.Fail("exports absents dans la copie");
        return false;
    }
    HRESULT hr = d.getClassObject(CLSID_OpticalVolumeApo, __uuidof(IClassFactory),
                                  reinterpret_cast<void**>(d.factory.ReleaseAndGetAddressOf()));
    if (FAILED(hr) || !d.factory) {
        t.Fail("DllGetClassObject (copie) : %s", HrText(hr).c_str());
        return false;
    }
    return true;
}

// Libère la copie et attend son déchargement effectif (les fils de travail rendent leur
// propre référence en sortant). Le fichier de trace est fermé par DllMain.
void UnloadTracedCopy(TestContext& t, TracedDll& d)
{
    d.factory.Reset();
    if (!d.module) return;
    double t0 = NowMs();
    HRESULT hr = S_FALSE;
    while (NowMs() - t0 < 3000) {
        hr = d.canUnloadNow();
        if (hr == S_OK) break;
        Sleep(10);
    }
    if (hr != S_OK) {
        t.Fail("copie : DllCanUnloadNow = %s après 3 s (copie conservée)", HrText(hr).c_str());
        return;
    }
    DWORD code = SehFreeLibrary(d.module);
    if (code) t.Fail("copie : exception 0x%08X dans FreeLibrary", static_cast<unsigned>(code));
    d.module = nullptr;
    t0 = NowMs();
    while (GetModuleHandleW(d.path.c_str()) && NowMs() - t0 < 3000) Sleep(10);
    if (GetModuleHandleW(d.path.c_str())) t.Fail("copie toujours chargée 3 s après FreeLibrary");
    else DeleteFileW(d.path.c_str());
}

bool CreateApoFrom(TestContext& t, IClassFactory* factory, Apo& a)
{
    HRESULT hr = factory->CreateInstance(nullptr, __uuidof(IAudioProcessingObject),
                                         reinterpret_cast<void**>(a.apo.GetAddressOf()));
    if (FAILED(hr) || !a.apo) {
        t.Fail("CreateInstance (copie) : %s", HrText(hr).c_str());
        return false;
    }
    if (FAILED(a.apo.As(&a.rt)) || FAILED(a.apo.As(&a.cfg)) || FAILED(a.apo.As(&a.notif)) || FAILED(a.apo.As(&a.fx3))) {
        t.Fail("interface manquante sur l'objet APO (copie)");
        return false;
    }
    return true;
}

// Contenu d'un fichier à partir d'un décalage, lu en partage (le module peut l'avoir ouvert).
std::string ReadFileFrom(const std::wstring& path, size_t offset)
{
    std::string content;
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return content;
    LARGE_INTEGER size{};
    if (GetFileSizeEx(h, &size) && static_cast<unsigned long long>(size.QuadPart) > offset) {
        LARGE_INTEGER pos{};
        pos.QuadPart = static_cast<LONGLONG>(offset);
        SetFilePointerEx(h, pos, nullptr, FILE_BEGIN);
        content.resize(static_cast<size_t>(size.QuadPart) - offset);
        DWORD read = 0;
        if (!ReadFile(h, &content[0], static_cast<DWORD>(content.size()), &read, nullptr)) read = 0;
        content.resize(read);
    }
    CloseHandle(h);
    return content;
}

size_t CountOf(const std::string& s, const std::string& needle)
{
    size_t n = 0;
    for (size_t pos = s.find(needle); pos != std::string::npos; pos = s.find(needle, pos + needle.size())) ++n;
    return n;
}

// Textes des événements de la source OpticalVolume émis par ce processus depuis `since`
// (secondes depuis 1970), du plus récent au plus ancien. Journal Application, lecture
// permise sans élévation.
std::vector<std::string> ReadOurEvents(DWORD since)
{
    std::vector<std::string> result;
    HANDLE log = OpenEventLogW(nullptr, L"Application");
    if (!log) return result;
    const std::string marker = "[pid " + std::to_string(GetCurrentProcessId()) + " ";
    std::vector<BYTE> buf(0x10000);
    bool done = false;
    while (!done) {
        DWORD read = 0, needed = 0;
        if (!ReadEventLogW(log, EVENTLOG_SEQUENTIAL_READ | EVENTLOG_BACKWARDS_READ, 0, buf.data(),
                           static_cast<DWORD>(buf.size()), &read, &needed)) {
            if (GetLastError() == ERROR_INSUFFICIENT_BUFFER && needed > buf.size()) {
                buf.resize(needed);
                continue;
            }
            break;
        }
        BYTE* p = buf.data();
        while (read >= sizeof(EVENTLOGRECORD)) {
            const auto* rec = reinterpret_cast<const EVENTLOGRECORD*>(p);
            if (rec->Length == 0 || rec->Length > read) {
                done = true;
                break;
            }
            if (rec->TimeGenerated + 60 < since) { // plus ancien que le test : fin
                done = true;
                break;
            }
            const auto* source = reinterpret_cast<const wchar_t*>(p + sizeof(EVENTLOGRECORD));
            if (rec->TimeGenerated + 2 >= since && _wcsicmp(source, ov::kTraceEventSource) == 0 && rec->NumStrings >= 1) {
                std::string text = Narrow(reinterpret_cast<const wchar_t*>(p + rec->StringOffset));
                if (text.find(marker) != std::string::npos) result.push_back(text);
            }
            read -= rec->Length;
            p += rec->Length;
        }
    }
    CloseEventLog(log);
    return result;
}

void T34(TestContext& t)
{
    const DWORD since = static_cast<DWORD>(time(nullptr));
    const std::wstring tracePath = g_dll.statusDir + L"\\trace-" + std::to_wstring(GetCurrentProcessId()) + L".log";
    DeleteFileW(tracePath.c_str());

    // --- Partie A : journal complet (événements + fichier) sur un scénario normal ---
    {
        TracedDll d;
        if (!LoadTracedCopy(t, L"OvTraceA.dll", L"1", d)) return;
        {
            Endpoint e = MakeEndpoint(EndpointId(0x3401), true);
            e.volume->Set(-12.0f, 0.5f, false);
            Apo a;
            if (CreateApoFrom(t, d.factory.Get(), a)) {
                for (int i = 0; i < 5; ++i) { // répétitions : 3 lignes au plus
                    IUnknown* p = nullptr;
                    a.apo->QueryInterface(__uuidof(IAudioProcessingObjectVBR), reinterpret_cast<void**>(&p));
                    if (p) p->Release();
                }
                ExpectHr(t, "Initialize v3 (copie)", S_OK, InitV3(a, e.collection.Get()));
                auto req = MakeFormat(SampleKind::Int16, 2, 48000);
                auto opp = MakeFormat(SampleKind::Float32, 2, 48000);
                IAudioMediaType* sup = nullptr;
                ExpectHr(t, "IsOutputFormatSupported int16 (copie)", S_FALSE,
                         a.apo->IsOutputFormatSupported(opp.Get(), req.Get(), &sup));
                if (sup) sup->Release();
                Processor p(a, 2, 48000, 480);
                if (ExpectHr(t, "LockForProcess (copie)", S_OK, p.Lock())) {
                    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.25f, -12.0f, 0.0f);
                    Notify(t, a, n);
                    for (int i = 0; i < 20; ++i) p.RunConst(t, 480);
                    Sleep(400); // lecture initiale, rappel et repli (délais divisés par 10)
                    ExpectHr(t, "UnlockForProcess (copie)", S_OK, p.Unlock());
                }
            }
        } // destruction de l'instance : arrêt du fil de travail
        UnloadTracedCopy(t, d);
    }
    const std::string a = ReadFileFrom(tracePath, 0);
    if (a.empty()) {
        t.Fail("fichier de trace %s absent ou vide", Narrow(tracePath).c_str());
        return;
    }
    t.Info("partie A : %zu octets, %zu lignes dans %s", a.size(), CountOf(a, "\r\n"), Narrow(tracePath).c_str());
    const char* expected[] = {
        "(journal de diagnostic, compilé",
        "événements = journal Application, source OpticalVolume",
        "DllGetClassObject(CLSID {447372CA-F60F-4FCD-B086-E9778983C8D0}, IID IClassFactory) -> 0x00000000 (S_OK)",
        "fabrique : CreateInstance(externe nul, IID IAudioProcessingObject) -> 0x00000000 (S_OK)",
        "QueryInterface(IAudioSystemEffects3) -> 0x00000000 (S_OK)",
        "QueryInterface(IAudioProcessingObjectVBR) REFUSÉE -> 0x80004002 (E_NOINTERFACE)",
        "Initialize : cbDataSize 80 (attendu v1 56, v2 88, v3 80",
        "Initialize : structure v3 (initStruct 3), découverte 0, mode DEFAULT",
        "Initialize : collection[2] = {0.0.0.00000000}.{aef9835f-d797-4686-954e-a6b63a853401}",
        "IsOutputFormatSupported : demandé [EXTENSIBLE/PCM, 2 can., 48000 Hz, 16 bits",
        "suggestion EXTENSIBLE/IEEE_FLOAT, 2 can., 48000 Hz, 32 bits (valides 32)",
        "LockForProcess : entrée[0] type",
        "LockForProcess : verrouillé, 2 canaux, 48000 Hz, max 480 trames",
        "fil de travail démarré : sortie {0.0.0.00000000}.{aef9835f-d797-4686-954e-a6b63a853401}",
        "fil : CoInitializeEx(MTA) -> 0x00000000 (S_OK)",
        "HandleNotification ENDPOINT_VOLUME2 : sourdine 0, scalaire 0.2500, maître -12.00 dB",
        "fil : fichier d'état écrit",
        "UnlockForProcess : APOProcess 20 appel(s) traité(s)",
        "destructeur",
        "DLL déchargée",
    };
    for (const char* e : expected)
        if (a.find(e) == std::string::npos) t.Fail("trace : ligne attendue absente : \"%s\"", e);
    const size_t vbr = CountOf(a, "QueryInterface(IAudioProcessingObjectVBR) REFUSÉE");
    if (vbr != ov::kTraceMaxRepeats) t.Fail("répétitions : %zu lignes identiques, attendu %u", vbr, ov::kTraceMaxRepeats);
    const std::string fileLine = "fichier = " + Narrow(tracePath);
    if (a.find(fileLine) == std::string::npos) t.Fail("trace : chemin du fichier non annoncé (\"%s\")", fileLine.c_str());

    // Événements : même texte, lisibles sans élévation dans le journal Application.
    std::vector<std::string> events = ReadOurEvents(since);
    t.Info("partie A : %zu événement(s) de la source OpticalVolume pour ce processus", events.size());
    bool header = false, getClass = false;
    for (const std::string& ev : events) {
        if (ev.find("(journal de diagnostic, compilé") != std::string::npos) header = true;
        if (ev.find("DllGetClassObject(CLSID {447372CA") != std::string::npos) getClass = true;
    }
    if (!header || !getClass)
        t.Fail("journal Application : en-tête %s, DllGetClassObject %s (%zu événement(s))", header ? "vu" : "absent",
               getClass ? "vu" : "absent", events.size());
    const size_t eventsA = events.size();

    // --- Partie B : fichier seulement (OPTICALVOLUME_TRACE=2), plafond du journal ---
    {
        TracedDll d;
        if (!LoadTracedCopy(t, L"OvTraceB.dll", L"2", d)) return;
        {
            Apo b;
            if (CreateApoFrom(t, d.factory.Get(), b)) {
                for (unsigned i = 0; i < ov::kTraceMaxLines + 50; ++i) { // lignes toutes différentes
                    IID iid = { 0x0BADF00D, 0x0000, 0x0000, { 0, 0, 0, 0, 0, 0, static_cast<BYTE>(i >> 8), static_cast<BYTE>(i) } };
                    IUnknown* p = nullptr;
                    HRESULT hr = b.apo->QueryInterface(iid, reinterpret_cast<void**>(&p));
                    if (hr != E_NOINTERFACE) {
                        t.Fail("QueryInterface synthétique %u : %s", i, HrText(hr).c_str());
                        if (p) p->Release();
                        break;
                    }
                }
                // L'objet reste utilisable après le plafond.
                ExpectHr(t, "Initialize après plafond", S_OK, b.apo->Initialize(0, nullptr));
            }
        }
        UnloadTracedCopy(t, d);
    }
    const std::string bText = ReadFileFrom(tracePath, a.size());
    const size_t linesB = CountOf(bText, "\r\n");
    t.Info("partie B : %zu lignes", linesB);
    if (linesB > ov::kTraceMaxLines) t.Fail("plafond dépassé : %zu lignes, attendu au plus %u", linesB, ov::kTraceMaxLines);
    const std::string capped = "journal plafonné à " + std::to_string(ov::kTraceMaxLines) + " lignes";
    const size_t capPos = bText.find(capped);
    if (capPos == std::string::npos) t.Fail("ligne \"%s\" absente", capped.c_str());
    else if (bText.find("\r\n", capPos) + 2 != bText.size()) t.Fail("lignes écrites après le plafond");
    if (bText.find("événements = désactivés (OPTICALVOLUME_TRACE=2)") == std::string::npos)
        t.Fail("partie B : mode fichier seul non annoncé");
    events = ReadOurEvents(since);
    for (const std::string& ev : events)
        if (ev.find("{0BADF00D-") != std::string::npos) {
            t.Fail("OPTICALVOLUME_TRACE=2 : un événement a été écrit (%s)", ev.c_str());
            break;
        }
    if (events.size() < eventsA) t.Info("événements relus : %zu (partie A : %zu)", events.size(), eventsA);
}

// ===========================================================================
// T35 Agrégation COM (audiodg crée l'APO agrégé, IID_IUnknown)
// ===========================================================================

// Faux objet externe : identité propre, délègue toute autre interface à l'interne.
class FakeOuter final : public IUnknown {
public:
    static std::atomic<long> s_live;

    FakeOuter() { s_live.fetch_add(1); }
    ~FakeOuter()
    {
        if (m_inner) m_inner->Release();
        s_live.fetch_sub(1);
    }

    void SetInner(IUnknown* inner) { m_inner = inner; } // reprend la référence rendue par CreateInstance
    ULONG Refs() const { return m_ref.load(); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override
    {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (riid == __uuidof(IUnknown)) {
            *ppv = static_cast<IUnknown*>(this);
            AddRef();
            return S_OK;
        }
        return m_inner ? m_inner->QueryInterface(riid, ppv) : E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return m_ref.fetch_add(1) + 1; }
    STDMETHODIMP_(ULONG) Release() override
    {
        const ULONG count = m_ref.fetch_sub(1) - 1;
        if (count == 0) {
            m_ref.store(1); // protection contre la ré-entrée pendant la destruction
            delete this;
        }
        return count;
    }

private:
    std::atomic<ULONG> m_ref{ 1 };
    IUnknown* m_inner = nullptr;
};

std::atomic<long> FakeOuter::s_live{ 0 };

void T35(TestContext& t)
{
    std::string err;
    if (!EnsureDllLoaded(err)) {
        t.Fail("DLL non chargée : %s", err.c_str());
        return;
    }
    FakeOuter* outer = new FakeOuter();

    // Agrégation avec une autre interface que IUnknown : refusée.
    {
        void* p = reinterpret_cast<void*>(static_cast<uintptr_t>(1));
        HRESULT hr = g_dll.factory->CreateInstance(outer, __uuidof(IAudioProcessingObject), &p);
        ExpectHr(t, "CreateInstance(externe, IAudioProcessingObject)", CLASS_E_NOAGGREGATION, hr);
        if (p) t.Fail("CreateInstance refusé : pointeur de sortie non remis à nul");
    }

    // Agrégation acceptée : l'interne non délégant est rendu, l'externe n'est pas touché.
    IUnknown* inner = nullptr;
    HRESULT hr = g_dll.factory->CreateInstance(outer, __uuidof(IUnknown), reinterpret_cast<void**>(&inner));
    if (FAILED(hr) || !inner) {
        t.Fail("CreateInstance(externe, IUnknown) : %s", HrText(hr).c_str());
        outer->Release();
        return;
    }
    outer->SetInner(inner);
    if (outer->Refs() != 1) t.Fail("création agrégée : compteur de l'externe %lu, attendu 1", outer->Refs());

    // QI(IUnknown) sur l'interne : lui-même, pas l'externe.
    {
        IUnknown* self = nullptr;
        hr = inner->QueryInterface(__uuidof(IUnknown), reinterpret_cast<void**>(&self));
        if (FAILED(hr) || self != inner) t.Fail("interne : QI(IUnknown) ne rend pas le non délégant (%s)", HrText(hr).c_str());
        if (self) self->Release();
        if (outer->Refs() != 1) t.Fail("interne : QI(IUnknown) a touché l'externe (compteur %lu)", outer->Refs());
    }

    // QI(IAudioProcessingObject) sur l'interne, puis identité depuis l'interface.
    IAudioProcessingObject* apo = nullptr;
    hr = inner->QueryInterface(__uuidof(IAudioProcessingObject), reinterpret_cast<void**>(&apo));
    if (FAILED(hr) || !apo) {
        t.Fail("interne : QI(IAudioProcessingObject) : %s", HrText(hr).c_str());
        outer->Release();
        return;
    }
    if (outer->Refs() != 2) t.Fail("QI sur l'interne : compteur de l'externe %lu, attendu 2", outer->Refs());
    {
        IUnknown* id = nullptr;
        hr = apo->QueryInterface(__uuidof(IUnknown), reinterpret_cast<void**>(&id));
        if (FAILED(hr) || id != static_cast<IUnknown*>(outer))
            t.Fail("identité : QI(IUnknown) depuis IAudioProcessingObject ne rend pas l'externe (%s)", HrText(hr).c_str());
        if (id) id->Release();
    }
    // AddRef/Release via une interface de l'APO : compteur de l'externe.
    {
        const ULONG before = outer->Refs();
        apo->AddRef();
        if (outer->Refs() != before + 1) t.Fail("AddRef via l'APO : compteur externe %lu, attendu %lu", outer->Refs(), before + 1);
        apo->Release();
        if (outer->Refs() != before) t.Fail("Release via l'APO : compteur externe %lu, attendu %lu", outer->Refs(), before);
    }

    // Cycle complet via les interfaces obtenues de l'externe.
    {
        Endpoint e = MakeEndpoint(EndpointId(0x3501), true);
        e.volume->Set(-10.0f, 0.5f, false);
        Apo a;
        a.apo = apo;
        bool ok = SUCCEEDED(a.apo.As(&a.rt)) && SUCCEEDED(a.apo.As(&a.cfg)) && SUCCEEDED(a.apo.As(&a.notif)) &&
                  SUCCEEDED(a.apo.As(&a.fx3));
        if (!ok) t.Fail("agrégé : interface manquante");
        if (ok && ExpectHr(t, "Initialize (agrégé)", S_OK, InitV3(a, e.collection.Get()))) {
            Processor p(a, 2, 48000, 480);
            if (ExpectHr(t, "LockForProcess (agrégé)", S_OK, p.Lock())) {
                auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
                Notify(t, a, n);
                p.Settle(t, DbGain(-10.0f), "APOProcess (agrégé)");
                ExpectHr(t, "UnlockForProcess (agrégé)", S_OK, p.Unlock());
            }
        }
    }
    apo->Release();
    apo = nullptr;
    if (outer->Refs() != 1) t.Fail("après libération des interfaces : compteur externe %lu, attendu 1", outer->Refs());

    // Libération de l'externe : il relâche le non délégant, qui détruit l'objet.
    outer->Release();
    if (FakeOuter::s_live.load() != 0) t.Fail("externe non détruit");

    // Plus aucun objet de la DLL : DllCanUnloadNow revient à S_OK (fabrique relâchée,
    // elle sera recréée par EnsureDllLoaded au besoin).
    g_dll.factory.Reset();
    double t0 = NowMs();
    hr = S_FALSE;
    while (NowMs() - t0 < 3000) {
        hr = g_dll.canUnloadNow();
        if (hr == S_OK) break;
        Sleep(10);
    }
    if (hr != S_OK) t.Fail("DllCanUnloadNow : %s après destruction de l'objet agrégé", HrText(hr).c_str());
    else t.Info("DllCanUnloadNow = S_OK après %.0f ms", NowMs() - t0);
}

// ===========================================================================
// Outils de registre : clé produit simulée du banc (HKCU, OPTICALVOLUME_REGKEY)
// ===========================================================================

// Chemin HKCU de <clé produit>[\sub].
std::wstring BenchKey(const std::wstring& sub)
{
    return sub.empty() ? g_dll.regKey : g_dll.regKey + L"\\" + sub;
}

// Écrit une valeur (la clé est créée au besoin). false et échec du test en cas d'erreur.
bool RegPut(TestContext& t, const std::wstring& sub, const wchar_t* name, DWORD type, const void* data, DWORD size)
{
    HKEY key = nullptr;
    LONG r = RegCreateKeyExW(HKEY_CURRENT_USER, BenchKey(sub).c_str(), 0, nullptr, 0, KEY_SET_VALUE, nullptr, &key,
                             nullptr);
    if (r == ERROR_SUCCESS) {
        r = RegSetValueExW(key, name, 0, type, static_cast<const BYTE*>(data), size);
        RegCloseKey(key);
    }
    if (r != ERROR_SUCCESS) t.Fail("écriture de %s\\%s : erreur %ld", Narrow(BenchKey(sub)).c_str(), Narrow(name).c_str(), r);
    return r == ERROR_SUCCESS;
}

bool RegPutDword(TestContext& t, const std::wstring& sub, const wchar_t* name, DWORD value)
{
    return RegPut(t, sub, name, REG_DWORD, &value, sizeof(value));
}

void RegRemoveValue(const std::wstring& sub, const wchar_t* name)
{
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, BenchKey(sub).c_str(), 0, KEY_SET_VALUE, &key) == ERROR_SUCCESS) {
        RegDeleteValueW(key, name);
        RegCloseKey(key);
    }
}

// Supprime <clé produit>\sub et ses sous-clés.
void RegRemoveKey(const std::wstring& sub)
{
    RegDeleteTreeW(HKEY_CURRENT_USER, BenchKey(sub).c_str());
    RegDeleteKeyW(HKEY_CURRENT_USER, BenchKey(sub).c_str());
}

// ===========================================================================
// T36 TraceLevel (DESIGN-V2 § 5.1 et § 8.1)
// ===========================================================================

LONGLONG FileSize(const std::wstring& path)
{
    WIN32_FILE_ATTRIBUTE_DATA data{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &data)) return 0;
    return (static_cast<LONGLONG>(data.nFileSizeHigh) << 32) | data.nFileSizeLow;
}

void T36(TestContext& t)
{
    const std::wstring tracePath = g_dll.statusDir + L"\\trace-" + std::to_wstring(GetCurrentProcessId()) + L".log";
    const std::string where = "HKCU\\" + Narrow(g_dll.regKey);

    enum Kind { kAbsent, kDword, kString, kQword, kBinary };
    enum Expect { kNone, kFileOnly, kFull };
    struct Case {
        const char* label;
        const wchar_t* env; // OPTICALVOLUME_TRACE, nullptr = absente
        Kind kind;
        DWORD value;
        Expect expect;
    };
    const Case cases[] = {
        { "sans variable ni valeur (désactivé par défaut)", nullptr, kAbsent, 0, kNone },
        { "TraceLevel=0", nullptr, kDword, 0, kNone },
        { "TraceLevel=1", nullptr, kDword, 1, kFull },
        { "TraceLevel=2", nullptr, kDword, 2, kFileOnly },
        { "TraceLevel=3", nullptr, kDword, 3, kNone },
        { "TraceLevel REG_SZ \"1\"", nullptr, kString, 1, kNone },
        { "TraceLevel REG_QWORD 1", nullptr, kQword, 1, kNone },
        { "TraceLevel REG_BINARY 4 octets = 1", nullptr, kBinary, 1, kNone },
        { "OPTICALVOLUME_TRACE=0 l'emporte sur TraceLevel=1", L"0", kDword, 1, kNone },
        { "OPTICALVOLUME_TRACE=2 l'emporte sur TraceLevel=1", L"2", kDword, 1, kFileOnly },
        { "OPTICALVOLUME_TRACE=1 l'emporte sur TraceLevel=0", L"1", kDword, 0, kFull },
    };

    int index = 0;
    for (const Case& c : cases) {
        ++index;
        RegRemoveValue(L"", ov::kTraceLevelValue);
        bool written = true;
        switch (c.kind) {
        case kAbsent:
            break;
        case kDword:
            written = RegPutDword(t, L"", ov::kTraceLevelValue, c.value);
            break;
        case kString: {
            const wchar_t text[] = L"1";
            written = RegPut(t, L"", ov::kTraceLevelValue, REG_SZ, text, sizeof(text));
            break;
        }
        case kQword: {
            const unsigned long long q = c.value;
            written = RegPut(t, L"", ov::kTraceLevelValue, REG_QWORD, &q, sizeof(q));
            break;
        }
        case kBinary:
            written = RegPut(t, L"", ov::kTraceLevelValue, REG_BINARY, &c.value, sizeof(c.value));
            break;
        }
        if (!written) return;

        const LONGLONG before = FileSize(tracePath);
        wchar_t name[32];
        swprintf_s(name, L"OvT36-%02d.dll", index);
        TracedDll d;
        if (!LoadTracedCopy(t, name, c.env, d)) return; // DllGetClassObject : première ligne tracée
        UnloadTracedCopy(t, d);
        const std::string added = ReadFileFrom(tracePath, static_cast<size_t>(before));

        if (c.expect == kNone) {
            if (!added.empty()) t.Fail("%s : %zu octet(s) écrits dans le journal, attendu aucun", c.label, added.size());
            continue;
        }
        if (added.find("DllGetClassObject(CLSID {447372CA") == std::string::npos) {
            t.Fail("%s : journal attendu, ligne DllGetClassObject absente (%zu octets)", c.label, added.size());
            continue;
        }
        if (c.expect == kFileOnly) {
            const std::string cause = c.env ? "événements = désactivés (OPTICALVOLUME_TRACE=2)"
                                            : "événements = désactivés (TraceLevel=2)";
            if (added.find(cause) == std::string::npos) t.Fail("%s : \"%s\" absent de l'en-tête", c.label, cause.c_str());
        } else if (added.find("événements = journal Application, source OpticalVolume") == std::string::npos &&
                   added.find("événements = RegisterEventSourceW en échec") == std::string::npos) {
            t.Fail("%s : mode complet non annoncé", c.label);
        }
        // Origine du niveau annoncée : la variable, ou la valeur lue sous la clé simulée.
        const std::string origin = c.env ? std::string("niveau du journal : OPTICALVOLUME_TRACE=") + Narrow(c.env)
                                         : "niveau du journal : TraceLevel=" + std::to_string(c.value) + " dans " + where;
        if (added.find(origin) == std::string::npos) t.Fail("%s : origine du niveau absente (\"%s\")", c.label, origin.c_str());
    }
    RegRemoveValue(L"", ov::kTraceLevelValue);
    t.Info("%d cas, clé produit simulée HKCU\\%s", index, Narrow(g_dll.regKey).c_str());
}

// ===========================================================================
// T37 modulePath et moduleVersion dans le fichier d'état (DESIGN-V2 § 5.2)
// ===========================================================================

// Attend un fichier d'état contenant `needle` (3 s au plus) en faisant tourner le traitement.
bool WaitStatus(TestContext& t, Processor& p, const std::wstring& path, const char* needle, std::string& content)
{
    double t0 = NowMs();
    while (NowMs() - t0 < 3000) {
        p.RunConst(t, 480);
        if (ReadStatusFile(path, content) && content.find(needle) != std::string::npos) return true;
        Sleep(20);
    }
    return false;
}

void T37(TestContext& t)
{
    const std::wstring path = StatusPathFor(0x3701);
    DeleteFileW(path.c_str());
    Endpoint e = MakeEndpoint(EndpointId(0x3701), false);
    Apo a;
    if (!CreateApo(t, a)) return;
    if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
    Processor p(a, 2, 48000, 480);
    if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
    auto n = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
    Notify(t, a, n);
    std::string content;
    if (!WaitStatus(t, p, path, "volumeSource=notification2", content)) {
        t.Fail("fichier d'état %s absent ou incomplet après 3 s", Narrow(path).c_str());
        return;
    }
    const std::string modulePath = StatusValue(content, "modulePath");
    const std::string moduleVersion = StatusValue(content, "moduleVersion");
    wchar_t loaded[MAX_PATH] = {};
    GetModuleFileNameW(g_dll.module, loaded, MAX_PATH);
    if (modulePath.empty()) t.Fail("clé modulePath absente");
    else if (_stricmp(modulePath.c_str(), Narrow(g_dll.path).c_str()) != 0 &&
             _stricmp(modulePath.c_str(), Narrow(loaded).c_str()) != 0)
        t.Fail("modulePath=%s, attendu %s", modulePath.c_str(), Narrow(g_dll.path).c_str());
    if (moduleVersion != OV_VERSION_STRING)
        t.Fail("moduleVersion=%s, attendu %s (OV_VERSION_STRING du banc)", moduleVersion.c_str(), OV_VERSION_STRING);
    if (StatusValue(content, "ceilingDb") != "0.0")
        t.Fail("ceilingDb=%s, attendu 0.0 (aucun plafond)", StatusValue(content, "ceilingDb").c_str());
    // Toujours une ligne clé=valeur, CRLF, format=1 conservé.
    if (StatusValue(content, "format") != "1") t.Fail("format=%s, attendu 1", StatusValue(content, "format").c_str());
    t.Info("modulePath=%s ; moduleVersion=%s", modulePath.c_str(), moduleVersion.c_str());
}

// ===========================================================================
// T38 Plafond de volume par sortie (DESIGN-V2 § 11.1)
// ===========================================================================

// Sous-clé Settings\{guid} de la sortie de test n.
std::wstring SettingsSub(unsigned n)
{
    std::wstring id = EndpointId(n);
    return std::wstring(ov::kSettingsSubKey) + L"\\" + id.substr(id.rfind(L'{'));
}

// Oracle du document : gain final = ComputeTargetGain(...) × 10^(-X/20), X en dB.
float Capped(float gain, DWORD tenths)
{
    return gain * powf(10.0f, -static_cast<float>(tenths) / 200.0f);
}

// Comme Processor::WaitFor, en vérifiant en plus l'absence de saut : d'un échantillon au
// suivant, la sortie ne bouge pas plus qu'un pas de rampe (30 ms) de l'écart total. Marge
// de 5e-5 (-86 dB) : la rampe cumule ses pas en float et rejoint la cible exacte à la
// dernière trame, ce qui laisse un petit écart d'arrondi.
bool WaitSmooth(TestContext& t, Processor& p, float from, float to, double timeoutMs, const char* label)
{
    const float maxStep = fabsf(to - from) / static_cast<float>(p.rampFrames) * 1.01f + 5e-5f;
    float previous = from;
    double t0 = NowMs();
    for (;;) {
        if (!p.RunConst(t, 480)) return false;
        for (UINT32 f = 0; f < 480; ++f) {
            const float v = p.out[static_cast<size_t>(f) * p.ch];
            if (fabsf(v - previous) > maxStep) {
                t.Fail("%s : saut de %.6f entre deux trames (pas de rampe maximal %.6f)", label, fabsf(v - previous), maxStep);
                return false;
            }
            previous = v;
        }
        if (p.AllConst(480, to)) return true;
        if (NowMs() - t0 > timeoutMs) {
            t.Fail("%s : attendu %.6f, obtenu %.6f après %.0f ms", label, to, previous, NowMs() - t0);
            return false;
        }
        Sleep(1);
    }
}

void T38(TestContext& t)
{
    const float g10 = DbGain(-10.0f);

    // --- A. Plafond présent au verrouillage, relu en direct, valeurs invalides ---
    {
        const unsigned n = 0x3801;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return;
        Endpoint e = MakeEndpoint(EndpointId(n), false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto v = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
        Notify(t, a, v);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, Capped(g10, 60), 1000, &el, &last)) {
            t.Fail("plafond 6 dB au verrouillage : attendu %.6f, obtenu %.6f", Capped(g10, 60), last);
            return;
        }
        std::string content;
        if (!WaitStatus(t, p, StatusPathFor(n), "ceilingDb=-6.0", content))
            t.Fail("fichier d'état : ceilingDb=-6.0 absent (%s)", StatusValue(content, "ceilingDb").c_str());
        else if (fabs(atof(StatusValue(content, "targetGainDb").c_str()) + 16.0) > 0.05)
            t.Fail("targetGainDb=%s, attendu -16.0 (plafond compris)", StatusValue(content, "targetGainDb").c_str());

        // Changements en direct, sans redémarrage ni clic.
        struct Step { DWORD tenths; const char* label; };
        const Step steps[] = { { 120, "12 dB" }, { 0, "0 dB" }, { 400, "40 dB (borne)" }, { 5, "0,5 dB" } };
        float current = Capped(g10, 60);
        for (const Step& s : steps) {
            if (!RegPutDword(t, sub, ov::kCeilingValue, s.tenths)) return;
            if (!WaitSmooth(t, p, current, Capped(g10, s.tenths), 1000, s.label)) return;
            current = Capped(g10, s.tenths);
        }
        // Valeur supprimée : plafond 0.
        RegRemoveValue(sub, ov::kCeilingValue);
        if (!WaitSmooth(t, p, current, g10, 1000, "valeur supprimée")) return;
        current = g10;

        // Valeurs invalides : chacune après un plafond valide, doit ramener à 0 dB.
        const DWORD outOfRange = 401;
        const DWORD huge = 0xFFFFFFFFu;
        const wchar_t text[] = L"60";
        const unsigned long long q = 60;
        const DWORD binary = 60;
        const BYTE shortDword[2] = { 60, 0 };
        struct Bad { const char* label; DWORD type; const void* data; DWORD size; };
        const Bad bads[] = {
            { "REG_DWORD 401 (hors bornes)", REG_DWORD, &outOfRange, sizeof(outOfRange) },
            { "REG_DWORD 0xFFFFFFFF", REG_DWORD, &huge, sizeof(huge) },
            { "REG_SZ \"60\"", REG_SZ, text, sizeof(text) },
            { "REG_QWORD 60", REG_QWORD, &q, sizeof(q) },
            { "REG_BINARY 4 octets", REG_BINARY, &binary, sizeof(binary) },
            { "REG_DWORD de 2 octets", REG_DWORD, shortDword, sizeof(shortDword) },
        };
        for (const Bad& b : bads) {
            if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return;
            if (!p.WaitFor(t, Capped(g10, 60), 1000, &el, &last)) {
                t.Fail("avant « %s » : plafond 6 dB non appliqué (%.6f)", b.label, last);
                return;
            }
            if (!RegPut(t, sub, ov::kCeilingValue, b.type, b.data, b.size)) return;
            if (!p.WaitFor(t, g10, 1000, &el, &last)) {
                t.Fail("%s : plafond 0 dB attendu (%.6f), obtenu %.6f", b.label, g10, last);
                return;
            }
        }
        if (!WaitStatus(t, p, StatusPathFor(n), "ceilingDb=0.0", content))
            t.Fail("fichier d'état : ceilingDb=0.0 attendu après une valeur invalide (%s)",
                   StatusValue(content, "ceilingDb").c_str());
        RegRemoveKey(sub);
    }

    // --- B. Clé absente au démarrage (sortie installée par la v1), créée puis supprimée ---
    {
        const unsigned n = 0x3802;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        Endpoint e = MakeEndpoint(EndpointId(n), false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto v = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
        Notify(t, a, v);
        if (!p.Settle(t, g10, "clé absente : plafond 0")) return;
        Sleep(50);
        if (!p.Settle(t, g10, "clé absente : plafond 0 (après 50 ms)")) return;

        // Nouvel essai d'ouverture : délai kCeilingRetryMs / 10 (1 s) avec les délais rapides.
        const double retry = ov::kCeilingRetryMs / 10.0;
        if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return;
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, Capped(g10, 60), retry * 2 + 500, &el, &last)) {
            t.Fail("clé créée après le démarrage : plafond non appliqué après %.0f ms (%.6f)", el, last);
            return;
        }
        t.Info("clé créée après le démarrage : plafond appliqué après %.0f ms (nouvel essai toutes les %.0f ms)", el, retry);

        // Surveillée ensuite : un changement est vu tout de suite.
        if (!RegPutDword(t, sub, ov::kCeilingValue, 120)) return;
        if (!p.WaitFor(t, Capped(g10, 120), 500, &el, &last)) {
            t.Fail("clé rouverte : changement non vu après %.0f ms (%.6f)", el, last);
            return;
        }
        // Clé supprimée (/remove) : plafond 0.
        RegRemoveKey(sub);
        if (!p.WaitFor(t, g10, retry * 2 + 500, &el, &last)) {
            t.Fail("clé supprimée : plafond 0 attendu, obtenu %.6f après %.0f ms", last, el);
            return;
        }
        t.Info("clé supprimée : plafond 0 après %.0f ms", el);
        // Recréée : de nouveau lue.
        if (!RegPutDword(t, sub, ov::kCeilingValue, 30)) return;
        if (!p.WaitFor(t, Capped(g10, 30), retry * 2 + 500, &el, &last))
            t.Fail("clé recréée : plafond 3 dB non appliqué après %.0f ms (%.6f)", el, last);
        RegRemoveKey(sub);
    }

    // --- C. Plafond appliqué au gain de secours ---
    {
        const unsigned n = 0x3803;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return;
        Endpoint e = MakeEndpoint(EndpointId(n), false); // aucune lecture possible
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        const float expected = Capped(DbGain(ov::kFallbackGainDb), 60);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, expected, 3000, &el, &last)) {
            t.Fail("secours plafonné : attendu %.6f (-36 dB), obtenu %.6f après %.0f ms", expected, last, el);
            return;
        }
        // Changement du plafond pendant le secours.
        if (!RegPutDword(t, sub, ov::kCeilingValue, 0)) return;
        if (!p.WaitFor(t, DbGain(ov::kFallbackGainDb), 1000, &el, &last))
            t.Fail("secours, plafond retiré : attendu %.6f (-30 dB), obtenu %.6f", DbGain(ov::kFallbackGainDb), last);
        std::string content;
        if (!WaitStatus(t, p, StatusPathFor(n), "volumeSource=fallback", content))
            t.Fail("fichier d'état : volumeSource=fallback absent");
        RegRemoveKey(sub);
    }

    // --- D. Sourdine et curseur à 0 % restent silencieux, plafond ou non ---
    {
        const unsigned n = 0x3804;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        if (!RegPutDword(t, sub, ov::kCeilingValue, 100)) return;
        Endpoint e = MakeEndpoint(EndpointId(n), false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        auto v = VolumeNotification::MakeV2(e.device.Get(), false, 1.0f, 0.0f, 0.0f);
        Notify(t, a, v);
        double el = 0;
        float last = 0;
        if (!p.WaitFor(t, Capped(1.0f, 100), 1000, &el, &last))
            t.Fail("100 %% avec plafond 10 dB : attendu %.6f, obtenu %.6f", Capped(1.0f, 100), last);
        auto m = VolumeNotification::MakeV2(e.device.Get(), true, 1.0f, 0.0f, 0.0f);
        Notify(t, a, m);
        p.Settle(t, 0.0f, "sourdine avec plafond");
        RegRemoveKey(sub);
    }

    // --- E. Aucune fuite : clé et événement du plafond fermés à l'arrêt du fil ---
    {
        const unsigned n = 0x3805;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        // Une instance d'abord : allocations uniques du processus (pool de fils, COM...).
        auto cycle = [&](bool withKey) -> bool {
            if (withKey) {
                if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return false;
            } else {
                RegRemoveKey(sub);
            }
            Endpoint e = MakeEndpoint(EndpointId(n), false);
            Apo a;
            if (!CreateApo(t, a)) return false;
            if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return false;
            Processor p(a, 2, 48000, 480);
            if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return false;
            p.RunConst(t, 480);
            Sleep(20); // le fil a ouvert (ou tenté d'ouvrir) la clé
            return true; // destruction : arrêt du fil, attendu par le destructeur
        };
        if (!cycle(true)) return;
        Sleep(100);
        DWORD before = 0, after = 0;
        GetProcessHandleCount(GetCurrentProcess(), &before);
        const int rounds = 20;
        for (int i = 0; i < rounds; ++i)
            if (!cycle(i % 2 == 0)) return;
        Sleep(200);
        GetProcessHandleCount(GetCurrentProcess(), &after);
        t.Info("poignées du processus : %lu avant, %lu après %d instances", before, after, rounds);
        if (after > before + 6) t.Fail("fuite probable : %lu poignées de plus après %d instances", after - before, rounds);
        RegRemoveKey(sub);
    }
}

// § 11.1 : le plafond est lu par LockForProcess, avant le fil de travail. Une notification
// reçue juste avant ou juste après le verrouillage ne publie jamais une cible sans plafond :
// plus d'une rampe est traitée aussitôt, sans laisser au fil le temps de lire la clé, et
// aucun échantillon ne dépasse le gain plafonné.
void T39(TestContext& t)
{
    const float capped = Capped(DbGain(-10.0f), 60);
    const float limit = capped * (1.0f + 1e-5f) + 1e-7f;
    const char* const labels[] = { "notification avant le verrouillage", "notification juste après le verrouillage" };
    for (unsigned variant = 0; variant < 2; ++variant) {
        const unsigned n = 0x3901 + variant;
        const std::wstring sub = SettingsSub(n);
        RegRemoveKey(sub);
        if (!RegPutDword(t, sub, ov::kCeilingValue, 60)) return;
        Endpoint e = MakeEndpoint(EndpointId(n), false);
        Apo a;
        if (!CreateApo(t, a)) return;
        if (!ExpectHr(t, "Initialize", S_OK, InitV3(a, e.collection.Get()))) return;
        Processor p(a, 2, 48000, 480);
        auto v = VolumeNotification::MakeV2(e.device.Get(), false, 0.5f, -10.0f, 0.0f);
        if (variant == 0) Notify(t, a, v);
        if (!ExpectHr(t, "LockForProcess", S_OK, p.Lock())) return;
        if (variant == 1) Notify(t, a, v);
        float peak = 0.0f;
        const UINT32 chunks = p.rampFrames / 480 + 2;
        for (UINT32 i = 0; i < chunks; ++i) {
            if (!p.RunConst(t, 480)) return;
            for (size_t s = 0; s < static_cast<size_t>(480) * p.ch; ++s)
                if (p.out[s] > peak) peak = p.out[s];
        }
        if (peak > limit)
            t.Fail("%s : %.6f dépasse le gain plafonné %.6f (plafond 6 dB non appliqué)", labels[variant], peak, capped);
        else if (!p.AllConst(480, capped))
            t.Fail("%s : gain plafonné %.6f non atteint (%.6f)", labels[variant], capped, p.out[0]);
        else
            t.Info("%s : crête %.6f, gain plafonné %.6f", labels[variant], peak, capped);
        RegRemoveKey(sub);
    }
}

const TestEntry kTests[] = {
    { "T01", "Chargement, fabrique, création, QueryInterface", T01 },
    { "T02", "GetRegistrationProperties", T02 },
    { "T03", "Initialize", T03 },
    { "T04", "Choix de la sortie dans la collection", T04 },
    { "T05", "Formats d'entrée/sortie", T05 },
    { "T06", "LockForProcess/UnlockForProcess", T06 },
    { "T07", "Notification initiale VOLUME2", T07 },
    { "T08", "Rampe", T08 },
    { "T09", "Silence avant toute valeur", T09 },
    { "T10", "Sourdine", T10 },
    { "T11", "Curseur à 0 % non muet", T11 },
    { "T12", "Bornes dB", T12 },
    { "T13", "Notification d'une autre sortie", T13 },
    { "T14", "Notification VOLUME (v1)", T14 },
    { "T15", "Lecture initiale de repli", T15 },
    { "T16", "Rappel de repli", T16 },
    { "T17", "Gain de secours", T17 },
    { "T18", "Tampon BUFFER_SILENT", T18 },
    { "T19", "En place / hors place", T19 },
    { "T20", "Robustesse APOProcess", T20 },
    { "T21", "Instance de découverte", T21 },
    { "T22", "Enregistrement des notifications", T22 },
    { "T23", "Fichier d'état", T23 },
    { "T24", "Notifications concurrentes", T24 },
    { "T25", "Déchargement", T25 },
    { "T26", "Performance (informatif)", T26 },
    { "T27", "Cache de gain : âge maximal et repli", T27 },
    { "T28", "Relecture après rappel de repli", T28 },
    { "T29", "Reverrouillage de la même instance", T29 },
    { "T30", "Valeur extrême dans le fichier d'état", T30 },
    { "T31", "Fichier d'état à l'arrêt", T31 },
    { "T32", "Gain de secours, fil bloqué", T32 },
    { "T33", "Initialize : structure v3 agrandie de 16 octets", T33 },
    { "T34", "Journal de diagnostic (fichier, événements, plafond)", T34 },
    { "T35", "Agrégation COM (création par audiodg)", T35 },
    { "T36", "TraceLevel lu dans la clé produit", T36 },
    { "T37", "modulePath et moduleVersion dans le fichier d'état", T37 },
    { "T38", "Plafond de volume par sortie", T38 },
    { "T39", "Plafond lu au verrouillage, notification immédiate", T39 },
};

} // namespace

const TestEntry* GetTests(size_t* count)
{
    *count = sizeof(kTests) / sizeof(kTests[0]);
    return kTests;
}

} // namespace bench
