using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace OpticalVolume.Modele;

/// <summary>Une InfoBar globale (§ 4.6).</summary>
public sealed partial class ModeleInfoBar : Notifiant
{
    private readonly Func<Task>? action;
    private readonly Action<ModeleInfoBar> fermeture;

    public ModeleInfoBar(string cle, InfoBarSeverity gravite, string titre, string message,
                         string? texteBouton, Func<Task>? action, bool refermable, Action<ModeleInfoBar> fermeture)
    {
        Cle = cle;
        Gravite = gravite;
        Titre = titre;
        Message = message;
        TexteBouton = texteBouton ?? string.Empty;
        this.action = action;
        Refermable = refermable;
        this.fermeture = fermeture;
    }

    /// <summary>Clé resw (IbAttente, IbErreur…) : sert à remplacer une InfoBar du même type.</summary>
    public string Cle { get; }
    public InfoBarSeverity Gravite { get; }
    public string Titre { get; }
    public string Message { get; }
    public string TexteBouton { get; }
    public bool BoutonVisible => action != null && TexteBouton.Length > 0;
    public bool Refermable { get; }
    /// <summary>InfoBar passagère (résultat d'une action) plutôt que reflet de l'état.</summary>
    public bool Passagere { get; init; }

    /// <summary>Bouton d'action de l'InfoBar.</summary>
    public async void Agir()
    {
        if (action != null)
        {
            await action();
        }
    }

    /// <summary>Croix de fermeture.</summary>
    public void Fermer()
    {
        fermeture(this);
    }
}
