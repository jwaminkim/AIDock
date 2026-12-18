namespace AIDock.Core;

/// <summary>예전 이름(DesktopPet) 때 쓰던 저장 폴더의 설정을 새 폴더로 옮긴다.</summary>
public static class LegacyData
{
    private static readonly string[] Files = ["settings.json", "tasks.json", "claude-limits.json"];

    public static string OldAppData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopPet");

    /// <summary>새 폴더에 설정이 없고 예전 폴더가 있으면 설정 파일을 복사한다.</summary>
    /// <returns>복사했으면 true</returns>
    public static bool CopyTo(string oldDirectory, string newDirectory)
    {
        if (!Directory.Exists(oldDirectory) || File.Exists(Path.Combine(newDirectory, "settings.json")))
            return false;
        Directory.CreateDirectory(newDirectory);
        foreach (var name in Files)
        {
            var from = Path.Combine(oldDirectory, name);
            if (File.Exists(from))
                File.Copy(from, Path.Combine(newDirectory, name), overwrite: true);
        }
        return true;
    }
}
