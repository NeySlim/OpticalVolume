using System;
using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace OpticalVolume.Modele;

/// <summary>Accès aux chaînes de Strings/fr-FR/Resources.resw depuis le code (§ 4.10).</summary>
public static class Textes
{
    private static ResourceLoader? chargeur;

    /// <summary>Culture des nombres affichés (« −23,5 »).</summary>
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("fr-FR");

    private static ResourceLoader Chargeur
    {
        get
        {
            if (chargeur == null)
            {
                // Hors package, le PRI s'appelle comme l'exe (OpticalVolume.pri) : le constructeur
                // par défaut cherche resources.pri puis <exe>.pri.
                chargeur = new ResourceLoader();
            }
            return chargeur;
        }
    }

    /// <summary>Texte d'une clé de code (sans point). Renvoie la clé entre crochets si elle manque.</summary>
    public static string Get(string cle)
    {
        string valeur;
        try
        {
            valeur = Chargeur.GetString(cle);
        }
        catch (Exception)
        {
            valeur = string.Empty;
        }
        return string.IsNullOrEmpty(valeur) ? "[" + cle + "]" : valeur;
    }

    public static string Format(string cle, params object[] arguments)
    {
        return string.Format(Culture, Get(cle), arguments);
    }

    /// <summary>
    /// Chemin qui ne se coupe pas en fin de ligne : un WORD JOINER (U+2060) suit chaque « : » et
    /// « \ », sinon « C:\ProgramData » se coupe après « C: ».
    /// </summary>
    public static string CheminInsecable(string chemin)
    {
        string joint = ((char)0x2060).ToString();
        return chemin.Replace(":", ":" + joint).Replace("\\", joint + "\\" + joint);
    }

    /// <summary>Valeur en dB avec une décimale et le vrai signe moins : « −23,5 », « 0,0 ».</summary>
    public static string Decibels(double db)
    {
        double arrondi = Math.Round(db, 1, MidpointRounding.AwayFromZero);
        string absolu = Math.Abs(arrondi).ToString("N1", Culture);
        return arrondi < 0 ? "\u2212" + absolu : absolu;
    }
}
