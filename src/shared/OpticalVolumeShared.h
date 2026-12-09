#pragma once
#include <windows.h>

// Version unique (DESIGN-V2 § 6.7) : chaîne écrite dans le fichier d'état (moduleVersion).
// Valeur par défaut pour une compilation à la main ; build.ps1 la remplace par celle de
// version.txt avec /DOV_VERSION_STRING=\"x.y.z\" (même valeur pour la DLL et le banc).
#ifndef OV_VERSION_STRING
#define OV_VERSION_STRING "2.0.0"
#endif

// {447372CA-F60F-4FCD-B086-E9778983C8D0}
inline constexpr GUID CLSID_OpticalVolumeApo =
    { 0x447372ca, 0xf60f, 0x4fcd, { 0xb0, 0x86, 0xe9, 0x77, 0x89, 0x83, 0xc8, 0xd0 } };
namespace ov {
inline constexpr DWORD  kApoFlags              = 0xF;
inline constexpr DWORD  kVersionMajor          = 1;    // version de l'interface APO (GetRegistrationProperties)
inline constexpr DWORD  kVersionMinor          = 0;
inline constexpr char   kVersionString[]       = OV_VERSION_STRING;
inline constexpr wchar_t kFriendlyName[]       = L"OpticalVolume";
inline constexpr float  kRampMs                = 30.0f;
inline constexpr float  kSilenceDb             = -120.0f;
inline constexpr float  kScalarZero            = 0.005f;
inline constexpr float  kFallbackGainDb        = -30.0f;
inline constexpr DWORD  kInitialWaitMs         = 250;
inline constexpr DWORD  kCallbackFallbackMs    = 2000;
inline constexpr DWORD  kFallbackGainDelayMs   = 3000;
inline constexpr DWORD  kWorkerStopTimeoutMs   = 2000;
inline constexpr DWORD  kStatusMinIntervalMs   = 1000;
inline constexpr DWORD  kCacheMaxAgeMs         = 2000; // âge maximal d'une entrée du cache de gain
inline constexpr wchar_t kStatusDirEnv[]       = L"OPTICALVOLUME_STATUS_DIR";
inline constexpr wchar_t kFastTimersEnv[]      = L"OPTICALVOLUME_FAST_TIMERS"; // "1" : délais divisés par 10
inline constexpr wchar_t kStatusSubDir[]       = L"OpticalVolume\\Etat";       // sous %ProgramData%
// Journal de diagnostic : "0" = désactivé, "2" = fichier seulement, toute autre valeur =
// événements (journal Application, source OpticalVolume) + fichier trace-<pid>.log.
// Si la variable est absente, la valeur TraceLevel de la clé produit décide (DESIGN-V2 § 5.1).
inline constexpr wchar_t kTraceEnv[]           = L"OPTICALVOLUME_TRACE";
inline constexpr wchar_t kTraceEventSource[]   = L"OpticalVolume";
inline constexpr unsigned kTraceMaxLines       = 400;  // lignes au plus par chargement de la DLL
inline constexpr unsigned kTraceMaxRepeats     = 3;    // une ligne identique au plus 3 fois

// Clé produit (DESIGN-V2 § 5.1 et § 11.1). Par défaut HKLM\SOFTWARE\OpticalVolume (vue 64 bits).
// Si OPTICALVOLUME_REGKEY est définie (banc, simulation), la clé produit devient
// HKEY_CURRENT_USER\<valeur> ; aucun effet en production (audiodg n'a pas cette variable).
inline constexpr wchar_t kRegKeyEnv[]          = L"OPTICALVOLUME_REGKEY";
inline constexpr wchar_t kProductKeyPath[]     = L"SOFTWARE\\OpticalVolume";
// TraceLevel (REG_DWORD) : 1 = complet, 2 = fichier seul, absent ou autre = désactivé.
inline constexpr wchar_t kTraceLevelValue[]    = L"TraceLevel";
inline constexpr DWORD  kTraceLevelFull        = 1;
inline constexpr DWORD  kTraceLevelFileOnly    = 2;
// Plafond par sortie : <clé produit>\Settings\{guid}, valeur CeilingTenthsDb (REG_DWORD,
// dixièmes de dB d'atténuation, 0 à 400 ; absente, d'un autre type ou hors bornes = 0).
inline constexpr wchar_t kSettingsSubKey[]     = L"Settings";
inline constexpr wchar_t kCeilingValue[]       = L"CeilingTenthsDb";
inline constexpr DWORD  kCeilingMaxTenthsDb    = 400;
// Clé Settings\{guid} absente ou illisible : nouvel essai d'ouverture par le fil de travail
// à cet intervalle (divisé par 10 avec OPTICALVOLUME_FAST_TIMERS=1).
inline constexpr DWORD  kCeilingRetryMs        = 10000;

float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb); // définie dans VolumeShared.cpp
}
