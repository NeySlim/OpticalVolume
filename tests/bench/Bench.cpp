// OvTestBench.exe : banc de test de OpticalVolumeApo.dll sans installation (section 13.1).
// Usage : OvTestBench.exe [chemin\OpticalVolumeApo.dll] [/only Txx]
// Aucun droit requis. Seule écriture dans le registre : la clé produit simulée du banc,
// HKCU\Software\OpticalVolumeSimulation\Banc-<pid>\... (OPTICALVOLUME_REGKEY), supprimée à
// la fin. Code de sortie = nombre d'échecs.
#include "Fakes.h"

#include <cctype>
#include <cstdio>
#include <cwchar>

namespace bench {

BenchDll g_dll;

bool EnsureDllLoaded(std::string& error)
{
    if (g_dll.module && g_dll.factory) return true;
    if (!g_dll.module) {
        // Chemin complet : les dépendances éventuelles sont cherchées à côté de la DLL.
        g_dll.module = LoadLibraryExW(g_dll.path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!g_dll.module) {
            char buf[64];
            snprintf(buf, sizeof(buf), " (erreur Windows %lu)", GetLastError());
            error = "LoadLibrary " + Narrow(g_dll.path) + buf;
            return false;
        }
        g_dll.getClassObject = reinterpret_cast<PfnDllGetClassObject>(GetProcAddress(g_dll.module, "DllGetClassObject"));
        g_dll.canUnloadNow = reinterpret_cast<PfnDllCanUnloadNow>(GetProcAddress(g_dll.module, "DllCanUnloadNow"));
        if (!g_dll.getClassObject || !g_dll.canUnloadNow) {
            error = "exports DllGetClassObject ou DllCanUnloadNow absents";
            return false;
        }
    }
    HRESULT hr = g_dll.getClassObject(CLSID_OpticalVolumeApo, __uuidof(IClassFactory),
                                      reinterpret_cast<void**>(g_dll.factory.ReleaseAndGetAddressOf()));
    if (FAILED(hr) || !g_dll.factory) {
        error = "DllGetClassObject(CLSID_OpticalVolumeApo) : " + HrText(hr);
        return false;
    }
    return true;
}

} // namespace bench

namespace {

using namespace bench;

// Exécute un test ; une exception SEH qui s'en échappe devient un échec.
DWORD RunGuarded(const TestEntry* entry, TestContext* ctx)
{
    __try {
        entry->run(*ctx);
    } __except (EXCEPTION_EXECUTE_HANDLER) {
        return GetExceptionCode();
    }
    return 0;
}

std::wstring ExeDirectory()
{
    wchar_t buf[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, buf, MAX_PATH);
    std::wstring s(buf, n);
    size_t slash = s.find_last_of(L"\\/");
    return slash == std::wstring::npos ? std::wstring(L".") : s.substr(0, slash);
}

std::wstring FullPath(const std::wstring& p)
{
    wchar_t buf[MAX_PATH * 2];
    DWORD n = GetFullPathNameW(p.c_str(), static_cast<DWORD>(sizeof(buf) / sizeof(buf[0])), buf, nullptr);
    return (n > 0 && n < sizeof(buf) / sizeof(buf[0])) ? std::wstring(buf, n) : p;
}

// Dossier temporaire propre au banc : reçoit les fichiers d'état de la DLL.
std::wstring MakeStatusDir()
{
    wchar_t tmp[MAX_PATH];
    DWORD n = GetTempPathW(MAX_PATH, tmp);
    std::wstring base = (n > 0 && n < MAX_PATH) ? std::wstring(tmp, n) : std::wstring(L".\\");
    wchar_t name[64];
    swprintf_s(name, L"OvTestBench-%lu-%llu", GetCurrentProcessId(), static_cast<unsigned long long>(GetTickCount64()));
    std::wstring dir = base + name;
    CreateDirectoryW(dir.c_str(), nullptr);
    return dir;
}

void RemoveStatusDir(const std::wstring& dir)
{
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW((dir + L"\\*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) DeleteFileW((dir + L"\\" + fd.cFileName).c_str());
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    RemoveDirectoryW(dir.c_str());
}

constexpr wchar_t kSimulationRoot[] = L"Software\\OpticalVolumeSimulation";

// Supprime l'arbre du banc, puis la racine de simulation si elle est vide (une simulation
// en cours peut l'occuper : RegDeleteKeyW échoue alors sans rien toucher).
void RemoveBenchRegistry(const std::wstring& root)
{
    if (root.empty()) return;
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, root.c_str(), 0, KEY_ALL_ACCESS, &key) == ERROR_SUCCESS) {
        RegDeleteTreeW(key, nullptr);
        RegCloseKey(key);
        RegDeleteKeyW(HKEY_CURRENT_USER, root.c_str());
    }
    RegDeleteKeyW(HKEY_CURRENT_USER, kSimulationRoot);
}

void PrintUsage()
{
    printf("Usage : OvTestBench.exe [chemin\\OpticalVolumeApo.dll] [/only Txx]\n");
    printf("  Par défaut, la DLL est cherchée dans le dossier du banc.\n");
    printf("  Code de sortie : nombre de tests en échec (0 = tout bon).\n");
}

} // namespace

int wmain(int argc, wchar_t** argv)
{
    SetConsoleOutputCP(CP_UTF8);
    setvbuf(stdout, nullptr, _IOFBF, 4096);

    std::wstring dllPath;
    std::string only;
    for (int i = 1; i < argc; ++i) {
        std::wstring a = argv[i];
        if (_wcsicmp(a.c_str(), L"/only") == 0 || _wcsicmp(a.c_str(), L"-only") == 0) {
            if (i + 1 >= argc) {
                PrintUsage();
                return 100;
            }
            only = Narrow(argv[++i]);
            for (auto& c : only) c = static_cast<char>(toupper(static_cast<unsigned char>(c)));
        } else if (a == L"/?" || a == L"-h" || a == L"--help") {
            PrintUsage();
            return 0;
        } else if (dllPath.empty()) {
            dllPath = a;
        } else {
            PrintUsage();
            return 100;
        }
    }
    if (dllPath.empty()) dllPath = ExeDirectory() + L"\\OpticalVolumeApo.dll";
    g_dll.path = FullPath(dllPath);

    // Variables lues par la DLL à son chargement : à fixer avant LoadLibrary.
    g_dll.statusDir = MakeStatusDir();
    SetEnvironmentVariableW(ov::kFastTimersEnv, L"1");
    SetEnvironmentVariableW(ov::kStatusDirEnv, g_dll.statusDir.c_str());
    // Journal de diagnostic désactivé pour la DLL testée : il ne doit fausser aucune durée.
    // T34 charge des copies de la DLL avec le journal actif.
    SetEnvironmentVariableW(ov::kTraceEnv, L"0");
    // Clé produit simulée, propre à ce processus : TraceLevel (T36) et plafonds (T38). La
    // DLL ne lit donc jamais HKLM pendant le banc.
    g_dll.regRoot = std::wstring(kSimulationRoot) + L"\\Banc-" + std::to_wstring(GetCurrentProcessId());
    g_dll.regKey = g_dll.regRoot + L"\\HKLM\\SOFTWARE\\OpticalVolume";
    RemoveBenchRegistry(g_dll.regRoot);
    SetEnvironmentVariableW(ov::kRegKeyEnv, g_dll.regKey.c_str());

    HRESULT hrCom = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hrCom)) {
        printf("CoInitializeEx : %s\n", HrText(hrCom).c_str());
        return 100;
    }

    printf("OvTestBench : %s\n", Narrow(g_dll.path).c_str());
    printf("Dossier d'état : %s\n", Narrow(g_dll.statusDir).c_str());
    fflush(stdout);

    size_t count = 0;
    const TestEntry* tests = GetTests(&count);
    int run = 0, failures = 0;
    for (size_t i = 0; i < count; ++i) {
        const TestEntry& entry = tests[i];
        if (!only.empty() && only != entry.id) continue;
        ++run;
        TestContext ctx;
        DWORD code = RunGuarded(&entry, &ctx);
        if (code) ctx.Fail("exception 0x%08X non rattrapée pendant le test", static_cast<unsigned>(code));
        if (ctx.Failed()) {
            ++failures;
            if (ctx.FailureCount() > 1)
                printf("ECHEC %s %s : %s (+%d autre(s))\n", entry.id, entry.name, ctx.FirstFailure().c_str(),
                       ctx.FailureCount() - 1);
            else
                printf("ECHEC %s %s : %s\n", entry.id, entry.name, ctx.FirstFailure().c_str());
        } else {
            printf("OK   %s %s\n", entry.id, entry.name);
        }
        for (const std::string& info : ctx.Infos()) printf("     %s\n", info.c_str());
        fflush(stdout);
    }
    if (run == 0) {
        printf("Aucun test ne correspond à \"%s\".\n", only.c_str());
        RemoveStatusDir(g_dll.statusDir);
        RemoveBenchRegistry(g_dll.regRoot);
        CoUninitialize();
        return 100;
    }
    printf("Résultat : %d test(s), %d réussi(s), %d échec(s)\n", run, run - failures, failures);
    fflush(stdout);

    g_dll.factory.Reset();
    // La DLL n'est pas déchargée ici (T25 s'en charge) : des fils de travail peuvent
    // encore être en train de s'arrêter.
    RemoveBenchRegistry(g_dll.regRoot);
    if (failures == 0) RemoveStatusDir(g_dll.statusDir);
    else printf("Fichiers d'état conservés dans %s\n", Narrow(g_dll.statusDir).c_str());
    fflush(stdout);
    CoUninitialize();
    return failures;
}
