using System.Globalization;
using System.Text;

namespace Aquitera.GameBooster.Core.Logging;

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? ex = null);
}

/// <summary>Thread-safe text logger with size-based rotation (app.log, app.1.log ... app.N.log).</summary>
public sealed class RotatingFileLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly int _maxFiles;

    public RotatingFileLogger(string path, long maxBytes = 1_048_576, int maxFiles = 5)
    {
        _path = path;
        _maxBytes = maxBytes;
        _maxFiles = maxFiles;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");

    private void Write(string level, string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} [{level}] {message}{Environment.NewLine}");
        lock (_gate)
        {
            try
            {
                RotateIfNeeded();
                File.AppendAllText(_path, line, Encoding.UTF8);
            }
            catch (IOException)
            {
                // Logging must never crash the app.
            }
        }
    }

    private void RotateIfNeeded()
    {
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length < _maxBytes) return;

        string Numbered(int n) => Path.Combine(info.DirectoryName!,
            $"{Path.GetFileNameWithoutExtension(_path)}.{n}{Path.GetExtension(_path)}");

        var oldest = Numbered(_maxFiles);
        if (File.Exists(oldest)) File.Delete(oldest);
        for (var i = _maxFiles - 1; i >= 1; i--)
        {
            var src = Numbered(i);
            if (File.Exists(src)) File.Move(src, Numbered(i + 1));
        }
        File.Move(_path, Numbered(1));
    }
}
