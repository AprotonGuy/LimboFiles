using LimboFiles.Core.Data;

namespace LimboFiles.Tests;

/// <summary>Favourite apps ("Open in" buttons) and LIMBOFILES' own default app per file type.</summary>
public class FavouriteAppsTests
{
    private const string Illustrator = @"C:\Program Files\Adobe\Adobe Illustrator 2025\Support Files\Contents\Windows\Illustrator.exe";
    private const string Photoshop = @"C:\Program Files\Adobe\Adobe Photoshop 2025\Photoshop.exe";
    private const string Blender = @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe";

    [Fact]
    public void Favourites_keep_their_order_and_survive_a_restart()
    {
        using var env = new TestEnv();
        var sessions = env.Vault.Sessions;
        sessions.AddFavourite(Illustrator, "Illustrator");
        sessions.AddFavourite(Photoshop, "Photoshop");
        sessions.AddFavourite(Blender, "Blender");
        sessions.AddFavourite(Illustrator, "Adobe Illustrator"); // adding again keeps its place, refreshes the name

        sessions.SetFavouriteOrder([Blender, Illustrator]);
        var reopened = env.Reopen().Sessions.GetFavourites();

        Assert.Equal([Blender, Illustrator, Photoshop], reopened.Select(f => f.AppPath));
        Assert.Equal("Adobe Illustrator", reopened[1].AppName);
    }

    [Fact]
    public void Default_types_move_between_apps_and_removing_a_favourite_returns_them_to_windows()
    {
        using var env = new TestEnv();
        var sessions = env.Vault.Sessions;
        sessions.AddFavourite(Illustrator, "Illustrator");
        sessions.AddFavourite(Photoshop, "Photoshop");

        sessions.SetDefaultExtensions(Illustrator, "Illustrator", [".AI", "eps", "*.svg", "not valid!", "eps"]);
        sessions.SetDefaultExtensions(Photoshop, "Photoshop", ["psd", "svg"]); // takes .svg over from Illustrator

        Assert.Equal(["ai", "eps"], sessions.GetDefaultExtensions(Illustrator));
        Assert.Equal(["psd", "svg"], sessions.GetDefaultExtensions(Photoshop));
        Assert.Equal(Photoshop, sessions.GetPreference("svg")!.AppPath);

        sessions.SetDefaultExtensions(Illustrator, "Illustrator", ["ai"]); // .eps goes back to Windows' default
        Assert.Null(sessions.GetPreference("eps"));

        sessions.RemoveFavourite(Photoshop);
        Assert.Null(sessions.GetPreference("psd"));
        Assert.Equal(Illustrator, Assert.Single(sessions.GetFavourites()).AppPath);
        Assert.Equal(Illustrator, sessions.GetPreference("ai")!.AppPath);
    }

    [Theory]
    [InlineData(".EPS", "eps")]
    [InlineData("  *.Blend ", "blend")]
    [InlineData("tar.gz", null)]
    [InlineData("", null)]
    [InlineData("../exe", null)]
    public void File_types_are_normalised_and_odd_input_is_ignored(string input, string? expected) =>
        Assert.Equal(expected, SessionRepository.NormalizeExtension(input));

    [Fact]
    public void Older_vaults_get_the_favourites_table_on_upgrade()
    {
        using var env = new TestEnv();
        Assert.True(LimboDatabase.CurrentSchemaVersion >= 5);
        env.Vault.Sessions.AddFavourite(Blender, "Blender");
        Assert.Single(env.Reopen().Sessions.GetFavourites());
    }
}
