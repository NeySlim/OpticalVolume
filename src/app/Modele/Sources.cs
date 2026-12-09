using OpticalVolume.Services;

namespace OpticalVolume.Modele;

/// <summary>Choix de la source de données selon la ligne de commande (§ 8.2).</summary>
public static class Sources
{
    public static ISourceEtat Creer(Options options)
    {
        // --demo : données fictives, sans moteur. Sinon la source réelle, sur l'arbre simulé
        // avec --simulate (dossier déjà validé par Options), sur le système sinon.
        if (options.Demo)
        {
            return new SourceDemo();
        }
        return new SourceReelle(new OvChemins(options.DossierSimulation));
    }
}
