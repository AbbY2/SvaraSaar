using SvaraSaar.Core.Models;
using SvaraSaar.Core.Settings;
using SvaraSaar.Data;

namespace SvaraSaar.Tests;

public sealed class BuiltInNotesTests
{
    [Fact]
    public void Built_in_engine_and_model_survive_a_settings_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), "svarasaar-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = new SvaraSaarSettings();
            SettingsFile.Save(path, s with { Notes = s.Notes with { Engine = NotesEngine.BuiltIn, BuiltInModel = "qwen3.5-4b" } });
            Assert.Contains("\"builtIn\"", File.ReadAllText(path), StringComparison.Ordinal);
            var back = SettingsFile.Load(path);
            Assert.Equal(NotesEngine.BuiltIn, back.Notes.Engine);
            Assert.Equal("qwen3.5-4b", back.Notes.BuiltInModel);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_default_model_is_offered_first_and_unknown_aliases_fall_back_to_it()
    {
        Assert.Equal(new NotesSettings().BuiltInModel, BuiltInModels.All[0].Alias);
        Assert.Equal(BuiltInModels.All[0], BuiltInModels.Find("no-such-model"));
        Assert.All(BuiltInModels.All, m => Assert.Equal("Apache-2.0", m.License));
        Assert.Equal(BuiltInModels.All.Count, BuiltInModels.All.Select(m => m.Alias).Distinct().Count());
    }
}

public sealed class BackoffTests
{
    [Fact]
    public void Waits_double_after_each_failure_up_to_the_limit()
    {
        var five = TimeSpan.FromMinutes(5);
        var max = TimeSpan.FromHours(2);
        Assert.Equal(TimeSpan.Zero, Core.Backoff.After(0, five, max));
        Assert.Equal(five, Core.Backoff.After(1, five, max));
        Assert.Equal(TimeSpan.FromMinutes(10), Core.Backoff.After(2, five, max));
        Assert.Equal(TimeSpan.FromMinutes(80), Core.Backoff.After(5, five, max));
        Assert.Equal(max, Core.Backoff.After(6, five, max));
        Assert.Equal(max, Core.Backoff.After(500, five, max));
    }
}
