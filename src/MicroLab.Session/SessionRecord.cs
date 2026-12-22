namespace MicroLab.Session;

public sealed record SessionRecord(
    Guid Id,
    string Sample,
    string Operator,
    string Folder,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt = null);

public sealed record StackFrameCleanup(
    IReadOnlyList<string> RemovedFolders,
    IReadOnlyList<string> FailedFolders);

public sealed record RawFileCleanup(int RemovedFiles, IReadOnlyList<string> FailedFiles);

public sealed record SessionEvent(
    Guid Id,
    DateTimeOffset Timestamp,
    string Category,
    string Message,
    string? MethodId = null,
    string? StepId = null);
