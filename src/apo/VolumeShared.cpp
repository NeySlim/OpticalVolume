#include "VolumeShared.h"

#include <cmath>
#include <cwchar>
#include <limits>
#include <new>

#include "Trace.h"

namespace ov {

std::atomic<long> g_objectCount{ 0 };
std::atomic<long> g_lockCount{ 0 };
std::atomic<long> g_workerCount{ 0 };

// Conversion volume -> gain, telle que figée en section 6.1.
float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb)
{
    if (muted) return 0.0f;                                       // sourdine
    if (!(scalar >= kScalarZero)) return 0.0f;                    // curseur à 0 % (et NaN)
    float db = masterDb - (std::isfinite(maxDb) ? maxDb : 0.0f);  // 100 % = 0 dB
    if (!std::isfinite(db)) return 0.0f;
    if (db > 0.0f) db = 0.0f;                                     // plafond 0 dB, jamais d'amplification
    if (db <= kSilenceDb) return 0.0f;                            // -120 dB et moins = silence
    return powf(10.0f, db / 20.0f);
}

const char* VolumeSourceName(VolumeSource source)
{
    switch (source)
    {
    case VolumeSource::Notification2: return "notification2";
    case VolumeSource::Notification1: return "notification1";
    case VolumeSource::InitialRead:   return "initialRead";
    case VolumeSource::Callback:      return "callback";
    case VolumeSource::Fallback:      return "fallback";
    default:                          return "none";
    }
}

// ---------------------------------------------------------------------------
// Délais

namespace {
Timings g_timings = { kInitialWaitMs, kCallbackFallbackMs, kFallbackGainDelayMs, kStatusMinIntervalMs,
                      kCacheMaxAgeMs, kCeilingRetryMs };
}

void InitTimingsFromEnvironment()
{
    // Lecture simple d'une variable d'environnement : sans danger sous le verrou du chargeur.
    wchar_t value[8] = {};
    const DWORD len = GetEnvironmentVariableW(kFastTimersEnv, value, ARRAYSIZE(value));
    if (len == 1 && value[0] == L'1')
    {
        g_timings.initialWaitMs = kInitialWaitMs / 10;
        g_timings.callbackFallbackMs = kCallbackFallbackMs / 10;
        g_timings.fallbackGainDelayMs = kFallbackGainDelayMs / 10;
        g_timings.statusMinIntervalMs = kStatusMinIntervalMs / 10;
        g_timings.cacheMaxAgeMs = kCacheMaxAgeMs / 10;
        g_timings.ceilingRetryMs = kCeilingRetryMs / 10;
    }
}

const Timings& GetTimings()
{
    return g_timings;
}

void LogError(const wchar_t* context, HRESULT hr)
{
    // _TRUNCATE : un texte trop long est tronqué au lieu de terminer le processus.
    wchar_t text[256];
    if (_snwprintf_s(text, _TRUNCATE, L"[OpticalVolume] %s : 0x%08X\n", context ? context : L"?",
                     static_cast<unsigned int>(hr)) > 0)
    {
        OutputDebugStringW(text);
    }
    trace::LineHr(hr, L"erreur : %s", context ? context : L"?");
}

bool GetStatusDirectory(wchar_t* dir, size_t chars)
{
    if (!dir || chars == 0) return false;
    dir[0] = L'\0';
    DWORD len = GetEnvironmentVariableW(kStatusDirEnv, dir, static_cast<DWORD>(chars));
    if (len == 0 || len >= chars)
    {
        wchar_t programData[MAX_PATH] = {};
        len = GetEnvironmentVariableW(L"ProgramData", programData, MAX_PATH);
        if (len == 0 || len >= MAX_PATH) wcscpy_s(programData, L"C:\\ProgramData");
        // _TRUNCATE : un chemin trop long est refusé au lieu de terminer le processus.
        if (_snwprintf_s(dir, chars, _TRUNCATE, L"%s\\%s", programData, kStatusSubDir) < 0)
        {
            dir[0] = L'\0';
            return false;
        }
    }
    size_t dirLen = wcsnlen(dir, chars);
    while (dirLen > 0 && (dir[dirLen - 1] == L'\\' || dir[dirLen - 1] == L'/')) dir[--dirLen] = L'\0';
    return dirLen > 0;
}

const wchar_t* ProcessIgnoredReasonName(uint32_t reason)
{
    switch (reason)
    {
    case kIgnoredNone:            return L"aucun";
    case kIgnoredNotLocked:       return L"non verrouillé";
    case kIgnoredConnectionCount: return L"nombre de connexions";
    case kIgnoredNullConnection:  return L"connexion nulle";
    case kIgnoredNullBuffer:      return L"tampon nul";
    default:                      return L"?";
    }
}

// ---------------------------------------------------------------------------
// VolumeShared

VolumeShared::VolumeShared()
{
    const float nan = std::numeric_limits<float>::quiet_NaN();
    masterDb.store(nan);
    maxDb.store(nan);
    scalar.store(nan);
}

VolumeShared::~VolumeShared()
{
    if (wakeEvent) CloseHandle(wakeEvent);
    if (stopEvent) CloseHandle(stopEvent);
}

VolumeShared* VolumeShared::Create()
{
    VolumeShared* shared = new (std::nothrow) VolumeShared();
    if (!shared) return nullptr;
    shared->wakeEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    shared->stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!shared->wakeEvent || !shared->stopEvent)
    {
        shared->Release();
        return nullptr;
    }
    return shared;
}

void VolumeShared::AddRef()
{
    m_ref.fetch_add(1, std::memory_order_relaxed);
}

void VolumeShared::Release()
{
    if (m_ref.fetch_sub(1, std::memory_order_acq_rel) == 1)
    {
        delete this;
    }
}

namespace {
// Essais au plus pour publier une cible cohérente (voir RefreshTarget).
constexpr int kRefreshAttempts = 16;
} // namespace

// Écrit un gain issu d'une vraie valeur de volume (sans plafond). Si un gain de secours est
// en cours de publication sur un autre fil (known == 2), sa vérification voit known changer
// et republie : la valeur réelle gagne toujours.
void VolumeShared::StoreRealGain(float gain)
{
    m_lastRealGain.store(gain);
    known.store(1);
    RefreshTarget();
}

// Chaque fil qui change une entrée (gain réel, secours, plafond) recalcule la cible après son
// changement, puis relit les entrées après son écriture : la dernière écriture de targetGain
// est donc toujours faite avec des entrées à jour. Atomiques séquentielles, sans verrou ni
// attente (le fil de notification ne doit jamais attendre).
void VolumeShared::RefreshTarget()
{
    const float fallback = powf(10.0f, kFallbackGainDb / 20.0f);
    for (int attempt = 0; attempt < kRefreshAttempts; ++attempt)
    {
        const uint32_t state = known.load();
        const float real = m_lastRealGain.load();
        const float limit = m_fallbackLimit.load();
        const float ceiling = ceilingGain.load();
        float gain = 0.0f;
        if (state == 1)
        {
            gain = real * ceiling;
        }
        else if (state == 2)
        {
            gain = fallback * ceiling;
            if (gain > limit) gain = limit;
        }
        else
        {
            return; // rien de publié : silence ou gain amorcé par le cache (plafond déjà compris)
        }
        targetGain.store(gain);
        if (known.load() == state && m_lastRealGain.load() == real && m_fallbackLimit.load() == limit &&
            ceilingGain.load() == ceiling)
        {
            return;
        }
    }
}

void VolumeShared::SetCeiling(uint32_t tenthsDb)
{
    if (tenthsDb > kCeilingMaxTenthsDb) tenthsDb = 0; // ne devrait pas arriver : l'appelant valide
    ceilingTenthsDb.store(tenthsDb);
    ceilingGain.store(tenthsDb == 0 ? 1.0f : powf(10.0f, -static_cast<float>(tenthsDb) / 200.0f));
    RefreshTarget();
}

void VolumeShared::Publish(bool isMuted, float scalarValue, float masterDbValue, float maxDbValue,
                           VolumeSource from)
{
    const float gain = ComputeTargetGain(isMuted, scalarValue, masterDbValue, maxDbValue);
    muted.store(isMuted ? 1u : 0u);
    scalar.store(scalarValue);
    masterDb.store(masterDbValue);
    maxDb.store(maxDbValue);
    source.store(static_cast<uint32_t>(from));
    StoreRealGain(gain);
}

void VolumeShared::PublishZero(bool isMuted, float scalarValue, VolumeSource from)
{
    muted.store(isMuted ? 1u : 0u);
    scalar.store(scalarValue);
    source.store(static_cast<uint32_t>(from));
    StoreRealGain(0.0f);
}

void VolumeShared::PublishFallbackIfNothing()
{
    // Gain amorcé par le cache mais jamais confirmé : le secours ne dépasse pas ce gain,
    // pour ne pas garder indéfiniment un gain fort peut-être périmé. Le gain de secours
    // (-30 dB) reçoit aussi le plafond de la sortie (§ 11.1), appliqué par RefreshTarget.
    // Les deux appelants calculent la même borne : l'écrire avant l'échange est sans danger.
    m_fallbackLimit.store(seededFromCache.load() != 0 ? m_seedGain.load() : 1.0f);
    uint32_t expected = 0;
    if (!known.compare_exchange_strong(expected, 2)) return;
    source.store(static_cast<uint32_t>(VolumeSource::Fallback));
    // Si une vraie valeur arrive pendant ce temps, RefreshTarget le voit et la publie.
    RefreshTarget();
    // Hors temps réel (fil de travail, temporisateur ou LockForProcess).
    const float gain = targetGain.load();
    trace::Line(L"gain de secours publié : %.1f dB (aucune valeur de volume reçue%s, plafond -%u.%u dB)",
                gain > 0.0f ? 20.0 * log10(static_cast<double>(gain)) : -999.0,
                seededFromCache.load() != 0 ? L", instance amorcée par le cache" : L"",
                ceilingTenthsDb.load() / 10, ceilingTenthsDb.load() % 10);
}

void VolumeShared::SeedFromCache(float gain)
{
    if (known.load() != 0) return;
    if (!(gain >= 0.0f)) gain = 0.0f;
    if (gain > 1.0f) gain = 1.0f;
    m_seedGain.store(gain);
    targetGain.store(gain);
    seededFromCache.store(1);
}

void VolumeShared::RequestRead(VolumeSource from)
{
    m_pendingRead.store(static_cast<uint32_t>(from));
    Wake();
}

VolumeSource VolumeShared::TakeReadRequest()
{
    return static_cast<VolumeSource>(m_pendingRead.exchange(static_cast<uint32_t>(VolumeSource::None)));
}

void VolumeShared::NoteError(HRESULT hr)
{
    lastError.store(static_cast<int32_t>(hr));
}

void VolumeShared::Wake()
{
    if (wakeEvent) SetEvent(wakeEvent);
}

// ---------------------------------------------------------------------------
// Cache de processus

namespace {

constexpr size_t kCacheEntries = 16;
constexpr size_t kCacheIdChars = 128;

struct CacheEntry
{
    wchar_t id[kCacheIdChars];
    float gain;
    ULONGLONG storedTick; // GetTickCount64 de la dernière écriture
    bool used;
};

SRWLOCK g_cacheLock = SRWLOCK_INIT;
CacheEntry g_cache[kCacheEntries] = {};
size_t g_cacheNext = 0;

bool IdFits(const wchar_t* id)
{
    return id && id[0] != L'\0' && wcsnlen(id, kCacheIdChars) < kCacheIdChars;
}

} // namespace

bool GainCacheLookup(const wchar_t* endpointId, float* gain, DWORD maxAgeMs)
{
    if (!IdFits(endpointId) || !gain) return false;
    bool found = false;
    const ULONGLONG now = GetTickCount64();
    AcquireSRWLockShared(&g_cacheLock);
    for (const CacheEntry& entry : g_cache)
    {
        if (entry.used && _wcsicmp(entry.id, endpointId) == 0)
        {
            // Entrée trop ancienne : le volume a pu changer sans qu'aucune instance le voie.
            if (now >= entry.storedTick && now - entry.storedTick <= maxAgeMs)
            {
                *gain = entry.gain;
                found = true;
            }
            break;
        }
    }
    ReleaseSRWLockShared(&g_cacheLock);
    return found;
}

void GainCacheStore(const wchar_t* endpointId, float gain)
{
    if (!IdFits(endpointId)) return;
    AcquireSRWLockExclusive(&g_cacheLock);
    CacheEntry* slot = nullptr;
    for (CacheEntry& entry : g_cache)
    {
        if (entry.used && _wcsicmp(entry.id, endpointId) == 0)
        {
            slot = &entry;
            break;
        }
    }
    if (!slot)
    {
        for (CacheEntry& entry : g_cache)
        {
            if (!entry.used)
            {
                slot = &entry;
                break;
            }
        }
    }
    if (!slot)
    {
        // Table pleine : remplacement circulaire.
        slot = &g_cache[g_cacheNext];
        g_cacheNext = (g_cacheNext + 1) % kCacheEntries;
    }
    wcscpy_s(slot->id, endpointId);
    slot->gain = gain;
    slot->storedTick = GetTickCount64();
    slot->used = true;
    ReleaseSRWLockExclusive(&g_cacheLock);
}

} // namespace ov
