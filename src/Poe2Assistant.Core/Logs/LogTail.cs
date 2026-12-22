using System.Text;

namespace Poe2Assistant.Core.Logs;

/// <summary>
/// Follows Client.txt like `tail -f`: starts at the current end (history is not replayed), returns complete new
/// lines, restarts from the top if the file shrinks (rotated or truncated). Never locks the game out of its log.
/// </summary>
public sealed class LogTail(string path)
{
    long _pos = -1;
    readonly StringBuilder _partial = new();
    readonly Decoder _decoder = Encoding.UTF8.GetDecoder(); // keeps a multi-byte char split across reads

    public string Path => path;

    public IReadOnlyList<string> ReadNew()
    {
        FileStream fs;
        try { fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException) { return []; }

        using (fs)
        {
            var len = fs.Length;
            if (_pos < 0) { _pos = len; return []; }
            if (len < _pos) { _pos = 0; _partial.Clear(); _decoder.Reset(); }
            if (len == _pos) return [];

            fs.Seek(_pos, SeekOrigin.Begin);
            var bytes = new byte[len - _pos];
            var read = fs.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            _pos += read;
            var chars = new char[_decoder.GetCharCount(bytes, 0, read)];
            _decoder.GetChars(bytes, 0, read, chars, 0);
            _partial.Append(chars);
        }

        var text = _partial.ToString();
        var cut = text.LastIndexOf('\n');
        if (cut < 0) return [];
        _partial.Clear().Append(text, cut + 1, text.Length - cut - 1);
        return text[..cut].Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    }
}
