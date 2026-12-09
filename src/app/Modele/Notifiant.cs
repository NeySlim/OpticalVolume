using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpticalVolume.Modele;

/// <summary>Base des modèles de vue : notification de changement pour x:Bind (Mode=OneWay).</summary>
public abstract partial class Notifiant : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Affecte le champ et notifie si la valeur change. Renvoie vrai si elle a changé.</summary>
    protected bool Definir<T>(ref T champ, T valeur, [CallerMemberName] string? nom = null)
    {
        if (EqualityComparer<T>.Default.Equals(champ, valeur))
        {
            return false;
        }
        champ = valeur;
        Signaler(nom);
        return true;
    }

    protected void Signaler(string? nom)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nom));
    }
}
