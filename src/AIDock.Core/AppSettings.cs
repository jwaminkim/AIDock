using System.Text.Json;

namespace AIDock.Core;

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public bool SetupDone { get; set; }
    public List<string> Enabled { get; set; } = ["claude"];
    public bool ClaudeLimits { get; set; }
    public bool Collapsed { get; set; }

    /// <summary>위젯 불투명도(%). 20~100</summary>
    public int WidgetOpacity { get; set; } = 100;

    // Claude Code 작업
    public bool Tasks { get; set; } = true;
    public bool NotifyWaiting { get; set; } = true;
    public bool NotifyDone { get; set; } = true;
    public bool NotifyStopped { get; set; } = true;
    public bool Recent { get; set; } = true;

    // 위젯에서 펼쳐 둔 구역
    public bool TasksExpanded { get; set; } = true;
    public bool RecentExpanded { get; set; }
    public bool UsageExpanded { get; set; } = true;

    public double? Left { get; set; }
    public double? Top { get; set; }

    public static AppSettings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // 첫 실행이거나 손상된 경우: 기본값으로 초기 설정 창을 다시 보여준다.
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
        File.Move(temporary, path, overwrite: true);
    }
}
