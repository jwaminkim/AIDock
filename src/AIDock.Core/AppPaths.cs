namespace AIDock.Core;

public static class AppPaths
{
    private static readonly string User = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string AppData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIDock");

    public static string Settings => Path.Combine(AppData, "settings.json");
    public static string ClaudeLimits => Path.Combine(AppData, "claude-limits.json");
    public static string Bridge => Path.Combine(AppData, "ClaudeBridge.exe");
    public static string Tasks => Path.Combine(AppData, "tasks.json");
    public static string ErrorLog => Path.Combine(AppData, "error.log");

    // 각 도구가 지원하는 위치 변경용 환경 변수를 따른다.
    public static string ClaudeConfig => FromEnvironment("CLAUDE_CONFIG_DIR") ?? Path.Combine(User, ".claude");
    public static string ClaudeSessions => Path.Combine(ClaudeConfig, "sessions");
    public static string ClaudeProjects => Path.Combine(ClaudeConfig, "projects");
    public static string CodexHome => FromEnvironment("CODEX_HOME") ?? Path.Combine(User, ".codex");
    public static string OpenCodeData =>
        Path.Combine(FromEnvironment("XDG_DATA_HOME") ?? Path.Combine(User, ".local", "share"), "opencode");

    private static string? FromEnvironment(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}
