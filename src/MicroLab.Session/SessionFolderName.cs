using System.Globalization;
using System.IO;

namespace MicroLab.Session;

/// <summary>Имя папки сеанса: префикс, дата и номер сеанса за эту дату.</summary>
public static class SessionFolderName
{
    public static string Next(string parentFolder, string prefix, DateOnly date)
    {
        string stem = Stem(prefix, date);
        int max = 0;
        if (!string.IsNullOrWhiteSpace(parentFolder) && Directory.Exists(parentFolder))
        {
            foreach (string directory in Directory.EnumerateDirectories(parentFolder))
            {
                if (TryReadNumber(Path.GetFileName(directory), stem, out int number) && number > max)
                    max = number;
            }
        }
        return stem + (max + 1).ToString(CultureInfo.InvariantCulture);
    }

    public static IReadOnlyList<(int Number, string Folder)> Matching(string parentFolder, string prefix, DateOnly date)
    {
        var found = new List<(int Number, string Folder)>();
        if (string.IsNullOrWhiteSpace(parentFolder) || !Directory.Exists(parentFolder)) return found;
        string stem = Stem(prefix, date);
        foreach (string directory in Directory.EnumerateDirectories(parentFolder))
        {
            if (TryReadNumber(Path.GetFileName(directory), stem, out int number))
                found.Add((number, directory));
        }
        found.Sort((left, right) => right.Number.CompareTo(left.Number));
        return found;
    }

    public static string Stem(string prefix, DateOnly date) =>
        $"{Sanitize(prefix)}_{date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}_";

    public static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "S";
        char[] invalid = Path.GetInvalidFileNameChars();
        string sanitized = new(value.Trim().Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray());
        sanitized = sanitized.Trim().Trim('.');
        return string.IsNullOrWhiteSpace(sanitized) ? "S" : sanitized;
    }

    private static bool TryReadNumber(string? name, string stem, out int number)
    {
        number = 0;
        if (string.IsNullOrEmpty(name) || name.Length <= stem.Length) return false;
        if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) return false;
        string tail = name[stem.Length..];
        if (tail.Length == 0 || tail.Any(c => !char.IsDigit(c))) return false;
        return int.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
    }
}
