using Microsoft.UI.Xaml.Controls;
using SvaraSaar.Core.Model;

namespace SvaraSaar.App.Pages;

public sealed partial class NotesPage : HostPage
{
    private static readonly (string Label, NoteType? Type)[] Filters =
    [
        ("All notes", null), ("Bugs", NoteType.BugExplanation), ("Features", NoteType.FeatureRequirement),
        ("Decisions", NoteType.Decision), ("Open questions", NoteType.Question), ("Good to know", NoteType.Info),
    ];

    private bool _ready;

    public NotesPage()
    {
        InitializeComponent();
        TypeFilter.ItemsSource = Filters.Select(f => f.Label).ToList();
        TypeFilter.SelectedIndex = 0;
        DayPicker.Date = DateTimeOffset.Now;
        _ready = true;
    }

    protected override void Refresh()
    {
        var day = DateOnly.FromDateTime((DayPicker.Date ?? DateTimeOffset.Now).DateTime);
        var type = Filters[Math.Max(0, TypeFilter.SelectedIndex)].Type;
        var notes = Host!.Ui.Notes.ListNotes(day, type).Select(NoteItem.From).ToList();
        NoteList.ItemsSource = notes;
        Empty.Visibility = Show(notes.Count == 0);
    }

    private void OnDayChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (_ready)
        {
            SafeRefresh();
        }
    }

    private void OnFilter(object sender, SelectionChangedEventArgs e)
    {
        if (_ready)
        {
            SafeRefresh();
        }
    }
}
