using System.IO;
using System.Text.Json;

namespace WindowAnchor.Services;

// Launcher registration is read from Windows, never mirrored in this file.
internal sealed record Preferences(bool ExitAfterRestore = true, bool StartInTray = false, bool Dark = false, int StartupDesktop = 2)
{
    public bool ShouldExit(bool switched) => ExitAfterRestore && switched;

    public static Preferences Read(string path)
    {
        if (!File.Exists(path)) return new();
        var options = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path))
            ?? throw new InvalidDataException("设置文件为空。");
        return options with { StartupDesktop = options.StartupDesktop is >= 1 and <= 64 ? options.StartupDesktop : 2 };
    }

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
        File.Move(temp, path, true);
    }
}
