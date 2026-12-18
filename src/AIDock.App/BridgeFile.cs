using System.IO;

namespace AIDock.App;

internal static class BridgeFile
{
    /// <summary>exe 안에 든 보조 프로그램을 고정된 위치에 푼다. 내용이 같으면 건드리지 않는다.</summary>
    /// <returns>보조 프로그램이 들어 있지 않은 개발용 빌드면 false</returns>
    public static bool Extract(string path)
    {
        using var resource = typeof(BridgeFile).Assembly.GetManifestResourceStream("ClaudeBridge.exe");
        if (resource is null)
            return false;
        if (File.Exists(path) && HasSameContent(resource, path))
            return true;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        resource.Position = 0;
        using (var file = File.Create(temporary))
            resource.CopyTo(file);
        File.Move(temporary, path, overwrite: true);
        return true;
    }

    // 10MB가 넘는 파일이라 통째로 메모리에 올리지 않고 조금씩 비교한다.
    private static bool HasSameContent(Stream expected, string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length != expected.Length)
            return false;
        var (a, b) = (new byte[32 * 1024], new byte[32 * 1024]);
        int count;
        while ((count = expected.ReadAtLeast(a, a.Length, throwOnEndOfStream: false)) > 0)
        {
            if (file.ReadAtLeast(b.AsSpan(0, count), count, throwOnEndOfStream: false) != count
                || !a.AsSpan(0, count).SequenceEqual(b.AsSpan(0, count)))
                return false;
        }
        return true;
    }
}
