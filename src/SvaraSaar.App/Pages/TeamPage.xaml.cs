using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Data;
using SvaraSaar.Integrations;

namespace SvaraSaar.App.Pages;

/// <summary>A topic a teammate shared.</summary>
public sealed record TeamTopicItem(string Title, string Author, string Meta, string Summary, string Details)
{
    public static TeamTopicItem From(TeamItem i)
    {
        var details = new StringBuilder();
        if (JsonNode.Parse(i.ContentJson) is JsonObject c)
        {
            foreach (var s in c["sections"]?.AsArray() ?? [])
            {
                details.AppendLine(CultureInfo.CurrentCulture, $"{s?["day"]}: {s?["summary"]}");
                foreach (var p in s?["points"]?.AsArray() ?? [])
                {
                    details.Append("  • ").AppendLine(p?.ToString());
                }
            }

            foreach (var n in c["notes"]?.AsArray() ?? [])
            {
                details.AppendLine(CultureInfo.CurrentCulture, $"Note ({n?["type"]}): {n?["title"]}");
            }

            foreach (var t in c["todos"]?.AsArray() ?? [])
            {
                details.AppendLine(CultureInfo.CurrentCulture, $"To-do: {t?["title"]} · {t?["owner"]} · {t?["status"]}{(t?["due"] is { } d ? " · due " + d : "")}");
            }
        }

        return new TeamTopicItem(i.Title, i.AuthorName,
            $"{i.AuthorName} · {i.Project} · updated {i.UpdatedAt.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture)}",
            i.Summary, details.ToString().TrimEnd());
    }

    public override string ToString() => $"{Title}, shared by {Author}";
}

public sealed record MySharedItem(long TopicId, string Title)
{
    public override string ToString() => Title;
}

/// <summary>Team workspace: create or join, the signed team rules, what the team shared, what you share.</summary>
public sealed partial class TeamPage : HostPage
{
    public TeamPage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var host = Host!;
        var state = host.TeamState();
        Setup.Visibility = Show(state is null);
        Workspace.Visibility = Show(state is not null);
        if (state is null)
        {
            var me = host.Settings.Notes.MyName is { Length: > 0 } n && n != "Me" ? n : Environment.UserName;
            CreateName.Text = CreateName.Text.Length == 0 ? me : CreateName.Text;
            JoinName.Text = JoinName.Text.Length == 0 ? me : JoinName.Text;
            return;
        }

        TeamTitle.Text = state.Name;
        ToolTipService.SetToolTip(TeamMeta, state.Folder);
        TeamMeta.Text = $"You are {(state.IsAdmin ? "the admin" : "a member")} as {state.MemberName} · folder \"{Path.GetFileName(state.Folder.TrimEnd('\\'))}\" · " +
                        (state.LastSync is { } at ? $"synced {at.ToLocalTime():d MMM HH:mm}" : "not synced yet") +
                        (state.LastError is { } err ? $" · {err}" : "");
        InviteButton.Visibility = Show(state.IsAdmin);
        var members = host.TeamMembers();
        StatMembers.Text = members.Count.ToString(CultureInfo.CurrentCulture);
        MembersText.Text = members.Count == 0 ? "Members" : string.Join(", ", members.Select(m => m.Role == "admin" ? m.Name + " (admin)" : m.Name));

        var policy = host.TeamPolicyInForce();
        PolicyText.Text = policy is null ? "No team rules received yet." : "In force: " + policy.Describe();
        PolicyEditor.Visibility = Show(state.IsAdmin);
        if (state.IsAdmin && policy is not null)
        {
            MaxTranscript.Value = policy.MaxTranscriptDays;
            MaxNotes.Value = policy.MaxNotesDays;
            RequireRedaction.IsChecked = policy.RequireRedaction;
            RequireConsent.IsChecked = policy.RequireConsentPrompt;
        }

        var items = host.TeamItems().Select(TeamTopicItem.From).ToList();
        TeamTopics.ItemsSource = items;
        NoTeamTopics.Visibility = Show(items.Count == 0);
        StatShared.Text = items.Count.ToString(CultureInfo.CurrentCulture);
        TeamTopicsHeader.Text = $"Shared by the team ({items.Count})";

        var mine = host.MySharedTopics().Select(s => new MySharedItem(s.TopicId, host.Ui.Notes.GetTopic(s.TopicId)?.Title ?? $"Topic #{s.TopicId}")).ToList();
        MyTopics.ItemsSource = mine;
        NoMyTopics.Visibility = Show(mine.Count == 0);
        StatMine.Text = mine.Count.ToString(CultureInfo.CurrentCulture);
    }

    private void Say(InfoBarSeverity severity, string title, string message)
    {
        Result.Severity = severity;
        Result.Title = title;
        Result.Message = message;
        Result.IsOpen = true;
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async void OnBrowseCreate(object sender, RoutedEventArgs e) => CreateFolder.Text = await PickFolderAsync().ConfigureAwait(true) ?? CreateFolder.Text;

    private async void OnBrowseJoin(object sender, RoutedEventArgs e) => JoinFolder.Text = await PickFolderAsync().ConfigureAwait(true) ?? JoinFolder.Text;

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        try
        {
            var (name, folder, me) = (TeamName.Text.Trim(), CreateFolder.Text.Trim(), CreateName.Text.Trim());
            var invite = await Task.Run(() => Host!.CreateTeam(name, folder, me)).ConfigureAwait(true);
            Copy(invite);
            Say(InfoBarSeverity.Success, $"Team \"{name}\" created",
                "The invite is on your clipboard. Send it to teammates privately (it contains the team key), and share the folder with them.");
            SafeRefresh();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(InfoBarSeverity.Error, "Could not create the team", ex.Message);
        }
    }

    private async void OnJoin(object sender, RoutedEventArgs e)
    {
        try
        {
            var (invite, folder, me) = (InviteCode.Password, JoinFolder.Text.Trim(), JoinName.Text.Trim());
            await Task.Run(() => Host!.JoinTeam(invite, folder, me)).ConfigureAwait(true);
            InviteCode.Password = "";
            Say(InfoBarSeverity.Success, "Joined", "You are in. The team's rules now apply on this PC, and shared topics appear below.");
            SafeRefresh();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(InfoBarSeverity.Error, "Could not join", ex.Message);
        }
    }

    private async void OnSync(object sender, RoutedEventArgs e)
    {
        SyncButton.IsEnabled = false;
        try
        {
            var r = await Task.Run(Host!.SyncTeam).ConfigureAwait(true);
            Say(r.Problems.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, "Synced",
                $"Published {r.Published}, removed {r.Removed}, read {r.Received} from teammates, {r.Members} member(s)." +
                (r.Problems.Count == 0 ? "" : " " + string.Join(" ", r.Problems.Take(3))));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(InfoBarSeverity.Error, "Sync failed", ex.Message);
        }
        finally
        {
            SyncButton.IsEnabled = true;
            SafeRefresh();
        }
    }

    private void OnInvite(object sender, RoutedEventArgs e)
    {
        Copy(Host!.TeamInvite());
        Say(InfoBarSeverity.Informational, "Invite copied", "Send it privately: anyone with it can read what the team shares. Also share the folder with them.");
    }

    private async void OnLeave(object sender, RoutedEventArgs e)
    {
        var admin = Host!.TeamState()?.IsAdmin == true;
        var dialog = new ContentDialog
        {
            Title = "Leave the team?",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "Your shared topics are removed from the team folder and teammates' topics are removed from this PC. Your own notes stay." +
                       (admin ? " You are the admin: nobody else can change the team rules after you leave." : ""),
            },
            PrimaryButtonText = "Leave",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await Task.Run(Host.LeaveTeam).ConfigureAwait(true);
            Say(InfoBarSeverity.Informational, "You left the team", "");
            SafeRefresh();
        }
    }

    private async void OnSavePolicy(object sender, RoutedEventArgs e)
    {
        try
        {
            var policy = new TeamPolicy
            {
                MaxTranscriptDays = Days(MaxTranscript.Value),
                MaxNotesDays = Days(MaxNotes.Value),
                RequireRedaction = RequireRedaction.IsChecked == true,
                RequireConsentPrompt = RequireConsent.IsChecked == true,
            };
            await Task.Run(() => Host!.SetTeamPolicy(policy)).ConfigureAwait(true);
            Say(InfoBarSeverity.Success, "Team rules saved and signed", policy.Describe() + " Teammates get them at their next sync.");
            SafeRefresh();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Say(InfoBarSeverity.Error, "Could not save the rules", ex.Message);
        }
    }

    private async void OnUnshare(object sender, RoutedEventArgs e)
    {
        await Host!.ShareTopicAsync((long)((FrameworkElement)sender).Tag, share: false).ConfigureAwait(true);
        SafeRefresh();
    }

    private static int Days(double v) => double.IsNaN(v) ? 0 : (int)Math.Clamp(v, 0, 3650);

    private static void Copy(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }
}
