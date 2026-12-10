using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

/// <summary>One audit record in plain words: "To-do #12 edited: status open → done".</summary>
public sealed record AuditItem(string What, string When, string Detail, string Glyph, Brush Brush)
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["segments"] = "Transcript line", ["notes"] = "Note", ["todos"] = "To-do", ["topic_updates"] = "Topic section", ["compliance"] = "Compliance mode",
    };

    public static AuditItem From(AuditEntry e)
    {
        var name = Names.GetValueOrDefault(e.Table, e.Table);
        var what = e.Table == "compliance"
            ? $"{name} turned {(e.Action == "turned_on" ? "on" : "off")}"
            : $"{name} #{e.RowId} {e.Action switch { "insert" => "added", "update" => "edited", "delete" => "deleted", _ => e.Action }}";
        var detail = e.Action switch
        {
            "update" => Diff(e.OldJson, e.NewJson),
            "insert" => Summary(e.NewJson),
            "delete" => "Was: " + Summary(e.OldJson),
            _ => "",
        };
        var sealedText = e.Hash is null ? " · not sealed yet" : " · sealed " + e.Hash[..10];
        var (glyph, color) = e.Action switch
        {
            "delete" or "turned_off" => ("", (Brush)Application.Current.Resources["SvLiveBrush"]),
            "update" => ("", (Brush)Application.Current.Resources["SvWaitBrush"]),
            _ => ("", (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"]),
        };
        return new AuditItem(what, e.At.ToLocalTime().ToString("d MMM yyyy HH:mm:ss", CultureInfo.CurrentCulture) + sealedText, detail, glyph, color);
    }

    private static string Summary(string? json)
    {
        if (JsonNode.Parse(json ?? "{}") is not JsonObject o)
        {
            return "";
        }

        foreach (var key in new[] { "text", "title", "summary" })
        {
            if (o[key]?.ToString() is { Length: > 0 } v)
            {
                return v;
            }
        }

        return string.Join(", ", o.Select(kv => $"{kv.Key}: {kv.Value}"));
    }

    private static string Diff(string? oldJson, string? newJson)
    {
        var o = JsonNode.Parse(oldJson ?? "{}") as JsonObject ?? [];
        var n = JsonNode.Parse(newJson ?? "{}") as JsonObject ?? [];
        var changes = n.Where(kv => o[kv.Key]?.ToJsonString() != kv.Value?.ToJsonString())
            .Select(kv => $"{kv.Key.Replace('_', ' ')}: {Short(o[kv.Key])} → {Short(kv.Value)}").ToList();
        return changes.Count == 0 ? "No visible change" : string.Join("; ", changes);
    }

    private static string Short(JsonNode? v)
    {
        var s = v is null ? "(empty)" : v.ToString();
        return s.Length > 60 ? s[..57] + "…" : s;
    }

    public override string ToString() => $"{What}, {When}. {Detail}";
}

/// <summary>Compliance mode: the switch, the seal of the record, checking it, exporting it, and the audit trail.</summary>
public sealed partial class CompliancePage : HostPage
{
    private bool _loading;
    private static string? _lastCheck;

    public CompliancePage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var s = Host!.ComplianceStatus();
        _loading = true;
        ModeSwitch.IsOn = s.Enabled;
        _loading = false;
        StatState.Text = s.Enabled ? "On" : "Off";
        StatState.Foreground = s.Enabled ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)) : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        StatSince.Text = s.ChangedAt is { } at ? $"Compliance mode, since {at.ToLocalTime():d MMM yyyy HH:mm}" : "Compliance mode";
        StatRecords.Text = s.Records.ToString("N0", CultureInfo.CurrentCulture);
        StatSealed.Text = s.Unsealed == 0 ? "Audit records, all sealed" : $"Audit records, {s.Unsealed} waiting to be sealed";
        StatCheck.Text = _lastCheck ?? "—";
        HeadHash.Text = s.HeadHash ?? "";
        var trail = Host.AuditTrail().Select(AuditItem.From).ToList();
        Trail.ItemsSource = trail;
        Empty.Visibility = Show(trail.Count == 0);
        TrailHeader.Text = trail.Count == 0 ? "Audit trail" : $"Audit trail (latest {trail.Count})";
    }

    private async void OnToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        var on = ModeSwitch.IsOn;
        var dialog = new ContentDialog
        {
            Title = on ? "Turn on compliance mode?" : "Turn off compliance mode?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = on
                    ? "From now on the original transcript cannot be changed, and every addition, edit and deletion of transcript lines, notes, to-dos and topic sections is recorded and sealed. Retention and \"delete all\" still work, and each deletion is recorded."
                    : "Changes will no longer be recorded. Turning it off is itself recorded and sealed, so an auditor will see the gap.",
            },
            PrimaryButtonText = on ? "Turn on" : "Turn off",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await Task.Run(() => Host!.SetCompliance(on)).ConfigureAwait(true);
        }

        SafeRefresh();
    }

    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        try
        {
            var check = await Task.Run(Host!.VerifyCompliance).ConfigureAwait(true);
            _lastCheck = check.Ok ? "Intact" : "Problem";
            Result.Severity = check.Ok ? InfoBarSeverity.Success : InfoBarSeverity.Error;
            Result.Title = check.Ok ? $"The record is intact: {check.Checked:N0} sealed records check out." : "The record does not check out.";
            Result.Message = check.Ok
                ? "Every hash matches, and every transcript line, note and to-do matches its last recorded version."
                : string.Join(" ",
                    check.ChainIntact ? "" : $"The hash chain breaks at record #{check.BrokenAt}: a sealed record was changed or removed.",
                    check.ChangedOutside.Count == 0 ? "" :
                        $"{check.ChangedOutside.Count} item(s) differ from their last recorded version (changed while compliance mode was off, or outside SvaraSaar): " +
                        string.Join(", ", check.ChangedOutside.Take(10)) + (check.ChangedOutside.Count > 10 ? "…" : "")).Trim();
            Result.IsOpen = true;
            SafeRefresh();
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        var path = await Task.Run(Host!.ExportAudit).ConfigureAwait(true);
        Result.Severity = InfoBarSeverity.Success;
        Result.Title = "Exported for an auditor";
        Result.Message = path + " (one JSON record per line, with a summary and the seal first)";
        Result.IsOpen = true;
    }

    private void OnCopyHash(object sender, RoutedEventArgs e)
    {
        if (HeadHash.Text.Length > 0)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText($"SvaraSaar audit seal {DateTime.Now:yyyy-MM-dd HH:mm}: {HeadHash.Text}");
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }
}
