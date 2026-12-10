using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;

namespace SvaraSaar.App.Pages;

/// <summary>The "Add to-do" form and the "Remind me" picker, shared by Today and the Board.</summary>
internal static class TodoDialogs
{
    private static readonly string[] AlwaysProjects = ["Personal", "Other"];

    /// <summary>Ask for a new to-do. Null when cancelled.</summary>
    public static Task<NewTodo?> AddAsync(XamlRoot root, AppHost host) => FormAsync(root, host, null, isNew: true);

    /// <summary>Edit a to-do: the form filled with what it says now. Null when cancelled.</summary>
    public static Task<NewTodo?> EditAsync(XamlRoot root, AppHost host, Todo todo) => FormAsync(root, host, todo, isNew: false);

    /// <summary>
    /// "Add as a to-do" on a transcript line: the form drafted from the line (owner, due date and priority read from the
    /// words), with the quote and the meeting kept on the to-do. Null when cancelled.
    /// </summary>
    public static async Task<NewTodo?> FromLineAsync(XamlRoot root, AppHost host, TranscriptLine line)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(line);
        var day = DateOnly.FromDateTime(line.At.LocalDateTime);
        var draft = Core.Text.LineTodo.Draft(line.Text, line.Speaker, line.Source == AudioSourceKind.Me, day, host.Settings.Notes.MyName);
        var project = host.Meeting(line.ConversationId)?.Conversation.Project ?? "";
        var prefill = new Todo(0, day, draft.Title, "", TodoKind.Other, draft.Priority, draft.Owner, draft.Due, project, TodoStatus.Open, Evidence: draft.Evidence);
        return await FormAsync(root, host, prefill, isNew: true).ConfigureAwait(true) is { } input
            ? input with { Evidence = draft.Evidence, ConversationId = line.ConversationId, Day = day }
            : null;
    }

    private static async Task<NewTodo?> FormAsync(XamlRoot root, AppHost host, Todo? todo, bool isNew)
    {
        var title = new TextBox { Header = "What needs doing", PlaceholderText = "For example: Send the invoice API fix to QA", MaxLength = 200, Text = todo?.Title ?? "" };
        var detail = new TextBox { Header = "Details (optional)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 140, Text = todo?.Detail ?? "" };
        var owner = new TextBox { Header = "Who does it", Text = todo?.Owner ?? "me", PlaceholderText = "me, or the person you are waiting on" };
        var due = new CalendarDatePicker { Header = "Due (optional)", PlaceholderText = "No due date", FirstDayOfWeek = Windows.Globalization.DayOfWeek.Monday };
        if (todo?.Due is { } d0)
        {
            due.Date = new DateTimeOffset(d0.ToDateTime(TimeOnly.MinValue));
        }

        var priorities = Priorities.Order.Reverse().ToList();
        var priority = new ComboBox { Header = "Priority", ItemsSource = priorities, SelectedIndex = Math.Max(0, priorities.IndexOf(todo?.Priority ?? Priorities.None)), MinWidth = 140 };
        var projects = host.Settings.Notes.Projects.Concat(AlwaysProjects).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!isNew && todo is not null && !projects.Contains(todo.Project, StringComparer.OrdinalIgnoreCase))
        {
            projects.Add(todo.Project);     // a project since removed from Settings stays selectable for this to-do
        }

        var project = new ComboBox
        {
            Header = "Project", ItemsSource = projects, MinWidth = 160,
            SelectedIndex = todo is null ? 0 : Math.Max(0, projects.FindIndex(p => string.Equals(p, todo.Project, StringComparison.OrdinalIgnoreCase))),
        };
        var (remindOn, remindDate, remindTime, remindRow) = ReminderFields(todo?.RemindAt ?? DateTimeOffset.Now.AddHours(1));
        remindOn.IsChecked = todo?.RemindAt is not null;

        var form = new StackPanel { Spacing = 12, MinWidth = 420 };
        form.Children.Add(title);
        form.Children.Add(detail);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(owner);
        row.Children.Add(due);
        form.Children.Add(row);
        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row2.Children.Add(priority);
        row2.Children.Add(project);
        form.Children.Add(row2);
        form.Children.Add(remindOn);
        form.Children.Add(remindRow);

        if (todo is { Evidence: { Length: > 0 } heard })
        {
            form.Children.Add(new TextBlock
            {
                Text = $"Heard: “{heard}”",
                TextWrapping = TextWrapping.Wrap,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                Style = (Style)Application.Current.Resources["SvCaption"],
            });
        }

        var dialog = new ContentDialog
        {
            Title = isNew ? (todo is null ? "Add a to-do" : "Add a to-do from this line") : $"Edit T{todo!.Id}",
            Content = new ScrollViewer { Content = form, MaxHeight = 560 },
            PrimaryButtonText = isNew ? "Add" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = title.Text.Trim().Length > 0,
            XamlRoot = root,
        };
        title.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = title.Text.Trim().Length > 0;
        title.Loaded += (_, _) => title.Focus(FocusState.Programmatic);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        return new NewTodo(title.Text, detail.Text, owner.Text, due.Date is { } d ? DateOnly.FromDateTime(d.Date) : null,
            (string)priority.SelectedItem, (string)project.SelectedItem, remindOn.IsChecked == true ? At(remindDate, remindTime) : null);
    }

    /// <summary>
    /// Ask when to be reminded of a to-do. Returns (true, time) to set, (true, null) to clear, (false, _) when cancelled.
    /// </summary>
    public static async Task<(bool Changed, DateTimeOffset? At)> RemindAsync(XamlRoot root, Todo todo)
    {
        ArgumentNullException.ThrowIfNull(todo);
        var suggested = todo.RemindAt ?? (todo.Due is { } due ? new DateTimeOffset(due.ToDateTime(new TimeOnly(9, 30))) : DateTimeOffset.Now.AddHours(1));
        var (_, date, time, row) = ReminderFields(suggested);
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(new TextBlock { Text = todo.Title, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        form.Children.Add(row);
        form.Children.Add(new TextBlock
        {
            Text = "A Windows notification comes at that time (or as soon as SvaraSaar runs, if it was closed).",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["SvCaption"],
        });
        row.Visibility = Visibility.Visible;
        var dialog = new ContentDialog
        {
            Title = "Remind me",
            Content = form,
            PrimaryButtonText = "Remind me",
            SecondaryButtonText = todo.RemindAt is null ? "" : "No reminder",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => (true, At(date, time)),
            ContentDialogResult.Secondary => (true, null),
            _ => (false, null),
        };
    }

    private static (CheckBox On, DatePicker Date, TimePicker Time, StackPanel Row) ReminderFields(DateTimeOffset suggested)
    {
        var local = suggested.ToLocalTime();
        var on = new CheckBox { Content = "Remind me" };
        var date = new DatePicker { Header = "Day", Date = local.Date };
        var time = new TimePicker { Header = "Time", Time = new TimeSpan(local.Hour, local.Minute / 5 * 5, 0), MinuteIncrement = 5, ClockIdentifier = "24HourClock" };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Visibility = Visibility.Collapsed };
        row.Children.Add(date);
        row.Children.Add(time);
        on.Checked += (_, _) => row.Visibility = Visibility.Visible;
        on.Unchecked += (_, _) => row.Visibility = Visibility.Collapsed;
        return (on, date, time, row);
    }

    private static DateTimeOffset At(DatePicker date, TimePicker time) =>
        new(date.Date.Date + time.Time, TimeZoneInfo.Local.GetUtcOffset(date.Date.Date + time.Time));
}
