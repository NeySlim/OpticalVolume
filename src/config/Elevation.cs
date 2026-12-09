// Élévation : détection du jeton administrateur et relance de l'exe avec un verbe (9.3).
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace OpticalVolume
{
    static class Elevation
    {
        public static bool IsElevated()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        // Met une chaîne entre guillemets selon les règles de CommandLineToArgvW.
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return arg;
            StringBuilder sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') sb.Append('\\', backslashes * 2 + 1);
                else sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinArguments(string[] args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Quote(a));
            }
            return sb.ToString();
        }

        // Lance l'exe avec les arguments donnés : élevé (runas) en vrai, sans élévation en simulation
        // (l'option /simulate est alors ajoutée en tête). Renvoie null si l'utilisateur a refusé l'UAC.
        public static Process Start(OvContext ctx, string[] verbArgs)
        {
            string[] args = verbArgs;
            if (ctx.Simulated)
            {
                args = new string[verbArgs.Length + 2];
                args[0] = "/simulate";
                args[1] = ctx.SimulationFolder;
                Array.Copy(verbArgs, 0, args, 2, verbArgs.Length);
            }
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, JoinArguments(args));
            if (ctx.Simulated)
            {
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
            }
            else
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
            }
            try
            {
                return Process.Start(psi);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == NativeMethods.ERROR_CANCELLED) return null;
                throw;
            }
        }

        // Variante asynchrone pour l'interface : démarre sur le fil d'interface (pour que la
        // fenêtre UAC ait le premier plan), attend sur un fil de travail et rappelle `done`
        // sur le fil d'interface avec le code de sortie (-1 si annulé).
        public static void RunAsync(Control owner, OvContext ctx, string[] verbArgs, Action<int> done)
        {
            Process p = Start(ctx, verbArgs);
            if (p == null)
            {
                done(-1);
                return;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                int code;
                try
                {
                    p.WaitForExit();
                    code = p.ExitCode;
                }
                catch (Exception)
                {
                    code = ExitCodes.Unexpected;
                }
                finally
                {
                    p.Dispose();
                }
                try
                {
                    owner.BeginInvoke(done, code);
                }
                catch (InvalidOperationException)
                {
                    // Fenêtre déjà fermée : plus personne à prévenir.
                }
            });
        }
    }
}
