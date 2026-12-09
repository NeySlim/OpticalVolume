using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpticalVolume.Services;

/// <summary>Capture PNG d'un élément (--capture, § 8.2) par RenderTargetBitmap.</summary>
public static class Capture
{
    /// <summary>Attend <paramref name="nombre"/> événements CompositionTarget.Rendering.</summary>
    public static Task AttendreRendusAsync(int nombre)
    {
        var fin = new TaskCompletionSource();
        int restants = nombre;
        void SurRendu(object? sender, object e)
        {
            restants--;
            if (restants <= 0)
            {
                CompositionTarget.Rendering -= SurRendu;
                fin.TrySetResult();
            }
        }
        CompositionTarget.Rendering += SurRendu;
        return fin.Task;
    }

    /// <summary>Rend l'élément à sa taille naturelle et l'écrit en PNG. Renvoie vrai si le fichier est écrit.</summary>
    public static async Task<bool> EcrireAsync(UIElement element, string fichier, double echelle)
    {
        var rendu = new RenderTargetBitmap();
        await rendu.RenderAsync(element);
        IBuffer pixels = await rendu.GetPixelsAsync();
        if (rendu.PixelWidth == 0 || rendu.PixelHeight == 0)
        {
            return false;
        }
        byte[] octets = pixels.ToArray();

        string chemin = Path.GetFullPath(fichier);
        string? dossier = Path.GetDirectoryName(chemin);
        if (!string.IsNullOrEmpty(dossier))
        {
            Directory.CreateDirectory(dossier);
        }

        using var memoire = new InMemoryRandomAccessStream();
        BitmapEncoder encodeur = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memoire);
        encodeur.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)rendu.PixelWidth, (uint)rendu.PixelHeight, 96 * echelle, 96 * echelle, octets);
        await encodeur.FlushAsync();

        memoire.Seek(0);
        using (Stream entree = memoire.AsStreamForRead())
        using (var sortie = new FileStream(chemin, FileMode.Create, FileAccess.Write))
        {
            await entree.CopyToAsync(sortie);
        }
        return File.Exists(chemin);
    }
}
