using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.Globalization;
using OpticalVolume.Modele;
using OpticalVolume.Services;

namespace OpticalVolume;

/// <summary>Point d'entrée : options, instance unique, mutex de l'installeur (§ 4.1, S13).</summary>
public static class Program
{
    /// <summary>Clé d'instance unique.</summary>
    private const string CleInstance = "OpticalVolume.Interface";
    /// <summary>Mutex surveillé par l'installeur (AppMutex, § 7.4).</summary>
    private const string NomMutex = "OpticalVolume.Interface";

    private static App? application;

    [STAThread]
    private static int Main(string[] arguments)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        Options? options = Options.Lire(arguments, out string? erreur);
        // Langue fixée avant tout chargement de ressource (x:Uid compris) : --lang, sinon la langue
        // d'affichage de Windows. Hors package, la valeur n'est pas conservée d'un lancement à l'autre.
        string langue = Langue.Choisir(options?.Langue, CultureInfo.CurrentUICulture.Name);
        ApplicationLanguages.PrimaryLanguageOverride = langue;
        Textes.DefinirLangue(langue);
        if (options == null)
        {
            Console.Error.WriteLine(Textes.Format(Options.ErreurOptionInconnue ? "OptionInconnueFormat" : "ArgumentRefuseFormat", erreur ?? string.Empty));
            return 2;
        }

        Mutex? mutex = null;
        if (!options.Capture)
        {
            AppInstance instance = AppInstance.FindOrRegisterForKey(CleInstance);
            if (!instance.IsCurrent)
            {
                Rediriger(instance);
                return 0;
            }
            instance.Activated += Instance_Activated;
            mutex = new Mutex(false, NomMutex);
        }

        Application.Start(p =>
        {
            var contexte = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(contexte);
            application = new App(options);
        });

        GC.KeepAlive(mutex);
        mutex?.Dispose();
        return options.Capture ? FenetrePrincipale.CodeCapture : 0;
    }

    /// <summary>
    /// Redirige l'activation vers la première instance. RedirectActivationToAsync doit être attendu
    /// hors du fil STA (exemple de S13) : on attend sur un fil du pool.
    /// </summary>
    private static void Rediriger(AppInstance premiere)
    {
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        Task.Run(async () => await premiere.RedirectActivationToAsync(activation)).Wait(TimeSpan.FromSeconds(10));
    }

    /// <summary>Une seconde instance a été lancée : la fenêtre revient au premier plan.</summary>
    private static void Instance_Activated(object? sender, AppActivationArguments e)
    {
        App? app = application;
        FenetrePrincipale? fenetre = app?.Fenetre;
        fenetre?.DispatcherQueue.TryEnqueue(fenetre.MettreAuPremierPlan);
    }
}
