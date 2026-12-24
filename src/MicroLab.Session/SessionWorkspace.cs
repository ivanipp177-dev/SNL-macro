using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace MicroLab.Session;

/// <summary>A persisted folder containing session metadata and an append-only event journal.</summary>
public sealed class SessionWorkspace
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly JsonSerializerOptions EventJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly System.Text.UTF8Encoding Utf8WithoutBom = new(false);
    private readonly object _sync = new();
    private readonly string _metadataPath;
    private readonly string _eventsPath;
    private readonly List<SessionEvent> _events = [];

    private SessionWorkspace(SessionRecord record)
    {
        Record = record;
        _metadataPath = Path.Combine(record.Folder, "session.json");
        _eventsPath = Path.Combine(record.Folder, "events.jsonl");
    }

    public SessionRecord Record { get; private set; }
    public IReadOnlyList<SessionEvent> Events
    {
        get { lock (_sync) return _events.ToArray(); }
    }

    public event EventHandler<SessionEvent>? EventAdded;

    public static SessionWorkspace Create(string parentFolder, string sample, string operatorName)
    {
        if (string.IsNullOrWhiteSpace(sample)) throw new ArgumentException("Укажите образец.", nameof(sample));
        if (string.IsNullOrWhiteSpace(operatorName)) throw new ArgumentException("Укажите оператора.", nameof(operatorName));
        if (string.IsNullOrWhiteSpace(parentFolder)) throw new ArgumentException("Укажите папку сеансов.", nameof(parentFolder));

        string parent = Path.GetFullPath(parentFolder.Trim());
        Directory.CreateDirectory(parent);
        DateTimeOffset now = DateTimeOffset.Now;
        string baseName = $"{now:yyyyMMdd_HHmmss}_{Sanitize(sample)}";
        string folder = Path.Combine(parent, baseName);
        for (int suffix = 2; Directory.Exists(folder); suffix++)
            folder = Path.Combine(parent, $"{baseName}_{suffix}");
        Directory.CreateDirectory(folder);

        var workspace = new SessionWorkspace(new SessionRecord(Guid.NewGuid(), sample.Trim(), operatorName.Trim(),
            folder, now));
        workspace.SaveRecord();
        workspace.AppendEvent("session", $"Сеанс создан. Образец: {workspace.Record.Sample}; оператор: {workspace.Record.Operator}.");
        return workspace;
    }

    /// <summary>Создать сеанс в папке «префикс_дата_номер» внутри родительской папки пользователя.</summary>
    public static SessionWorkspace CreateDaily(string parentFolder, string prefix, DateOnly date, string sample, string operatorName)
    {
        if (string.IsNullOrWhiteSpace(sample)) throw new ArgumentException("Укажите образец.", nameof(sample));
        if (string.IsNullOrWhiteSpace(operatorName)) throw new ArgumentException("Укажите оператора.", nameof(operatorName));
        if (string.IsNullOrWhiteSpace(parentFolder)) throw new ArgumentException("Укажите папку сеансов.", nameof(parentFolder));

        string parent = Path.GetFullPath(parentFolder.Trim());
        Directory.CreateDirectory(parent);
        string stem = SessionFolderName.Stem(prefix, date);
        string firstName = SessionFolderName.Next(parent, prefix, date);
        int firstNumber = int.Parse(firstName[stem.Length..], CultureInfo.InvariantCulture);
        for (int number = firstNumber; number < firstNumber + 1000; number++)
        {
            string folderName = stem + number.ToString(CultureInfo.InvariantCulture);
            string folder = Path.Combine(parent, folderName);
            if (Directory.Exists(folder)) continue;
            Directory.CreateDirectory(folder);
            var workspace = new SessionWorkspace(new SessionRecord(Guid.NewGuid(), sample.Trim(), operatorName.Trim(),
                folder, DateTimeOffset.Now));
            workspace.SaveRecord();
            workspace.AppendEvent("session",
                $"Сеанс создан. Папка: {folderName}; образец: {workspace.Record.Sample}; оператор: {workspace.Record.Operator}.");
            return workspace;
        }
        throw new IOException($"Не удалось создать папку сеанса с префиксом «{stem}».");
    }

    /// <summary>Последняя непустая папка сеанса этого пользователя за дату.</summary>
    public static string? FindLatestNonEmpty(string parentFolder, string prefix, DateOnly date, string operatorName)
    {
        foreach ((int _, string folder) in SessionFolderName.Matching(parentFolder, prefix, date))
        {
            if (!HasContent(folder)) continue;
            SessionRecord? record = TryReadRecord(folder);
            if (record is null) continue;
            if (!string.Equals(record.Operator, operatorName, StringComparison.OrdinalIgnoreCase)) continue;
            return folder;
        }
        return null;
    }

    public static SessionWorkspace Open(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Укажите папку сеанса.", nameof(folder));
        string fullFolder = Path.GetFullPath(folder.Trim());
        SessionRecord record = TryReadRecord(fullFolder)
            ?? throw new FileNotFoundException("В папке нет описания сеанса.", Path.Combine(fullFolder, "session.json"));
        if (!string.Equals(Path.GetFullPath(record.Folder), fullFolder, StringComparison.OrdinalIgnoreCase))
            record = record with { Folder = fullFolder };
        var workspace = new SessionWorkspace(record);
        workspace.LoadStoredEvents();
        if (workspace.Record.EndedAt is not null)
        {
            workspace.Record = workspace.Record with { EndedAt = null };
            workspace.SaveRecord();
        }
        workspace.AppendEvent("session", "Сеанс продолжен.");
        return workspace;
    }

    public static bool HasContent(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
        return Directory.EnumerateFileSystemEntries(folder).Any();
    }

    /// <summary>Удаляет временные RAW-стеки EDF из других сеансов этого пользователя. Готовые снимки не трогает.</summary>
    public static StackFrameCleanup DeleteOtherStackFrames(string parentFolder, string operatorName, string? keepFolder)
    {
        var removed = new List<string>();
        var failed = new List<string>();
        if (string.IsNullOrWhiteSpace(parentFolder) || !Directory.Exists(parentFolder))
            return new StackFrameCleanup(removed, failed);
        string? keep = string.IsNullOrWhiteSpace(keepFolder) ? null : Path.GetFullPath(keepFolder);
        foreach (string directory in Directory.EnumerateDirectories(parentFolder))
        {
            string full = Path.GetFullPath(directory);
            if (keep is not null && string.Equals(full, keep, StringComparison.OrdinalIgnoreCase))
                continue;
            SessionRecord? record = TryReadRecord(full);
            if (record is null || !string.Equals(record.Operator, operatorName, StringComparison.OrdinalIgnoreCase))
                continue;
            string stacks = Path.Combine(full, "EDF_Stacks");
            if (!Directory.Exists(stacks)) continue;
            try
            {
                Directory.Delete(stacks, recursive: true);
                removed.Add(stacks);
            }
            catch (IOException)
            {
                failed.Add(stacks);
            }
            catch (UnauthorizedAccessException)
            {
                failed.Add(stacks);
            }
        }
        return new StackFrameCleanup(removed, failed);
    }

    /// <summary>Удаляет только RAW-кадры из EDF_Stacks. В режиме всех сессий затрагивает только записи указанного оператора.</summary>
    public static RawFileCleanup DeleteEdfRawFiles(string parentFolder, string operatorName,
        string? currentSessionFolder, bool allSessions)
    {
        int removed = 0;
        var failed = new List<string>();
        if (string.IsNullOrWhiteSpace(parentFolder))
            return new RawFileCleanup(removed, failed);

        string? current = string.IsNullOrWhiteSpace(currentSessionFolder)
            ? null
            : Path.GetFullPath(currentSessionFolder);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (allSessions && Directory.Exists(parentFolder))
        {
            foreach (string directory in Directory.EnumerateDirectories(parentFolder))
            {
                string full = Path.GetFullPath(directory);
                SessionRecord? record = TryReadRecord(full);
                if (record is not null && string.Equals(record.Operator, operatorName, StringComparison.OrdinalIgnoreCase))
                    targets.Add(full);
            }
        }
        else if (current is not null)
        {
            targets.Add(current);
        }
        else
        {
            targets.Add(Path.GetFullPath(parentFolder));
        }
        if (allSessions && current is not null) targets.Add(current);

        foreach (string folder in targets)
        {
            string stacks = Path.Combine(folder, "EDF_Stacks");
            if (!Directory.Exists(stacks)) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(stacks, "*.raw", SearchOption.AllDirectories).ToArray(); }
            catch (IOException) { failed.Add(stacks); continue; }
            catch (UnauthorizedAccessException) { failed.Add(stacks); continue; }
            foreach (string file in files)
            {
                try { File.Delete(file); removed++; }
                catch (IOException) { failed.Add(file); }
                catch (UnauthorizedAccessException) { failed.Add(file); }
            }
        }
        return new RawFileCleanup(removed, failed);
    }

    private static SessionRecord? TryReadRecord(string folder)
    {
        string path = Path.Combine(folder, "session.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void LoadStoredEvents()
    {
        lock (_sync)
        {
            _events.Clear();
            _events.AddRange(ReadEventsUnlocked());
        }
    }

    public SessionEvent AppendEvent(string category, string message, string? methodId = null, string? stepId = null)
    {
        if (string.IsNullOrWhiteSpace(category)) throw new ArgumentException("Укажите категорию события.", nameof(category));
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("Текст события не может быть пустым.", nameof(message));

        var entry = new SessionEvent(Guid.NewGuid(), DateTimeOffset.Now, category.Trim(), message.Trim(), methodId, stepId);
        lock (_sync)
        {
            _events.Add(entry);
            EnsureTrailingNewline(_eventsPath);
            File.AppendAllText(_eventsPath,
                JsonSerializer.Serialize(entry, EventJsonOptions) + Environment.NewLine, Utf8WithoutBom);
        }
        EventAdded?.Invoke(this, entry);
        return entry;
    }

    public IReadOnlyList<SessionEvent> ReadEvents()
    {
        lock (_sync) return ReadEventsUnlocked();
    }

    private List<SessionEvent> ReadEventsUnlocked()
    {
        if (!File.Exists(_eventsPath)) return [];
        string json = File.ReadAllText(_eventsPath, Encoding.UTF8);
        if (json.Length > 0 && json[0] == '\uFEFF') json = json[1..];

        var result = new List<SessionEvent>();
        int position = 0;
        while (position < json.Length)
        {
            int recordStart = json.IndexOf('{', position);
            if (recordStart < 0) break;
            int recordEnd = FindObjectEnd(json, recordStart);
            if (recordEnd >= 0 && TryParseEvent(json[recordStart..(recordEnd + 1)], out SessionEvent? entry))
            {
                result.Add(entry);
                position = recordEnd + 1;
            }
            else
            {
                // A truncated or malformed record (for example, after a crash without a trailing
                // newline) may swallow the next event. Resume from the next '{' after its start.
                position = recordStart + 1;
            }
        }
        return result;
    }

    private static int FindObjectEnd(string text, int start)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;
        for (int i = start; i < text.Length; i++)
        {
            char current = text[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (current == '\\') escaped = true;
                else if (current == '\"') inString = false;
                continue;
            }

            if (current == '\"') inString = true;
            else if (current == '{') depth++;
            else if (current == '}' && --depth == 0) return i;
        }
        return -1;
    }

    private static bool TryParseEvent(string recordJson, [NotNullWhen(true)] out SessionEvent? entry)
    {
        entry = null;
        try
        {
            SessionEvent? parsed = JsonSerializer.Deserialize<SessionEvent>(recordJson);
            if (parsed is null || parsed.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(parsed.Category) || parsed.Message is null)
                return false;
            entry = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ensures the next appended record starts on its own line even if the previous write was cut off
    /// (for example, by a crash) before its trailing newline.
    /// </summary>
    private static void EnsureTrailingNewline(string path)
    {
        if (!File.Exists(path)) return;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length == 0) return;
        stream.Seek(-1, SeekOrigin.End);
        if (stream.ReadByte() == '\n') return;
        stream.Seek(0, SeekOrigin.End);
        byte[] newline = Encoding.UTF8.GetBytes(Environment.NewLine);
        stream.Write(newline, 0, newline.Length);
    }

    public void End()
    {
        lock (_sync)
        {
            if (Record.EndedAt is not null) return;
            Record = Record with { EndedAt = DateTimeOffset.Now };
            SaveRecord();
        }
        AppendEvent("session", "Сеанс завершён.");
    }

    private void SaveRecord()
    {
        string tempPath = _metadataPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(Record, JsonOptions));
        File.Move(tempPath, _metadataPath, overwrite: true);
    }

    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string sanitized = new(value.Trim().Where(c => !invalid.Contains(c) && !char.IsControl(c)).ToArray());
        sanitized = string.Join('_', sanitized.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        return string.IsNullOrWhiteSpace(sanitized) ? "sample" : sanitized;
    }
}
