#include "Trace.h"

#include <mmdeviceapi.h>
#include <endpointvolume.h>
#include <audiomediatype.h>
#include <audioenginebaseapo.h>
#include <audioengineextensionapo.h>
#include <ocidl.h>
#include <servprov.h>
#include <atomic>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cwchar>

#include "OpticalVolumeShared.h"
#include "ProductKey.h"
#include "VolumeShared.h"

namespace ov {
namespace trace {

namespace {

constexpr size_t kLineChars = 1024;    // texte d'une ligne, avant préfixe
constexpr size_t kPrefixedChars = kLineChars + 96;
constexpr size_t kSeenSlots = 1024;    // > kTraceMaxLines : la table ne se remplit jamais

// Identifiants d'événement (source non enregistrée : seul le texte compte).
constexpr DWORD kEventInfo = 1;
constexpr DWORD kEventFailure = 2;
constexpr DWORD kEventCapped = 3;

enum Mode : uint32_t
{
    kModeOff = 0,
    kModeFileOnly = 1,
    kModeFull = 2,
    kModeUnresolved = 3, // pas encore résolu : premier appel d'Enabled() (InitOnce)
};

std::atomic<uint32_t> g_mode{ kModeUnresolved };
HMODULE g_module = nullptr;
FILETIME g_loadedUtc = {};
ULONGLONG g_loadedTick = 0;

// Valeur brute d'OPTICALVOLUME_TRACE notée dans DllMain (longueur 0 = absente).
wchar_t g_envTrace[8] = {};
DWORD g_envTraceLen = 0;

// Résolution du niveau, une seule fois, hors du verrou du chargeur (DESIGN-V2 § 5.1).
INIT_ONCE g_modeOnce = INIT_ONCE_STATIC_INIT;
wchar_t g_levelOrigin[700] = {}; // d'où vient le niveau (en-tête du journal)
wchar_t g_fileOnlyCause[40] = {}; // texte « désactivés (...) » du mode fichier seul

// Tout ce qui suit est protégé par g_lock (méthodes non temps réel uniquement).
SRWLOCK g_lock = SRWLOCK_INIT;
bool g_opened = false;
bool g_capped = false;
unsigned g_lines = 0;
unsigned g_suppressed = 0;
HANDLE g_eventSource = nullptr;
HANDLE g_file = INVALID_HANDLE_VALUE;

struct SeenEntry
{
    uint64_t hash;   // 0 = libre
    uint32_t count;
};
SeenEntry g_seen[kSeenSlots] = {};

// Tampons de mise en forme réservés à EmitLocked (sous g_lock) : pas de grosse pile.
wchar_t g_prefixed[kPrefixedChars];
char g_utf8[kPrefixedChars * 3 + 4];

// Ouvre en ajout (création si absent), partagé : l'utilisateur peut lire pendant l'écriture.
// Un fichier neuf reçoit la marque d'ordre UTF-8, pour que Get-Content et le Bloc-notes
// affichent les accents sans option.
HANDLE OpenAppend(const wchar_t* path)
{
    HANDLE file = CreateFileW(path, FILE_APPEND_DATA | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file != INVALID_HANDLE_VALUE && GetLastError() != ERROR_ALREADY_EXISTS)
    {
        static const char kBom[] = { '\xEF', '\xBB', '\xBF' };
        DWORD written = 0;
        WriteFile(file, kBom, sizeof(kBom), &written, nullptr); // échec ignoré
    }
    return file;
}

void EmitLocked(const wchar_t* text, bool failure, DWORD eventId)
{
    ++g_lines;
    const DWORD tid = GetCurrentThreadId();

    if (g_file != INVALID_HANDLE_VALUE)
    {
        SYSTEMTIME st = {};
        GetLocalTime(&st);
        // Tronqué au besoin (_TRUNCATE) ; la fin de ligne est rétablie ci-dessous.
        _snwprintf_s(g_prefixed, _TRUNCATE, L"%04u-%02u-%02u %02u:%02u:%02u.%03u [tid %lu] %u %s\r\n", st.wYear,
                     st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, tid, g_lines,
                     text ? text : L"");
        const size_t len = wcsnlen(g_prefixed, kPrefixedChars);
        if (len >= 2 && g_prefixed[len - 1] != L'\n')
        {
            g_prefixed[len - 2] = L'\r';
            g_prefixed[len - 1] = L'\n';
        }
        const int bytes = WideCharToMultiByte(CP_UTF8, 0, g_prefixed, -1, g_utf8, static_cast<int>(sizeof(g_utf8)),
                                              nullptr, nullptr);
        if (bytes > 1)
        {
            DWORD written = 0;
            WriteFile(g_file, g_utf8, static_cast<DWORD>(bytes - 1), &written, nullptr); // échec ignoré
        }
    }

    if (g_eventSource)
    {
        _snwprintf_s(g_prefixed, _TRUNCATE, L"[pid %lu tid %lu n° %u] %s", GetCurrentProcessId(), tid, g_lines,
                     text ? text : L"");
        LPCWSTR strings[1] = { g_prefixed };
        ReportEventW(g_eventSource, failure ? EVENTLOG_WARNING_TYPE : EVENTLOG_INFORMATION_TYPE, 0, eventId,
                     nullptr, 1, 0, strings, nullptr); // échec ignoré
    }
}

void FormatUtc(const FILETIME& time, wchar_t* text, size_t chars)
{
    SYSTEMTIME st = {};
    if (!FileTimeToSystemTime(&time, &st) ||
        _snwprintf_s(text, chars, _TRUNCATE, L"%04u-%02u-%02uT%02u:%02u:%02u.%03uZ", st.wYear, st.wMonth, st.wDay,
                     st.wHour, st.wMinute, st.wSecond, st.wMilliseconds) < 0)
    {
        wcsncpy_s(text, chars, L"?", _TRUNCATE);
    }
}

void EnvValue(const wchar_t* name, wchar_t* text, size_t chars)
{
    const DWORD len = GetEnvironmentVariableW(name, text, static_cast<DWORD>(chars));
    if (len == 0 || len >= chars) wcsncpy_s(text, chars, L"(absente)", _TRUNCATE);
}

// Premier appel : ouverture des deux canaux, puis lignes d'en-tête (chargement de la DLL,
// canaux retenus). Les appels qui échouent sont seulement consignés.
void OpenLocked()
{
    g_opened = true;
    const DWORD pid = GetCurrentProcessId();

    DWORD eventError = ERROR_SUCCESS;
    if (g_mode.load() == kModeFull)
    {
        g_eventSource = RegisterEventSourceW(nullptr, kTraceEventSource);
        if (!g_eventSource) eventError = GetLastError();
    }

    wchar_t primary[MAX_PATH] = {};
    wchar_t fallback[MAX_PATH] = {};
    DWORD primaryError = ERROR_SUCCESS;
    DWORD fallbackError = ERROR_SUCCESS;
    bool usedFallback = false;
    {
        wchar_t dir[MAX_PATH] = {};
        if (GetStatusDirectory(dir, MAX_PATH) &&
            _snwprintf_s(primary, _TRUNCATE, L"%s\\trace-%lu.log", dir, pid) > 0)
        {
            g_file = OpenAppend(primary);
            if (g_file == INVALID_HANDLE_VALUE) primaryError = GetLastError();
        }
        else
        {
            primaryError = ERROR_FILENAME_EXCED_RANGE;
        }
    }
    if (g_file == INVALID_HANDLE_VALUE)
    {
        wchar_t temp[MAX_PATH] = {};
        const DWORD len = GetTempPathW(MAX_PATH, temp);
        if (len > 0 && len < MAX_PATH &&
            _snwprintf_s(fallback, _TRUNCATE, L"%sOpticalVolume-trace-%lu.log", temp, pid) > 0)
        {
            g_file = OpenAppend(fallback);
            if (g_file == INVALID_HANDLE_VALUE) fallbackError = GetLastError();
            else usedFallback = true;
        }
        else
        {
            fallbackError = ERROR_FILENAME_EXCED_RANGE;
        }
    }

    // Canaux retenus (ou erreurs d'ouverture) : annoncés dès le premier événement.
    wchar_t events[160] = {};
    if (g_mode.load() != kModeFull)
        _snwprintf_s(events, _TRUNCATE, L"désactivés (%s)", g_fileOnlyCause);
    else if (g_eventSource)
        wcsncpy_s(events, L"journal Application, source OpticalVolume", _TRUNCATE);
    else
        _snwprintf_s(events, _TRUNCATE, L"RegisterEventSourceW en échec (erreur %lu)", eventError);

    wchar_t file[3 * MAX_PATH] = {};
    if (g_file != INVALID_HANDLE_VALUE && !usedFallback)
        _snwprintf_s(file, _TRUNCATE, L"%s", primary);
    else if (usedFallback)
        _snwprintf_s(file, _TRUNCATE, L"%s (ouverture de %s impossible : erreur %lu)", fallback, primary, primaryError);
    else
        _snwprintf_s(file, _TRUNCATE, L"aucun (%s : erreur %lu ; %s : erreur %lu)", primary, primaryError, fallback,
                     fallbackError);

    // En-tête 1 : hôte, compte, canaux du journal.
    wchar_t host[MAX_PATH] = {};
    if (GetModuleFileNameW(nullptr, host, MAX_PATH) == 0) wcsncpy_s(host, L"?", _TRUNCATE);
    wchar_t user[128] = {};
    DWORD userChars = ARRAYSIZE(user);
    if (!GetUserNameW(user, &userChars)) _snwprintf_s(user, _TRUNCATE, L"? (erreur %lu)", GetLastError());
    DWORD session = 0;
    if (!ProcessIdToSessionId(pid, &session)) session = 0xFFFFFFFF;

    wchar_t line[kLineChars];
    _snwprintf_s(line, _TRUNCATE,
                 L"OpticalVolume %hs (journal de diagnostic, compilé %hs %hs) chargé dans %s (pid %lu, session %lu, "
                 L"compte %s) ; canaux du journal : événements = %s ; fichier = %s",
                 kVersionString, __DATE__, __TIME__, host, pid, session, user, events, file);
    EmitLocked(line, g_file == INVALID_HANDLE_VALUE || (g_mode.load() == kModeFull && !g_eventSource), kEventInfo);

    // En-tête 2 : la DLL, son heure de chargement, les variables d'environnement lues.
    wchar_t dll[MAX_PATH] = {};
    if (!g_module || GetModuleFileNameW(g_module, dll, MAX_PATH) == 0) wcsncpy_s(dll, L"?", _TRUNCATE);
    wchar_t loaded[40] = {};
    FormatUtc(g_loadedUtc, loaded, ARRAYSIZE(loaded));
    wchar_t fast[16] = {};
    EnvValue(kFastTimersEnv, fast, ARRAYSIZE(fast));
    wchar_t status[MAX_PATH] = {};
    EnvValue(kStatusDirEnv, status, ARRAYSIZE(status));
    _snwprintf_s(line, _TRUNCATE,
                 L"DLL %s chargée à %s (il y a %llu ms) ; %s=%s ; %s=%s ; niveau du journal : %s ; plafond %u lignes, "
                 L"répétitions limitées à %u",
                 dll, loaded, GetTickCount64() - g_loadedTick, kFastTimersEnv, fast, kStatusDirEnv, status,
                 g_levelOrigin, kTraceMaxLines, kTraceMaxRepeats);
    EmitLocked(line, false, kEventInfo);
}

// Vrai si la ligne peut être écrite : une ligne identique n'est écrite que
// kTraceMaxRepeats fois (FNV-1a 64 bits sur le texte). Le numéro d'instance en tête
// ("#12 ") est ignoré : audiodg crée beaucoup d'instances qui reçoivent les mêmes appels,
// et le plafond doit laisser de la place aux étapes suivantes (LockForProcess...).
bool AllowRepeatLocked(const wchar_t* text)
{
    const wchar_t* start = text;
    if (start[0] == L'#')
    {
        const wchar_t* p = start + 1;
        while (*p >= L'0' && *p <= L'9') ++p;
        if (p > start + 1 && *p == L' ') start = p + 1;
    }
    uint64_t hash = 14695981039346656037ull;
    for (const wchar_t* p = start; *p; ++p)
    {
        hash ^= static_cast<uint16_t>(*p);
        hash *= 1099511628211ull;
    }
    if (hash == 0) hash = 1;
    size_t i = static_cast<size_t>(hash % kSeenSlots);
    for (size_t probe = 0; probe < kSeenSlots; ++probe, i = (i + 1) % kSeenSlots)
    {
        if (g_seen[i].hash == hash)
        {
            if (g_seen[i].count >= kTraceMaxRepeats) return false;
            ++g_seen[i].count;
            return true;
        }
        if (g_seen[i].hash == 0)
        {
            g_seen[i].hash = hash;
            g_seen[i].count = 1;
            return true;
        }
    }
    return true;
}

void WriteLine(const wchar_t* text, bool failure)
{
    if (!Enabled()) return;
    AcquireSRWLockExclusive(&g_lock);
    if (!g_capped)
    {
        if (!g_opened) OpenLocked();
        if (!AllowRepeatLocked(text))
        {
            ++g_suppressed;
        }
        else if (g_lines + 1 >= kTraceMaxLines)
        {
            wchar_t last[200];
            _snwprintf_s(last, _TRUNCATE,
                         L"journal plafonné à %u lignes : plus rien ne sera écrit pour ce chargement de la DLL "
                         L"(%u répétitions déjà supprimées)",
                         kTraceMaxLines, g_suppressed);
            EmitLocked(last, true, kEventCapped);
            g_capped = true;
        }
        else
        {
            EmitLocked(text, failure, failure ? kEventFailure : kEventInfo);
        }
    }
    ReleaseSRWLockExclusive(&g_lock);
}

struct NamedIid
{
    IID iid;
    const wchar_t* name;
};

// IID absents des en-têtes inclus.
constexpr IID kIidInspectable = { 0xAF86E2E0, 0xB12D, 0x4C6A, { 0x9C, 0x5A, 0xD7, 0xAA, 0x65, 0x10, 0x1E, 0x90 } };
constexpr IID kIidKsControl = { 0x28F54685, 0x06FD, 0x11D2, { 0xB2, 0x7A, 0x00, 0xA0, 0xC9, 0x22, 0x31, 0x96 } };
constexpr IID kIidWeakReferenceSource = { 0x00000038, 0x0000, 0x0000, { 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46 } };

const NamedIid kKnownIids[] = {
    { __uuidof(IUnknown), L"IUnknown" },
    { __uuidof(IClassFactory), L"IClassFactory" },
    { __uuidof(IAudioProcessingObject), L"IAudioProcessingObject" },
    { __uuidof(IAudioProcessingObjectRT), L"IAudioProcessingObjectRT" },
    { __uuidof(IAudioProcessingObjectVBR), L"IAudioProcessingObjectVBR" },
    { __uuidof(IAudioProcessingObjectConfiguration), L"IAudioProcessingObjectConfiguration" },
    { __uuidof(IAudioDeviceModulesClient), L"IAudioDeviceModulesClient" },
    { __uuidof(IAudioSystemEffects), L"IAudioSystemEffects" },
    { __uuidof(IAudioSystemEffects2), L"IAudioSystemEffects2" },
    { __uuidof(IAudioSystemEffects3), L"IAudioSystemEffects3" },
    { __uuidof(IAudioSystemEffectsCustomFormats), L"IAudioSystemEffectsCustomFormats" },
    { __uuidof(IApoAuxiliaryInputConfiguration), L"IApoAuxiliaryInputConfiguration" },
    { __uuidof(IApoAuxiliaryInputRT), L"IApoAuxiliaryInputRT" },
    { __uuidof(IApoAcousticEchoCancellation), L"IApoAcousticEchoCancellation" },
    { __uuidof(IApoAcousticEchoCancellation2), L"IApoAcousticEchoCancellation2" },
    { __uuidof(IAudioProcessingObjectNotifications), L"IAudioProcessingObjectNotifications" },
    { __uuidof(IAudioProcessingObjectNotifications2), L"IAudioProcessingObjectNotifications2" },
    { __uuidof(IAudioProcessingObjectRTQueueService), L"IAudioProcessingObjectRTQueueService" },
    { __uuidof(IAudioProcessingObjectLoggingService), L"IAudioProcessingObjectLoggingService" },
    { __uuidof(IAudioProcessingObjectPreferredFormatSupport), L"IAudioProcessingObjectPreferredFormatSupport" },
    { __uuidof(IAudioMediaType), L"IAudioMediaType" },
    { __uuidof(IMMDevice), L"IMMDevice" },
    { __uuidof(IAudioEndpointVolume), L"IAudioEndpointVolume" },
    { __uuidof(IAudioEndpointVolumeCallback), L"IAudioEndpointVolumeCallback" },
    { __uuidof(IMarshal), L"IMarshal" },
    { __uuidof(INoMarshal), L"INoMarshal" },
    { __uuidof(IAgileObject), L"IAgileObject" },
    { __uuidof(IExternalConnection), L"IExternalConnection" },
    { __uuidof(IStdMarshalInfo), L"IStdMarshalInfo" },
    { __uuidof(IMultiQI), L"IMultiQI" },
    { __uuidof(IClientSecurity), L"IClientSecurity" },
    { __uuidof(ICallFactory), L"ICallFactory" },
    { __uuidof(IDispatch), L"IDispatch" },
    { __uuidof(IPersist), L"IPersist" },
    { __uuidof(IObjectWithSite), L"IObjectWithSite" },
    { __uuidof(IServiceProvider), L"IServiceProvider" },
    { __uuidof(IProvideClassInfo), L"IProvideClassInfo" },
    { kIidInspectable, L"IInspectable" },
    { kIidKsControl, L"IKsControl" },
    { kIidWeakReferenceSource, L"IWeakReferenceSource" },
};

struct NamedGuid
{
    GUID guid;
    const wchar_t* name;
};

const NamedGuid kProcessingModes[] = {
    { { 0xC18E2F7E, 0x933D, 0x4965, { 0xB7, 0xD1, 0x1E, 0xEF, 0x22, 0x8D, 0x2A, 0xF3 } }, L"DEFAULT" },
    { { 0x9E90EA20, 0xB493, 0x4FD1, { 0xA1, 0xA8, 0x7E, 0x13, 0x61, 0xA9, 0x56, 0xCF } }, L"RAW" },
    { { 0x98951333, 0xB9CD, 0x48B1, { 0xA0, 0xA3, 0xFF, 0x40, 0x68, 0x2D, 0x73, 0xF7 } }, L"COMMUNICATIONS" },
    { { 0xFC1CFC9B, 0xB9D6, 0x4CFA, { 0xB5, 0xE0, 0x4B, 0xB2, 0x16, 0x68, 0x78, 0xB2 } }, L"SPEECH" },
    { { 0x9CF2A70B, 0xF377, 0x403B, { 0xBD, 0x6B, 0x36, 0x08, 0x63, 0xE0, 0x35, 0x5C } }, L"NOTIFICATION" },
    { { 0x4780004E, 0x7133, 0x41D8, { 0x8C, 0x74, 0x66, 0x0D, 0xAD, 0xD2, 0xC0, 0xEE } }, L"MEDIA" },
    { { 0xB26FEB0D, 0xEC94, 0x477C, { 0x94, 0x94, 0xD1, 0xAB, 0x8E, 0x75, 0x3F, 0x6E } }, L"MOVIE" },
    { { 0x28941CBA, 0x3BE6, 0x4A78, { 0x9A, 0x76, 0x30, 0xFD, 0x91, 0x55, 0x9B, 0x64 } }, L"FAR_FIELD_SPEECH" },
};

// Résolution du niveau (InitOnceExecuteOnce, premier appel d'Enabled()). Jamais sous le
// verrou du chargeur : DllMain ne fait que noter la variable d'environnement.
// 1. OPTICALVOLUME_TRACE définie : elle l'emporte ("0" désactivé, "2" fichier seul, sinon complet).
// 2. Sinon TraceLevel (REG_DWORD) de la clé produit : 1 complet, 2 fichier seul, tout le
//    reste (absente, autre valeur, autre type, erreur) désactivé.
BOOL CALLBACK ResolveMode(PINIT_ONCE once, PVOID parameter, PVOID* context)
{
    UNREFERENCED_PARAMETER(once);
    UNREFERENCED_PARAMETER(parameter);
    UNREFERENCED_PARAMETER(context);

    uint32_t mode = kModeOff;
    if (g_envTraceLen > 0)
    {
        if (g_envTraceLen == 1 && g_envTrace[0] == L'0') mode = kModeOff;
        else if (g_envTraceLen == 1 && g_envTrace[0] == L'2') mode = kModeFileOnly;
        else mode = kModeFull;
        _snwprintf_s(g_levelOrigin, _TRUNCATE, L"%s=%s (prioritaire sur %s)", kTraceEnv,
                     g_envTraceLen < ARRAYSIZE(g_envTrace) ? g_envTrace : L"(valeur longue)", kTraceLevelValue);
        _snwprintf_s(g_fileOnlyCause, _TRUNCATE, L"%s=2", kTraceEnv);
    }
    else
    {
        wchar_t where[600] = {};
        HKEY key = nullptr;
        LONG result = OpenProductKey(nullptr, KEY_QUERY_VALUE, &key, where, ARRAYSIZE(where));
        DWORD level = 0;
        if (result == ERROR_SUCCESS)
        {
            result = ReadStrictDword(key, kTraceLevelValue, &level);
            RegCloseKey(key);
        }
        if (result == ERROR_SUCCESS && level == kTraceLevelFull) mode = kModeFull;
        else if (result == ERROR_SUCCESS && level == kTraceLevelFileOnly) mode = kModeFileOnly;
        if (result == ERROR_SUCCESS)
            _snwprintf_s(g_levelOrigin, _TRUNCATE, L"%s=%lu dans %s", kTraceLevelValue, level, where);
        else
            _snwprintf_s(g_levelOrigin, _TRUNCATE, L"%s illisible dans %s (erreur %ld)", kTraceLevelValue, where,
                         result);
        _snwprintf_s(g_fileOnlyCause, _TRUNCATE, L"%s=2", kTraceLevelValue);
    }
    g_mode.store(mode);
    return TRUE;
}

} // namespace

// ---------------------------------------------------------------------------

void InitFromEnvironment(HMODULE module)
{
    g_module = module;
    GetSystemTimeAsFileTime(&g_loadedUtc);
    g_loadedTick = GetTickCount64();
    // Lecture simple d'une variable d'environnement : sans danger sous le verrou du chargeur.
    // Le niveau lui-même (variable ou registre) est résolu plus tard, par Enabled().
    g_envTraceLen = GetEnvironmentVariableW(kTraceEnv, g_envTrace, ARRAYSIZE(g_envTrace));
    if (g_envTraceLen >= ARRAYSIZE(g_envTrace)) g_envTrace[0] = L'\0'; // trop longue : « autre valeur »
}

void ShutdownFromDllMain(bool processTerminating)
{
    if (processTerminating || g_mode.load() == kModeOff) return;
    // Jamais d'attente sous le verrou du chargeur : si le verrou est pris, on renonce.
    if (!TryAcquireSRWLockExclusive(&g_lock)) return;
    // Pas d'appel RPC dans DllMain : la dernière ligne va au fichier seulement, et la source
    // d'événements n'est pas fermée (DeregisterEventSource fait un appel RPC ; la poignée
    // est abandonnée avec l'image de la DLL).
    g_eventSource = nullptr;
    if (g_file != INVALID_HANDLE_VALUE)
    {
        if (!g_capped)
        {
            wchar_t line[160];
            _snwprintf_s(line, _TRUNCATE, L"DLL déchargée (%u lignes écrites, %u répétitions supprimées)",
                         g_lines + 1, g_suppressed);
            EmitLocked(line, false, kEventInfo);
        }
        CloseHandle(g_file);
        g_file = INVALID_HANDLE_VALUE;
    }
    g_capped = true;
    ReleaseSRWLockExclusive(&g_lock);
}

bool Enabled()
{
    uint32_t mode = g_mode.load(std::memory_order_relaxed);
    if (mode == kModeUnresolved)
    {
        // Premier appel (DllGetClassObject en pratique) : lecture unique, les autres fils attendent.
        InitOnceExecuteOnce(&g_modeOnce, ResolveMode, nullptr, nullptr);
        mode = g_mode.load();
    }
    return mode != kModeOff && mode != kModeUnresolved;
}

void Line(const wchar_t* format, ...)
{
    if (!Enabled() || !format) return;
    wchar_t text[kLineChars];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(text, _TRUNCATE, format, args); // tronqué au besoin, toujours terminé
    va_end(args);
    WriteLine(text, false);
}

void LineHr(HRESULT hr, const wchar_t* format, ...)
{
    if (!Enabled() || !format) return;
    wchar_t text[kLineChars];
    va_list args;
    va_start(args, format);
    _vsnwprintf_s(text, _TRUNCATE, format, args);
    va_end(args);
    const size_t len = wcsnlen(text, kLineChars);
    const wchar_t* name = HrName(hr);
    if (len < kLineChars)
    {
        _snwprintf_s(text + len, kLineChars - len, _TRUNCATE, L" -> 0x%08X%s%s%s", static_cast<unsigned int>(hr),
                     name[0] ? L" (" : L"", name, name[0] ? L")" : L"");
    }
    WriteLine(text, FAILED(hr));
}

void FormatGuid(const GUID& g, wchar_t* text, size_t chars)
{
    if (!text || chars == 0) return;
    if (_snwprintf_s(text, chars, _TRUNCATE, L"{%08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X}", g.Data1,
                     g.Data2, g.Data3, g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5],
                     g.Data4[6], g.Data4[7]) < 0)
    {
        text[0] = L'\0';
    }
}

void DescribeIid(REFIID iid, wchar_t* text, size_t chars)
{
    if (!text || chars == 0) return;
    for (const NamedIid& known : kKnownIids)
    {
        if (known.iid == iid)
        {
            wcsncpy_s(text, chars, known.name, _TRUNCATE);
            return;
        }
    }
    FormatGuid(iid, text, chars);
}

void DescribeProcessingMode(const GUID& mode, wchar_t* text, size_t chars)
{
    if (!text || chars == 0) return;
    for (const NamedGuid& known : kProcessingModes)
    {
        if (known.guid == mode)
        {
            wcsncpy_s(text, chars, known.name, _TRUNCATE);
            return;
        }
    }
    FormatGuid(mode, text, chars);
}

const wchar_t* HrName(HRESULT hr)
{
    switch (hr)
    {
    case S_OK: return L"S_OK";
    case S_FALSE: return L"S_FALSE";
    case E_POINTER: return L"E_POINTER";
    case E_INVALIDARG: return L"E_INVALIDARG";
    case E_NOINTERFACE: return L"E_NOINTERFACE";
    case E_OUTOFMEMORY: return L"E_OUTOFMEMORY";
    case E_FAIL: return L"E_FAIL";
    case E_NOTIMPL: return L"E_NOTIMPL";
    case E_UNEXPECTED: return L"E_UNEXPECTED";
    case E_ACCESSDENIED: return L"E_ACCESSDENIED / ERROR_ACCESS_DENIED";
    case CLASS_E_CLASSNOTAVAILABLE: return L"CLASS_E_CLASSNOTAVAILABLE";
    case CLASS_E_NOAGGREGATION: return L"CLASS_E_NOAGGREGATION";
    case CO_E_NOTINITIALIZED: return L"CO_E_NOTINITIALIZED";
    case RPC_E_CHANGED_MODE: return L"RPC_E_CHANGED_MODE";
    case APOERR_ALREADY_INITIALIZED: return L"APOERR_ALREADY_INITIALIZED";
    case APOERR_NOT_INITIALIZED: return L"APOERR_NOT_INITIALIZED";
    case APOERR_FORMAT_NOT_SUPPORTED: return L"APOERR_FORMAT_NOT_SUPPORTED";
    case APOERR_INVALID_APO_CLSID: return L"APOERR_INVALID_APO_CLSID";
    case APOERR_BUFFERS_OVERLAP: return L"APOERR_BUFFERS_OVERLAP";
    case APOERR_ALREADY_UNLOCKED: return L"APOERR_ALREADY_UNLOCKED";
    case APOERR_NUM_CONNECTIONS_INVALID: return L"APOERR_NUM_CONNECTIONS_INVALID";
    case APOERR_INVALID_OUTPUT_MAXFRAMECOUNT: return L"APOERR_INVALID_OUTPUT_MAXFRAMECOUNT";
    case APOERR_INVALID_CONNECTION_FORMAT: return L"APOERR_INVALID_CONNECTION_FORMAT";
    case APOERR_APO_LOCKED: return L"APOERR_APO_LOCKED";
    case HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND): return L"ERROR_FILE_NOT_FOUND";
    case HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND): return L"ERROR_PATH_NOT_FOUND";
    case HRESULT_FROM_WIN32(ERROR_TIMEOUT): return L"ERROR_TIMEOUT";
    case HRESULT_FROM_WIN32(ERROR_NOT_FOUND): return L"ERROR_NOT_FOUND";
    default: return L"";
    }
}

} // namespace trace
} // namespace ov
