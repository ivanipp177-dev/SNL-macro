using System.IO;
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
