using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

/// <summary>A conversation in the Meetings list.</summary>
public sealed record MeetingListItem(long Id, string When, string Title, string Meta)
{
    public static MeetingListItem From(Conversation c)
    {
        var start = c.StartedAt.ToLocalTime();
        var minutes = Math.Max(1, (int)Math.Round((c.EndedAt - c.StartedAt).TotalMinutes));
        var meta = new List<string> { $"{minutes} min" };
        if (c.SourceApp is { Length: > 0 } app)
        {
            meta.Add(app);
        }

        if (c.Project is { Length: > 0 } project)
        {
            meta.Add(project);
        }

        meta.Add(EnumNames.ToText(c.Status).Replace('_', ' '));
        return new MeetingListItem(c.Id, start.ToString("ddd d MMM yyyy · HH:mm", CultureInfo.CurrentCulture), c.Title ?? "(no notes yet)", string.Join(" · ", meta));
    }

    public override string ToString() => $"{When}: {Title}";
}

/// <summary>A choice in the Meetings "With" box: anyone (null) or one person.</summary>
public sealed record PersonOption(long? Id, string Name)
{
    public override string ToString() => Id is null ? "With anyone" : $"With {Name}";
}

/// <summary>Open Meetings showing only the meetings with one person (from the People page).</summary>
public sealed record PersonFilter(long PersonId);

/// <summary>One transcript line in the meeting view; the line a search pointed at is highlighted.</summary>
public sealed record MeetingLine(long Id, string Time, string Who, string Text, string Initial, Brush Avatar, Brush Highlight, TranscriptLine Line)
{
    /// <summary>The star button: filled when the line is a key moment.</summary>
    public string StarGlyph => Line.Highlighted ? "" : "";

    public string StarLabel => Line.Highlighted ? "Remove the star" : "Star this line (a key moment)";

    public override string ToString() => $"{Who}, {Time}: {Text}" + (Line.Highlighted ? " (starred)" : "");
}

/// <summary>
/// Meetings: every conversation, and one at a time in full: summary, notes, to-dos and the whole transcript with
/// speakers. Ask, Search and Today open it on a meeting (and a line) through a <see cref="MeetingLink"/>.
/// </summary>
public sealed partial class MeetingsPage : HostPage
{
    private List<MeetingListItem> _all = [];
    private MeetingLink? _open;
    private MeetingView? _shown;

    public MeetingsPage()
    {
        InitializeComponent();
    }

    private long? _person;              // the "With" filter: a person id, or null for anyone
    private bool _fillingPeople;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _open = e.Parameter as MeetingLink;
        if (_open is not null)
        {
            RangeBox.SelectedIndex = 3;     // "All", so the meeting is surely in the list
        }

        if (e.Parameter is PersonFilter filter)
        {
            _person = filter.PersonId;
            RangeBox.SelectedIndex = 3;     // every meeting with them
        }
    }

    protected override void Refresh()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var from = RangeBox.SelectedIndex switch { 0 => today.AddDays(-6), 1 => today.AddDays(-29), 2 => today.AddDays(-89), _ => DateOnly.MinValue };
        FillPeople();
        var meetings = Host!.Meetings(from, today);
        if (_person is { } person)
        {
            var with = Host.ConversationIdsWith(person);
            meetings = meetings.Where(c => with.Contains(c.Id)).ToList();
        }

        FillProjects(meetings);
        if (_project is { } project)
        {
            meetings = meetings.Where(c => string.Equals(c.Project, project, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        _all = [.. meetings.Select(MeetingListItem.From)];
        ApplyFilter();
        if (_open is { } link)
        {
            _open = null;
            MeetingList.SelectedItem = _all.FirstOrDefault(m => m.Id == link.ConversationId);
            Show(link);
        }
    }

    private void ApplyFilter()
    {
        var f = TitleFilter.Text.Trim();
        var shown = f.Length == 0 ? _all : [.. _all.Where(m => m.Title.Contains(f, StringComparison.CurrentCultureIgnoreCase))];
        MeetingList.ItemsSource = shown;
        Empty.Visibility = Show(shown.Count == 0);
    }

    private void OnFilter(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

    private const string AnyProject = "Any project";
    private string? _project;           // the "Project" filter, or null for any
    private bool _fillingProjects;

    /// <summary>"Any project", then the projects in Settings and those the shown meetings have, keeping the choice.</summary>
    private void FillProjects(IReadOnlyList<Conversation> meetings)
    {
        _fillingProjects = true;
        try
        {
            List<string> options = [AnyProject, .. Host!.Settings.Notes.Projects
                .Concat(meetings.Select(c => c.Project).OfType<string>().Where(p => p.Length > 0))
                .Concat(_project is { } keep ? new[] { keep } : Array.Empty<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase)];
            if (ProjectBox.ItemsSource is not List<string> shown || !shown.SequenceEqual(options))
            {
                ProjectBox.ItemsSource = options;
            }

            ProjectBox.SelectedIndex = _project is null ? 0 : Math.Max(0, options.FindIndex(o => o.Equals(_project, StringComparison.OrdinalIgnoreCase)));
        }
        finally
        {
            _fillingProjects = false;
        }
    }

    private void OnProject(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingProjects || !IsLoaded || ProjectBox.SelectedItem is not string choice)
        {
            return;
        }

        var project = choice == AnyProject ? null : choice;
        if (project != _project)
        {
            _project = project;
            SafeRefresh();
        }
    }

    /// <summary>"With anyone" plus everyone heard (you first, then by talk time), keeping the current choice.</summary>
    private void FillPeople()
    {
        _fillingPeople = true;
        try
        {
            List<PersonOption> options = [new(null, ""), .. Host!.Ui.Speakers.People(0).Select(p => new PersonOption(p.Id, p.Name))];
            if (PersonBox.ItemsSource is not List<PersonOption> shown || !shown.SequenceEqual(options))
            {
                PersonBox.ItemsSource = options;
            }

            PersonBox.SelectedIndex = Math.Max(0, options.FindIndex(o => o.Id == _person));
            if (PersonBox.SelectedIndex == 0)
            {
                _person = null;             // a person since forgotten or merged away
            }
        }
        finally
        {
            _fillingPeople = false;
        }
    }

    private void OnPerson(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingPeople || !IsLoaded || PersonBox.SelectedItem is not PersonOption choice || choice.Id == _person)
        {
            return;
        }

        _person = choice.Id;
        SafeRefresh();
    }

    private void OnRange(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            SafeRefresh();
        }
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (MeetingList.SelectedItem is MeetingListItem m && _shown?.Conversation.Id != m.Id)
        {
            Show(new MeetingLink(m.Id));
        }
    }

    private void Show(MeetingLink link)
    {
        if (Host!.Meeting(link.ConversationId) is not { } view)
        {
            return;
        }

        _shown = view;
        var c = view.Conversation;
        PickHint.Visibility = Visibility.Collapsed;
        DetailScroller.Visibility = Visibility.Visible;
        MeetingTitle.Text = c.Title ?? "(no notes yet)";
        var minutes = Math.Max(1, (int)Math.Round((c.EndedAt - c.StartedAt).TotalMinutes));
        MeetingMeta.Text = $"{c.StartedAt.ToLocalTime().ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.CurrentCulture)} · {minutes} min" +
                    (c.SourceApp is { Length: > 0 } app ? $" · {app}" : "") +
                    (view.People.Count > 0 ? " · with " + string.Join(", ", view.People) : "");
        MeetingSummary.Text = c.Summary ?? "";
        MeetingSummary.Visibility = Show(!string.IsNullOrWhiteSpace(c.Summary));

        var notes = view.Notes.Select(NoteItem.From).ToList();
        NoteList.ItemsSource = notes;
        NotesHeader.Visibility = Show(notes.Count > 0);
        var todos = view.Todos.Select(TodoItem.From).ToList();
        TodoList.ItemsSource = todos;
        TodosHeader.Visibility = Show(todos.Count > 0);

        var mark = (Brush)Application.Current.Resources["SvSoftAccentFill"];
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var lines = view.Lines.Select(l =>
        {
            var item = LineItem.From(l);
            return new MeetingLine(l.Id, item.Time, item.Who, item.Text, item.Initial, item.Avatar, l.Id == link.LineId ? mark : none, l);
        }).ToList();
        TranscriptList.ItemsSource = lines;
        ShowKeyMoments(view.Lines);
        TranscriptHeader.Text = lines.Count == 1 ? "Transcript (1 line)" : $"Transcript ({lines.Count} lines)";
        NoTranscript.Visibility = Show(lines.Count == 0);
        DetailScroller.ChangeView(null, 0, null, disableAnimation: true);

        // Opened from a search result: bring that line into view once it is laid out.
        if (link.LineId is { } lineId && lines.FindIndex(l => l.Id == lineId) is var index and >= 0)
        {
            DispatcherQueue.Enqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, "meeting line scroll", () =>
            {
                TranscriptList.UpdateLayout();
                if (TranscriptList.ContainerFromIndex(index) is FrameworkElement row)
                {
                    row.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = true });
                }
            });
        }
    }

    private async void OnRecap(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        RecapButton.IsEnabled = false;
        try
        {
            var draft = await Task.Run(() => Host!.DraftRecapAsync(view.Conversation.Id)).ConfigureAwait(true);
            if (draft is null)
            {
                await Say("Recap", "No notes model is set. In Claude Code, ask for a recap (it reads the meeting through get_meeting_for_recap), or set a model in Settings.").ConfigureAwait(true);
                return;
            }

            await ShowText("Recap draft: review before sending", $"Subject: {draft.Subject}\n\n{draft.Body}").ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Say("Recap failed", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            RecapButton.IsEnabled = true;
        }
    }

    private async void OnTranslate(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        TranslateButton.IsEnabled = false;
        try
        {
            var result = await Task.Run(() => Host!.TranslateAsync(view.Conversation.Id, "English")).ConfigureAwait(true);
            await ShowText("Translation: English", result.Text + (result.Untranslated > 0 ? $"\n\n({result.Untranslated} line(s) shown as heard.)" : "")).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Say("Translation failed", ex.Message).ConfigureAwait(true);
        }
        finally
        {
            TranslateButton.IsEnabled = true;
        }
    }

    private async void OnLineTodo(object sender, RoutedEventArgs e)
    {
        await AddTodoFromLineAsync(sender).ConfigureAwait(true);
        if (_shown is { } view && Host!.Meeting(view.Conversation.Id) is { } fresh)
        {
            TodoList.ItemsSource = fresh.Todos.Select(TodoItem.From).ToList();     // the new to-do shows with the meeting's
            TodosHeader.Visibility = Show(fresh.Todos.Count > 0);
        }
    }

    private void OnCopyLine(object sender, RoutedEventArgs e) => CopyLine(sender);

    /// <summary>Star a line: the transcript and the key moments update in place (the scroll position stays).</summary>
    private void OnStar(object sender, RoutedEventArgs e)
    {
        if (ToggleStar(sender) && _shown is { } view && Host!.Meeting(view.Conversation.Id) is { } fresh)
        {
            _shown = fresh;
            var marks = TranscriptList.ItemsSource as List<MeetingLine>;
            TranscriptList.ItemsSource = fresh.Lines.Select(l =>
            {
                var item = LineItem.From(l);
                var old = marks?.FirstOrDefault(m => m.Id == l.Id);
                return new MeetingLine(l.Id, item.Time, item.Who, item.Text, item.Initial, item.Avatar,
                    old?.Highlight ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent), l);
            }).ToList();
            ShowKeyMoments(fresh.Lines);
        }
    }

    /// <summary>The starred lines of the meeting, under the summary.</summary>
    private void ShowKeyMoments(IReadOnlyList<TranscriptLine> lines)
    {
        var starred = lines.Where(l => l.Highlighted).Select(l =>
        {
            var item = LineItem.From(l);
            return $"{item.Time[..5]}  {(l.Speaker.Length > 0 ? l.Speaker : l.Source == AudioSourceKind.Me ? "Me" : "Call")}: {l.Text}";
        }).ToList();
        KeyMomentsList.ItemsSource = starred;
        KeyMomentsHeader.Visibility = Show(starred.Count > 0);
        KeyMomentsList.Visibility = Show(starred.Count > 0);
    }

    private async void OnNameVoice(object sender, RoutedEventArgs e)
    {
        if (await NameVoiceAsync(sender).ConfigureAwait(true) && _shown is { } view)
        {
            Show(new MeetingLink(view.Conversation.Id));       // every line, the attendees and the to-dos show the new name
        }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_shown is { } view)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(Host!.Transcript(view.Conversation.Id));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    // ------------------------------------------------------------------ minutes of meeting

    private Ai.Minutes? Minutes() => _shown is { } view ? Host!.MinutesFor(view.Conversation.Id, MinutesTranscript.IsChecked) : null;

    private void OnMinutesWord(object sender, RoutedEventArgs e) => _ = SaveMinutesAsync(".docx", "Word document", (m, s) => Ai.MeetingMinutes.Word(m, s));

    private void OnMinutesMarkdown(object sender, RoutedEventArgs e) => _ = SaveMinutesAsync(".md", "Markdown", (m, s) =>
    {
        using var w = new StreamWriter(s, new System.Text.UTF8Encoding(false), leaveOpen: true);
        w.Write(Ai.MeetingMinutes.Markdown(m));
    });

    /// <summary>"Rename…": your own title. Shown at once in the list and the page.</summary>
    private async void OnRename(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        try
        {
            var box = new TextBox { Text = view.Conversation.Title ?? "", PlaceholderText = "Meeting title", MaxLength = 200 };
            box.SelectAll();
            var dialog = new ContentDialog
            {
                Title = "Rename meeting", Content = box, PrimaryButtonText = "Rename", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(box.Text);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(box.Text))
            {
                return;
            }

            var (id, title) = (view.Conversation.Id, box.Text);     // read on the UI thread, not inside Task.Run
            if (await Task.Run(() => Host!.RenameMeeting(id, title)).ConfigureAwait(true))
            {
                SafeRefresh();
                Show(new MeetingLink(id));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("rename meeting failed", ex);
        }
    }

    /// <summary>"Merge with the meeting before…": one call split by a long pause becomes one meeting again.</summary>
    private async void OnMerge(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        try
        {
            var later = view.Conversation;
            var earlier = await Task.Run(() => Host!.MeetingBefore(later.Id)).ConfigureAwait(true);
            if (earlier is null)
            {
                await Say("Nothing to merge with", "There is no earlier meeting on the same day.").ConfigureAwait(true);
                return;
            }

            if (later.Status is ConversationStatus.Open or ConversationStatus.Processing ||
                earlier.Status is ConversationStatus.Open or ConversationStatus.Processing)
            {
                await Say("Not now", "One of these meetings is still being noted or having its notes made. Merge them once that is over.")
                    .ConfigureAwait(true);
                return;
            }

            static string When(Conversation c) => c.StartedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) + "–" +
                                                  c.EndedAt.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
            var dialog = new ContentDialog
            {
                Title = "Merge into one meeting?",
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"\"{earlier.Title ?? "(no notes yet)"}\" ({When(earlier)}) and \"{later.Title ?? "(no notes yet)"}\" ({When(later)}) " +
                           "become one meeting with both transcripts, keeping the first title. Its notes and to-dos are then made " +
                           "again from the whole call; ones you added or edited yourself stay.",
                },
                PrimaryButtonText = "Merge", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            if (await Task.Run(() => Host!.MergeMeetings(earlier.Id, later.Id)).ConfigureAwait(true))
            {
                SafeRefresh();
                Show(new MeetingLink(earlier.Id));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("merge meetings failed", ex);
        }
    }

    private sealed record SplitChoice(TranscriptLine Line, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// "Split the meeting here…" on a line, or "Split into two meetings…" in the ⋯ menu (pick the line; the longest
    /// pause is picked first). The chosen line and those after it become a new meeting; both get their notes again.
    /// </summary>
    private async void OnSplit(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        try
        {
            var c = view.Conversation;
            var lines = view.Lines;
            if (lines.Count < 2)
            {
                await Say("Nothing to split", "This meeting has only one line.").ConfigureAwait(true);
                return;
            }

            if (c.Status is ConversationStatus.Open or ConversationStatus.Processing)
            {
                await Say("Not now", "This meeting is still being noted or having its notes made. Split it once that is over.").ConfigureAwait(true);
                return;
            }

            static string Short(string text) => text.Length > 60 ? text[..57] + "…" : text;
            var choices = lines.Skip(1).Select((l, i) =>
            {
                var gap = l.At - lines[i].At;
                var label = l.At.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture) +
                            (gap >= TimeSpan.FromMinutes(1) ? $" · after {(int)gap.TotalMinutes} min quiet" : "") + $" · {Short(l.Text)}";
                return new SplitChoice(l, label);
            }).ToList();
            var start = sender is FrameworkElement { Tag: TranscriptLine at }
                ? choices.FindIndex(x => x.Line.Id == at.Id)
                : Enumerable.Range(0, choices.Count).MaxBy(i => choices[i].Line.At - lines[i].At);
            if (start < 0)
            {
                await Say("Nothing to split", "The first line starts the meeting: pick a later line.").ConfigureAwait(true);
                return;
            }

            var pick = new ComboBox { ItemsSource = choices, SelectedIndex = start, HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 520 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pick, "Start the new meeting at");
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "Start a new meeting at this line. It and every line after it (with their stars) move to the new meeting. " +
                       "Notes and to-dos are then made again for both; ones you added or edited yourself stay with the first.",
            });
            panel.Children.Add(pick);
            var dialog = new ContentDialog
            {
                Title = "Split into two meetings?", Content = panel, PrimaryButtonText = "Split", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || pick.SelectedItem is not SplitChoice chosen)
            {
                return;
            }

            var segmentId = chosen.Line.Id;
            if (await Task.Run(() => Host!.SplitMeeting(segmentId)).ConfigureAwait(true) is { } newId)
            {
                SafeRefresh();
                Show(new MeetingLink(newId));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("split meeting failed", ex);
        }
    }

    /// <summary>"Delete meeting…": asks first; a meeting still being noted cannot be deleted.</summary>
    private async void OnDeleteMeeting(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        try
        {
            var c = view.Conversation;
            if (c.Status is ConversationStatus.Open or ConversationStatus.Processing)
            {
                await Say("Not now", c.Status == ConversationStatus.Open
                    ? "This meeting is still being noted. Delete it once it has ended."
                    : "Notes are being made for this meeting. Delete it once they are ready.").ConfigureAwait(true);
                return;
            }

            static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";
            var withNotes = new CheckBox { Content = $"Also delete its notes and to-dos ({Count(view.Notes.Count, "note")}, {Count(view.Todos.Count, "to-do")})" };
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"\"{c.Title ?? "This meeting"}\" and its whole transcript ({Count(view.Lines.Count, "line")}) will be deleted, " +
                       "with the moments you starred. This cannot be undone here; backups made earlier still have it. " +
                       "Its notes and to-dos stay unless you tick the box.",
            });
            if (view.Notes.Count + view.Todos.Count > 0)
            {
                panel.Children.Add(withNotes);
            }

            var dialog = new ContentDialog
            {
                Title = "Delete this meeting?", Content = panel, PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            var alsoNotes = withNotes.IsChecked == true;
            if (await Task.Run(() => Host!.DeleteMeeting(c.Id, alsoNotes)).ConfigureAwait(true))
            {
                _shown = null;
                DetailScroller.Visibility = Visibility.Collapsed;
                PickHint.Visibility = Visibility.Visible;
                SafeRefresh();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("delete meeting failed", ex);
        }
    }

    /// <summary>"Agenda for the next meeting…": the draft in an editable box, with Copy.</summary>
    private async void OnNextAgenda(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } view)
        {
            return;
        }

        try
        {
            var text = await Task.Run(() => Host!.NextAgendaFor(view.Conversation.Id)).ConfigureAwait(true) ?? "";
            await ShowText("Agenda for the next meeting", text).ConfigureAwait(true);
            Host!.Events.Log("agenda_drafted", $"conversation {view.Conversation.Id}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Core.AppLog.Error("agenda draft failed", ex);
        }
    }

    private void OnMinutesCopy(object sender, RoutedEventArgs e)
    {
        if (Minutes() is { } m)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(Ai.MeetingMinutes.Markdown(m));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    /// <summary>Ask where to save ("MoM - title - date"), write the file, and show it in Explorer.</summary>
    private async Task SaveMinutesAsync(string extension, string kind, Action<Ai.Minutes, Stream> write)
    {
        if (Minutes() is not { } m || _shown is not { } view)
        {
            return;
        }

        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            SuggestedFileName = SafeName($"MoM - {m.Title} - {view.Conversation.LocalDay:yyyy-MM-dd}"),
        };
        picker.FileTypeChoices.Add(kind, [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.CurrentApp.MainWindowHandle);
        if (await picker.PickSaveFileAsync() is not { } file)
        {
            return;
        }

        try
        {
            await using (var stream = new FileStream(file.Path, FileMode.Create, FileAccess.ReadWrite))
            {
                write(m, stream);
            }

            Host!.Events.Log("minutes_saved", $"conversation {view.Conversation.Id} as {extension}");
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file.Path}\"");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Say("Could not save the minutes", ex.Message).ConfigureAwait(true);
        }
    }

    private static string SafeName(string name)
    {
        var clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c)).Trim();
        return clean.Length > 120 ? clean[..120] : clean;
    }

    private async Task Say(string title, string text) =>
        await new ContentDialog { Title = title, Content = text, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();

    private async Task ShowText(string title, string text)
    {
        var box = new TextBox { AcceptsReturn = true, Text = text, TextWrapping = TextWrapping.Wrap, MinHeight = 320, MaxHeight = 520 };
        var dialog = new ContentDialog { Title = title, Content = box, PrimaryButtonText = "Copy", CloseButtonText = "Close", XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(box.Text.ReplaceLineEndings());     // a TextBox keeps bare \r line breaks
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }
}
