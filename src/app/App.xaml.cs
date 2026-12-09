using Microsoft.UI.Xaml;
using OpticalVolume.Modele;
using OpticalVolume.Services;

namespace OpticalVolume;

/// <summary>Application : crée la source de données, le modèle de vue et la fenêtre.</summary>
public partial class App : Application
{
    private readonly Options options;
    private FenetrePrincipale? fenetre;

    public App(Options options)
    {
        this.options = options;
        InitializeComponent();
    }

    public FenetrePrincipale? Fenetre => fenetre;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ISourceEtat source = Sources.Creer(options);
        var vue = new VuePrincipale(source, Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        fenetre = new FenetrePrincipale(vue, options);
        // Rappels Core Audio et surveillance retirés à la fermeture.
        fenetre.Closed += (s, e) => (source as System.IDisposable)?.Dispose();
        fenetre.Activate();
    }
}
