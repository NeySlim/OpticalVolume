using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace OpticalVolume.Tests;

/// <summary>
/// Exécute une action sous le jeton du processus restreint en utilisateur standard : groupe
/// Administrateurs en refus seul et privilèges retirés, comme le jeton filtré d'une session non
/// élevée. Hors élévation, Administrateurs est déjà en refus seul : rien ne change. Dans un
/// processus élevé (runner de l'intégration continue, où l'UAC est désactivé), les vérifications
/// d'accès faites pour les Utilisateurs gardent ainsi leur sens au lieu de passer par les droits
/// d'Administrateurs.
/// </summary>
internal static unsafe partial class UtilisateurStandard
{
    private const uint DisableMaxPrivilege = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateRestrictedToken(IntPtr existingToken, uint flags, uint disableSidCount,
        SidAndAttributes* sidsToDisable, uint deletePrivilegeCount, IntPtr privilegesToDelete,
        uint restrictedSidCount, IntPtr sidsToRestrict, out IntPtr newToken);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ImpersonateLoggedOnUser(IntPtr token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RevertToSelf();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    /// <summary>Vrai si le processus a le groupe Administrateurs actif (processus élevé).</summary>
    public static bool ProcessusEleve()
    {
        using WindowsIdentity moi = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(moi).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static void Executer(Action action)
    {
        using WindowsIdentity moi = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate |
            TokenAccessLevels.AssignPrimary | TokenAccessLevels.Impersonate);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        byte[] sid = new byte[admins.BinaryLength];
        admins.GetBinaryForm(sid, 0);
        IntPtr restreint;
        fixed (byte* p = sid)
        {
            var refus = new SidAndAttributes { Sid = (IntPtr)p, Attributes = 0 };
            if (!CreateRestrictedToken(moi.Token, DisableMaxPrivilege, 1, &refus, 0, IntPtr.Zero, 0, IntPtr.Zero, out restreint))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateRestrictedToken");
        }
        try
        {
            if (!ImpersonateLoggedOnUser(restreint))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "ImpersonateLoggedOnUser");
            try
            {
                action();
            }
            finally
            {
                if (!RevertToSelf()) Environment.FailFast("RevertToSelf a échoué : le test continuerait sous le jeton restreint.");
            }
        }
        finally
        {
            CloseHandle(restreint);
        }
    }
}
