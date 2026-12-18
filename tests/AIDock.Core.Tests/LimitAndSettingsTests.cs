using System.Text.Json.Nodes;
using AIDock.Core;

namespace AIDock.Core.Tests;

public sealed class LimitAndSettingsTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 12, 17, 11, 8, 0, DateTimeKind.Local));

    private readonly string _root = Directory.CreateTempSubdirectory("AIDockTests").FullName;
    private string SettingsFile => Path.Combine(_root, "settings.json");
    private StatusLineInstaller Installer => new(SettingsFile, @"C:\Users\me\AppData\Local\AIDock\ClaudeBridge.exe");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static LimitWindow Window(double used, DateTimeOffset reset, DateTimeOffset updated) =>
        new("5시간", used, reset, updated);

    [Fact]
    public void Status_line_limits_survive_save_and_load()
    {
        var reset = Now.AddHours(2).ToUnixTimeSeconds();
        var parsed = ClaudeLimitStore.ParseStatusLine(
            $$$"""{"session_id":"x","rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":{{{reset}}} },"seven_day":null} }""", Now);
        var path = Path.Combine(_root, "limits.json");
        ClaudeLimitStore.Write(path, parsed);
        Assert.Equal(parsed, ClaudeLimitStore.Read(path));
        Assert.Equal(76.5, Assert.Single(parsed).LeftPercent);
    }

    [Fact]
    public void Update_text_marks_values_older_than_a_day()
    {
        Assert.Equal("5분 전 갱신", DisplayText.Updated(Now.AddMinutes(-5), Now));
        Assert.Equal("12/16 11:09 갱신", DisplayText.Updated(Now.AddDays(-1).AddMinutes(1), Now));
        Assert.Equal("12/16 11:08 기준", DisplayText.Updated(Now.AddDays(-1), Now));
    }

    [Fact]
    public void Missing_or_broken_limit_data_means_no_limits()
    {
        Assert.Empty(ClaudeLimitStore.ParseStatusLine("{}", Now));
        var path = Path.Combine(_root, "limits.json");
        Assert.Empty(ClaudeLimitStore.Read(path));
        File.WriteAllText(path, "{\"a\":");
        Assert.Empty(ClaudeLimitStore.Read(path));
        File.WriteAllText(path, "[{\"name\":\"5시간\"}]");
        Assert.Empty(ClaudeLimitStore.Read(path));
    }

    [Fact]
    public void Merge_ignores_stale_values_from_idle_sessions()
    {
        var saved = Window(60, Now.AddHours(2), Now.AddMinutes(-1));
        LimitWindow Merge(LimitWindow incoming) => Assert.Single(ClaudeLimitStore.Merge([saved], [incoming]));

        Assert.Equal(60, Merge(Window(40, Now.AddHours(2), Now)).UsedPercent);
        Assert.Equal(61, Merge(Window(61, Now.AddHours(2), Now)).UsedPercent);
        Assert.Equal(60, Merge(Window(90, Now.AddHours(-3), Now)).UsedPercent);
        Assert.Equal(1, Merge(Window(1, Now.AddHours(5), Now)).UsedPercent);
        Assert.Equal(60, Merge(Window(90, Now.AddMinutes(30), Now.AddMinutes(40))).UsedPercent);
        Assert.Equal(5, Merge(Window(5, Now.AddHours(2), Now.AddMinutes(40))).UsedPercent);
    }

    [Fact]
    public void Install_backs_up_and_keeps_other_settings_then_uninstall_restores()
    {
        const string original = """{"model":"opus","permissions":{"deny":["읽기<금지>"]}}""";
        File.WriteAllText(SettingsFile, original);

        Assert.Equal(StatusLineResult.Done, Installer.Install());
        Assert.Equal(StatusLineResult.NoChange, Installer.Install());
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "*.bak"))));
        var root = JsonNode.Parse(File.ReadAllText(SettingsFile))!;
        Assert.Equal("C:/Users/me/AppData/Local/AIDock/ClaudeBridge.exe", (string?)root["statusLine"]!["command"]);
        Assert.Contains("읽기<금지>", File.ReadAllText(SettingsFile));

        Assert.Equal(StatusLineResult.Done, Installer.Uninstall());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(File.ReadAllText(SettingsFile))));
    }

    [Theory]
    [InlineData("""{"statusLine":{"type":"command","command":"mine"}}""", StatusLineResult.OtherStatusLineExists, StatusLineResult.NoChange)]
    [InlineData("""{"model":"a","model":"b"}""", StatusLineResult.UnreadableSettings, StatusLineResult.UnreadableSettings)]
    [InlineData("""{ // 주석""", StatusLineResult.UnreadableSettings, StatusLineResult.UnreadableSettings)]
    public void Install_never_touches_foreign_or_unreadable_settings(string content, StatusLineResult install, StatusLineResult uninstall)
    {
        File.WriteAllText(SettingsFile, content);
        Assert.Equal(install, Installer.Install());
        Assert.Equal(uninstall, Installer.Uninstall());
        Assert.Equal(content, File.ReadAllText(SettingsFile));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void Install_creates_missing_settings_file()
    {
        Assert.Equal(StatusLineResult.Done, Installer.Install());
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(SettingsFile))!["statusLine"]);
    }

    [Fact]
    public void Display_matches_mockup()
    {
        Assert.Equal(["999", "12.4K", "5.93M", "1.00M"], new long[] { 999, 12_400, 5_930_000, 999_999 }.Select(DisplayText.Tokens));
        Assert.Equal("2시간 10분", DisplayText.Duration(TimeSpan.FromMinutes(130)));
        Assert.Equal("3일 4시간", DisplayText.Duration(TimeSpan.FromHours(76)));
        Assert.Equal("오늘 13:18 초기화", DisplayText.Reset(Now.AddMinutes(130), Now));
        Assert.Equal("12/20 15:08 초기화", DisplayText.Reset(Now.AddHours(76), Now));
        Assert.Equal(["5시간", "7일", "30일", "90분"], new long[] { 300, 10080, 43200, 90 }.Select(DisplayText.WindowName));
        Assert.Equal(("31% 사용", "69% 남음"), (DisplayText.Used(Window(31, Now, Now)), DisplayText.Left(Window(31, Now, Now))));
        Assert.Equal(("100% 사용", "0% 남음"), (DisplayText.Used(Window(104, Now, Now)), DisplayText.Left(Window(104, Now, Now))));
        Assert.Equal(LimitLevel.Warning, DisplayText.Level(Window(80, Now.AddHours(1), Now), Now));
        Assert.Equal(LimitLevel.Critical, DisplayText.Level(Window(95, Now.AddHours(1), Now), Now));
        Assert.Equal(LimitLevel.Expired, DisplayText.Level(Window(10, Now, Now), Now));
    }

    [Fact]
    public void App_settings_round_trip_and_fall_back_to_defaults()
    {
        Assert.Equal(["claude"], AppSettings.Load(SettingsFile).Enabled);
        new AppSettings { SetupDone = true, Enabled = ["codex"], Left = 10 }.Save(SettingsFile);
        var loaded = AppSettings.Load(SettingsFile);
        Assert.True(loaded.SetupDone);
        Assert.Equal(["codex"], loaded.Enabled);
        File.WriteAllText(SettingsFile, "broken");
        Assert.False(AppSettings.Load(SettingsFile).SetupDone);
    }

    [Fact]
    public void Status_line_moves_from_old_bridge_path_only()
    {
        var old = new StatusLineInstaller(SettingsFile, @"C:\Users\me\AppData\Local\DesktopPet\ClaudeBridge.exe");
        old.Install();
        Assert.Equal(StatusLineResult.Done, Installer.ReplaceFrom(@"C:\Users\me\AppData\Local\DesktopPet\ClaudeBridge.exe"));
        var root = JsonNode.Parse(File.ReadAllText(SettingsFile))!;
        Assert.Equal("C:/Users/me/AppData/Local/AIDock/ClaudeBridge.exe", (string?)root["statusLine"]!["command"]);

        // 다른 statusLine은 건드리지 않는다.
        File.WriteAllText(SettingsFile, """{"statusLine":{"type":"command","command":"my-line"}}""");
        Assert.Equal(StatusLineResult.NoChange, Installer.ReplaceFrom(@"C:\Users\me\AppData\Local\DesktopPet\ClaudeBridge.exe"));
    }

    [Fact]
    public void Legacy_settings_copy_once_into_new_folder()
    {
        var oldDir = Path.Combine(_root, "DesktopPet");
        var newDir = Path.Combine(_root, "AIDock");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(oldDir, "tasks.json"), "[]");
        Assert.True(LegacyData.CopyTo(oldDir, newDir));
        Assert.True(File.Exists(Path.Combine(newDir, "tasks.json")));
        Assert.False(LegacyData.CopyTo(oldDir, newDir));
        Assert.False(LegacyData.CopyTo(Path.Combine(_root, "none"), Path.Combine(_root, "other")));
    }
}
