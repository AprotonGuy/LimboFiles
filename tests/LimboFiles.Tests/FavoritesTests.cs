using LimboFiles.Core.Model;
using LimboFiles.Core.Settings;

namespace LimboFiles.Tests;

public class FavoritesTests
{
    [Fact]
    public async Task A_star_on_a_stored_item_is_kept_after_a_restart_and_survives_a_rename()
    {
        using var env = new TestEnv();
        var item = (await env.Vault.Import.ImportAsync([env.CreateSource("logo.png")], ImportMode.Copy))[0].Item!;
        Assert.False(item.IsFavorite);

        env.Vault.Items.SetFavorite(item.Id, true);
        Assert.True((await env.Vault.Rename.RenameStoredAsync(item.Id, "logo-final.png")).Renamed);

        var reopened = env.Reopen().Items.Get(item.Id)!;
        Assert.True(reopened.IsFavorite);
        Assert.False(reopened.IsPinned); // separate from pins

        env.Vault.Items.SetFavorite(item.Id, false);
        Assert.False(env.Vault.Items.Get(item.Id)!.IsFavorite);
    }

    [Fact]
    public void Stars_on_files_shown_from_a_folder_are_saved_in_the_settings()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.OutsideDir, "draft.txt");
        env.Vault.Settings.Save(new LimboSettings { FavoritePaths = [path] });

        Assert.Equal([path], env.Reopen().Settings.Load().FavoritePaths);
    }

    [Fact]
    public void Favorites_groups_with_their_members_and_open_state_are_kept_after_a_restart()
    {
        using var env = new TestEnv();
        var path = Path.Combine(env.OutsideDir, "draft.txt");
        env.Vault.Settings.Save(new LimboSettings
        {
            FavoriteGroups = [new FavoriteGroup("Work", [FavoriteKeys.ForItem("abc"), FavoriteKeys.ForPath(path)]), new FavoriteGroup("Old", [], Collapsed: true)],
        });

        var groups = env.Reopen().Settings.Load().FavoriteGroups;
        Assert.Equal(["Work", "Old"], groups.Select(g => g.Name));
        Assert.Equal(["id:abc", "path:" + path], groups[0].Members);
        Assert.False(groups[0].Collapsed);
        Assert.True(groups[1].Collapsed);
    }

    [Fact]
    public void Moving_a_favourite_puts_it_in_exactly_one_group_or_none()
    {
        IReadOnlyList<FavoriteGroup> groups = [new("A", []), new("B", ["id:1"])];

        groups = FavoriteKeys.Move(groups, "id:1", "a"); // names match without minding capitals
        Assert.Equal(["id:1"], groups[0].Members);
        Assert.Empty(groups[1].Members);

        groups = FavoriteKeys.Move(groups, "id:1", null);
        Assert.All(groups, g => Assert.Empty(g.Members));
    }

    [Fact]
    public void Paths_in_groups_match_like_windows_and_follow_a_rename()
    {
        Assert.True(FavoriteKeys.Same(@"path:C:\Down\Photo.PNG", @"path:c:\down\photo.png"));
        Assert.True(FavoriteKeys.Same(@"path:C:\Down\Sub\", @"path:C:\Down\Sub"));
        Assert.False(FavoriteKeys.Same("id:ab", "id:AB"));

        IReadOnlyList<FavoriteGroup> groups = [new("A", [@"path:C:\Down\old.txt", "id:2"])];
        groups = FavoriteKeys.Replace(groups, @"path:c:\down\OLD.txt", @"path:C:\Down\new.txt");
        Assert.Equal([@"path:C:\Down\new.txt", "id:2"], groups[0].Members);
    }

    [Fact]
    public void Group_names_must_be_filled_in_short_and_unique()
    {
        IReadOnlyList<FavoriteGroup> groups = [new("Work", [])];
        Assert.NotNull(FavoriteKeys.GroupNameProblem("", groups));
        Assert.NotNull(FavoriteKeys.GroupNameProblem("   ", groups));
        Assert.NotNull(FavoriteKeys.GroupNameProblem(new string('x', 61), groups));
        Assert.NotNull(FavoriteKeys.GroupNameProblem("work", groups));
        Assert.Null(FavoriteKeys.GroupNameProblem("work", groups, except: "Work")); // renaming it to other capitals
        Assert.Null(FavoriteKeys.GroupNameProblem(" Photos ", groups));
    }
}
