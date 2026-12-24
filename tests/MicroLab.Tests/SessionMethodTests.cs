using System.IO;
using System.Text;
using System.Text.Json;
using MicroLab.Hardware.Abstractions;
using MicroLab.Methods.Abstractions;
using MicroLab.Session;

namespace MicroLab.Tests;

public sealed class SessionMethodTests
{
    [Fact]
    public void SessionPersistsMetadataAndAppendOnlyEventJournal()
    {
        string parent = Helpers.TempDir();
        var workspace = SessionWorkspace.Create(parent, "Sample A", "Operator B");
        workspace.AppendEvent("note", "Microscope warmed up.");
        workspace.End();

        Assert.StartsWith(parent, workspace.Record.Folder);
        Assert.Equal("Sample A", workspace.Record.Sample);
        Assert.Equal("Operator B", workspace.Record.Operator);
        Assert.NotNull(workspace.Record.EndedAt);
        Assert.True(File.Exists(Path.Combine(workspace.Record.Folder, "session.json")));
        Assert.True(File.Exists(Path.Combine(workspace.Record.Folder, "events.jsonl")));
        Assert.Equal(3, workspace.ReadEvents().Count);
    }

    [Fact]
    public void SessionJournalReadsLegacyIndentedRecordsAndContinuesWithCompactJsonl()
    {
        string parent = Helpers.TempDir();
        var created = SessionWorkspace.Create(parent, "Sample", "Operator");
        string path = Path.Combine(created.Record.Folder, "events.jsonl");
        var first = new SessionEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, "note", "legacy one");
        var second = new SessionEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, "note", "legacy two");
        var indented = new JsonSerializerOptions { WriteIndented = true };
        string legacy = JsonSerializer.Serialize(first, indented) + Environment.NewLine +
            JsonSerializer.Serialize(second, indented) + Environment.NewLine;
        File.WriteAllText(path, legacy, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var reopened = SessionWorkspace.Open(created.Record.Folder);
        Assert.Contains(reopened.ReadEvents(), item => item.Message == "legacy one");
        Assert.Contains(reopened.ReadEvents(), item => item.Message == "legacy two");
        reopened.AppendEvent("note", "new compact event");

        Assert.Contains(reopened.ReadEvents(), item => item.Message == "new compact event");
        string finalLine = File.ReadLines(path).Last(line => !string.IsNullOrWhiteSpace(line));
        using JsonDocument parsed = JsonDocument.Parse(finalLine);
        Assert.Equal("new compact event", parsed.RootElement.GetProperty("Message").GetString());
    }

    [Fact]
    public void SessionJournalSkipsCorruptedRecordAndContinuesReadingLaterEvents()
    {
        string parent = Helpers.TempDir();
        var created = SessionWorkspace.Create(parent, "Sample", "Operator");
        string path = Path.Combine(created.Record.Folder, "events.jsonl");
        var before = new SessionEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, "note", "before corruption");
        var after = new SessionEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, "note", "after corruption");
        string corruptedMultiline = """
            {
              "Id": "truncated",
              "Message": "unfinished"
            """;
        File.WriteAllText(path,
            JsonSerializer.Serialize(before) + Environment.NewLine +
            """{"invalid": }""" + Environment.NewLine + corruptedMultiline +
            JsonSerializer.Serialize(after) + Environment.NewLine);

        var reopened = SessionWorkspace.Open(created.Record.Folder);

        Assert.Contains(reopened.ReadEvents(), item => item.Message == "before corruption");
        Assert.Contains(reopened.ReadEvents(), item => item.Message == "after corruption");
    }

    [Fact]
    public void SessionJournalAppendAfterCrashTruncatedRecordStartsOnNewLine()
    {
        string parent = Helpers.TempDir();
        var created = SessionWorkspace.Create(parent, "Sample", "Operator");
        string path = Path.Combine(created.Record.Folder, "events.jsonl");
        var before = new SessionEvent(Guid.NewGuid(), DateTimeOffset.UtcNow, "note", "before crash");
        File.WriteAllText(path,
            JsonSerializer.Serialize(before) + Environment.NewLine +
            """{"Id":"00000000-0000-0000-0000-000000000001","Message":"cut off""");

        var reopened = SessionWorkspace.Open(created.Record.Folder);
        reopened.AppendEvent("note", "after crash");

        IReadOnlyList<SessionEvent> events = reopened.ReadEvents();
        Assert.Contains(events, item => item.Message == "before crash");
        Assert.Contains(events, item => item.Message == "Сеанс продолжен.");
        Assert.Contains(events, item => item.Message == "after crash");
        string[] lines = File.ReadAllLines(path);
        Assert.EndsWith("\"cut off", lines[1], StringComparison.Ordinal);
        Assert.All(lines.Skip(2), line => JsonDocument.Parse(line).Dispose());
    }

    [Fact]
    public void NewSessionJournalIsCompactUtf8WithoutBom()
    {
        string parent = Helpers.TempDir();
        var workspace = SessionWorkspace.Create(parent, "Sample", "Operator");
        workspace.AppendEvent("note", "one line");
        string path = Path.Combine(workspace.Record.Folder, "events.jsonl");
        byte[] bytes = File.ReadAllBytes(path);

        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        string[] lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.False(line.Contains(Environment.NewLine, StringComparison.Ordinal)));
        Assert.All(lines, line => JsonDocument.Parse(line).Dispose());
    }

    [Fact]
    public void DailySessionFolderUsesPrefixDateAndNextNumber()
    {
        string parent = Helpers.TempDir();
        var date = new DateOnly(2026, 12, 16);
        Assert.Equal("Lab_20261216_1", SessionFolderName.Next(parent, "Lab", date));

        Directory.CreateDirectory(Path.Combine(parent, "Lab_20261216_1"));
        Directory.CreateDirectory(Path.Combine(parent, "Lab_20261216_2"));
        Directory.CreateDirectory(Path.Combine(parent, "Lab_20261215_9"));
        Directory.CreateDirectory(Path.Combine(parent, "Other_20261216_4"));
        Directory.CreateDirectory(Path.Combine(parent, "Lab_20261216_2_extra"));
        Assert.Equal("Lab_20261216_3", SessionFolderName.Next(parent, " Lab ", date));

        var first = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Ivan P.");
        var second = SessionWorkspace.CreateDaily(parent, "Lab", date, "Методика", "Ivan P.");
        Assert.Equal(Path.Combine(parent, "Lab_20261216_3"), first.Record.Folder);
        Assert.Equal(Path.Combine(parent, "Lab_20261216_4"), second.Record.Folder);
        Assert.Equal("Ivan P.", first.Record.Operator);
        Assert.True(File.Exists(Path.Combine(first.Record.Folder, "session.json")));
    }

    [Fact]
    public void ReopeningTodaySessionSkipsEmptyFoldersAndOtherUsers()
    {
        string parent = Helpers.TempDir();
        var date = new DateOnly(2026, 12, 16);
        Directory.CreateDirectory(Path.Combine(parent, "Lab_20261216_1"));
        var own = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Ivan P.");
        own.End();
        var other = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Other User");
        File.WriteAllText(Path.Combine(other.Record.Folder, "image.png"), "x");

        Assert.Equal(own.Record.Folder, SessionWorkspace.FindLatestNonEmpty(parent, "Lab", date, "ivan p."));
        Assert.Null(SessionWorkspace.FindLatestNonEmpty(parent, "Lab", date, "Nobody"));

        var resumed = SessionWorkspace.Open(own.Record.Folder);
        Assert.Null(resumed.Record.EndedAt);
        Assert.Contains(resumed.ReadEvents(), entry => entry.Message == "Сеанс продолжен.");
    }

    [Fact]
    public void NewSessionDeletesOnlyOtherUsersRawStacks()
    {
        string parent = Helpers.TempDir();
        var date = new DateOnly(2026, 12, 18);
        var previous = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Ivan P.");
        var other = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Other User");
        var current = SessionWorkspace.CreateDaily(parent, "Lab", date, "Сеанс", "Ivan P.");
        string previousStacks = Path.Combine(previous.Record.Folder, "EDF_Stacks", "EDF_20261218_120000_000");
        string otherStacks = Path.Combine(other.Record.Folder, "EDF_Stacks");
        string currentStacks = Path.Combine(current.Record.Folder, "EDF_Stacks");
        Directory.CreateDirectory(previousStacks);
        Directory.CreateDirectory(otherStacks);
        Directory.CreateDirectory(currentStacks);
        File.WriteAllText(Path.Combine(previousStacks, "frame_0001.raw"), "raw");
        File.WriteAllText(Path.Combine(previous.Record.Folder, "EDF_Result_20261218.png"), "png");
        File.WriteAllText(Path.Combine(otherStacks, "frame_0001.raw"), "raw");
        File.WriteAllText(Path.Combine(currentStacks, "frame_0001.raw"), "raw");

        var cleanup = SessionWorkspace.DeleteOtherStackFrames(parent, "ivan p.", current.Record.Folder);

        Assert.Single(cleanup.RemovedFolders);
        Assert.Empty(cleanup.FailedFolders);
        Assert.False(Directory.Exists(Path.Combine(previous.Record.Folder, "EDF_Stacks")));
        Assert.True(File.Exists(Path.Combine(previous.Record.Folder, "EDF_Result_20261218.png")));
        Assert.True(File.Exists(Path.Combine(otherStacks, "frame_0001.raw")));
        Assert.True(File.Exists(Path.Combine(currentStacks, "frame_0001.raw")));
    }

    [Fact]
    public void ManualMethodRunTracksChecklistProgress()
    {
        var method = new TestMethod();
        var run = new ManualMethodRun(method);
        int changes = 0;
        run.ProgressChanged += (_, _) => changes++;

        run.SetStepCompleted("step-1", true);
        Assert.True(run.IsStepCompleted("step-1"));
        Assert.Equal(1, run.CompletedCount);
        Assert.True(run.IsCompleted);
        Assert.Equal(1, changes);
        Assert.Throws<ArgumentException>(() => run.SetStepCompleted("unknown", true));
    }

    [Fact]
    public async Task ManualHardwareAdapterDoesNotClaimToControlTheDevice()
    {
        IHardwareActionAdapter adapter = new ManualHardwareActionAdapter();
        var result = await adapter.ExecuteAsync(new HardwareActionRequest("focus", "Вручную уточните фокус."));
        Assert.Equal(HardwareActionDisposition.RequiresOperator, result.Disposition);
        Assert.Contains("Вручную", result.Message);
    }

    private sealed class TestMethod : IMicroscopeMethod
    {
        public string Id => "test.manual";
        public string Name => "Test";
        public string Summary => "Test method";
        public IReadOnlyList<MethodStepDefinition> Steps { get; } =
        [new("step-1", "Step", "Summary", ["Instruction"] )];
    }
}
