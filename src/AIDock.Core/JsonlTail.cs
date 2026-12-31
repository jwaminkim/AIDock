using System.Buffers;

namespace AIDock.Core;

/// <summary>JSONL 파일에서 지난번 이후 추가된, 줄바꿈까지 기록된 줄만 읽는다.</summary>
internal sealed class JsonlTail
{
    private long _offset;
    private long _length = -1;

    /// <param name="onRestart">파일이 줄어들어 처음부터 다시 읽기 전에 호출된다.</param>
    public void Read(string path, Action onRestart, Action<ReadOnlyMemory<byte>> onLine)
    {
        // 커지거나 줄지 않은 파일은 열지 않는다.
        if (new FileInfo(path).Length == _length)
            return;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1);
        var length = stream.Length;
        if (length < _offset)
        {
            _offset = 0;
            onRestart();
        }
        stream.Position = _offset;
        _offset += ReadLines(stream, onLine, includeLastLine: false);
        _length = length;
    }

    /// <returns>처리한 바이트 수</returns>
    public static long ReadLines(Stream stream, Action<ReadOnlyMemory<byte>> onLine, bool includeLastLine) =>
        ReadLines(stream, line =>
        {
            onLine(line);
            return true;
        }, includeLastLine);

    /// <param name="onLine">false를 반환하면 더 읽지 않는다.</param>
    /// <returns>처리한 바이트 수</returns>
    public static long ReadLines(Stream stream, Func<ReadOnlyMemory<byte>, bool> onLine, bool includeLastLine)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
        try
        {
            long consumed = 0;
            var filled = 0;
            while (true)
            {
                if (filled == buffer.Length)
                {
                    var bigger = ArrayPool<byte>.Shared.Rent(buffer.Length * 2);
                    buffer.AsSpan(0, filled).CopyTo(bigger);
                    ArrayPool<byte>.Shared.Return(buffer);
                    buffer = bigger;
                }

                var read = stream.Read(buffer, filled, buffer.Length - filled);
                if (read == 0)
                    break;

                var scanFrom = filled;
                filled += read;
                var lineStart = 0;
                int newline;
                while ((newline = buffer.AsSpan(scanFrom, filled - scanFrom).IndexOf((byte)'\n')) >= 0)
                {
                    var end = scanFrom + newline;
                    if (!onLine(buffer.AsMemory(lineStart, end - lineStart)))
                        return consumed + end + 1;
                    lineStart = scanFrom = end + 1;
                }

                consumed += lineStart;
                buffer.AsSpan(lineStart, filled - lineStart).CopyTo(buffer);
                filled -= lineStart;
            }

            if (includeLastLine && filled > 0)
            {
                onLine(buffer.AsMemory(0, filled));
                consumed += filled;
            }
            return consumed;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
