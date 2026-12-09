// Remise en place automatique (DESIGN-V2 § 11.2) : verbe /follow, réglage /set-follow et tâche
// planifiée \OpticalVolume\Suivi. En simulation, la tâche n'est jamais créée : son XML est écrit
// dans <simulation>\TachePlanifiee\Suivi.xml.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace OpticalVolume
{
    static class Suivi
    {
        // Variable lue en simulation seulement : crête maximale simulée des sorties, nombre en
        // notation invariante (« 0 », « 0.000006 », « 0.01 »), comparée au seuil comme une vraie
        // mesure. Absence, valeur illisible ou NaN = doute : pas de redémarrage.
        public const string SimSonEnv = "OPTICALVOLUME_SIM_SON";

        // Règle du redémarrage du son : crête-mètre de chaque sortie relevé 10 fois en 1 s environ.
        const int RelevesCretes = 10;
        const int IntervalleCretesMs = 100;

        // Seuil du « son en cours » : 0,0001 (−80 dB pleine échelle). Une crête nulle ne suffit
        // pas comme critère : des utilitaires comme Sound Keeper jouent en permanence un signal
        // de maintien inaudible (relevé à 0,000006, environ −104 dB) pour empêcher la sortie de
        // s'endormir ; avec ce critère, le son ne serait jamais redémarré. Seule une crête
        // strictement supérieure au seuil compte comme du son en cours.
        const float SeuilSonEnCours = 0.0001f;

        // Déclencheur sur événement : Microsoft-Windows-Audio/Operational, ID 65 (« état du
        // périphérique audio modifié »), restreint à une sortie de rendu (flow = 0) qui devient
        // active (NewState = 1). Champs relevés sur la machine (événements 65 existants).
        public const string EventQuery =
            "<QueryList><Query Id=\"0\" Path=\"Microsoft-Windows-Audio/Operational\">"
            + "<Select Path=\"Microsoft-Windows-Audio/Operational\">"
            + "*[System[Provider[@Name='Microsoft-Windows-Audio'] and EventID=65]]"
            + " and *[EventData[Data[@Name='flow']='0' and Data[@Name='NewState']='1']]"
            + "</Select></Query></QueryList>";

        sealed class AppareilSuivi
        {
            public string Guid;
            public string AdapterKey;
            public string DeviceName;
        }

        // ---------------------------------------------------------------- /follow

        public static int Follow(OvContext ctx, Resultat r)
        {
            EtatProduit p = EtatProduit.Lire(ctx);
            if (!p.ProductKeyPresent)
            {
                Journal.Write("module non installé : rien à suivre");
                return ExitCodes.ModuleNotRegistered;
            }
            if (!p.FollowEnabled)
            {
                Journal.Write("remise en place automatique désactivée (FollowEnabled = 0) : rien à faire");
                return ExitCodes.Success;
            }
            Installer.CheckModuleRegistered(ctx);

            // 2. Appareils suivis : clé d'adaptateur et nom de chaque sortie installée.
            List<AppareilSuivi> suivis = new List<AppareilSuivi>();
            foreach (string g in p.Endpoints)
            {
                AppareilSuivi a = new AppareilSuivi();
                a.Guid = g;
                using (RegistryKey ep = ctx.OpenRead(OvChemins.EndpointPath(g)))
                {
                    if (ep != null)
                    {
                        a.AdapterKey = ep.GetValue(RegistryNames.AdapterKeyValue) as string;
                        a.DeviceName = ep.GetValue(RegistryNames.DeviceNameValue) as string;
                    }
                }
                if (string.IsNullOrEmpty(a.AdapterKey) || string.IsNullOrEmpty(a.DeviceName))
                {
                    SortieNoms n = FxEmplacements.LireNoms(ctx, g);
                    if (string.IsNullOrEmpty(a.AdapterKey)) a.AdapterKey = n.AdapterKey;
                    if (string.IsNullOrEmpty(a.DeviceName)) a.DeviceName = n.Name;
                }
                suivis.Add(a);
                Journal.Write("appareil suivi : " + g + " (" + (a.AdapterKey ?? "adaptateur inconnu") + ", « " + (a.DeviceName ?? "") + " »)");
            }
            if (suivis.Count == 0)
            {
                Journal.Write("aucune sortie installée : rien à suivre");
                return ExitCodes.Success;
            }

            // 3. Sorties actives d'un appareil suivi, sans notre CLSID dans ,7.
            List<string> modified = new List<string>();
            foreach (SortieVue s in Endpoints.Load(ctx))
            {
                AppareilSuivi origine = null;
                foreach (AppareilSuivi a in suivis)
                    if (a.Guid == s.Guid) { origine = a; break; }
                if (origine == null)
                    foreach (AppareilSuivi a in suivis)
                        if (FxEmplacements.SameAdapter(a.AdapterKey, a.DeviceName, s.Noms.AdapterKey, s.Noms.Name)) { origine = a; break; }
                if (origine == null) continue;

                string label = s.Guid + " (« " + (s.Noms.Name ?? "") + " », " + (s.Noms.AdapterKey ?? "adaptateur inconnu") + ")";
                if (!s.Active)
                {
                    Journal.Write(label + " : non active (état " + s.State + "), rien à faire");
                    continue;
                }
                FxEtat fx = FxEmplacements.Lire(ctx, s.Guid);
                if (!fx.HasFxKey) { Journal.Write(label + " : pas de FxProperties, rien à faire"); continue; }
                if (fx.Installed) { Journal.Write(label + " : OpticalVolume déjà en place"); continue; }
                if (fx.HasCompositeEndpoint)
                {
                    Journal.Write(label + " : clé composite, rien à faire (choix de l'utilisateur)");
                    continue;
                }
                if (fx.Occupied)
                {
                    Journal.Write(label + " : emplacement occupé par " + fx.FxEndpoint + " (" + FxEmplacements.ApoName(ctx, fx.FxEndpoint)
                        + "), rien à faire (le remplacement reste un choix de l'utilisateur)");
                    continue;
                }
                string raison = origine.Guid == s.Guid ? "réglage effacé" : "nouvelle sortie du même appareil que " + origine.Guid;
                try
                {
                    string outcome = Installer.InstallEndpoint(ctx, s.Guid, false);
                    r.Sortie(s.Guid).Outcome = outcome;
                    if (origine.Guid != s.Guid) CopyCeiling(ctx, origine.Guid, s.Guid);
                    Installer.WritePending(ctx, s.Guid, RegistryNames.PendingInstall);
                    modified.Add(s.Guid);
                    Journal.Write(label + " : remis en place (" + raison + ")");
                }
                catch (Exception ex)
                {
                    ResultatSortie rs = r.Sortie(s.Guid);
                    rs.Outcome = Resultat.Failed;
                    rs.ExitCode = ex is OvException ? ((OvException)ex).Code : ExitCodes.Unexpected;
                    rs.Message = ex.Message;
                    r.Warn(label + " : remise en place impossible (" + raison + ") : " + ex.Message);
                }
            }

            // 4. Rien de modifié : fin, sans rien toucher (le redémarrage du son redéclenche la tâche).
            if (modified.Count == 0)
            {
                Journal.Write("aucune modification");
                return ExitCodes.Success;
            }

            // 5. Règle du redémarrage du son : seulement si aucune sortie ne joue de son.
            string why;
            if (CanRestartAudio(ctx, out why))
            {
                Journal.Write("redémarrage du son : " + why);
                if (!Installer.RestartAudio(ctx, r, true)) return ExitCodes.AudioRestartFailed;
            }
            else
            {
                Journal.Write("son non redémarré : " + why + " ; changement en attente (Pending)");
                r.RestartAudioRecommended = true;
            }
            return ExitCodes.Success;
        }

        // Le plafond de la sortie d'origine est recopié dans Settings\{guid} de la nouvelle, sauf
        // si celle-ci en a déjà un.
        static void CopyCeiling(OvContext ctx, string fromGuid, string toGuid)
        {
            int tenths = EtatProduit.LirePlafondDixiemes(ctx, fromGuid);
            if (tenths <= 0) return;
            using (RegistryKey k = ctx.OpenWritable(OvChemins.SettingsPath(toGuid)))
            {
                if (k == null || k.GetValue(RegistryNames.CeilingValue) != null) return;
                k.SetValue(RegistryNames.CeilingValue, tenths, RegistryValueKind.DWord);
                Journal.Write(toGuid + " : plafond recopié de " + fromGuid + " (" + tenths + " dixièmes de dB)");
            }
        }

        // Le crête-mètre mesure le signal de la sortie elle-même, tous flux mélangés : il ne
        // dépend pas de la session Windows de l'application qui joue (la tâche tourne en SYSTEM,
        // session 0). Le moindre relevé au-dessus du seuil, un relevé NaN ou la moindre erreur :
        // pas de redémarrage.
        static bool CanRestartAudio(OvContext ctx, out string why)
        {
            string seuil = "seuil " + Nombre(SeuilSonEnCours);
            if (ctx.Simulated)
            {
                string v = Environment.GetEnvironmentVariable(SimSonEnv);
                float simulee;
                if (v == null || !float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out simulee)
                    || float.IsNaN(simulee))
                {
                    why = "simulation, doute (" + SimSonEnv + " absente, illisible ou NaN)";
                    return false;
                }
                return Decider("simulation, crête maximale " + Nombre(simulee) + ", " + seuil, simulee, out why);
            }
            BilanCretes b = CoreAudio.LireCretes(RelevesCretes, IntervalleCretesMs);
            foreach (string d in b.Details) Journal.Write("crête-mètre : " + d);
            string bilan = b.Sorties + " sortie(s) active(s), " + RelevesCretes + " relevés en "
                + (RelevesCretes - 1) * IntervalleCretesMs + " ms, crête maximale " + Nombre(b.CreteMax) + ", " + seuil;
            if (b.Erreur)
            {
                why = "doute (" + bilan + ", erreur de lecture)";
                return false;
            }
            if (b.NaN)
            {
                why = "doute (" + bilan + ", relevé NaN)";
                return false;
            }
            return Decider(bilan, b.CreteMax, out why);
        }

        static bool Decider(string bilan, float creteMax, out string why)
        {
            if (creteMax > SeuilSonEnCours)
            {
                why = "son en cours (" + bilan + ", crête au-dessus du seuil)";
                return false;
            }
            why = "aucun son en cours (" + bilan + ", crêtes sous le seuil)";
            return true;
        }

        static string Nombre(float f)
        {
            return f.ToString("0.000000", CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- /set-follow

        public static void SetFollow(OvContext ctx, bool enabled, Resultat r)
        {
            using (RegistryKey k = ctx.OpenWritable(RegistryNames.ProductKey))
            {
                if (k == null) throw new OvException(ExitCodes.ModuleNotRegistered, Messages.ModuleNotRegistered);
                k.SetValue(RegistryNames.FollowEnabledValue, enabled ? 1 : 0, RegistryValueKind.DWord);
            }
            Journal.Write("remise en place automatique : " + (enabled ? "activée" : "désactivée"));
            if (enabled) CreateTask(ctx);
            else DeleteTask(ctx);
        }

        // ---------------------------------------------------------------- tâche planifiée

        // XML de la tâche (schéma Task Scheduler 1.2) : compte SYSTEM, niveau le plus élevé,
        // une instance à la fois, 5 minutes au plus (pire cas du moteur : attente du mutex, arrêt du
        // service jusqu'à 60 s, essais de démarrage) ; démarrage (30 s), ouverture de session,
        // événement 65 d'une sortie de rendu devenue active.
        public static string TaskXml(string enginePath)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
            sb.Append("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
            sb.Append("  <RegistrationInfo>\r\n");
            sb.Append("    <Author>OpticalVolume</Author>\r\n");
            sb.Append("    <Description>").Append(SecurityElement.Escape(
                "Remet OpticalVolume en place quand l'appareil change de prise USB ou qu'une mise à jour retire le réglage."))
              .Append("</Description>\r\n");
            sb.Append("    <URI>").Append(SecurityElement.Escape(RegistryNames.FollowTaskName)).Append("</URI>\r\n");
            sb.Append("  </RegistrationInfo>\r\n");
            sb.Append("  <Triggers>\r\n");
            sb.Append("    <BootTrigger>\r\n      <Enabled>true</Enabled>\r\n      <Delay>PT30S</Delay>\r\n    </BootTrigger>\r\n");
            sb.Append("    <LogonTrigger>\r\n      <Enabled>true</Enabled>\r\n    </LogonTrigger>\r\n");
            sb.Append("    <EventTrigger>\r\n      <Enabled>true</Enabled>\r\n      <Subscription>")
              .Append(SecurityElement.Escape(EventQuery)).Append("</Subscription>\r\n    </EventTrigger>\r\n");
            sb.Append("  </Triggers>\r\n");
            sb.Append("  <Principals>\r\n");
            sb.Append("    <Principal id=\"Author\">\r\n      <UserId>").Append(RegistryNames.SidSystem)
              .Append("</UserId>\r\n      <RunLevel>HighestAvailable</RunLevel>\r\n    </Principal>\r\n");
            sb.Append("  </Principals>\r\n");
            sb.Append("  <Settings>\r\n");
            sb.Append("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n");
            sb.Append("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n");
            sb.Append("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n");
            sb.Append("    <AllowHardTerminate>true</AllowHardTerminate>\r\n");
            sb.Append("    <StartWhenAvailable>false</StartWhenAvailable>\r\n");
            sb.Append("    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n");
            sb.Append("    <IdleSettings>\r\n      <StopOnIdleEnd>false</StopOnIdleEnd>\r\n      <RestartOnIdle>false</RestartOnIdle>\r\n    </IdleSettings>\r\n");
            sb.Append("    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n");
            sb.Append("    <Enabled>true</Enabled>\r\n");
            sb.Append("    <Hidden>false</Hidden>\r\n");
            sb.Append("    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n");
            sb.Append("    <WakeToRun>false</WakeToRun>\r\n");
            sb.Append("    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>\r\n");
            sb.Append("    <Priority>7</Priority>\r\n");
            sb.Append("  </Settings>\r\n");
            sb.Append("  <Actions Context=\"Author\">\r\n");
            sb.Append("    <Exec>\r\n      <Command>").Append(SecurityElement.Escape(enginePath))
              .Append("</Command>\r\n      <Arguments>/follow</Arguments>\r\n    </Exec>\r\n");
            sb.Append("  </Actions>\r\n");
            sb.Append("</Task>\r\n");
            return sb.ToString();
        }

        static string SimulatedTaskFile(OvContext ctx)
        {
            return Path.Combine(Path.Combine(ctx.SimulationFolder, RegistryNames.FollowTaskSimulationFolder),
                RegistryNames.FollowTaskSimulationFile);
        }

        // UTF-16 avec marque d'ordre, comme l'attend schtasks /XML.
        static void WriteXml(string path, string xml)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path)) File.Delete(path);
            File.WriteAllText(path, xml, new UnicodeEncoding(false, true));
        }

        public static void CreateTask(OvContext ctx)
        {
            string xml = TaskXml(ctx.EnginePath);
            if (ctx.Simulated)
            {
                WriteXml(SimulatedTaskFile(ctx), xml);
                Journal.Write("simulation : tâche planifiée écrite dans " + SimulatedTaskFile(ctx));
                return;
            }
            // Fichier temporaire dans Journal (dossier protégé, § 3.6).
            string file = Path.Combine(ctx.JournalDir, "tache-suivi.xml");
            WriteXml(file, xml);
            try
            {
                string output;
                int code = RunSchtasks("/Create /TN " + Backup.Quote(RegistryNames.FollowTaskName)
                    + " /XML " + Backup.Quote(file) + " /F", out output);
                if (code != 0)
                    throw new OvException(ExitCodes.Unexpected, "schtasks /Create a échoué (" + code + ") : " + output);
                Journal.Write("tâche planifiée créée : " + RegistryNames.FollowTaskName);
            }
            finally
            {
                try { File.Delete(file); } catch (Exception) { }
            }
        }

        public static void DeleteTask(OvContext ctx)
        {
            if (ctx.Simulated)
            {
                string f = SimulatedTaskFile(ctx);
                if (File.Exists(f))
                {
                    File.Delete(f);
                    Journal.Write("simulation : tâche planifiée supprimée (" + f + ")");
                }
                return;
            }
            string output;
            if (RunSchtasks("/Query /TN " + Backup.Quote(RegistryNames.FollowTaskName), out output) != 0)
                return; // tâche absente
            int code = RunSchtasks("/Delete /TN " + Backup.Quote(RegistryNames.FollowTaskName) + " /F", out output);
            if (code != 0)
                throw new OvException(ExitCodes.Unexpected, "schtasks /Delete a échoué (" + code + ") : " + output);
            Journal.Write("tâche planifiée supprimée : " + RegistryNames.FollowTaskName);
            DeleteTaskFolder();
        }

        // Le dossier \OpticalVolume du planificateur, vide, est retiré par l'API COM (schtasks
        // ne sait pas supprimer un dossier). Échec sans conséquence.
        static void DeleteTaskFolder()
        {
            try
            {
                Type t = Type.GetTypeFromProgID("Schedule.Service");
                if (t == null) return;
                object service = Activator.CreateInstance(t);
                t.InvokeMember("Connect", System.Reflection.BindingFlags.InvokeMethod, null, service, new object[0]);
                object root = t.InvokeMember("GetFolder", System.Reflection.BindingFlags.InvokeMethod, null, service, new object[] { "\\" });
                root.GetType().InvokeMember("DeleteFolder", System.Reflection.BindingFlags.InvokeMethod, null, root,
                    new object[] { "OpticalVolume", 0 });
                Journal.Write("dossier \\OpticalVolume du planificateur supprimé");
            }
            catch (Exception ex)
            {
                Journal.Write("dossier \\OpticalVolume du planificateur laissé en place : " + ex.Message);
            }
        }

        static int RunSchtasks(string arguments, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                string outText = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch (Exception) { }
                    output = "délai dépassé";
                    return -1;
                }
                output = (outText + " " + err).Trim().Replace("\r", " ").Replace("\n", " ");
                return p.ExitCode;
            }
        }
    }
}
