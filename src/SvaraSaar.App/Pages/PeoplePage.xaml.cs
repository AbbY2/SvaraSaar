using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Core.Model;

namespace SvaraSaar.App.Pages;

public sealed partial class PeoplePage : HostPage
{
    private long? _selected;

    public PeoplePage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var people = Host!.Ui.Speakers.People().Select(PersonItem.From).ToList();
        PeopleList.ItemsSource = people;
        Empty.Visibility = Show(people.Count == 0);
        var again = people.FindIndex(p => p.Id == _selected);
        PeopleList.SelectedIndex = again >= 0 ? again : people.Count > 0 ? 0 : -1;
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (PeopleList.SelectedItem is not PersonItem p)
        {
            Editor.Visibility = Visibility.Collapsed;
            PickHint.Visibility = Visibility.Visible;
            return;
        }

        _selected = p.Id;
        Editor.Visibility = Visibility.Visible;
        PickHint.Visibility = Visibility.Collapsed;
        EditTitle.Text = p.Name;
        NameBox.Text = p.Name.StartsWith("Voice ", StringComparison.Ordinal) ? "" : p.Name;
        MeBox.IsChecked = p.IsMe;
        MergeTarget.ItemsSource = (PeopleList.ItemsSource as List<PersonItem>)?.Where(x => x.Id != p.Id).ToList();
        Message.Text = "";
    }

    /// <summary>"Their meetings": Meetings, showing only the meetings with the selected person.</summary>
    private void OnTheirMeetings(object sender, RoutedEventArgs e)
    {
        if (_selected is { } id)
        {
            App.CurrentApp.OpenPage("Meetings", new PersonFilter(id));
        }
    }

    /// <summary>"1:1 prep": the brief for the selected person, editable, with Copy.</summary>
    private async void OnPrep(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id)
        {
            return;
        }

        try
        {
            var text = await Task.Run(() => Host!.PersonBrief(id)).ConfigureAwait(true);
            var box = new TextBox { AcceptsReturn = true, Text = text, TextWrapping = TextWrapping.Wrap, MinHeight = 320, MaxHeight = 520, MinWidth = 480 };
            var dialog = new ContentDialog
            {
                Title = "1:1 prep", Content = box, PrimaryButtonText = "Copy", CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(box.Text.ReplaceLineEndings());
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("1:1 prep failed", ex);
        }
    }

    private void OnRename(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id)
        {
            return;
        }

        try
        {
            var s = Host!.Ui.Speakers.Rename(id, NameBox.Text, MeBox.IsChecked == true ? SpeakerKind.Me : SpeakerKind.Named);
            Message.Text = $"Saved. Transcripts now show {s.Name}.";
            SafeRefresh();
        }
        catch (ArgumentException ex)
        {
            Message.Text = ex.Message;
        }
    }

    private async void OnForget(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id || PeopleList.SelectedItem is not PersonItem p)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            Title = $"Forget {p.Name}?",
            Content = "Their voice fingerprint and name are deleted, so SvaraSaar no longer recognises them. Their lines stay in your " +
                      "transcripts without a speaker name. This cannot be undone.",
            PrimaryButtonText = "Forget",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        Host!.Ui.Speakers.Forget(id);
        Host.Events.Log("voice_forgotten", $"#{id}");
        _selected = null;
        Message.Text = $"{p.Name} was forgotten.";
        SafeRefresh();
    }

    private void OnMerge(object sender, RoutedEventArgs e)
    {
        if (_selected is not { } id || MergeTarget.SelectedItem is not PersonItem target)
        {
            Message.Text = "Choose who this voice really is.";
            return;
        }

        Host!.Ui.Speakers.Merge(id, target.Id);
        _selected = target.Id;
        Message.Text = $"Merged into {target.Name}.";
        SafeRefresh();
    }
}
