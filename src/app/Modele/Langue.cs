using System;

namespace OpticalVolume.Modele;

// Choix de la langue de l'interface : logique pure, sans WinUI, compilée aussi par tests/Logique.

/// <summary>Langue de l'interface : français si Windows est en français (toute variante), anglais sinon.</summary>
public static class Langue
{
    public const string Francais = "fr-FR";
    public const string Anglais = "en-US";

    /// <summary>
    /// Langue retenue : celle de --lang si elle est donnée (« fr » ou « en »), sinon le français
    /// pour une langue d'affichage française (fr, fr-FR, fr-CA, fr-BE…), l'anglais pour toute autre.
    /// </summary>
    /// <param name="option">Valeur de --lang, ou null.</param>
    /// <param name="langueWindows">Langue d'affichage de Windows (nom de culture BCP-47).</param>
    public static string Choisir(string? option, string? langueWindows)
    {
        if (option != null)
        {
            return option == "fr" ? Francais : Anglais;
        }
        string nom = langueWindows ?? string.Empty;
        bool francais = nom.Equals("fr", StringComparison.OrdinalIgnoreCase)
                        || nom.StartsWith("fr-", StringComparison.OrdinalIgnoreCase);
        return francais ? Francais : Anglais;
    }
}
