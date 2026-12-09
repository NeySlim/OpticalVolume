using System;
using System.Runtime.InteropServices;

namespace OpticalVolume.Services;

/// <summary>Appels Win32 de l'appli (générés par les sources, compatibles AOT).</summary>
internal static partial class Natif
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    internal const int SW_RESTORE = 9;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll")]
    internal static partial uint GetDpiForWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindow(IntPtr hwnd, int commande);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(IntPtr hwnd);

    // ---- COM (Core Audio, § 6.2) ----

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint reserve, uint mode);

    [LibraryImport("ole32.dll")]
    internal static partial int CoCreateInstance(in Guid clsid, nint exterieur, uint contexte, in Guid iid, out nint objet);

    // ---- Registre : plafond sans élévation (§ 11.1) et surveillance de la clé produit (§ 3.4) ----

    internal static readonly nint HKEY_CURRENT_USER = unchecked((nint)0x80000001);
    internal static readonly nint HKEY_LOCAL_MACHINE = unchecked((nint)0x80000002);
    internal const uint KEY_QUERY_VALUE = 0x0001;
    internal const uint KEY_SET_VALUE = 0x0002;
    internal const uint KEY_NOTIFY = 0x0010;
    internal const uint KEY_WOW64_64KEY = 0x0100;
    internal const uint REG_DWORD = 4;
    internal const uint REG_NOTIFY_CHANGE_NAME = 0x1;
    internal const uint REG_NOTIFY_CHANGE_LAST_SET = 0x4;
    internal const int ERROR_SUCCESS = 0;
    internal const int ERROR_FILE_NOT_FOUND = 2;
    internal const int ERROR_ACCESS_DENIED = 5;

    [LibraryImport("advapi32.dll", EntryPoint = "RegOpenKeyExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int RegOpenKeyEx(nint racine, string sousCle, uint options, uint droits, out nint cle);

    [LibraryImport("advapi32.dll", EntryPoint = "RegSetValueExW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int RegSetValueEx(nint cle, string nom, uint reserve, uint type, in uint donnee, uint taille);

    [LibraryImport("advapi32.dll")]
    internal static partial int RegCloseKey(nint cle);

    [LibraryImport("advapi32.dll")]
    internal static partial int RegNotifyChangeKeyValue(nint cle, [MarshalAs(UnmanagedType.Bool)] bool sousArbre, uint filtre,
                                                        nint evenement, [MarshalAs(UnmanagedType.Bool)] bool asynchrone);
}
