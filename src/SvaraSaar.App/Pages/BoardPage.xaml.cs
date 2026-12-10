using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Core.Model;
using SvaraSaar.Data;
using Windows.ApplicationModel.DataTransfer;

namespace SvaraSaar.App.Pages;

/// <summary>To do / Doing / Blocked / Done. Moving a card changes the to-do and logs it, as your own edit.</summary>
public sealed partial class BoardPage : HostPage
{
    public BoardPage()
    {
        InitializeComponent();
    }

    protected override void Refresh()
    {
        var notes = Host!.Ui.Notes;
        var open = notes.ListTodos(TodoStatus.Open);
        var done = notes.ListTodos(TodoStatus.Done).OrderByDescending(t => t.Id).Take(30).ToList();
        Fill(TodoColumn, TodoHeader, "To do", open.Where(t => t.Stage == TodoStage.Todo));
        Fill(DoingColumn, DoingHeader, "Doing", open.Where(t => t.Stage == TodoStage.Doing));
        Fill(BlockedColumn, BlockedHeader, "Blocked", open.Where(t => t.Stage == TodoStage.Blocked));
        Fill(DoneColumn, DoneHeader, "Done", done);
    }

    private static void Fill(ListView column, TextBlock header, string title, IEnumerable<Todo> todos)
    {
        var items = todos.Select(TodoItem.From).ToList();
        column.ItemsSource = items;
        header.Text = $"{title} ({items.Count})";
    }

    private void OnDragStart(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is TodoItem item)
        {
            e.Data.SetText(item.Id.ToString(CultureInfo.InvariantCulture));
            e.Data.RequestedOperation = DataPackageOperation.Move;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e) => e.AcceptedOperation = DataPackageOperation.Move;

    private async void OnAddTodo(object sender, RoutedEventArgs e)
    {
        if (await TodoDialogs.AddAsync(XamlRoot, Host!).ConfigureAwait(true) is { } input)
        {
            Host!.AddTodoByHand(input);
            SafeRefresh();
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (sender is not ListView column || !e.DataView.Contains(StandardDataFormats.Text))
        {
            return;
        }

        var text = await e.DataView.GetTextAsync();
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return;
        }

        var change = (string)column.Tag switch
        {
            "done" => new TodoChange(Status: TodoStatus.Done),
            "doing" => new TodoChange(Status: TodoStatus.Open, Stage: TodoStage.Doing),
            "blocked" => new TodoChange(Status: TodoStatus.Open, Stage: TodoStage.Blocked),
            _ => new TodoChange(Status: TodoStatus.Open, Stage: TodoStage.Todo),
        };
        Host!.Ui.Notes.UpdateTodo(id, change, null, byUser: true);
        _ = Task.Run(() => Host.SyncTodoStatusAsync(id));   // close or reopen the linked tracker item
        SafeRefresh();
    }

    /// <summary>Right-click (or Shift+F10) on a card: send it to the task tracker.</summary>
    private void OnCardMenu(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: TodoItem item })
        {
            return;
        }

        var tracker = Host!.TaskTracker();
        var send = new MenuFlyoutItem
        {
            Text = tracker is null ? "Send to a tracker (set one up in Settings)" : $"Send to {tracker.Name}",
            IsEnabled = tracker is not null && Host.Ui.Notes.GetTodo(item.Id)?.ExternalId is null,
        };
        send.Click += async (_, _) =>
        {
            try
            {
                var id = await Task.Run(() => Host.SendTodoAsync(item.Id)).ConfigureAwait(true);
                await new ContentDialog { Title = "Sent", Content = $"T{item.Id} is now {id}.", CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
            }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or KeyNotFoundException or TaskCanceledException)
            {
                await new ContentDialog { Title = "Could not send", Content = e.Message, CloseButtonText = "OK", XamlRoot = XamlRoot }.ShowAsync();
            }
        };
        var todo = Host.Ui.Notes.GetTodo(item.Id);
        var followUp = new MenuFlyoutItem
        {
            Text = todo is { IsMine: false } t ? $"Draft a follow-up to {t.Owner}…" : "Draft a follow-up (for to-dos you are waiting on)",
            Icon = new FontIcon { Glyph = "" },
            IsEnabled = todo is { IsMine: false, Status: TodoStatus.Open },
        };
        followUp.Click += async (_, _) =>
        {
            var call = todo!.ConversationId is { } c ? Host.Meeting(c)?.Conversation : null;
            var box = new TextBox
            {
                AcceptsReturn = true, Text = Core.FollowUpDraft.Build(todo, call, Host.Settings.Notes.MyName, DateOnly.FromDateTime(DateTime.Now)),
                TextWrapping = TextWrapping.Wrap, MinHeight = 160, MinWidth = 440,
            };
            var dialog = new ContentDialog
            {
                Title = $"Follow-up to {todo.Owner}", Content = box, PrimaryButtonText = "Copy", CloseButtonText = "Close",
                DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(box.Text.ReplaceLineEndings());
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                Host.Events.Log("follow_up_copied", $"T{todo.Id}");
            }
        };
        var remind = new MenuFlyoutItem
        {
            Text = todo?.RemindAt is { } at ? $"Reminder: {at.ToLocalTime():ddd d MMM, HH:mm}…" : "Remind me…",
            Icon = new FontIcon { Glyph = "" },
            IsEnabled = todo is { Status: TodoStatus.Open },
        };
        remind.Click += async (_, _) =>
        {
            var (changed, when) = await TodoDialogs.RemindAsync(XamlRoot, todo!).ConfigureAwait(true);
            if (changed)
            {
                Host.SetReminder(item.Id, when);
                SafeRefresh();
            }
        };
        var edit = new MenuFlyoutItem { Text = "Edit…", Icon = new FontIcon { Glyph = "" }, IsEnabled = todo is not null };
        edit.Click += (_, _) => _ = EditAsync(item.Id);
        var remove = new MenuFlyoutItem { Text = "Remove…", Icon = new FontIcon { Glyph = "" }, IsEnabled = todo is not null };
        remove.Click += async (_, _) =>
        {
            var confirm = new ContentDialog
            {
                Title = "Remove this to-do?",
                Content = new TextBlock
                {
                    Text = $"“{item.Title}” leaves the board and the lists. It is kept as removed in its history, and re-making the meeting's notes will not bring it back.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };
            if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            {
                Host.DropTodo(item.Id);
                SafeRefresh();
            }
        };
        var menu = new MenuFlyout();
        menu.Items.Add(edit);
        menu.Items.Add(remind);
        menu.Items.Add(followUp);
        menu.Items.Add(send);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(remove);
        // At the pointer for a right-click; beside the card for Shift+F10 or the menu key.
        var card = (FrameworkElement)sender;
        if (args.TryGetPosition(card, out var point))
        {
            menu.ShowAt(card, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        }
        else
        {
            menu.ShowAt(card);
        }

        args.Handled = true;
    }

    /// <summary>Double-click a card to edit it.</summary>
    private void OnCardDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoItem item })
        {
            _ = EditAsync(item.Id);
            e.Handled = true;
        }
    }

    private async Task EditAsync(long id)
    {
        if (Host!.Ui.Notes.GetTodo(id) is { } todo && await TodoDialogs.EditAsync(XamlRoot, Host, todo).ConfigureAwait(true) is { } input)
        {
            Host.EditTodo(id, input);
            SafeRefresh();
        }
    }
}
