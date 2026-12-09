using System;
using System.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using OpticalVolume.Modele;

namespace OpticalVolume.Vues;

/// <summary>Carte d'une sortie (§ 4.4) : en-tête, interrupteur, ligne « Niveau maximal » (§ 11.1).</summary>
public sealed partial class VueCarte : UserControl
{
    /// <summary>Largeur de carte sous laquelle l'interrupteur passe sous le texte (fenêtre de 640 epx moins les marges).</summary>
    private const double LargeurEtroite = 560;

    public static readonly DependencyProperty CarteProperty = DependencyProperty.Register(
        nameof(Carte), typeof(CarteSortie), typeof(VueCarte), new PropertyMetadata(null, CarteChangee));

    public static readonly DependencyProperty EnLigneProperty = DependencyProperty.Register(
        nameof(EnLigne), typeof(bool), typeof(VueCarte), new PropertyMetadata(false, EnLigneChange));

    private CarteSortie? abonnee;
    private bool glissement;
    private DispatcherQueueTimer? minuterieClavier;

    public VueCarte()
    {
        InitializeComponent();
        SizeChanged += (s, e) => MettreAJourLargeur(e.NewSize.Width);
        // Le Slider marque ces événements comme traités : on les écoute quand même.
        CurseurPlafond.AddHandler(PointerPressedEvent, new PointerEventHandler(Curseur_PointerPressed), true);
        CurseurPlafond.AddHandler(PointerReleasedEvent, new PointerEventHandler(Curseur_PointerReleased), true);
        CurseurPlafond.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Curseur_PointerReleased), true);
        Unloaded += (s, e) => Abonner(null);
        Loaded += (s, e) => Abonner(Carte);
    }

    public CarteSortie? Carte
    {
        get => (CarteSortie?)GetValue(CarteProperty);
        set => SetValue(CarteProperty, value);
    }

    /// <summary>Présentation en ligne (dans « Autres sorties ») plutôt qu'en carte.</summary>
    public bool EnLigne
    {
        get => (bool)GetValue(EnLigneProperty);
        set => SetValue(EnLigneProperty, value);
    }

    private static void CarteChangee(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var vue = (VueCarte)d;
        vue.Abonner(e.NewValue as CarteSortie);
    }

    private static void EnLigneChange(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var vue = (VueCarte)d;
        VisualStateManager.GoToState(vue, (bool)e.NewValue ? "EnLigneEtat" : "EnCarte", false);
    }

    private void Abonner(CarteSortie? carte)
    {
        if (abonnee != null)
        {
            abonnee.PropertyChanged -= Carte_PropertyChanged;
        }
        abonnee = carte;
        if (carte != null)
        {
            carte.PropertyChanged += Carte_PropertyChanged;
        }
        MettreAJourEtats();
    }

    private void Carte_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MettreAJourEtats();
    }

    private void MettreAJourEtats()
    {
        CarteSortie? carte = Carte;
        if (carte == null)
        {
            return;
        }
        VisualStateManager.GoToState(this, carte.Severite.ToString(), false);
        VisualStateManager.GoToState(this, carte.PlafondVisible && !EnLigne ? "AvecPlafond" : "SansPlafond", false);
        VisualStateManager.GoToState(this, carte.PeutBasculer ? "Disponible" : "Indisponible", false);
        VisualStateManager.GoToState(this, EnLigne ? "EnLigneEtat" : "EnCarte", false);
        // L'interrupteur suit toujours le modèle (un retour en arrière après annulation, par exemple).
        if (Interrupteur.IsOn != carte.EstActivee)
        {
            Interrupteur.IsOn = carte.EstActivee;
        }
    }

    private void MettreAJourLargeur(double largeur)
    {
        VisualStateManager.GoToState(this, largeur < LargeurEtroite ? "Etroite" : "Large", false);
    }

    /// <summary>
    /// IsOn est lié en sens unique : si la nouvelle position égale l'état du modèle, le changement
    /// vient du programme et on l'ignore ; sinon c'est l'utilisateur, et on ouvre le dialogue (§ 4.4).
    /// </summary>
    private async void Interrupteur_Toggled(object sender, RoutedEventArgs e)
    {
        CarteSortie? carte = Carte;
        if (carte == null || Interrupteur.IsOn == carte.EstActivee)
        {
            return;
        }
        bool demande = Interrupteur.IsOn;
        await carte.Vue.BasculerCarteAsync(carte, demande);
        // Annulation ou échec : l'interrupteur revient à l'état réel.
        if (Interrupteur.IsOn != carte.EstActivee)
        {
            Interrupteur.IsOn = carte.EstActivee;
        }
    }

    private void Lien_Click(object sender, RoutedEventArgs e)
    {
        CarteSortie? carte = Carte;
        carte?.Vue.OuvrirProprietes(carte);
    }

    // ---- Niveau maximal : écrit au relâchement, ou 400 ms après la dernière touche (§ 11.1) ----

    private void CurseurPlafond_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        CarteSortie? carte = Carte;
        if (carte == null)
        {
            return;
        }
        carte.PlafondAffiche = -e.NewValue;
        if (glissement)
        {
            return;
        }
        if (Math.Abs(-e.NewValue - carte.Donnees.PlafondDb) < 0.01)
        {
            // Retour à la valeur enregistrée (ou mise à jour par le programme) : rien à écrire.
            minuterieClavier?.Stop();
            carte.EditionPlafond = false;
            return;
        }
        carte.EditionPlafond = true;
        if (minuterieClavier == null)
        {
            minuterieClavier = DispatcherQueue.CreateTimer();
            minuterieClavier.Interval = TimeSpan.FromMilliseconds(400);
            minuterieClavier.IsRepeating = false;
            minuterieClavier.Tick += (t, a) => EcrirePlafond();
        }
        minuterieClavier.Stop();
        minuterieClavier.Start();
    }

    private void Curseur_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        glissement = true;
        minuterieClavier?.Stop();
        if (Carte != null)
        {
            Carte.EditionPlafond = true;
        }
    }

    private void Curseur_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!glissement)
        {
            return;
        }
        glissement = false;
        EcrirePlafond();
    }

    private async void EcrirePlafond()
    {
        minuterieClavier?.Stop();
        CarteSortie? carte = Carte;
        if (carte == null)
        {
            return;
        }
        double plafond = -CurseurPlafond.Value;
        // La relecture qui suit l'écriture (ou son échec) redonne la valeur enregistrée.
        carte.EditionPlafond = false;
        if (Math.Abs(plafond - carte.Donnees.PlafondDb) < 0.01)
        {
            return;
        }
        await carte.Vue.EcrirePlafondAsync(carte, plafond);
    }
}
