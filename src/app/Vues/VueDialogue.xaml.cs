using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpticalVolume.Modele;

namespace OpticalVolume.Vues;

/// <summary>Contenu d'un dialogue : titre, paragraphes, deux ou trois boutons.</summary>
public sealed partial class VueDialogue : UserControl
{
    public VueDialogue()
    {
        InitializeComponent();
    }

    /// <summary>Bouton choisi par l'utilisateur.</summary>
    public event EventHandler<ChoixDialogue>? Choisi;

    public void Afficher(DefinitionDialogue definition)
    {
        Titre.Text = definition.Titre;
        Paragraphes.Children.Clear();
        foreach (string paragraphe in definition.Paragraphes)
        {
            Paragraphes.Children.Add(new TextBlock
            {
                Text = paragraphe,
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            });
        }

        TextePrincipal.Text = definition.TextePrincipal;
        AutomationProperties.SetName(BoutonPrincipal, definition.TextePrincipal);
        TexteFermer.Text = definition.TexteFermer;
        AutomationProperties.SetName(BoutonFermer, definition.TexteFermer);

        bool secondaire = definition.TexteSecondaire != null;
        BoutonSecondaire.Visibility = secondaire ? Visibility.Visible : Visibility.Collapsed;
        if (secondaire)
        {
            TexteSecondaire.Text = definition.TexteSecondaire;
            AutomationProperties.SetName(BoutonSecondaire, definition.TexteSecondaire);
            Grid.SetColumn(BoutonFermer, 2);
            Commandes.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            // Deux boutons : comme le ContentDialog, chacun prend la moitié.
            Grid.SetColumn(BoutonFermer, 1);
            Commandes.ColumnDefinitions[2].Width = new GridLength(0);
        }
    }

    /// <summary>Le bouton principal est le bouton par défaut : il reçoit le focus à l'ouverture.</summary>
    public void DonnerFocus()
    {
        BoutonPrincipal.Focus(FocusState.Programmatic);
    }

    private void BoutonPrincipal_Click(object sender, RoutedEventArgs e) => Choisi?.Invoke(this, ChoixDialogue.Principal);
    private void BoutonSecondaire_Click(object sender, RoutedEventArgs e) => Choisi?.Invoke(this, ChoixDialogue.Secondaire);
    private void BoutonFermer_Click(object sender, RoutedEventArgs e) => Choisi?.Invoke(this, ChoixDialogue.Annuler);
}
