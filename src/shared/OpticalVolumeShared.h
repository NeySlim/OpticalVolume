#pragma once
#include <windows.h>
// {447372CA-F60F-4FCD-B086-E9778983C8D0}
inline constexpr GUID CLSID_OpticalVolumeApo =
    { 0x447372ca, 0xf60f, 0x4fcd, { 0xb0, 0x86, 0xe9, 0x77, 0x89, 0x83, 0xc8, 0xd0 } };
namespace ov {
inline constexpr DWORD  kApoFlags              = 0xF;
inline constexpr DWORD  kVersionMajor          = 1;
inline constexpr DWORD  kVersionMinor          = 0;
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
// Journal de diagnostic (révision 3) : "0" = désactivé, "2" = fichier seulement, sinon
// événements (journal Application, source OpticalVolume) + fichier trace-<pid>.log.
inline constexpr wchar_t kTraceEnv[]           = L"OPTICALVOLUME_TRACE";
inline constexpr wchar_t kTraceEventSource[]   = L"OpticalVolume";
inline constexpr unsigned kTraceMaxLines       = 400;  // lignes au plus par chargement de la DLL
inline constexpr unsigned kTraceMaxRepeats     = 3;    // une ligne identique au plus 3 fois
float ComputeTargetGain(bool muted, float scalar, float masterDb, float maxDb); // définie dans VolumeShared.cpp
}
