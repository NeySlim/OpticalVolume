// ACL des dossiers ProgramData (DESIGN-V2 § 3.6) et de Settings\{guid} (§ 11.1).
// En simulation, aucune ACL n'est posée (le processus n'est pas élevé et perdrait l'accès à
// ses propres dossiers) : le descripteur calculé est écrit en SDDL dans <simulation>\ACL\,
// où le test le vérifie.
using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace OpticalVolume
{
    static class Acl
    {
        static SecurityIdentifier Sid(string sid) { return new SecurityIdentifier(sid); }

        // Journal, Secours, Sauvegardes (et Conserve avec withLocalService) : protégée ; SYSTEM et
        // Administrateurs Contrôle total ; Utilisateurs Lecture et exécution ; propriétaire
        // Administrateurs (un dossier préparé par un utilisateur ne lui laisse pas WRITE_DAC).
        public static DirectorySecurity ProtectedDirectory(bool withLocalService)
        {
            DirectorySecurity sec = new DirectorySecurity();
            InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(Sid(RegistryNames.SidAdministrators));
            sec.AddAccessRule(new FileSystemAccessRule(Sid(RegistryNames.SidSystem), FileSystemRights.FullControl,
                inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sid(RegistryNames.SidAdministrators), FileSystemRights.FullControl,
                inherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(Sid(RegistryNames.SidUsers), FileSystemRights.ReadAndExecute,
                inherit, PropagationFlags.None, AccessControlType.Allow));
            if (withLocalService)
                sec.AddAccessRule(new FileSystemAccessRule(Sid(RegistryNames.SidLocalService), FileSystemRights.ReadAndExecute,
                    inherit, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        // Crée le dossier si besoin et pose l'ACL protégée (simulation : SDDL seulement).
        public static void SecureDirectory(OvContext ctx, string dir, bool withLocalService)
        {
            DirectorySecurity sec = ProtectedDirectory(withLocalService);
            if (ctx.Simulated)
            {
                Directory.CreateDirectory(dir);
                WriteSimulatedSddl(ctx, Path.GetFileName(dir), sec.GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner));
                return;
            }
            // Un dossier neuf naît avec son ACL (aucune fenêtre ouverte aux Utilisateurs).
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir, sec);
            else Directory.SetAccessControl(dir, sec);
        }

        // Conserve : si le dossier existe déjà, son propriétaire doit être Administrateurs ou
        // SYSTEM, et ce ne doit pas être un lien ; sinon il est supprimé puis recréé.
        public static void SecureConserveDirectory(OvContext ctx, string dir)
        {
            if (!ctx.Simulated && Directory.Exists(dir))
            {
                bool ok;
                DirectoryInfo di = new DirectoryInfo(dir);
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) ok = false;
                else
                {
                    IdentityReference owner = Directory.GetAccessControl(dir, AccessControlSections.Owner)
                        .GetOwner(typeof(SecurityIdentifier));
                    string o = owner == null ? "" : owner.Value;
                    ok = o == RegistryNames.SidAdministrators || o == RegistryNames.SidSystem;
                }
                if (!ok)
                {
                    Journal.Write("dossier Conserve préexistant refusé (propriétaire ou lien suspect) : supprimé puis recréé");
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(dir, false);
                    else Directory.Delete(dir, true);
                }
            }
            SecureDirectory(ctx, dir, true);
        }

        // Etat (DESIGN.md 6.6, inchangé) : héritage conservé, Modifier ajouté pour LOCAL SERVICE et
        // NT SERVICE\Audiosrv, hérité par les fichiers.
        public static void SecureStatusDirectory(OvContext ctx, string dir)
        {
            Directory.CreateDirectory(dir);
            DirectorySecurity sec = Directory.GetAccessControl(dir);
            foreach (string sid in new string[] { RegistryNames.SidLocalService, RegistryNames.SidAudiosrv })
            {
                sec.AddAccessRule(new FileSystemAccessRule(Sid(sid), FileSystemRights.Modify,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None,
                    AccessControlType.Allow));
            }
            if (ctx.Simulated)
            {
                WriteSimulatedSddl(ctx, Path.GetFileName(dir), sec.GetSecurityDescriptorSddlForm(AccessControlSections.Access));
                return;
            }
            Directory.SetAccessControl(dir, sec);
        }

        // Settings\{guid} : SYSTEM et Administrateurs Contrôle total ; Utilisateurs lecture et
        // écriture de valeurs seulement (pas de sous-clé ni de lien) ; protégée.
        public static RegistrySecurity SettingsKeySecurity()
        {
            RegistrySecurity sec = new RegistrySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(Sid(RegistryNames.SidAdministrators));
            sec.AddAccessRule(new RegistryAccessRule(Sid(RegistryNames.SidSystem), RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new RegistryAccessRule(Sid(RegistryNames.SidAdministrators), RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new RegistryAccessRule(Sid(RegistryNames.SidUsers),
                RegistryRights.QueryValues | RegistryRights.SetValue | RegistryRights.Notify | RegistryRights.ReadPermissions,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        public static void SecureSettingsKey(OvContext ctx, RegistryKey key, string guid)
        {
            RegistrySecurity sec = SettingsKeySecurity();
            if (ctx.Simulated)
            {
                WriteSimulatedSddl(ctx, "Settings-" + guid.ToLowerInvariant(),
                    sec.GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner));
                return;
            }
            key.SetAccessControl(sec);
        }

        public static void DeleteSimulatedSettingsSddl(OvContext ctx, string guid)
        {
            if (!ctx.Simulated) return;
            string file = Path.Combine(Path.Combine(ctx.SimulationFolder, RegistryNames.AclSimulationFolder),
                "Settings-" + guid.ToLowerInvariant() + ".sddl");
            if (File.Exists(file)) File.Delete(file);
        }

        static void WriteSimulatedSddl(OvContext ctx, string name, string sddl)
        {
            string dir = Path.Combine(ctx.SimulationFolder, RegistryNames.AclSimulationFolder);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, name + ".sddl"), sddl, new UTF8Encoding(false));
        }
    }
}
