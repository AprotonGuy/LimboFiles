using System.Text;
using LimboFiles.Core.Model;
using LimboFiles.Core.Settings;
using LimboFiles.Core.Vector;

namespace LimboFiles.Tests;

public class StepCCoreTests
{
    // ---------- SVG sanitizer ----------

    private static SvgSanitizer.Result Clean(string svg) =>
        SvgSanitizer.Sanitize(new MemoryStream(Encoding.UTF8.GetBytes(svg)));

    [Fact]
    public void Scripts_handlers_and_foreign_content_are_removed()
    {
        var result = Clean("""
            <svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)">
              <script>alert('x')</script>
              <foreignObject><iframe src="https://evil.example"/></foreignObject>
              <circle cx="5" cy="5" r="4" onclick="steal()" fill="red"/>
            </svg>
            """);

        Assert.DoesNotContain("script", result.Svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onload", result.Svg);
        Assert.DoesNotContain("onclick", result.Svg);
        Assert.DoesNotContain("foreignObject", result.Svg);
        Assert.Contains("circle", result.Svg);
        Assert.True(result.RemovedCount >= 4);
    }

    [Fact]
    public void External_references_are_dropped_but_internal_and_embedded_ones_kept()
    {
        var result = Clean("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink">
              <defs><linearGradient id="g"/></defs>
              <image href="https://tracker.example/pixel.png" width="1" height="1"/>
              <image xlink:href="file:///C:/Windows/win.ini"/>
              <use href="other.svg#part"/>
              <use href="#g"/>
              <image href="data:image/png;base64,iVBORw0KGgo=" width="1" height="1"/>
              <rect style="fill:url(https://evil.example/x)" width="1" height="1"/>
              <rect style="fill:url(#g)" width="1" height="1"/>
              <style>@import url(https://evil.example/a.css); .a{fill:url(http://x/y)}</style>
            </svg>
            """);

        Assert.DoesNotContain("tracker.example", result.Svg);
        Assert.DoesNotContain("win.ini", result.Svg);
        Assert.DoesNotContain("other.svg", result.Svg);
        Assert.DoesNotContain("evil.example", result.Svg);
        Assert.DoesNotContain("http://x", result.Svg);
        Assert.Contains("href=\"#g\"", result.Svg);
        Assert.Contains("data:image/png", result.Svg);
        Assert.Contains("url(#g)", result.Svg);
    }

    [Fact]
    public void Dtd_entities_xxe_and_billion_laughs_are_refused()
    {
        const string xxe = """
            <?xml version="1.0"?>
            <!DOCTYPE svg [<!ENTITY secret SYSTEM "file:///C:/Windows/win.ini">]>
            <svg xmlns="http://www.w3.org/2000/svg"><text>&secret;</text></svg>
            """;
        const string laughs = """
            <?xml version="1.0"?>
            <!DOCTYPE lolz [<!ENTITY lol "lol"><!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">]>
            <svg xmlns="http://www.w3.org/2000/svg"><text>&lol2;</text></svg>
            """;

        Assert.Throws<InvalidDataException>(() => Clean(xxe));
        Assert.Throws<InvalidDataException>(() => Clean(laughs));
    }

    [Fact]
    public void Non_svg_xml_is_refused() =>
        Assert.Throws<InvalidDataException>(() => Clean("<html><body>hi</body></html>"));

    // ---------- Settings ----------

    [Fact]
    public void Settings_round_trip_and_defaults_are_safe()
    {
        using var env = new TestEnv();
        var store = env.Vault.Settings;

        var defaults = store.Load();
        Assert.False(defaults.AutoCleanupEnabled);
        Assert.Equal("Q", defaults.QuickMenuKey);
        Assert.Equal("Ctrl+Alt+L", defaults.GlobalHotkey); // background quick menu is on by default (v0.2.6)
        Assert.True(defaults.KeepRunningInTray);
        Assert.Equal(ImportMode.Copy, defaults.DefaultDropMode);

        store.Save(defaults with { AutoCleanupEnabled = true, AutoCleanupDays = 14, GlobalHotkey = "Ctrl+Shift+Space", IsListView = true, Sort = ItemSort.LargestFirst });
        var loaded = env.Reopen().Settings.Load();

        Assert.True(loaded.AutoCleanupEnabled);
        Assert.Equal(14, loaded.AutoCleanupDays);
        Assert.Equal("Ctrl+Shift+Space", loaded.GlobalHotkey);
        Assert.True(loaded.IsListView);
        Assert.Equal(ItemSort.LargestFirst, loaded.Sort);
        Assert.False(File.Exists(env.Paths.SettingsPath + ".tmp"));
    }

    [Fact]
    public void Old_settings_get_the_background_quick_menu_once_and_later_choices_are_kept()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.Paths.SettingsDir);

        // Saved by v0.2.5 or older: tray off, no shortcut.
        File.WriteAllText(env.Paths.SettingsPath, """{ "Version": 1, "GlobalHotkey": null, "KeepRunningInTray": false, "AutoCleanupDays": 14 }""");
        var migrated = env.Vault.Settings.Load();
        Assert.Equal(2, migrated.Version);
        Assert.Equal("Ctrl+Alt+L", migrated.GlobalHotkey);
        Assert.True(migrated.KeepRunningInTray);
        Assert.Equal(14, migrated.AutoCleanupDays);

        // A custom shortcut chosen before survives the upgrade.
        File.WriteAllText(env.Paths.SettingsPath, """{ "Version": 1, "GlobalHotkey": "Ctrl+Shift+Space" }""");
        Assert.Equal("Ctrl+Shift+Space", env.Vault.Settings.Load().GlobalHotkey);

        // After the upgrade, switching the shortcut and the tray off stays off.
        env.Vault.Settings.Save(migrated with { GlobalHotkey = null, KeepRunningInTray = false });
        var reloaded = env.Reopen().Settings.Load();
        Assert.Null(reloaded.GlobalHotkey);
        Assert.False(reloaded.KeepRunningInTray);
    }

    [Fact]
    public void Damaged_settings_file_falls_back_to_defaults_and_is_kept()
    {
        using var env = new TestEnv();
        File.WriteAllText(env.Paths.SettingsPath, "{ this is not json");

        var settings = env.Vault.Settings.Load();

        Assert.False(settings.AutoCleanupEnabled);
        Assert.True(File.Exists(env.Paths.SettingsPath + ".bad"));
    }

    // ---------- Auto-cleanup ----------

    [Fact]
    public async Task Cleanup_is_off_by_default_and_never_touches_pinned_or_recent_items()
    {
        using var env = new TestEnv();
        var old = (await env.Vault.Import.ImportAsync([env.CreateSource("old.png", seed: 1)], ImportMode.Copy))[0].Item!;
        var pinned = (await env.Vault.Import.ImportAsync([env.CreateSource("pinned.png", seed: 2)], ImportMode.Copy))[0].Item!;
        var recent = (await env.Vault.Import.ImportAsync([env.CreateSource("recent.png", seed: 3)], ImportMode.Copy))[0].Item!;
        env.Vault.Items.SetPinned(pinned.Id, true);
        var future = DateTime.UtcNow.AddDays(40); // old and pinned are now 40 days old…
        var settings = new LimboSettings();

        Assert.Empty(env.Vault.Cleanup.FindExpired(settings, future)); // off by default

        var on = settings with { AutoCleanupEnabled = true, AutoCleanupDays = 30 };
        var expired = env.Vault.Cleanup.FindExpired(on, future);
        Assert.Equal(new[] { old.Id, recent.Id }.Order(), expired.Select(i => i.Id).Order()); // all three are "old" at +40 days, pinned excluded
        Assert.Empty(env.Vault.Cleanup.FindExpired(on, DateTime.UtcNow.AddDays(10)));

        env.Vault.Items.SetPinned(recent.Id, true); // pinned between listing and deleting
        var result = await env.Vault.Cleanup.DeleteAsync(expired);

        Assert.Equal(1, result.Deleted);
        Assert.Null(env.Vault.Items.Get(old.Id));
        Assert.NotNull(env.Vault.Items.Get(pinned.Id));
        Assert.NotNull(env.Vault.Items.Get(recent.Id));
        Assert.True(File.Exists(Path.Combine(env.SourceDir, "old.png")), "Cleanup never touches files outside LIMBOFILES.");
    }
}
