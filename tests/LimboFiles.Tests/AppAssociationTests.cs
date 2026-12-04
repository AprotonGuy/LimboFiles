using LimboFiles.App.Services;

namespace LimboFiles.Tests;

/// <summary>Uses the real Windows file associations of this PC (read-only).</summary>
public class AppAssociationTests
{
    [Fact]
    public void Text_files_have_at_least_one_app_and_a_default()
    {
        var apps = AppAssociations.ForExtension("txt");
        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.True(File.Exists(a.ExePath)));
        Assert.Equal(apps.Count, apps.Select(a => a.ExePath.ToLowerInvariant()).Distinct().Count());
    }

    [Fact]
    public void Unknown_extension_works_and_only_lists_real_programs() =>
        // Windows still offers apps registered for "any file"; they must all exist.
        Assert.All(AppAssociations.ForExtension("limbofiles-nothing-opens-this"), a => Assert.True(File.Exists(a.ExePath)));

    [Fact]
    public void Running_check_recognises_this_process_and_rejects_reused_ids()
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        Assert.True(AppAssociations.IsRunning(me.Id, DateTime.UtcNow));
        Assert.False(AppAssociations.IsRunning(me.Id, me.StartTime.ToUniversalTime().AddHours(-2))); // started long after the session
        Assert.False(AppAssociations.IsRunning(int.MaxValue - 7, DateTime.UtcNow));
    }
}
