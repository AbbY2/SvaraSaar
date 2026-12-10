using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SvaraSaar.App.Pages;

/// <summary>
/// Base for every page: gives access to the app host and calls <see cref="Refresh"/> when the page loads
/// and (at most twice a second) whenever the pipeline reports a change.
/// </summary>
public partial class HostPage : Page
{
    private bool _pending;

    public HostPage()
    {
        Loaded += (_, _) =>
        {
            if (Host is not null)
            {
                Host.Changed += OnChanged;
            }

            SafeRefresh();
        };
        Unloaded += (_, _) =>
        {
            if (Host is not null)
            {
                Host.Changed -= OnChanged;
            }
        };
    }

    protected static AppHost? Host => App.Host;

    /// <summary>Re-read data and update the page. Runs on the UI thread.</summary>
    protected virtual void Refresh()
    {
    }

    /// <summary>True for pages that should follow live changes (transcript, status); others refresh on load only.</summary>
    protected virtual bool FollowsLiveChanges => false;

    protected void SafeRefresh()
    {
        if (Host is null)
        {
            return;
        }

        try
        {
            Refresh();
        }
#pragma warning disable CA1031 // A page that fails to read must show the error, not crash the app.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Core.AppLog.Error($"{GetType().Name} could not load", e);
            // The dialog itself can fail (page gone, window hidden, another dialog open): never let that end the app.
            if (XamlRoot is { } root)
            {
                UiGuard.Run("page error dialog", () =>
                    _ = new ContentDialog { Title = "Could not load this page", Content = e.Message, CloseButtonText = "OK", XamlRoot = root }.ShowAsync());
            }
        }
    }

    protected void OnUi(Action action) => DispatcherQueue.Enqueue(GetType().Name, action);

    private void OnChanged(object? sender, EventArgs e)
    {
        if (!FollowsLiveChanges || _pending)
        {
            return;
        }

        _pending = true;
        DispatcherQueue.Enqueue(DispatcherQueuePriority.Low, GetType().Name + " live refresh", async () =>
        {
            await Task.Delay(500).ConfigureAwait(true);
            _pending = false;
            SafeRefresh();
        });
    }

    protected static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ a transcript line's menu (Today, Meetings)

    /// <summary>"Add as a to-do…" on a line (the menu item's Tag is the line): the drafted form, then the to-do.</summary>
    protected async Task AddTodoFromLineAsync(object sender)
    {
        if (sender is not FrameworkElement { Tag: Data.TranscriptLine line } || Host is not { } host || XamlRoot is not { } root)
        {
            return;
        }

        try
        {
            if (await TodoDialogs.FromLineAsync(root, host, line).ConfigureAwait(true) is { } input)
            {
                host.AddTodoByHand(input);
                SafeRefresh();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error("to-do from a line failed", e);
        }
    }

    /// <summary>
    /// "Name this voice…" on a line (the clicked element's Tag is the line): a name for the voice, with the names already
    /// known as suggestions. A name someone already has joins that person, and the form says so before saving.
    /// Returns true when a name was saved.
    /// </summary>
    protected async Task<bool> NameVoiceAsync(object sender)
    {
        if (sender is not FrameworkElement { Tag: Data.TranscriptLine line } || Host is not { } host || XamlRoot is not { } root)
        {
            return false;
        }

        try
        {
            if (line.SpeakerId is not { } voice)
            {
                await new ContentDialog
                {
                    Title = "No voice to name", XamlRoot = root, CloseButtonText = "OK",
                    Content = "This line has no voice attached (telling voices apart is off in Settings, or the line was too short).",
                }.ShowAsync();
                return false;
            }

            var people = host.Ui.Speakers.People(0);
            var current = people.FirstOrDefault(p => p.Id == voice)?.Name ?? line.Speaker;
            var box = new AutoSuggestBox
            {
                Header = "Name", PlaceholderText = "For example: Priya", MinWidth = 320,
                Text = current.StartsWith("Voice ", StringComparison.Ordinal) ? "" : current,
            };
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SvCaption"] };
            var form = new StackPanel { Spacing = 10 };
            form.Children.Add(new TextBlock
            {
                Text = $"“{(line.Text.Length > 160 ? line.Text[..160] + "…" : line.Text)}”",
                TextWrapping = TextWrapping.Wrap, FontStyle = Windows.UI.Text.FontStyle.Italic,
            });
            form.Children.Add(box);
            form.Children.Add(note);
            var dialog = new ContentDialog
            {
                Title = $"Who is {current}?", Content = form, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false, XamlRoot = root,
            };

            void Update()
            {
                var name = box.Text.Trim();
                var same = host.Ui.Speakers.SameName(voice, name);
                dialog.IsPrimaryButtonEnabled = name.Length is > 0 and <= 60 && !name.Equals(current, StringComparison.Ordinal);
                dialog.PrimaryButtonText = same is null ? "Save" : $"Join {same.Name}";
                note.Text = same is not null
                    ? $"{same.Name} is already known: this voice joins {same.Name}, with all its lines, and notes and to-dos that said “{current}”."
                    : $"Every line of this voice, and notes and to-dos that said “{current}”, will say {(name.Length > 0 ? name : "the new name")}.";
            }

            box.TextChanged += (s, e) =>
            {
                if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                {
                    var typed = s.Text.Trim();
                    s.ItemsSource = typed.Length == 0 ? null
                        : people.Where(p => p.Id != voice && p.Name.Contains(typed, StringComparison.OrdinalIgnoreCase)).Select(p => p.Name).Take(8).ToList();
                }

                Update();
            };
            box.SuggestionChosen += (s, e) => s.Text = (string)e.SelectedItem;
            box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
            Update();
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return false;
            }

            var (named, merged) = host.Ui.Speakers.NameVoice(voice, box.Text.Trim(), host.Settings.Speakers.MyName);
            host.Events.Log("voice_named", merged ? $"#{voice} joined #{named.Id}" : $"#{voice} named");
            host.NotifyChanged();
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Core.AppLog.Error("naming a voice failed", e);
            return false;
        }
    }

    /// <summary>Star or unstar a line (the clicked element's Tag is the line). Returns true when something changed.</summary>
    protected static bool ToggleStar(object sender)
    {
        if (sender is not FrameworkElement { Tag: Data.TranscriptLine line } || Host is not { } host)
        {
            return false;
        }

        try
        {
            var starred = host.Ui.Conversations.ToggleHighlight(line.Id);
            host.Events.Log(starred ? "line_starred" : "line_unstarred", $"line {line.Id}");
            host.NotifyChanged();
            return true;
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            Core.AppLog.Error("starring a line failed", e);
            return false;
        }
    }

    private static readonly Microsoft.UI.Xaml.Input.RightTappedEventHandler LineRightTapped = (sender, e) =>
    {
        if (sender is FrameworkElement row && row.ContextFlyout is Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase menu)
        {
            menu.ShowAt(row, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(row) });
            e.Handled = true;
        }
    };

    /// <summary>
    /// A transcript row's menu opens from anywhere on the row. Its selectable text eats the right-click, so the row's
    /// own ContextFlyout only opened from the caption; listening to handled right-taps too fixes that.
    /// </summary>
    /// <summary>
    /// Keeps a page's centred column (the ScrollViewer's content, with a MaxWidth) as wide as the window allows.
    /// With Stretch and a MaxWidth, WinUI centres by the content's natural width but draws it at the MaxWidth, so
    /// the column started too far right and was cut off (Insights). A set width centres exactly.
    /// </summary>
#pragma warning disable CA1822 // XAML event handlers must be instance methods
    protected void OnColumnHostSizeChanged(object sender, SizeChangedEventArgs e)
#pragma warning restore CA1822
    {
        if (sender is ScrollViewer { Content: FrameworkElement column } && e.NewSize.Width > 0)
        {
            column.HorizontalAlignment = HorizontalAlignment.Center;
            column.Width = Math.Min(column.MaxWidth, e.NewSize.Width);
        }
    }

#pragma warning disable CA1822 // XAML event handlers must be instance methods
    protected void OnLineRowLoaded(object sender, RoutedEventArgs e)
#pragma warning restore CA1822
    {
        if (sender is UIElement row)
        {
            row.RemoveHandler(UIElement.RightTappedEvent, LineRightTapped);
            row.AddHandler(UIElement.RightTappedEvent, LineRightTapped, handledEventsToo: true);
        }
    }

    /// <summary>"Copy line": who said it, when, and what.</summary>
    protected static void CopyLine(object sender)
    {
        if (sender is FrameworkElement { Tag: Data.TranscriptLine line })
        {
            var who = line.Speaker.Length > 0 ? line.Speaker : line.Source == Core.Model.AudioSourceKind.Me ? "Me" : "Call";
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText($"[{line.At.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)} {who}] {line.Text}");
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    /// <summary>
    /// Show these items, but leave the list alone when they are the same as before. Pages that follow live changes
    /// refresh up to twice a second; replacing a list each time would throw away the row being clicked or ticked.
    /// </summary>
    protected static void ShowItems<T>(ItemsControl list, List<T> items)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (list.ItemsSource is List<T> shown && shown.SequenceEqual(items))
        {
            return;
        }

        list.ItemsSource = items;
    }
}
