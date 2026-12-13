using System.IO;
using System.Text;

namespace DeskZone.App;

internal static class AppLog
{
    private static readonly object Gate = new();

    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeskZone",
        "logs");

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string context, Exception? exception = null)
    {
        var text = exception is null ? context : $"{context}{Environment.NewLine}{exception}";
        Write("ERROR", text);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                var path = Path.Combine(DirectoryPath, $"deskzone-{DateTime.Now:yyyyMMdd}.log");
                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(path, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Logging must never take the application down.
        }
    }
}
