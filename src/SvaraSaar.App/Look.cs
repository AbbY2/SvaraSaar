using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Core.Settings;

namespace SvaraSaar.App;

/// <summary>
/// Switches between the Glass and Standard looks: swaps the look dictionary (brushes and corner radii the
/// pages use) and the window material. Glass uses Desktop Acrylic so the desktop blurs through; Standard uses Mica.
/// Falls back to Mica, then to none, on PCs where Acrylic is not supported.
/// </summary>
internal static class Look
{
    private const string Marker = "ms-appx:///Themes/";

    public static LookStyle Current { get; private set; } = LookStyle.Glass;

    /// <summary>Load the look's resources into the application (call before windows are created, and on change).</summary>
    public static void Apply(LookStyle style)
    {
        Current = style;
        var merged = Application.Current.Resources.MergedDictionaries;
        // Only the look dictionary is swapped; Themes/Styles.xaml (the shared design system) stays.
        var old = merged.FirstOrDefault(d => d.Source?.OriginalString is (Marker + "Glass.xaml") or (Marker + "Standard.xaml"));
        if (old is not null)
        {
            merged.Remove(old);
        }

        merged.Add(new ResourceDictionary { Source = new Uri(Marker + (style == LookStyle.Glass ? "Glass.xaml" : "Standard.xaml")) });
    }

    /// <summary>The window material for the current look.</summary>
    public static SystemBackdrop Backdrop() =>
        Current == LookStyle.Glass && DesktopAcrylicController.IsSupported()
            ? new DesktopAcrylicBackdrop()
            : MicaController.IsSupported() ? new MicaBackdrop() : new DesktopAcrylicBackdrop();
}
