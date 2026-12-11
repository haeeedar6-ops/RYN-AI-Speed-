using System.IO;

namespace RynSpeed.App;

/// <summary>Arabic/English switch. Text is chosen at the call site: <c>Loc.T("عربي", "English")</c>.</summary>
internal static class Loc
{
    public static bool Arabic { get; set; } = true;

    public static string T(string arabic, string english) => Arabic ? arabic : english;
}

internal static class SettingsStore
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RYN-AI-Speed",
        "settings.txt");

    public static bool LoadArabic()
    {
        try
        {
            return !File.Exists(FilePath) || File.ReadAllText(FilePath).Trim() != "en";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static void Save(bool arabic)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? ".");
            File.WriteAllText(FilePath, arabic ? "ar" : "en");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the language is not worth interrupting the user.
        }
    }
}
