using OpticalVolume.Services;

namespace OpticalVolume.Modele;

/// <summary>
/// Écriture du plafond par l'appli, sans élévation (§ 11.1). Fichier à part pour que
/// tests\Logique l'exerce sur une clé de l'arbre simulé qui porte l'ACL posée par le moteur.
/// </summary>
internal static class EcriturePlafond
{
    /// <summary>Ouvre Settings\{guid} existante (jamais créée par l'appli) avec KEY_SET_VALUE seul,
    /// puis écrit le DWORD. Rend le code Win32.</summary>
    public static int Ecrire(OvChemins chemins, string guid, uint dixiemes)
    {
        nint racine = chemins.Simulated ? Natif.HKEY_CURRENT_USER : Natif.HKEY_LOCAL_MACHINE;
        string chemin = chemins.Simulated ? OvChemins.SimPath(OvChemins.SettingsPath(guid)) : OvChemins.SettingsPath(guid);
        int erreur = Natif.RegOpenKeyEx(racine, chemin, 0, Natif.KEY_SET_VALUE | Natif.KEY_WOW64_64KEY, out nint cle);
        if (erreur != Natif.ERROR_SUCCESS)
        {
            return erreur;
        }
        try
        {
            return Natif.RegSetValueEx(cle, RegistryNames.CeilingValue, 0, Natif.REG_DWORD, dixiemes, sizeof(uint));
        }
        finally
        {
            Natif.RegCloseKey(cle);
        }
    }
}
