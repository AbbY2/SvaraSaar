using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Ai;

namespace SvaraSaar.App.Pages;

/// <summary>One engine on the Usage page.</summary>
public sealed record UsageItem(string Engine, string Glyph, string Numbers, string Cost, Visibility LimitVisibility, double LimitValue, string LimitText, Brush LimitBrush)
{
    public static UsageItem From(EngineUsage u, string currency)
    {
        var numbers = u.Kind == "speech"
            ? string.Create(CultureInfo.CurrentCulture, $"Speech to text · {u.AudioMinutes:0.#} min · {u.Requests} windows")
            : string.Create(CultureInfo.CurrentCulture, $"Model · {u.InputTokens:N0} in + {u.OutputTokens:N0} out tokens · {u.Requests} calls");
        var share = u.LimitShareToday ?? 0;
        var brush = (Brush)Application.Current.Resources[share >= 1 ? "SvLiveBrush" : share >= 0.8 ? "SvWaitBrush" : "AccentFillColorDefaultBrush"];
        return new UsageItem(u.Engine, u.Kind == "speech" ? "" : "", numbers,
            u.Cost is { } c ? currency + c.ToString(c < 1 ? "0.000" : "0.00", CultureInfo.CurrentCulture) : (u.Engine.Contains("whisper", StringComparison.OrdinalIgnoreCase) ? "free" : ""),
            u.LimitShareToday is null ? Visibility.Collapsed : Visibility.Visible, Math.Min(1, share),
            u.LimitText is null ? "" : $"Today: {u.LimitText} ({share:P0} of the daily limit)", brush);
    }

    public override string ToString() => $"{Engine}: {Numbers} {Cost}";
}

/// <summary>The usage and cost meter: speech minutes and model tokens per engine, costs, and daily limits.</summary>
public sealed partial class UsagePage : HostPage
{
    public UsagePage()
    {
        InitializeComponent();
    }

    protected override bool FollowsLiveChanges => true;

    protected override void Refresh()
    {
        var days = Period.SelectedIndex switch { 1 => 7, 2 => 30, _ => 1 };
        var usage = Host!.UsageSummary(days);
        var currency = Host.Settings.Usage.Currency;
        Engines.ItemsSource = usage.Select(u => UsageItem.From(u, currency)).ToList();
        Empty.Visibility = Show(usage.Count == 0);
        StatMinutes.Text = usage.Where(u => u.Kind == "speech").Sum(u => u.AudioMinutes).ToString("0.#", CultureInfo.CurrentCulture);
        StatTokens.Text = usage.Where(u => u.Kind == "model").Sum(u => u.InputTokens + u.OutputTokens).ToString("N0", CultureInfo.CurrentCulture);
        var costs = usage.Where(u => u.Cost is not null).ToList();
        StatCost.Text = costs.Count == 0 ? "—" : currency + costs.Sum(u => u.Cost!.Value).ToString("0.00", CultureInfo.CurrentCulture);
        SettingsPath.Text = "Settings file: " + Host.Paths.SettingsPath;
    }

    private void OnPeriod(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            SafeRefresh();
        }
    }
}
