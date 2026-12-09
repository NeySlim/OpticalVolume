// Lecture de la clé produit (DESIGN-V2 § 5.1 et § 11.1) : TraceLevel et
// Settings\{guid}\CeilingTenthsDb. Lecture seule, jamais depuis DllMain ni APOProcess.
//
// La clé produit est HKLM\SOFTWARE\OpticalVolume (vue 64 bits), ou HKCU\<valeur> si la
// variable OPTICALVOLUME_REGKEY est définie (banc et simulation).
#pragma once

#include <windows.h>

namespace ov {

// Ouvre <clé produit>[\subKey] avec les droits demandés (KEY_WOW64_64KEY ajouté).
// subKey peut être nul. Renvoie le code Win32 ; *key ne reçoit une poignée qu'en cas de
// succès. described (facultatif) reçoit le chemin complet, pour le journal.
LONG OpenProductKey(const wchar_t* subKey, REGSAM access, HKEY* key, wchar_t* described, size_t describedChars);

// Lecture stricte d'une valeur REG_DWORD : type REG_DWORD et taille de 4 octets exigés.
// ERROR_SUCCESS, ERROR_FILE_NOT_FOUND (absente), ERROR_INVALID_DATATYPE (type ou taille
// incorrects) ou le code de RegQueryValueExW.
LONG ReadStrictDword(HKEY key, const wchar_t* name, DWORD* value);

// Ouvre <clé produit>\Settings\{guid} (guid entre accolades) avec les droits demandés.
LONG OpenSettingsKey(const wchar_t* endpointGuid, REGSAM access, HKEY* key, wchar_t* described,
                     size_t describedChars);

// Plafond de la sortie (Settings\{guid}\CeilingTenthsDb) en dixièmes de dB, validé comme le
// fait le fil de travail : REG_DWORD de 0 à kCeilingMaxTenthsDb, toute erreur = 0.
DWORD ReadCeilingTenths(const wchar_t* endpointGuid);

} // namespace ov
