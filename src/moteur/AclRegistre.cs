// Descripteurs de sécurité des clés Settings et Settings\{guid} (DESIGN-V2 § 11.1). Fichier à
// part, sans dépendance au reste du moteur : tests\Logique le compile pour poser réellement ces
// ACL sur l'arbre simulé (HKCU) et vérifier que l'appli y lit et y écrit le plafond.
// C# 5 (csc).
using System.Security.AccessControl;
using System.Security.Principal;

namespace OpticalVolume
{
    static partial class Acl
    {
        // Settings\{guid} : Utilisateurs lecture (KEY_READ) et écriture de valeurs, sans création
        // de sous-clé ni de lien. L'appli ouvre avec KEY_QUERY_VALUE pour lire et KEY_SET_VALUE
        // pour écrire, le module avec KEY_QUERY_VALUE | KEY_NOTIFY.
        public static RegistrySecurity SettingsKeySecurity()
        {
            return ProtectedKeySecurity(RegistryRights.ReadKey | RegistryRights.SetValue);
        }

        // Settings : Utilisateurs lecture seule (KEY_READ).
        public static RegistrySecurity SettingsParentKeySecurity()
        {
            return ProtectedKeySecurity(RegistryRights.ReadKey);
        }

        // Protégée ; SYSTEM et Administrateurs Contrôle total ; propriétaire Administrateurs.
        static RegistrySecurity ProtectedKeySecurity(RegistryRights users)
        {
            RegistrySecurity sec = new RegistrySecurity();
            sec.SetAccessRuleProtection(true, false);
            sec.SetOwner(new SecurityIdentifier(RegistryNames.SidAdministrators));
            sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(RegistryNames.SidSystem), RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(RegistryNames.SidAdministrators), RegistryRights.FullControl,
                InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new RegistryAccessRule(new SecurityIdentifier(RegistryNames.SidUsers), users,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }
    }
}
