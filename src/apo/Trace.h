// Journal de diagnostic du module (révision 3) : journal d'événements Windows
// « Application » (source OpticalVolume) et fichier texte trace-<pid>.log, tous deux
// lisibles sans droits administrateur.
//
// Règles :
// - Jamais depuis APOProcess (temps réel). Le temps réel ne fait que positionner des
//   atomiques, consignées plus tard par une méthode non temps réel ou le fil de travail.
// - Jamais depuis DllMain, sauf ShutdownFromDllMain (fermeture du fichier).
// - Aucune exception, aucune allocation sur le tas, tampons bornés (_TRUNCATE), verrou
//   court ; un échec d'écriture est ignoré.
// - Au plus kTraceMaxLines lignes par chargement de la DLL ; une même ligne (mêmes
//   arguments, même résultat) n'est écrite que kTraceMaxRepeats fois.
// - OPTICALVOLUME_TRACE (lue une fois au chargement) : "0" = désactivé ; "2" = fichier
//   seulement (banc de test) ; toute autre valeur ou absente = événements + fichier.
#pragma once

#include <windows.h>

#include "OpticalVolumeShared.h" // kTraceEnv, kTraceEventSource, kTraceMaxLines, kTraceMaxRepeats

namespace ov {
namespace trace {

// DllMain, DLL_PROCESS_ATTACH : lit OPTICALVOLUME_TRACE et note l'heure de chargement.
// Aucune E/S ici (verrou du chargeur).
void InitFromEnvironment(HMODULE module);
// DllMain, DLL_PROCESS_DETACH : dernière ligne dans le fichier puis fermeture. Ne fait
// rien si le processus se termine.
void ShutdownFromDllMain(bool processTerminating);

bool Enabled();

// Une ligne de journal (hors temps réel). Format de type wprintf (%s = chaîne large).
void Line(const wchar_t* format, ...);
// Idem, suivie de " -> 0x........ (NOM)" ; un échec produit un événement d'avertissement.
void LineHr(HRESULT hr, const wchar_t* format, ...);

// Mises en forme (tampons fournis par l'appelant, toujours terminés par un zéro).
void FormatGuid(const GUID& guid, wchar_t* text, size_t chars);
// Nom de l'interface si elle est connue, sinon le GUID.
void DescribeIid(REFIID iid, wchar_t* text, size_t chars);
// Nom du mode de traitement audio (DEFAULT, RAW...) ou GUID.
void DescribeProcessingMode(const GUID& mode, wchar_t* text, size_t chars);
// Nom symbolique d'un HRESULT connu, sinon chaîne vide.
const wchar_t* HrName(HRESULT hr);

} // namespace trace
} // namespace ov
