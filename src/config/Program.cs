// Point d'entrée : interface graphique sans argument, sinon un verbe de ligne de commande (9.3).
using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Threading;
using System.Windows.Forms;

namespace OpticalVolume
{
    static class Program
    {
        sealed class CommandLine
        {
            public string SimulationFolder;
            public string Verb;                 // null = interface
            public List<string> Guids = new List<string>();
            public bool Replace;
            public bool Quiet;
        }

        [STAThread]
        static int Main(string[] args)
        {
            CommandLine cl;
            string error;
            if (!Parse(args, out cl, out error))
            {
                // Pas encore de contexte : journal réel seulement s'il existe déjà.
                OvContext fallback = new OvContext(cl != null ? cl.SimulationFolder : null);
                Journal.Configure(fallback.ProgramDataDir, "arguments", fallback.Simulated);
                Journal.Write(error + " | " + Texts.Usage);
                return ExitCodes.InvalidArguments;
            }

            OvContext ctx = new OvContext(cl.SimulationFolder);
            if (cl.Verb == null) return RunInterface(ctx);

            bool elevated = Elevation.IsElevated();
            Journal.Configure(ctx.ProgramDataDir, cl.Verb, ctx.Simulated || elevated);

            // Hors simulation, les verbes ne s'exécutent que dans un processus élevé.
            if (!ctx.Simulated && !elevated)
            {
                if (cl.Verb == "uninstall" && !cl.Quiet) return InteractiveUninstall(ctx);
                Journal.Write("refusé : processus non élevé");
                return ExitCodes.AccessDenied;
            }

            if (cl.Verb == "uninstall" && !cl.Quiet && !ctx.Simulated)
            {
                // Lancé élevé depuis « Programmes et fonctionnalités » : confirmation puis résultat.
                Application.EnableVisualStyles();
                if (MessageBox.Show(Texts.DialogUninstall, Texts.WindowTitle, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return ExitCodes.Success;
                int code = RunVerb(ctx, cl);
                ShowResult(code, Texts.DialogUninstalled);
                return code;
            }
            return RunVerb(ctx, cl);
        }

        static bool Parse(string[] args, out CommandLine cl, out string error)
        {
            cl = new CommandLine();
            error = null;
            int i = 0;
            if (args.Length >= 1 && string.Equals(args[0], "/simulate", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Length < 2 || args[1].StartsWith("/"))
                {
                    cl.SimulationFolder = null;
                    error = "/simulate demande un dossier";
                    return false;
                }
                try
                {
                    cl.SimulationFolder = Path.GetFullPath(args[1]);
                }
                catch (Exception)
                {
                    error = "dossier de simulation invalide : " + args[1];
                    return false;
                }
                if (!IsSafeSimulationFolder(cl.SimulationFolder))
                {
                    // Le journal de l'erreur ne doit pas non plus aller dans ce dossier.
                    error = "dossier de simulation refusé (racine de lecteur ou vrais dossiers système) : " + cl.SimulationFolder;
                    cl.SimulationFolder = null;
                    return false;
                }
                i = 2;
            }
            if (i >= args.Length) return true; // interface

            string verb = args[i].ToLowerInvariant();
            i++;
            switch (verb)
            {
                case "/install":
                case "/remove":
                    cl.Verb = verb.Substring(1);
                    for (; i < args.Length; i++)
                    {
                        if (cl.Verb == "install" && string.Equals(args[i], "/replace", StringComparison.OrdinalIgnoreCase))
                            cl.Replace = true;
                        else if (args[i].StartsWith("/"))
                        {
                            error = "option inconnue : " + args[i];
                            return false;
                        }
                        else
                            cl.Guids.Add(args[i]);
                    }
                    if (cl.Guids.Count == 0)
                    {
                        error = verb + " demande au moins un identifiant de sortie";
                        return false;
                    }
                    return true;
                case "/uninstall":
                    cl.Verb = "uninstall";
                    for (; i < args.Length; i++)
                    {
                        if (string.Equals(args[i], "/quiet", StringComparison.OrdinalIgnoreCase)) cl.Quiet = true;
                        else
                        {
                            error = "argument inattendu : " + args[i];
                            return false;
                        }
                    }
                    return true;
                case "/restart-audio":
                    cl.Verb = "restart-audio";
                    if (i < args.Length)
                    {
                        error = "argument inattendu : " + args[i];
                        return false;
                    }
                    return true;
                default:
                    error = "verbe inconnu : " + args[i - 1];
                    return false;
            }
        }

        // Refuse une racine de lecteur et tout dossier dont les sous-dossiers ProgramData ou
        // ProgramFiles seraient les vrais dossiers de Windows (la simulation écrirait alors
        // dans le vrai %ProgramData%\OpticalVolume).
        static bool IsSafeSimulationFolder(string full)
        {
            string trimmed = full.TrimEnd('\\', '/');
            string root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(trimmed) || root == null
                || string.Equals(trimmed, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return false;
            string[,] pairs = {
                { "ProgramData", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) },
                { "ProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
            };
            for (int p = 0; p < pairs.GetLength(0); p++)
            {
                string real = pairs[p, 1];
                if (string.IsNullOrEmpty(real)) continue;
                string sim = Path.GetFullPath(Path.Combine(full, pairs[p, 0]));
                if (string.Equals(sim.TrimEnd('\\'), Path.GetFullPath(real).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }

        static int RunVerb(OvContext ctx, CommandLine cl)
        {
            Journal.Write("début" + (ctx.Simulated ? " (simulation dans " + ctx.SimulationFolder + ")" : "")
                + (cl.Guids.Count > 0 ? " : " + string.Join(" ", cl.Guids.ToArray()) : "")
                + (cl.Replace ? " /replace" : ""));
            int code;
            try
            {
                switch (cl.Verb)
                {
                    case "install": code = Installer.Install(ctx, cl.Guids, cl.Replace); break;
                    case "remove": code = Installer.Remove(ctx, cl.Guids); break;
                    case "uninstall": code = Installer.Uninstall(ctx); break;
                    case "restart-audio":
                        code = AudioService.Restart(ctx) ? ExitCodes.Success : ExitCodes.AudioRestartFailed;
                        break;
                    default: code = ExitCodes.InvalidArguments; break;
                }
            }
            catch (OvException ex)
            {
                Journal.Write("erreur : " + ex.Message);
                code = ex.Code;
            }
            catch (UnauthorizedAccessException ex)
            {
                Journal.Write("accès refusé : " + ex.Message);
                code = ExitCodes.AccessDenied;
            }
            catch (SecurityException ex)
            {
                Journal.Write("accès refusé : " + ex.Message);
                code = ExitCodes.AccessDenied;
            }
            catch (Exception ex)
            {
                Journal.Write("erreur inattendue : " + ex.ToString());
                code = ExitCodes.Unexpected;
            }
            Journal.Write("fin, code " + code);
            return code;
        }

        // /uninstall lancé sans élévation (entrée « Programmes et fonctionnalités ») : confirmation,
        // puis relance élevée de « /uninstall /quiet » ; ce processus-ci ne modifie rien.
        static int InteractiveUninstall(OvContext ctx)
        {
            Application.EnableVisualStyles();
            if (MessageBox.Show(Texts.DialogUninstall, Texts.WindowTitle, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return ExitCodes.Success;
            int code;
            try
            {
                System.Diagnostics.Process p = Elevation.Start(ctx, new string[] { "/uninstall", "/quiet" });
                if (p == null)
                {
                    MessageBox.Show(Texts.DialogCancelled, Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return ExitCodes.AccessDenied;
                }
                p.WaitForExit();
                code = p.ExitCode;
                p.Dispose();
            }
            catch (Exception ex)
            {
                Journal.Write("relance élevée impossible : " + ex.Message);
                code = ExitCodes.Unexpected;
            }
            ShowResult(code, Texts.DialogUninstalled);
            return code;
        }

        static void ShowResult(int code, string successText)
        {
            if (code == ExitCodes.Success)
                MessageBox.Show(successText, Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
                MessageBox.Show(string.Format(Texts.DialogErrorFormat, code, Texts.ErrorForCode(code)), Texts.WindowTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        static int RunInterface(OvContext ctx)
        {
            Journal.Configure(ctx.ProgramDataDir, "interface", ctx.Simulated);
            bool isNew;
            using (Mutex mutex = new Mutex(true, RegistryNames.MutexName, out isNew))
            {
                if (!isNew)
                {
                    MessageBox.Show(Texts.DialogAlreadyRunning, Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return ExitCodes.Success;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    Journal.Write("exception : " + e.Exception.ToString());
                    MessageBox.Show(string.Format(Texts.DialogErrorFormat, ExitCodes.Unexpected, e.Exception.Message),
                        Texts.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                };
                Application.Run(new MainForm(ctx));
                return ExitCodes.Success;
            }
        }
    }
}
