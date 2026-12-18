using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIDock.Core;

public enum StatusLineResult { Done, NoChange, OtherStatusLineExists, UnreadableSettings }

/// <summary>Claude Code의 settings.json에 statusLine을 추가하고, 이 앱이 추가한 것만 제거한다.</summary>
public sealed class StatusLineInstaller(string settingsFile, string bridgeExe)
{
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Claude Code는 Windows에서 Git Bash 또는 PowerShell로 실행하므로 양쪽에서 통하는 형태로 만든다.</summary>
    public string Command
    {
        get
        {
            var path = bridgeExe.Replace('\\', '/');
            return path.All(c => char.IsLetterOrDigit(c) || "/:._-".Contains(c))
                ? path
                : $"powershell -NoProfile -Command \"& '{path.Replace("'", "''")}'\"";
        }
    }

    public StatusLineResult Install()
    {
        if (Load() is not { } root)
            return StatusLineResult.UnreadableSettings;
        if (CurrentCommand(root) == Command)
            return StatusLineResult.NoChange;
        if (root["statusLine"] is not null)
            return StatusLineResult.OtherStatusLineExists;
        root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = Command };
        Save(root);
        return StatusLineResult.Done;
    }

    /// <summary>statusLine이 예전 경로의 보조 프로그램을 가리키면 이 경로로 바꾼다. 다른 statusLine은 건드리지 않는다.</summary>
    public StatusLineResult ReplaceFrom(string oldBridgeExe)
    {
        if (Load() is not { } root)
            return StatusLineResult.UnreadableSettings;
        if (CurrentCommand(root) != new StatusLineInstaller(settingsFile, oldBridgeExe).Command)
            return StatusLineResult.NoChange;
        root["statusLine"]!["command"] = Command;
        Save(root);
        return StatusLineResult.Done;
    }

    public StatusLineResult Uninstall()
    {
        if (Load() is not { } root)
            return StatusLineResult.UnreadableSettings;
        if (CurrentCommand(root) != Command)
            return StatusLineResult.NoChange;
        root.Remove("statusLine");
        Save(root);
        return StatusLineResult.Done;
    }

    private static string? CurrentCommand(JsonObject root) =>
        root["statusLine"] is JsonObject line && line["command"] is JsonValue value && value.TryGetValue(out string? text)
            ? text
            : null;

    /// <returns>파일이 없으면 빈 객체. 해석할 수 없거나 주석이 있어 내용을 잃을 수 있으면 null.</returns>
    private JsonObject? Load()
    {
        try
        {
            if (!File.Exists(settingsFile))
                return [];
            var root = JsonNode.Parse(File.ReadAllText(settingsFile)) as JsonObject;
            _ = root?["statusLine"]; // 같은 키가 중복된 파일은 첫 조회 때 예외가 나므로 여기서 걸러낸다.
            return root;
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private void Save(JsonObject root)
    {
        // 설정 파일이 링크면 링크를 유지하고 원본을 고친다.
        var target = File.Exists(settingsFile)
            ? File.ResolveLinkTarget(settingsFile, returnFinalTarget: true)?.FullName ?? settingsFile
            : settingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target))
            File.Copy(target, $"{target}.aidock-{DateTime.Now:yyyyMMddHHmmssfff}.bak");
        var temporary = target + ".aidock.tmp";
        File.WriteAllText(temporary, root.ToJsonString(Indented) + Environment.NewLine);
        File.Move(temporary, target, overwrite: true);
    }
}
