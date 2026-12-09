// Déclarations P/Invoke (Win32) utilisées par l'appli.
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpticalVolume
{
    static class NativeMethods
    {
        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_CANCELLED = 1223;

        // MoveFileEx
        public const int MOVEFILE_REPLACE_EXISTING = 0x1;
        public const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);

        // Bouclier UAC sur un bouton (FlatStyle.System requis)
        public const int BCM_SETSHIELD = 0x160C;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // Registre : ouverture en mode sauvegarde/restauration (8.4, repli)
        public static readonly IntPtr HKEY_LOCAL_MACHINE = new IntPtr(unchecked((int)0x80000002));
        public const int REG_OPTION_BACKUP_RESTORE = 0x4;
        public const int KEY_QUERY_VALUE = 0x1;
        public const int KEY_SET_VALUE = 0x2;
        public const int KEY_WOW64_64KEY = 0x100;
        public const int REG_OPENED_EXISTING_KEY = 0x2;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegCreateKeyEx(IntPtr hKey, string subKey, int reserved, string lpClass,
            int options, int samDesired, IntPtr securityAttributes, out SafeRegistryHandle result, out int disposition);

        // Privilèges du jeton
        public const int TOKEN_ADJUST_PRIVILEGES = 0x20;
        public const int TOKEN_QUERY = 0x8;
        public const int SE_PRIVILEGE_ENABLED = 0x2;

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_PRIVILEGES
        {
            public int PrivilegeCount;
            public LUID Luid;
            public int Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenProcessToken(IntPtr processHandle, int desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool LookupPrivilegeValue(string systemName, string name, out LUID luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
            ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        // Active un privilège déjà présent dans le jeton (élevé). Renvoie faux s'il n'est pas détenu.
        public static bool EnablePrivilege(string name)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                return false;
            try
            {
                LUID luid;
                if (!LookupPrivilegeValue(null, name, out luid)) return false;
                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Luid = luid;
                tp.Attributes = SE_PRIVILEGE_ENABLED;
                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
                // ERROR_NOT_ALL_ASSIGNED (1300) : le privilège n'est pas dans le jeton.
                return Marshal.GetLastWin32Error() == 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }
    }
}
