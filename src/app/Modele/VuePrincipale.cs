using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace OpticalVolume.Modele;

/// <summary>Services rendus par la fenêtre au modèle de vue (dialogues, presse-papiers, Narrateur…).</summary>
public interface IInterfaceUtilisateur
{
    Task<ChoixDialogue> MontrerDialogueAsync(DefinitionDialogue definition);
    /// <summary>Annonce au Narrateur (AutomationPeer.RaiseNotificationEvent).</summary>
    void Annoncer(string texte);
    void CopierTexte(string texte);
    /// <summary>Ouvre un dossier dans l'Explorateur ou une URI (ms-settings:…).</summary>
    void Ouvrir(string cheminOuUri);
    void FermerAppli();
}

/// <summary>Modèle de vue de la page unique (§ 4.2). Ne connaît la source que par <see cref="ISourceEtat"/>.</summary>
public sealed partial class VuePrincipale : Notifiant
{
    private readonly ISourceEtat source;
    private readonly DispatcherQueue fil;
    private IInterfaceUtilisateur? ui;
    private InstantaneEtat? etat;
    private bool actionEnCours;
    private bool suiviOccupe;
    private bool journalOccupe;
    private bool relectureDemandee;
    private DispatcherQueueTimer? minuterieSucces;

    public VuePrincipale(ISourceEtat source, DispatcherQueue fil)
    {
        this.source = source;
        this.fil = fil;
        source.EtatChange += (s, e) => fil.TryEnqueue(DemanderRelecture);
    }

    public void Attacher(IInterfaceUtilisateur interfaceUtilisateur)
    {
        ui = interfaceUtilisateur;
    }

    private IInterfaceUtilisateur Ui => ui ?? throw new InvalidOperationException("Interface non attachée.");

    public ObservableCollection<CarteSortie> Sorties { get; } = new();
    public ObservableCollection<CarteSortie> AutresSorties { get; } = new();
    public ObservableCollection<ModeleInfoBar> InfoBars { get; } = new();

    public string SousTitre => source.SousTitre ?? string.Empty;
    public bool Charge => etat != null;
    public bool AucuneSortie => etat != null && Sorties.Count == 0;
    public bool AutresSortiesVisibles => AutresSorties.Count > 0;

    /// <summary>Une action est en cours : tous les interrupteurs sont désactivés (une seule à la fois).</summary>
    public bool ActionEnCours
    {
        get => actionEnCours;
        private set
        {
            if (Definir(ref actionEnCours, value))
            {
                foreach (CarteSortie carte in Sorties)
                {
                    carte.SignalerDisponibilite();
                }
                foreach (CarteSortie carte in AutresSorties)
                {
                    carte.SignalerDisponibilite();
                }
                Signaler(nameof(InterrupteursLibres));
            }
        }
    }

    public bool InterrupteursLibres => !actionEnCours;

    // ---- Réglages (§ 11.2) ----

    public bool SuiviActive => etat?.SuiviActive ?? false;
    public string LibelleSuivi => Textes.Get(SuiviActive ? "LibelleActive" : "LibelleDesactive");
    public bool SuiviOccupe
    {
        get => suiviOccupe;
        private set
        {
            if (Definir(ref suiviOccupe, value))
            {
                Signaler(nameof(SuiviLibre));
            }
        }
    }
    public bool SuiviLibre => !suiviOccupe;

    // ---- Diagnostic (§ 4.8) ----

    public bool JournalActive => (etat?.NiveauJournal ?? 0) != 0;
    public string LibelleJournal => Textes.Get(JournalActive ? "LibelleActive" : "LibelleDesactive");
    public string DescriptionJournal => Textes.Format("JournalDescriptionFormat", Textes.CheminInsecable(etat?.DossierEtat ?? string.Empty));
    public bool JournalOccupe
    {
        get => journalOccupe;
        private set
        {
            if (Definir(ref journalOccupe, value))
            {
                Signaler(nameof(JournalLibre));
            }
        }
    }
    public bool JournalLibre => !journalOccupe;

    // ---- À propos (§ 4.8) ----

    public string TexteVersion => Textes.Format("AProposVersionFormat", etat?.VersionAppli ?? string.Empty);
    public string TexteModule => etat?.VersionModule != null
        ? Textes.Format("AProposModuleFormat", etat.VersionModule)
        : Textes.Get("AProposModuleAbsent");
    public string CheminSecours => etat?.CheminSecours ?? string.Empty;

    // ---- Lecture ----

    public async Task ChargerAsync()
    {
        InstantaneEtat lu = await source.LireAsync();
        Appliquer(lu);
    }

    /// <summary>Relecture regroupée : plusieurs signaux rapprochés ne donnent qu'une lecture.</summary>
    public void DemanderRelecture()
    {
        if (relectureDemandee)
        {
            return;
        }
        relectureDemandee = true;
        fil.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            relectureDemandee = false;
            await ChargerAsync();
        });
    }

    private void Appliquer(InstantaneEtat lu)
    {
        etat = lu;
        var principales = new List<DonneesCarte>();
        var autres = new List<DonneesCarte>();
        foreach (DonneesCarte carte in lu.Cartes)
        {
            (carte.DansAutresSorties ? autres : principales).Add(carte);
        }
        Fusionner(Sorties, principales);
        Fusionner(AutresSorties, autres);
        ReconstruireInfoBars(lu);
        Signaler(string.Empty);
    }

    /// <summary>Met à jour la collection en place : même clé = même objet (le focus est conservé).</summary>
    private void Fusionner(ObservableCollection<CarteSortie> collection, List<DonneesCarte> nouvelles)
    {
        var existantes = new Dictionary<string, CarteSortie>(StringComparer.OrdinalIgnoreCase);
        foreach (CarteSortie carte in collection)
        {
            existantes[carte.Cle] = carte;
        }
        for (int i = 0; i < nouvelles.Count; i++)
        {
            DonneesCarte donnees = nouvelles[i];
            CarteSortie? carte = TrouverCarte(donnees.Cle);
            if (carte != null && existantes.ContainsKey(donnees.Cle))
            {
                carte.Actualiser(donnees);
                int position = collection.IndexOf(carte);
                if (position != i)
                {
                    collection.Move(position, i);
                }
            }
            else
            {
                collection.Insert(i, new CarteSortie(this, donnees));
            }
        }
        while (collection.Count > nouvelles.Count)
        {
            collection.RemoveAt(collection.Count - 1);
        }
    }

    private CarteSortie? TrouverCarte(string cle)
    {
        foreach (CarteSortie carte in Sorties)
        {
            if (string.Equals(carte.Cle, cle, StringComparison.OrdinalIgnoreCase))
            {
                return carte;
            }
        }
        foreach (CarteSortie carte in AutresSorties)
        {
            if (string.Equals(carte.Cle, cle, StringComparison.OrdinalIgnoreCase))
            {
                return carte;
            }
        }
        return null;
    }

    // ---- InfoBars (§ 4.6) ----

    private void ReconstruireInfoBars(InstantaneEtat lu)
    {
        var persistantes = new List<ModeleInfoBar>();
        if (lu.ModuleAbsent)
        {
            persistantes.Add(Creer("IbModuleAbsent", InfoBarSeverity.Error, Textes.Get("IbModuleAbsentTitre"),
                Textes.Get("IbModuleAbsentMessage"), null, null, false));
        }
        if (lu.DossierConserve != null)
        {
            persistantes.Add(Creer("IbConserve", InfoBarSeverity.Warning, Textes.Get("IbConserveTitre"),
                Textes.Format("IbConserveMessageFormat", lu.DossierConserve), null, null, false));
        }
        if (lu.CartesEffacees.Count > 0)
        {
            var noms = new List<string>();
            foreach (DonneesCarte carte in lu.CartesEffacees)
            {
                noms.Add(carte.Nom);
            }
            DonneesCarte premiere = lu.CartesEffacees[0];
            persistantes.Add(Creer("IbEfface", InfoBarSeverity.Warning, Textes.Get("IbEffaceTitre"),
                Textes.Format("IbEffaceMessageFormat", string.Join(", ", noms)), Textes.Get("IbEffaceBouton"),
                () => ReactiverAsync(premiere.Cle), false));
        }
        if (lu.SortiesPrototype.Count > 0)
        {
            persistantes.Add(Creer("IbPrototype", InfoBarSeverity.Warning, Textes.Get("IbPrototypeTitre"),
                Textes.Format("IbPrototypeMessageFormat", string.Join(", ", lu.SortiesPrototype)), null, null, false));
        }
        if (lu.AttenteRedemarrage)
        {
            persistantes.Add(Creer("IbAttente", InfoBarSeverity.Informational, Textes.Get("IbAttenteTitre"),
                Textes.Get("IbAttenteMessage"), Textes.Get("IbAttenteBouton"), ConfirmerRedemarrageAsync, false));
        }

        // Les passagères (résultat d'une action) restent en tête ; les persistantes sont remplacées.
        var passageres = new List<ModeleInfoBar>();
        foreach (ModeleInfoBar barre in InfoBars)
        {
            if (barre.Passagere)
            {
                passageres.Add(barre);
            }
        }
        InfoBars.Clear();
        foreach (ModeleInfoBar barre in passageres)
        {
            InfoBars.Add(barre);
        }
        foreach (ModeleInfoBar barre in persistantes)
        {
            InfoBars.Add(barre);
        }
    }

    private ModeleInfoBar Creer(string cle, InfoBarSeverity gravite, string titre, string message,
                                string? bouton, Func<Task>? action, bool refermable, bool passagere = false)
    {
        return new ModeleInfoBar(cle, gravite, titre, message, bouton, action, refermable, RetirerInfoBar)
        {
            Passagere = passagere,
        };
    }

    public void RetirerInfoBar(ModeleInfoBar barre)
    {
        InfoBars.Remove(barre);
    }

    /// <summary>Affiche une InfoBar passagère en tête (une seule à la fois).</summary>
    private void MontrerPassagere(ModeleInfoBar barre)
    {
        for (int i = InfoBars.Count - 1; i >= 0; i--)
        {
            if (InfoBars[i].Passagere)
            {
                InfoBars.RemoveAt(i);
            }
        }
        InfoBars.Insert(0, barre);
        minuterieSucces?.Stop();
        if (barre.Gravite == InfoBarSeverity.Success)
        {
            // IbSucces : fermée automatiquement après 5 s.
            minuterieSucces = fil.CreateTimer();
            minuterieSucces.Interval = TimeSpan.FromSeconds(5);
            minuterieSucces.IsRepeating = false;
            minuterieSucces.Tick += (t, e) => InfoBars.Remove(barre);
            minuterieSucces.Start();
        }
    }

    private void MontrerSucces(string message)
    {
        MontrerPassagere(Creer("IbSucces", InfoBarSeverity.Success, Textes.Get("IbSuccesTitre"), message, null, null, true, true));
    }

    private void MontrerResultat(ResultatAction resultat)
    {
        if (resultat.Annulee)
        {
            MontrerPassagere(Creer("IbAnnule", InfoBarSeverity.Informational, Textes.Get("IbAnnuleTitre"),
                Textes.Get("IbAnnuleMessage"), null, null, true, true));
            return;
        }
        if (resultat.Code == 0)
        {
            MontrerSucces(Textes.Get("IbSuccesMessage"));
            return;
        }
        string texteCode = resultat.Code switch
        {
            1 or 3 or 4 or 5 or 6 or 8 or 9 or 11 => Textes.Get("ErreurCode" + resultat.Code),
            _ => Textes.Format("ErreurCodeAutreFormat", resultat.Code),
        };
        string chemin = etat?.CheminJournalMoteur ?? string.Empty;
        string message = texteCode + " " + Textes.Format("ErreurDetailsFormat", chemin);
        string details = message + Environment.NewLine + (resultat.Details ?? string.Empty);
        MontrerPassagere(Creer("IbErreur", InfoBarSeverity.Error, Textes.Get("IbErreurTitre"), message,
            Textes.Get("IbErreurBouton"), () => { Ui.CopierTexte(details.Trim()); return Task.CompletedTask; }, true, true));
    }

    // ---- Actions ----

    /// <summary>Exécute une action confiée à la source : une seule à la fois, puis relecture complète.</summary>
    private async Task<ResultatAction> ExecuterAsync(Func<Task<ResultatAction>> action, Action<bool> occupation)
    {
        ActionEnCours = true;
        occupation(true);
        ResultatAction resultat;
        try
        {
            resultat = await action();
        }
        catch (Exception ex)
        {
            resultat = new ResultatAction { Code = 1, Details = ex.ToString() };
        }
        finally
        {
            occupation(false);
            ActionEnCours = false;
        }
        MontrerResultat(resultat);
        await ChargerAsync();
        return resultat;
    }

    /// <summary>
    /// L'utilisateur a basculé l'interrupteur d'une carte vers <paramref name="demande"/>.
    /// Renvoie vrai si l'action a eu lieu ; sinon l'appelant remet l'interrupteur en place.
    /// </summary>
    public async Task<bool> BasculerCarteAsync(CarteSortie carte, bool demande)
    {
        if (actionEnCours)
        {
            return false;
        }
        DonneesCarte d = carte.Donnees;
        ChoixDialogue choix;
        if (demande)
        {
            string? occupant = d.Etat == EtatSortie.EmplacementOccupe ? d.Occupant : null;
            choix = await Ui.MontrerDialogueAsync(Dialogues.Activer(d.Nom, occupant, carte.NomsAutresMembres));
        }
        else
        {
            choix = await Ui.MontrerDialogueAsync(Dialogues.Desactiver(d.Nom));
        }
        if (choix == ChoixDialogue.Annuler)
        {
            return false;
        }
        bool redemarrer = choix == ChoixDialogue.Principal;
        bool remplacer = d.Etat == EtatSortie.EmplacementOccupe;
        ResultatAction resultat = await ExecuterAsync(
            () => demande ? source.ActiverAsync(d.IdsCibles, remplacer, redemarrer) : source.DesactiverAsync(d.IdsCibles, redemarrer),
            occupe => carte.Occupee = occupe);
        if (resultat.EstReussi)
        {
            Ui.Annoncer(Textes.Format(demande ? "AnnonceActiveFormat" : "AnnonceDesactiveFormat", d.Nom));
        }
        return resultat.EstReussi;
    }

    /// <summary>Bouton « Réactiver » de l'InfoBar IbEfface.</summary>
    private async Task ReactiverAsync(string cle)
    {
        CarteSortie? carte = TrouverCarte(cle);
        if (carte != null)
        {
            await BasculerCarteAsync(carte, true);
        }
    }

    /// <summary>« Redémarrer le son » (InfoBar ou Diagnostic) : dialogue puis /restart-audio.</summary>
    public async Task ConfirmerRedemarrageAsync()
    {
        if (actionEnCours)
        {
            return;
        }
        if (await Ui.MontrerDialogueAsync(Dialogues.Redemarrer()) != ChoixDialogue.Principal)
        {
            return;
        }
        await ExecuterAsync(source.RedemarrerSonAsync, occupe => { });
    }

    public async Task<bool> BasculerJournalAsync(bool demande)
    {
        if (actionEnCours)
        {
            return false;
        }
        ChoixDialogue choix = await Ui.MontrerDialogueAsync(Dialogues.Journal(demande));
        if (choix == ChoixDialogue.Annuler)
        {
            return false;
        }
        ResultatAction resultat = await ExecuterAsync(
            () => source.ReglerJournalAsync(demande ? 1 : 0, choix == ChoixDialogue.Principal),
            occupe => JournalOccupe = occupe);
        return resultat.EstReussi;
    }

    public async Task<bool> BasculerSuiviAsync(bool demande)
    {
        if (actionEnCours)
        {
            return false;
        }
        ResultatAction resultat = await ExecuterAsync(() => source.ReglerSuiviAsync(demande), occupe => SuiviOccupe = occupe);
        return resultat.EstReussi;
    }

    /// <summary>Écriture du niveau maximal (§ 11.1) : sans dialogue ni redémarrage du son.</summary>
    public async Task EcrirePlafondAsync(CarteSortie carte, double plafondDb)
    {
        ResultatAction resultat;
        try
        {
            resultat = await source.EcrirePlafondAsync(carte.Donnees.IdsCibles, plafondDb);
        }
        catch (Exception ex)
        {
            resultat = new ResultatAction { Code = 1, Details = ex.ToString() };
        }
        if (!resultat.EstReussi)
        {
            MontrerResultat(resultat);
        }
        // Relecture : en cas d'échec, le curseur revient à la valeur lue.
        await ChargerAsync();
    }

    public async Task CopierRapportAsync()
    {
        string rapport;
        try
        {
            rapport = await source.RapportDiagnosticAsync();
        }
        catch (Exception ex)
        {
            MontrerResultat(new ResultatAction { Code = ExitCodes.Unexpected, Details = ex.ToString() });
            return;
        }
        Ui.CopierTexte(rapport);
        MontrerSucces(Textes.Get("RapportCopie"));
    }

    public async Task DesinstallerAsync()
    {
        if (actionEnCours)
        {
            return;
        }
        if (await Ui.MontrerDialogueAsync(Dialogues.Desinstaller()) != ChoixDialogue.Principal)
        {
            return;
        }
        bool fermer;
        try
        {
            fermer = await source.LancerDesinstallationAsync();
        }
        catch (Exception ex)
        {
            // UninstallString absente (installation incomplète), lancement refusé, simulation.
            MontrerResultat(new ResultatAction { Code = ExitCodes.Unexpected, Details = ex.Message });
            return;
        }
        if (fermer)
        {
            Ui.FermerAppli();
        }
    }

    public void OuvrirDossierJournal()
    {
        if (etat != null)
        {
            Ui.Ouvrir(etat.DossierEtat);
        }
    }

    public void OuvrirDossierDonnees()
    {
        if (etat != null)
        {
            Ui.Ouvrir(etat.DossierDonnees);
        }
    }

    public void OuvrirProprietes(CarteSortie carte)
    {
        if (carte.Donnees.IdComplet != null)
        {
            Ui.Ouvrir("ms-settings:sound-properties?endpointId=" + carte.Donnees.IdComplet);
        }
    }
}
