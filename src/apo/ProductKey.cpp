#include "ProductKey.h"

#include <cwchar>

#include "OpticalVolumeShared.h"

namespace ov {

namespace {

constexpr size_t kPathChars = 512;

// Chemin relatif de la clé produit et sa racine. false si OPTICALVOLUME_REGKEY est définie
// mais inutilisable (trop longue) : on ne retombe alors pas sur HKLM.
bool ProductKeyLocation(HKEY* root, wchar_t* path, size_t chars)
{
    const DWORD len = GetEnvironmentVariableW(kRegKeyEnv, path, static_cast<DWORD>(chars));
    if (len >= chars) return false;
    if (len > 0)
    {
        *root = HKEY_CURRENT_USER;
        return true;
    }
    *root = HKEY_LOCAL_MACHINE;
    return wcsncpy_s(path, chars, kProductKeyPath, _TRUNCATE) == 0;
}

} // namespace

LONG OpenProductKey(const wchar_t* subKey, REGSAM access, HKEY* key, wchar_t* described, size_t describedChars)
{
    if (described && describedChars > 0) described[0] = L'\0';
    if (!key) return ERROR_INVALID_PARAMETER;
    *key = nullptr;

    HKEY root = nullptr;
    wchar_t base[kPathChars] = {};
    if (!ProductKeyLocation(&root, base, kPathChars)) return ERROR_FILENAME_EXCED_RANGE;

    wchar_t path[kPathChars * 2] = {};
    const int written = (subKey && subKey[0] != L'\0')
                            ? _snwprintf_s(path, _TRUNCATE, L"%s\\%s", base, subKey)
                            : _snwprintf_s(path, _TRUNCATE, L"%s", base);
    if (written < 0) return ERROR_FILENAME_EXCED_RANGE;
    if (described && describedChars > 0)
    {
        _snwprintf_s(described, describedChars, _TRUNCATE, L"%s\\%s",
                     root == HKEY_CURRENT_USER ? L"HKCU" : L"HKLM", path);
    }

    HKEY opened = nullptr;
    const LONG result = RegOpenKeyExW(root, path, 0, access | KEY_WOW64_64KEY, &opened);
    if (result == ERROR_SUCCESS) *key = opened;
    return result;
}

LONG ReadStrictDword(HKEY key, const wchar_t* name, DWORD* value)
{
    if (!key || !value) return ERROR_INVALID_PARAMETER;
    *value = 0;
    DWORD type = REG_NONE;
    DWORD data = 0;
    DWORD size = sizeof(data);
    const LONG result = RegQueryValueExW(key, name, nullptr, &type, reinterpret_cast<BYTE*>(&data), &size);
    // Valeur plus grande que 4 octets : ERROR_MORE_DATA, traitée comme un type incorrect.
    if (result == ERROR_MORE_DATA) return ERROR_INVALID_DATATYPE;
    if (result != ERROR_SUCCESS) return result;
    if (type != REG_DWORD || size != sizeof(DWORD)) return ERROR_INVALID_DATATYPE;
    *value = data;
    return ERROR_SUCCESS;
}

LONG OpenSettingsKey(const wchar_t* endpointGuid, REGSAM access, HKEY* key, wchar_t* described,
                     size_t describedChars)
{
    if (key) *key = nullptr;
    if (!endpointGuid || endpointGuid[0] != L'{' || wcschr(endpointGuid, L'\\')) return ERROR_INVALID_PARAMETER;
    wchar_t sub[96] = {};
    if (_snwprintf_s(sub, _TRUNCATE, L"%s\\%s", kSettingsSubKey, endpointGuid) < 0) return ERROR_FILENAME_EXCED_RANGE;
    return OpenProductKey(sub, access, key, described, describedChars);
}

DWORD ReadCeilingTenths(const wchar_t* endpointGuid)
{
    HKEY key = nullptr;
    if (OpenSettingsKey(endpointGuid, KEY_QUERY_VALUE, &key, nullptr, 0) != ERROR_SUCCESS) return 0;
    DWORD tenths = 0;
    const LONG result = ReadStrictDword(key, kCeilingValue, &tenths);
    RegCloseKey(key);
    return (result == ERROR_SUCCESS && tenths <= kCeilingMaxTenthsDb) ? tenths : 0;
}

} // namespace ov
