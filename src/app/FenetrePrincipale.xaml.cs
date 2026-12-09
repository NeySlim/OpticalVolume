using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using OpticalVolume.Modele;
using OpticalVolume.Services;
using OpticalVolume.Vues;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace OpticalVolume;

/// <summary>Fenêtre unique de l'appli (§ 4.2, § 4.3).</summary>
public sealed partial class FenetrePrincipale : Window, IInterfaceUtilisateur
{
    /// <summary>Largeur de fenêtre (epx) sous laquelle la mise en page passe en disposition étroite.</summary>
    private const double LargeurEtroite = 640;

    private readonly Options options;
    private bool dialogueOuvert;

    public FenetrePrincipale(VuePrincipale vue, Options options)
    {
        Vue = vue;
        this.options = options;
        InitializeComponent();
        vue.Attacher(this);

        // Barre de titre intégrée au contenu (S17, S18).
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(BarreTitre);
        AppWindow.Title = Textes.Get("BarreTitre/Title") is { } titre && !titre.StartsWith('[') ? titre : "OpticalVolume";
        Fenetre.DefinirIcone(this);

        if (options.Theme != null)
        {
            ElementTheme theme = options.Theme == "dark" ? ElementTheme.Dark : ElementTheme.Light;
            Racine.RequestedTheme = theme;
            AppWindow.TitleBar.PreferredTheme = theme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        }
        if (options.Capture)
        {
            // Mica n'apparaît pas dans RenderTargetBitmap : fond plein (§ 8.2).
            FondCapture.Visibility = Visibility.Visible;
        }

        // Logos par chemin de fichier : hors package, ms-appx:/// ne les trouve pas (essai du lot 4).
        string logo = Path.Combine(AppContext.BaseDirectory, "Assets", "Logo-64.png");
        if (File.Exists(logo))
        {
            LogoAPropos.Source = new BitmapImage(new Uri(logo));
        }
        string logoBarre = Path.Combine(AppContext.BaseDirectory, "Assets", "Logo-32.png");
        if (File.Exists(logoBarre))
        {
            BarreTitre.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri(logoBarre)) };
        }

        Fenetre.Dimensionner(this, options.Largeur, options.Hauteur, options.Capture);
        Fenetre.DefinirMinimum(this);

        // F5 actualise (§ 4.9).
        var actualiser = new KeyboardAccelerator { Key = VirtualKey.F5 };
        actualiser.Invoked += (s, e) =>
        {
            e.Handled = true;
            Vue.DemanderRelecture();
        };
        Racine.KeyboardAccelerators.Add(actualiser);

        Racine.SizeChanged += (s, e) => AppliquerLargeur(e.NewSize.Width);
        Racine.Loaded += Racine_Loaded;
        Activated += (s, e) =>
        {
            // Relecture complète au retour au premier plan (§ 3.4).
            if (e.WindowActivationState != WindowActivationState.Deactivated && Vue.Charge && !options.Capture && !dialogueOuvert)
            {
                Vue.DemanderRelecture();
            }
        };
    }

    public VuePrincipale Vue { get; }

    /// <summary>Code de sortie du processus en mode --capture (0 si le PNG est écrit).</summary>
    public static int CodeCapture { get; private set; } = 1;

    private async void Racine_Loaded(object sender, RoutedEventArgs e)
    {
        await Vue.ChargerAsync();
        AppliquerLargeur(Racine.ActualWidth);

        if (options.Deplier == "diagnostic")
        {
            Diagnostic.IsExpanded = true;
        }
        else if (options.Deplier == "autres")
        {
            AutresSorties.IsExpanded = true;
        }

        if (options.Dialogue != null)
        {
            DefinitionDialogue? definition = DialoguePourCapture(options.Dialogue);
            if (definition != null)
            {
                if (options.Capture)
                {
                    DialogueEnLigne.Afficher(definition);
                    CoucheDialogue.Visibility = Visibility.Visible;
                }
                else
                {
                    await MontrerDialogueAsync(definition);
                }
            }
        }

        if (options.Capture)
        {
            await CapturerAsync();
        }
        else if (options.Desinstaller)
        {
            // Ancien raccourci v1 (/uninstall) : dialogue Désinstaller directement (§ 4.8).
            await Vue.DesinstallerAsync();
        }
    }

    /// <summary>Dialogue à rendre pour --dialog, sur la première carte qui s'y prête.</summary>
    private DefinitionDialogue? DialoguePourCapture(string nom)
    {
        switch (nom)
        {
            case "activer":
            {
                CarteSortie? cible = null;
                foreach (CarteSortie carte in Vue.Sorties)
                {
                    if (!carte.EstActivee && carte.PeutBasculer && (cible == null || carte.Donnees.Etat == EtatSortie.EmplacementOccupe))
                    {
                        cible = carte;
                    }
                }
                if (cible == null)
                {
                    return null;
                }
                string? occupant = cible.Donnees.Etat == EtatSortie.EmplacementOccupe ? cible.Donnees.Occupant : null;
                return Dialogues.Activer(cible.Nom, occupant, cible.NomsAutresMembres);
            }
            case "desactiver":
                foreach (CarteSortie carte in Vue.Sorties)
                {
                    if (carte.EstActivee && carte.PeutBasculer)
                    {
                        return Dialogues.Desactiver(carte.Nom);
                    }
                }
                return null;
            case "redemarrer":
                return Dialogues.Redemarrer();
            case "desinstaller":
                return Dialogues.Desinstaller();
            default:
                return null;
        }
    }

    private async Task CapturerAsync()
    {
        // Délai maximal de 10 s (§ 8.2).
        var delai = Task.Delay(TimeSpan.FromSeconds(10));
        var travail = CapturerSansDelaiAsync();
        if (await Task.WhenAny(travail, delai) == travail)
        {
            CodeCapture = await travail ? 0 : 1;
        }
        Application.Current.Exit();
    }

    private async Task<bool> CapturerSansDelaiAsync()
    {
        try
        {
            // Mise en page et premier rendu des ItemsRepeater (deux rendus), puis fin des animations
            // d'état (interrupteurs qui passent à Activé, Expander déplié), environ 300 ms.
            await Capture.AttendreRendusAsync(2);
            await Task.Delay(600);
            Expander? deplie = options.Deplier switch
            {
                "diagnostic" => Diagnostic,
                "autres" => AutresSorties,
                _ => null,
            };
            if (deplie != null && !options.PageEntiere)
            {
                // L'Expander déplié est amené en haut de la zone visible, sinon la capture ne le montre pas.
                double haut = deplie.TransformToVisual(Contenu).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                Defilement.ChangeView(null, Math.Max(0, haut - 24), null, true);
            }
            await Capture.AttendreRendusAsync(2);
            UIElement cible = Racine;
            if (options.PageEntiere)
            {
                // Toute la page, au-delà de la zone visible : le contenu du ScrollViewer, sur fond plein.
                Contenu.Background = FondCapture.Background;
                cible = Contenu;
            }
            return await Capture.EcrireAsync(cible, options.FichierCapture!, Racine.XamlRoot.RasterizationScale);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return false;
        }
    }

    /// <summary>Disposition étroite sous 640 epx : marges réduites, interrupteurs et boutons sous le texte.</summary>
    private void AppliquerLargeur(double largeur)
    {
        if (largeur <= 0)
        {
            return;
        }
        bool etroite = largeur < LargeurEtroite;
        Contenu.Padding = etroite ? new Thickness(16, 4, 16, 24) : new Thickness(36, 4, 36, 36);
        Orientation orientation = etroite ? Orientation.Vertical : Orientation.Horizontal;
        BoutonsDiagnostic.Orientation = orientation;
        BoutonsAPropos.Orientation = orientation;
        PlacerInterrupteur(ZoneSuivi, etroite, 2);
        PlacerInterrupteur(ZoneJournal, etroite, 1);
    }

    private static void PlacerInterrupteur(FrameworkElement zone, bool etroite, int colonneLarge)
    {
        Grid.SetRow(zone, etroite ? 1 : 0);
        Grid.SetColumn(zone, etroite ? colonneLarge - 1 : colonneLarge);
        zone.HorizontalAlignment = etroite ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        zone.Margin = etroite ? new Thickness(0, 8, 0, 0) : new Thickness(0);
    }

    // ---- Interrupteurs des réglages : même logique que les cartes (§ 4.4) ----

    private async void InterrupteurSuivi_Toggled(object sender, RoutedEventArgs e)
    {
        if (InterrupteurSuivi.IsOn == Vue.SuiviActive)
        {
            return;
        }
        await Vue.BasculerSuiviAsync(InterrupteurSuivi.IsOn);
        if (InterrupteurSuivi.IsOn != Vue.SuiviActive)
        {
            InterrupteurSuivi.IsOn = Vue.SuiviActive;
        }
    }

    private async void InterrupteurJournal_Toggled(object sender, RoutedEventArgs e)
    {
        if (InterrupteurJournal.IsOn == Vue.JournalActive)
        {
            return;
        }
        await Vue.BasculerJournalAsync(InterrupteurJournal.IsOn);
        if (InterrupteurJournal.IsOn != Vue.JournalActive)
        {
            InterrupteurJournal.IsOn = Vue.JournalActive;
        }
    }

    private void DossierJournal_Click(object sender, RoutedEventArgs e) => Vue.OuvrirDossierJournal();
    private async void Rapport_Click(object sender, RoutedEventArgs e) => await Vue.CopierRapportAsync();
    private async void Redemarrer_Click(object sender, RoutedEventArgs e) => await Vue.ConfirmerRedemarrageAsync();
    private void DossierDonnees_Click(object sender, RoutedEventArgs e) => Vue.OuvrirDossierDonnees();
    private async void Desinstaller_Click(object sender, RoutedEventArgs e) => await Vue.DesinstallerAsync();

    /// <summary>« Script de secours : {0} » (fonction x:Bind).</summary>
    public string TexteSecours(string chemin) => Textes.Format("AProposSecoursFormat", chemin);

    // ---- IInterfaceUtilisateur ----

    public async Task<ChoixDialogue> MontrerDialogueAsync(DefinitionDialogue definition)
    {
        if (dialogueOuvert)
        {
            return ChoixDialogue.Annuler;
        }
        var contenu = new VueDialogue();
        contenu.Afficher(definition);
        var dialogue = new ContentDialog
        {
            XamlRoot = Racine.XamlRoot,
            RequestedTheme = Racine.ActualTheme,
            Content = contenu,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        // Nos boutons remplacent ceux du ContentDialog : son contenu occupe toute la surface.
        dialogue.Resources["ContentDialogPadding"] = new Thickness(0);
        dialogue.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialogue.Resources["ContentDialogTitleMargin"] = new Thickness(0);

        var choix = ChoixDialogue.Annuler;
        contenu.Choisi += (s, c) =>
        {
            choix = c;
            dialogue.Hide();
        };
        dialogue.Opened += (s, e) => contenu.DonnerFocus();
        dialogueOuvert = true;
        try
        {
            // Échap ferme le dialogue : le résultat reste « Annuler ».
            await dialogue.ShowAsync();
        }
        finally
        {
            dialogueOuvert = false;
        }
        return choix;
    }

    public void Annoncer(string texte)
    {
        AutomationPeer? pair = FrameworkElementAutomationPeer.FromElement(Racine)
                               ?? FrameworkElementAutomationPeer.CreatePeerForElement(Racine);
        pair?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent, texte, "OpticalVolume.Resultat");
    }

    public void CopierTexte(string texte)
    {
        var paquet = new DataPackage();
        paquet.SetText(texte);
        Clipboard.SetContent(paquet);
    }

    public async void Ouvrir(string cheminOuUri)
    {
        if (cheminOuUri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            await Launcher.LaunchUriAsync(new Uri(cheminOuUri));
            return;
        }
        if (Directory.Exists(cheminOuUri))
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { cheminOuUri }, UseShellExecute = false });
        }
    }

    public void FermerAppli()
    {
        Close();
    }

    /// <summary>Seconde instance lancée : la fenêtre revient au premier plan (§ 4.1).</summary>
    public void MettreAuPremierPlan()
    {
        Fenetre.MettreAuPremierPlan(this);
    }
}
