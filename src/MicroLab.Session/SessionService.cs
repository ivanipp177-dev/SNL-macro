namespace MicroLab.Session;

/// <summary>Owns the current interactive session and its event journal.</summary>
public sealed class SessionService : IDisposable
{
    public SessionWorkspace? Current { get; private set; }
    public SessionWorkspace? Last { get; private set; }
    public bool IsActive => Current is not null && Current.Record.EndedAt is null;

    public SessionWorkspace Start(string parentFolder, string sample, string operatorName)
    {
        if (IsActive) throw new InvalidOperationException("Сначала завершите текущий сеанс.");
        Current = SessionWorkspace.Create(parentFolder, sample, operatorName);
        return Current;
    }

    public SessionWorkspace StartDaily(string parentFolder, string prefix, DateOnly date, string sample, string operatorName)
    {
        if (IsActive) throw new InvalidOperationException("Сначала завершите текущий сеанс.");
        Current = SessionWorkspace.CreateDaily(parentFolder, prefix, date, sample, operatorName);
        return Current;
    }

    public SessionWorkspace Resume(string folder)
    {
        if (IsActive) throw new InvalidOperationException("Сначала завершите текущий сеанс.");
        Current = SessionWorkspace.Open(folder);
        return Current;
    }

    public void RecordEvent(string category, string message, string? methodId = null, string? stepId = null) =>
        (Current ?? throw new InvalidOperationException("Активный сеанс не создан."))
        .AppendEvent(category, message, methodId, stepId);

    public void End()
    {
        if (Current is { } current)
        {
            current.End();
            Last = current;
            Current = null;
        }
    }

    public void Dispose() => End();
}
