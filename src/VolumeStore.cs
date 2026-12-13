using System.Globalization;

namespace ClaudeFm;

static class VolumeStore
{
    static readonly string? FilePath = Folder() is { } folder
        ? Path.Combine(folder, "claudefm", "volume")
        : null;

    static string? Folder()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrEmpty(folder) ? null : folder;
    }

    /// <summary>Returns the volume saved by an earlier run, from 0 to 1, or null when none is saved or the file cannot be read.</summary>
    public static float? Load()
    {
        if (FilePath == null)
            return null;
        try
        {
            var text = File.ReadAllText(FilePath).Trim();
            return
                float.TryParse(
                    text,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var volume
                ) && volume is >= 0 and <= 1
                ? volume
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Saves the volume for the next run. Returns false when it cannot be written.</summary>
    public static bool Save(float volume)
    {
        if (FilePath == null)
            return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, volume.ToString("0.00", CultureInfo.InvariantCulture));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
