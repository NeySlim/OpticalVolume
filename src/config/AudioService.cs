// Redémarrage du service audio Windows (8.6) : arrêt puis démarrage d'Audiosrv, 15 s max par état.
using System;
using System.Collections.Generic;
using System.ServiceProcess;

namespace OpticalVolume
{
    static class AudioService
    {
        static readonly TimeSpan StateTimeout = TimeSpan.FromSeconds(15);

        // Renvoie vrai si le service tourne à la fin. En simulation, ne touche à rien.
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
                    foreach (ServiceController d in sc.DependentServices)
                    {
                        if (d.Status == ServiceControllerStatus.Running) dependents.Add(d.ServiceName);
                        d.Dispose();
                    }

                    sc.Refresh();
                    if (sc.Status != ServiceControllerStatus.Stopped)
                    {
                        if (sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, StateTimeout);
                    }
                    Journal.Write("service audio arrêté");
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, StateTimeout);
                    Journal.Write("service audio démarré");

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
                    return true;
                }
            }
            catch (Exception ex)
            {
                Journal.Write("échec du redémarrage du service audio : " + ex.Message);
                return false;
            }
        }
    }
}
