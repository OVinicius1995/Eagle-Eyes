using System.Globalization;

namespace EagleEyes.Core;

public static class RecordingFiles
{
    public static string GetFileName(DateTime savedAt) =>
        "EagleEyes-" + savedAt.ToString("dd-MM-yyyy - HH'h'mm'm'ss's'", CultureInfo.GetCultureInfo("pt-BR"));

    public static string? FindLatest(string outputDirectory)
    {
        var directory = new DirectoryInfo(outputDirectory);
        if (!directory.Exists) return null;

        return directory.EnumerateFiles("EagleEyes-*.mp4")
            .MaxBy(file => (file.LastWriteTimeUtc, file.CreationTimeUtc, file.Name))?.FullName;
    }
}
