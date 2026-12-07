using System.Text.Json;

namespace Freetime.Core;

public static class FreetimeSdk
{
    public const string Name = "Freetime Core";
}

public sealed record FreetimeAppInfo(string PackageName, string VersionName,
                                     long VersionCode);

public abstract record FreetimeResult<T>
{
    private FreetimeResult()
    {
    }
    public sealed record Success(T Value) : FreetimeResult<T>;
    public sealed record Error(Exception Exception) : FreetimeResult<T>;
}

public enum ThemeMode
{
    System,
    Light,
    Dark,
    Oled,
    AutoTime
}
public enum BrowserMode
{
    External,
    InApp
}

public sealed record FreetimePreferencesState(
    ThemeMode ThemeMode = ThemeMode.AutoTime,
    BrowserMode BrowserMode = BrowserMode.External, int DarkHour = 19,
    int LightHour = 7, bool ReduceMotion = false,
    bool ReduceTransparency = false, bool HighContrast = false,
    bool FloatingBottomNavigationGlassEnabled = true);

public sealed class FreetimePreferences(string filePath)
{
    private readonly JsonFile<FreetimePreferencesState> file =
        new(filePath, () => new());

    public FreetimePreferencesState Read() => file.Read();

    public FreetimePreferencesState Update(
        Func<FreetimePreferencesState, FreetimePreferencesState> transform) =>
        file.Update(state =>
                    {
                        var updated = transform(state);
                        if (updated.DarkHour is < 0 or > 23 ||
                            updated.LightHour is < 0 or > 23)
                            throw new ArgumentOutOfRangeException(
                                nameof(transform),
                                "Theme hours must be between 0 and 23.");
                        return updated;
                    });

    public void Reset() => file.Update(
        _ => new());
}

internal sealed class JsonFile<T>(string path, Func<T> create)
    where T : class
{
    private readonly string fullPath = Path.GetFullPath(path);
    private static readonly object Gate = new();

    public T Read()
    {
        lock (Gate)
        {
            try
            {
                using var stream = File.OpenRead(fullPath);
                return JsonSerializer.Deserialize<T>(stream) ??
                       throw new JsonException("Settings cannot be null.");
            }
            catch (FileNotFoundException)
            {
                return create();
            }
            catch (DirectoryNotFoundException)
            {
                return create();
            }
        }
    }

    public T Update(Func<T, T> transform)
    {
        lock (Gate)
        {
            var value = transform(Read());
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var temp = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew,
                                                   FileAccess.Write))
                    JsonSerializer.Serialize(stream, value);
                File.Move(temp, fullPath, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
            return value;
        }
    }
}
