// Redémarrage du service audio Windows (8.6) : arrêt puis démarrage d'Audiosrv.
// Le démarrage est tenté dans tous les cas, même si l'arrêt a échoué ou dépassé le délai :
// la machine ne doit jamais rester sans service audio.
using System;
using System.Collections.Generic;
using System.ServiceProcess;
using System.Threading;

namespace OpticalVolume
{
    static class AudioService
    {
        static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(15);
        // Arrêt lent (audiodg bloqué) : on continue d'attendre jusqu'à 60 s au total.
        static readonly TimeSpan StopTimeoutTotal = TimeSpan.FromSeconds(60);
        const int StartAttempts = 4;

        // Renvoie vrai si le service a bien été arrêté puis tourne à la fin. En simulation, ne touche à rien.
        public static bool Restart(OvContext ctx)
        {
            if (ctx.Simulated)
            {
                Journal.Write("simulation : service audio non redémarré");
                return true;
            }
            try
            {
                using (ServiceController sc = new ServiceController(RegistryNames.AudioServiceName))
                {
                    // Stop() arrête aussi les services dépendants : on note ceux qui tournaient
                    // pour les relancer ensuite.
                    List<string> dependents = new List<string>();
                    bool stopped = false;
                    try
                    {
                        foreach (ServiceController d in sc.DependentServices)
                        {
                            if (d.Status == ServiceControllerStatus.Running) dependents.Add(d.ServiceName);
                            d.Dispose();
                        }

                        sc.Refresh();
                        if (sc.Status != ServiceControllerStatus.Stopped)
                        {
                            if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                            if (!WaitFor(sc, ServiceControllerStatus.Stopped, StateTimeout))
                            {
                                Journal.Write("le service audio ne s'est pas arrêté en "
                                    + (int)StateTimeout.TotalSeconds + " s : attente prolongée");
                                stopped = WaitFor(sc, ServiceControllerStatus.Stopped, StopTimeoutTotal - StateTimeout);
                            }
                            else stopped = true;
                        }
                        else stopped = true;
                        Journal.Write(stopped ? "service audio arrêté"
                            : "le service audio ne s'est pas arrêté en " + (int)StopTimeoutTotal.TotalSeconds + " s");
                    }
                    catch (Exception ex)
                    {
                        Journal.Write("échec de l'arrêt du service audio : " + ex.Message);
                    }

                    // Démarrage dans tous les cas.
                    bool started;
                    bool running = EnsureRunning(sc, out started);
                    // Un arrêt tardif suivi d'un démarrage ici vaut redémarrage complet.
                    if (started) stopped = true;
                    try
                    {
                        sc.Refresh();
                        Journal.Write("état final du service audio : " + sc.Status);
                    }
                    catch (Exception ex)
                    {
                        Journal.Write("état final du service audio illisible : " + ex.Message);
                    }
                    if (!running) return false;

                    foreach (string name in dependents)
                    {
                        try
                        {
                            using (ServiceController d = new ServiceController(name))
                            {
                                d.Refresh();
                                if (d.Status == ServiceControllerStatus.Stopped) d.Start();
                            }
                        }
                        catch (Exception ex)
                        {
                            Journal.Write("service dépendant " + name + " non relancé : " + ex.Message);
                        }
                    }
                    return stopped;
                }
            }
            catch (Exception ex)
            {
                Journal.Write("échec du redémarrage du service audio : " + ex.Message);
                return false;
            }
        }

        // Attend un état ; faux si le délai est dépassé.
        static bool WaitFor(ServiceController sc, ServiceControllerStatus status, TimeSpan timeout)
        {
            try
            {
                sc.WaitForStatus(status, timeout);
                return true;
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                return false;
            }
        }

        // Démarre le service s'il n'est pas déjà en marche, avec quelques réessais (arrêt encore
        // en cours, démarrage refusé momentanément). Renvoie vrai si le service tourne ;
        // started indique qu'un démarrage a été demandé ici (le service était donc arrêté).
        static bool EnsureRunning(ServiceController sc, out bool started)
        {
            started = false;
            for (int attempt = 1; attempt <= StartAttempts; attempt++)
            {
                try
                {
                    sc.Refresh();
                    ServiceControllerStatus s = sc.Status;
                    if (s == ServiceControllerStatus.Running) return true;
                    if (s == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        started = true;
                        if (WaitFor(sc, ServiceControllerStatus.Running, StateTimeout))
                        {
                            Journal.Write("service audio démarré");
                            return true;
                        }
                        Journal.Write("tentative " + attempt + " : le service audio n'a pas démarré en "
                            + (int)StateTimeout.TotalSeconds + " s");
                    }
                    else if (s == ServiceControllerStatus.StopPending)
                    {
                        WaitFor(sc, ServiceControllerStatus.Stopped, StateTimeout);
                    }
                    else if (s == ServiceControllerStatus.StartPending)
                    {
                        if (WaitFor(sc, ServiceControllerStatus.Running, StateTimeout)) return true;
                    }
                    else
                    {
                        Thread.Sleep(1000);
                    }
                }
                catch (Exception ex)
                {
                    Journal.Write("tentative " + attempt + " de démarrage du service audio : " + ex.Message);
                    Thread.Sleep(1000);
                }
            }
            return false;
        }
    }
}
