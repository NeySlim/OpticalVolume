// Point d'entrée du moteur sans interface (DESIGN-V2 § 3.3) :
//   OpticalVolumeMoteur.exe [/simulate <dossier>] [/result-id <32 hex>] <verbe> [arguments]
// Hors simulation, chaque verbe exige un processus élevé (code 5 sinon). Un seul moteur à la
// fois (mutex Global\OpticalVolume.Moteur, attente de 30 s au plus, code 11 ensuite).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace OpticalVolume
{
    static class Program
    {
        static readonly TimeSpan MutexWait = TimeSpan.FromSeconds(30);
        const int FollowDelayMs = 3000;

        sealed class CommandLine
        {
            public string SimulationFolder;
            public bool SimulateRequested;      // /simulate présent, même refusé
            public string ResultId;
            public string Verb;                 // register, install, remove, restart-audio, set-trace, set-follow, follow, uninstall
            public List<string> Guids = new List<string>();
            public string DllPath;
            public int Level;
            public bool Replace;
            public bool RestartAudio;
        }

        [STAThread]
        static int Main(string[] args)
        {
            CommandLine cl;
            string error;
            if (!Parse(args, out cl, out error))
            {
                // Journal et résultat dans le dossier simulé s'il est valide. Une simulation refusée
                // n'écrit rien nulle part ; hors simulation, seul un processus élevé écrit (le
                // journal réel, s'il existe déjà).
                OvChemins fallback = new OvChemins(cl.SimulationFolder);
                bool write = fallback.Simulated || (!cl.SimulateRequested && IsElevated());
                Journal.Configure(write ? fallback.JournalPath : null, "arguments", fallback.Simulated);
                Journal.Write(error + " | " + Messages.Usage);
                Resultat bad = NewResult(cl);
                bad.ExitCode = ExitCodes.InvalidArguments;
                bad.Message = error;
                if (write) WriteResult(fallback, cl, bad);
                return ExitCodes.InvalidArguments;
            }

            OvContext ctx = new OvContext(cl.SimulationFolder);
            bool elevated = IsElevated();
            Journal.Configure(ctx.JournalPath, cl.Verb, ctx.Simulated || elevated);
            Resultat r = NewResult(cl);

            int code;
            if (!ctx.Simulated && !elevated)
            {
                Journal.Write(Messages.NotElevated);
                r.Message = Messages.NotElevated;
                code = ExitCodes.AccessDenied;
            }
            else
            {
                // /follow : les propriétés d'une sortie neuve se stabilisent avant l'examen.
                if (cl.Verb == "follow") Thread.Sleep(FollowDelayMs);
                code = RunLocked(ctx, cl, r);
            }
            r.ExitCode = code;
            if (ctx.Simulated || elevated) WriteResult(ctx, cl, r);
            return code;
        }

        static Resultat NewResult(CommandLine cl)
        {
            Resultat r = new Resultat();
            r.Verb = cl.Verb ?? "";
            r.EngineVersion = Messages.EngineVersion;
            return r;
        }

        static void WriteResult(OvChemins chemins, CommandLine cl, Resultat r)
        {
            if (cl.ResultId == null) return;
            try
            {
                r.Write(chemins, cl.ResultId);
            }
            catch (Exception ex)
            {
                Journal.Write("résultat non écrit : " + ex.Message);
            }
        }

        static bool IsElevated()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        // Exécute le verbe sous le mutex du moteur.
        static int RunLocked(OvContext ctx, CommandLine cl, Resultat r)
        {
            string name = ctx.Simulated ? RegistryNames.EngineMutexNameSimulation : RegistryNames.EngineMutexName;
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, name);
            }
            catch (Exception ex)
            {
                Journal.Write("mutex " + name + " inaccessible : " + ex.Message);
                r.Message = ex.Message;
                return ExitCodes.Busy;
            }
            using (mutex)
            {
                bool owned;
                try
                {
                    owned = mutex.WaitOne(MutexWait);
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // un moteur précédent s'est arrêté brutalement : le mutex nous revient
                }
                if (!owned)
                {
                    Journal.Write(Messages.Busy);
                    r.Message = Messages.Busy;
                    return ExitCodes.Busy;
                }
                try
                {
                    Resultat.PurgeOld(ctx);
                    return RunVerb(ctx, cl, r);
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        static int RunVerb(OvContext ctx, CommandLine cl, Resultat r)
        {
            Journal.Write("début" + (ctx.Simulated ? " (simulation dans " + ctx.SimulationFolder + ")" : "")
                + " ; moteur " + r.EngineVersion
                + (cl.Guids.Count > 0 ? " : " + string.Join(" ", cl.Guids.ToArray()) : "")
                + (cl.DllPath != null ? " : " + cl.DllPath : "")
                + (cl.Verb == "set-trace" || cl.Verb == "set-follow" ? " : " + cl.Level : "")
                + (cl.Replace ? " /replace" : "") + (cl.RestartAudio ? " /restart-audio" : ""));
            int code;
            try
            {
                bool changed = false;
                code = ExitCodes.Success;
                switch (cl.Verb)
                {
                    case "register":
                        Installer.Register(ctx, cl.DllPath, r);
                        break;
                    case "install":
                        changed = Installer.Install(ctx, cl.Guids, cl.Replace, r);
                        break;
                    case "remove":
                        changed = Installer.Remove(ctx, cl.Guids, r);
                        break;
                    case "set-trace":
                        changed = Installer.SetTrace(ctx, cl.Level, r);
                        break;
                    case "restart-audio":
                        if (!Installer.RestartAudio(ctx, r, true)) code = ExitCodes.AudioRestartFailed;
                        break;
                    case "set-follow":
                        Suivi.SetFollow(ctx, cl.Level == 1, r);
                        break;
                    case "follow":
                        code = Suivi.Follow(ctx, r);
                        break;
                    case "uninstall":
                        code = Installer.Uninstall(ctx, r);
                        break;
                    default:
                        code = ExitCodes.InvalidArguments;
                        break;
                }
                // Option /restart-audio des verbes install, remove et set-trace.
                if (code == ExitCodes.Success && cl.RestartAudio)
                {
                    if (!Installer.RestartAudio(ctx, r, true)) code = ExitCodes.AudioRestartFailed;
                }
                else if (code == ExitCodes.Success && changed)
                {
                    r.RestartAudioRecommended = true;
                }
            }
            catch (OvException ex)
            {
                Journal.Write("erreur : " + ex.Message);
                r.Message = ex.Message;
                code = ex.Code;
            }
            catch (UnauthorizedAccessException ex)
            {
                Journal.Write("accès refusé : " + ex.Message);
                r.Message = "accès refusé : " + ex.Message;
                code = ExitCodes.AccessDenied;
            }
            catch (SecurityException ex)
            {
                Journal.Write("accès refusé : " + ex.Message);
                r.Message = "accès refusé : " + ex.Message;
                code = ExitCodes.AccessDenied;
            }
            catch (Exception ex)
            {
                Journal.Write("erreur inattendue : " + ex.ToString());
                r.Message = "erreur inattendue : " + ex.Message;
                code = ExitCodes.Unexpected;
            }
            if (code == ExitCodes.AudioRestartFailed && r.Message.Length == 0)
                r.Message = "le service audio n'a pas pu être redémarré";
            Journal.Write("fin, code " + code);
            return code;
        }

        // ---------------------------------------------------------------- analyse

        static bool IsOption(string a, string name)
        {
            return string.Equals(a, name, StringComparison.OrdinalIgnoreCase);
        }

        static bool Parse(string[] args, out CommandLine cl, out string error)
        {
            cl = new CommandLine();
            error = null;
            int i = 0;

            // Options préfixes, dans n'importe quel ordre : /simulate <dossier>, /result-id <id>.
            while (i < args.Length)
            {
                if (IsOption(args[i], "/simulate"))
                {
                    cl.SimulateRequested = true;
                    if (cl.SimulationFolder != null || i + 1 >= args.Length || args[i + 1].StartsWith("/"))
                    {
                        cl.SimulationFolder = null;
                        error = "/simulate demande un dossier";
                        return false;
                    }
                    string full;
                    try
                    {
                        full = Path.GetFullPath(args[i + 1]);
                    }
                    catch (Exception)
                    {
                        error = "dossier de simulation invalide : " + args[i + 1];
                        return false;
                    }
                    if (!OvChemins.IsSafeSimulationFolder(full))
                    {
                        // Le journal de l'erreur ne doit pas non plus aller dans ce dossier.
                        error = "dossier de simulation refusé (racine de lecteur ou vrais dossiers système) : " + full;
                        return false;
                    }
                    cl.SimulationFolder = full;
                    i += 2;
                }
                else if (IsOption(args[i], "/result-id"))
                {
                    if (cl.ResultId != null || i + 1 >= args.Length || !Regex.IsMatch(args[i + 1], "^[0-9a-fA-F]{32}$"))
                    {
                        error = "/result-id demande 32 caractères hexadécimaux";
                        return false;
                    }
                    cl.ResultId = args[i + 1].ToLowerInvariant();
                    i += 2;
                }
                else break;
            }
            if (i >= args.Length)
            {
                error = "verbe manquant";
                return false;
            }

            string verb = args[i].ToLowerInvariant();
            i++;
            switch (verb)
            {
                case "/register":
                    cl.Verb = "register";
                    if (i != args.Length - 1 || args[i].StartsWith("/"))
                    {
                        error = "/register demande un seul argument : le chemin complet de " + RegistryNames.DllName;
                        return false;
                    }
                    cl.DllPath = args[i];
                    return true;

                case "/install":
                case "/remove":
                    cl.Verb = verb.Substring(1);
                    for (; i < args.Length; i++)
                    {
                        if (cl.Verb == "install" && IsOption(args[i], "/replace")) cl.Replace = true;
                        else if (IsOption(args[i], "/restart-audio")) cl.RestartAudio = true;
                        else if (args[i].StartsWith("/"))
                        {
                            error = "option inconnue : " + args[i];
                            return false;
                        }
                        else cl.Guids.Add(args[i]);
                    }
                    if (cl.Guids.Count == 0)
                    {
                        error = verb + " demande au moins un identifiant de sortie";
                        return false;
                    }
                    return true;

                case "/restart-audio":
                case "/follow":
                    cl.Verb = verb.Substring(1);
                    if (i < args.Length)
                    {
                        error = "argument inattendu : " + args[i];
                        return false;
                    }
                    return true;

                case "/set-trace":
                case "/set-follow":
                    cl.Verb = verb.Substring(1);
                    int max = cl.Verb == "set-trace" ? 2 : 1;
                    if (i >= args.Length || args[i].Length != 1 || args[i][0] < '0' || args[i][0] > (char)('0' + max))
                    {
                        error = verb + " demande une valeur de 0 à " + max;
                        return false;
                    }
                    cl.Level = args[i][0] - '0';
                    i++;
                    for (; i < args.Length; i++)
                    {
                        if (cl.Verb == "set-trace" && IsOption(args[i], "/restart-audio")) cl.RestartAudio = true;
                        else
                        {
                            error = "argument inattendu : " + args[i];
                            return false;
                        }
                    }
                    return true;

                case "/uninstall":
                    cl.Verb = "uninstall";
                    for (; i < args.Length; i++)
                    {
                        // /quiet est accepté et ignoré : le moteur n'a pas d'interface.
                        if (!IsOption(args[i], "/quiet"))
                        {
                            error = "argument inattendu : " + args[i];
                            return false;
                        }
                    }
                    return true;

                default:
                    error = "verbe inconnu : " + args[i - 1];
                    return false;
            }
        }
    }
}
