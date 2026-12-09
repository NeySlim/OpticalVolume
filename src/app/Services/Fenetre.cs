using System;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace OpticalVolume.Services;

/// <summary>Taille, position, icône et premier plan de la fenêtre (§ 4.1).</summary>
public static class Fenetre
{
    /// <summary>Taille minimale en epx (§ 4.1).</summary>
    public const int LargeurMinimale = 520;
    public const int HauteurMinimale = 480;

    public static IntPtr Handle(Window fenetre)
    {
        return WinRT.Interop.WindowNative.GetWindowHandle(fenetre);
    }

    /// <summary>Échelle de l'écran de la fenêtre, avant le premier rendu (GetDpiForWindow / 96).</summary>
    public static double Echelle(Window fenetre)
    {
        uint dpi = Natif.GetDpiForWindow(Handle(fenetre));
        return dpi == 0 ? 1.0 : dpi / 96.0;
    }

    /// <summary>
    /// Dimensionne la fenêtre en epx et la centre sur la zone de travail de l'écran qui contient
    /// le curseur. AppWindow compte en pixels physiques : on multiplie par l'échelle.
    /// </summary>
    public static void Dimensionner(Window fenetre, int largeurEpx, int hauteurEpx, bool horsEcran)
    {
        AppWindow appWindow = fenetre.AppWindow;
        Natif.GetCursorPos(out Natif.POINT curseur);
        DisplayArea ecran = DisplayArea.GetFromPoint(new PointInt32(curseur.X, curseur.Y), DisplayAreaFallback.Nearest);
        RectInt32 zone = ecran.WorkArea;

        // L'échelle est celle de l'écran visé ; la fenêtre n'y est peut-être pas encore.
        double echelle = Echelle(fenetre);
        int largeur = (int)Math.Round(largeurEpx * echelle);
        int hauteur = (int)Math.Round(hauteurEpx * echelle);

        int x;
        int y;
        if (horsEcran)
        {
            // Captures : la fenêtre est rendue normalement mais sans rien masquer à l'utilisateur.
            x = zone.X + zone.Width + 64;
            y = zone.Y;
        }
        else
        {
            x = zone.X + Math.Max(0, (zone.Width - largeur) / 2);
            y = zone.Y + Math.Max(0, (zone.Height - hauteur) / 2);
        }
        appWindow.MoveAndResize(new RectInt32(x, y, largeur, hauteur));
    }

    /// <summary>
    /// Taille minimale. L'unité de PreferredMinimumWidth/Height n'est pas documentée (S23) ;
    /// comme le reste d'AppWindow, on la suppose en pixels physiques.
    /// </summary>
    public static void DefinirMinimum(Window fenetre)
    {
        if (fenetre.AppWindow.Presenter is OverlappedPresenter presentateur)
        {
            double echelle = Echelle(fenetre);
            presentateur.PreferredMinimumWidth = (int)Math.Round(LargeurMinimale * echelle);
            presentateur.PreferredMinimumHeight = (int)Math.Round(HauteurMinimale * echelle);
        }
    }

    /// <summary>Icône de la fenêtre : AppWindow.SetIcon n'accepte que du .ico (S17).</summary>
    public static void DefinirIcone(Window fenetre)
    {
        string icone = Path.Combine(AppContext.BaseDirectory, "Assets", "OpticalVolume.ico");
        if (File.Exists(icone))
        {
            fenetre.AppWindow.SetIcon(icone);
        }
    }

    /// <summary>Remet la fenêtre au premier plan (seconde instance lancée, § 4.1).</summary>
    public static void MettreAuPremierPlan(Window fenetre)
    {
        IntPtr hwnd = Handle(fenetre);
        if (Natif.IsIconic(hwnd))
        {
            Natif.ShowWindow(hwnd, Natif.SW_RESTORE);
        }
        Natif.SetForegroundWindow(hwnd);
    }
}
