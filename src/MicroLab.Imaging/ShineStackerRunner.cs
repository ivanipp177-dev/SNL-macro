using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using MicroLab.Core;

namespace MicroLab.Imaging;

public sealed record ShineStackerProgress(
    int Percent,
    string Phase,
    string Message,
    int Completed,
    int Total);

/// <summary>
/// Launches the optional Shine Stacker Python API adapter as a separate process.
/// The third-party package is resolved from the selected Python environment.
/// </summary>
public static class ShineStackerRunner
{
    private static readonly TimeSpan MaximumRunTime = TimeSpan.FromMinutes(30);
    private static readonly Regex AnsiEscape = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\))|\u009B[0-?]*[ -/]*[@-~]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex BareAnsiColor = new(@"\[(?:\d{1,3}(?:;\d{1,3})*)m",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed record WorkerResult(
        int Width,
        int Height,
        int Stride,
        string Format,
        int FrameCount,
        int FramesUsed,
        int ReferenceFrameIndex,
        string RawFile,
        string OutputFile,
        string Engine,
        List<EdfProcessingStageTiming>? StageTimings);

    /// <summary>Run the Shine Stacker workflow without changing or deleting the original RAW stack.</summary>
    public static async Task<EdfStackedImage> StackAsync(
        string? savedStackDirectory,
        IReadOnlyList<EdfCaptureFrame> frames,
        string cameraId,
        string cameraName,
        string pythonExecutable,
        string workerScript,
        IProgress<ShineStackerProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count < 2)
            throw new InvalidOperationException("Для Shine Stacker нужно не менее двух кадров EDF.");
        ArgumentException.ThrowIfNullOrWhiteSpace(workerScript);
        if (!File.Exists(workerScript))
            throw new FileNotFoundException("Не найден адаптер Shine Stacker, поставляемый с приложением.", workerScript);

        string tempParent = Path.GetTempPath();
        if (!string.IsNullOrWhiteSpace(savedStackDirectory) && Directory.Exists(savedStackDirectory))
        {
            string? savedStackParent = Path.GetDirectoryName(Path.GetFullPath(savedStackDirectory));
            if (!string.IsNullOrWhiteSpace(savedStackParent) && Directory.Exists(savedStackParent))
                tempParent = savedStackParent;
        }

        string workDirectory = Path.Combine(tempParent, ".microlab-shine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);
        string? inputStackDirectory = IsUsableStackDirectory(savedStackDirectory)
            ? Path.GetFullPath(savedStackDirectory!)
            : null;

        try
        {
            if (inputStackDirectory is null)
            {
                string temporaryInputParent = Path.Combine(workDirectory, "source");
                inputStackDirectory = EdfCaptureStore.Save(
                    temporaryInputParent, cameraId, cameraName, frames);
            }

            string resultJson = Path.Combine(workDirectory, "result.json");
            string progressJson = Path.Combine(workDirectory, "progress.json");
            string python = string.IsNullOrWhiteSpace(pythonExecutable) ? "python" : pythonExecutable.Trim();
            var startInfo = new ProcessStartInfo
            {
                FileName = python,
                WorkingDirectory = workDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(Path.GetFullPath(workerScript));
            startInfo.ArgumentList.Add("--input-stack");
            startInfo.ArgumentList.Add(inputStackDirectory);
            startInfo.ArgumentList.Add("--work-dir");
            startInfo.ArgumentList.Add(workDirectory);
            startInfo.ArgumentList.Add("--result-json");
            startInfo.ArgumentList.Add(resultJson);
            startInfo.ArgumentList.Add("--progress-json");
            startInfo.ArgumentList.Add(progressJson);
            startInfo.Environment["PYTHONUNBUFFERED"] = "1";
            startInfo.Environment["QT_QPA_PLATFORM"] = "offscreen";

            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            try
            {
                if (!process.Start())
                    throw new InvalidOperationException("Не удалось запустить Python для Shine Stacker.");
            }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                throw new InvalidOperationException(
                    $"Не удалось запустить Python «{python}». Выберите python.exe из окружения, где установлен Shine Stacker.", ex);
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(MaximumRunTime);
            Task progressMonitor = MonitorProgressAsync(progressJson, progress, timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch { /* preserve timeout/cancellation */ }
                if (cancellationToken.IsCancellationRequested) throw;
                throw new TimeoutException($"Обработка Shine Stacker превысила {MaximumRunTime.TotalMinutes:0} минут.");
            }
            finally
            {
                if (!timeout.IsCancellationRequested) timeout.Cancel();
                try { await progressMonitor.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                // Keep stderr last: the Python traceback is written there, while verbose
                // progress/log output commonly fills stdout and must not push the cause out of view.
                string stdoutTail = CleanConsoleOutput(Tail(stdout, 2000));
                string stderrTail = CleanConsoleOutput(Tail(stderr, 6000));
                var errorSections = new List<string>();
                if (!string.IsNullOrWhiteSpace(stdoutTail))
                    errorSections.Add("Вывод worker (последние строки):" + Environment.NewLine + stdoutTail);
                if (!string.IsNullOrWhiteSpace(stderrTail))
                    errorSections.Add("Ошибка / traceback (последние строки):" + Environment.NewLine + stderrTail);
                string details = string.Join(Environment.NewLine + Environment.NewLine, errorSections);
                throw new InvalidOperationException(
                    $"Shine Stacker завершился с кодом {process.ExitCode}.\n{details}");
            }
            if (!File.Exists(resultJson))
                throw new InvalidOperationException("Shine Stacker завершился без файла описания результата.");

            WorkerResult result = JsonSerializer.Deserialize<WorkerResult>(
                await File.ReadAllTextAsync(resultJson, cancellationToken).ConfigureAwait(false), JsonOptions)
                ?? throw new InvalidOperationException("Не удалось прочитать описание результата Shine Stacker.");
            if (result.Width <= 0 || result.Height <= 0 || result.Stride < checked(result.Width * 3) ||
                !string.Equals(result.Format, "Bgr24", StringComparison.OrdinalIgnoreCase) ||
                result.FrameCount != frames.Count || result.FramesUsed < 1 || result.FramesUsed > frames.Count ||
                result.ReferenceFrameIndex < 0 || result.ReferenceFrameIndex >= frames.Count)
                throw new InvalidOperationException("Shine Stacker вернул неподдерживаемые размеры, формат или сведения о кадрах.");
            if (Path.GetFileName(result.RawFile) != result.RawFile)
                throw new InvalidOperationException("Некорректное имя временного файла результата Shine Stacker.");
            string rawResultPath = Path.Combine(workDirectory, result.RawFile);
            byte[] pixels = await File.ReadAllBytesAsync(rawResultPath, cancellationToken).ConfigureAwait(false);
            long expectedBytes = checked((long)result.Stride * result.Height);
            if (pixels.LongLength != expectedBytes)
                throw new InvalidOperationException(
                    $"Размер результата Shine Stacker не совпадает с метаданными: {pixels.LongLength} байт вместо {expectedBytes}.");

            return new EdfStackedImage(result.Width, result.Height, PixelFormat.Bgr24,
                result.Stride, pixels, result.FrameCount, result.FramesUsed, result.ReferenceFrameIndex)
            {
                MethodName = string.IsNullOrWhiteSpace(result.Engine)
                    ? "Shine Stacker"
                    : result.Engine,
                StageTimings = result.StageTimings ?? [],
            };
        }
        finally
        {
            try { Directory.Delete(workDirectory, recursive: true); }
            catch { /* retain the processing result/error; temp cleanup is best effort */ }
        }
    }

    private static async Task MonitorProgressAsync(string progressPath,
        IProgress<ShineStackerProgress>? progress, CancellationToken cancellationToken)
    {
        if (progress is null) return;
        string? previous = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (File.Exists(progressPath))
                {
                    string json = await File.ReadAllTextAsync(progressPath, cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(json, previous, StringComparison.Ordinal))
                    {
                        ShineStackerProgress? value = JsonSerializer.Deserialize<ShineStackerProgress>(json, JsonOptions);
                        if (value is not null)
                        {
                            progress.Report(value with { Percent = Math.Clamp(value.Percent, 0, 100) });
                            previous = json;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (IOException) { }
            catch (JsonException) { }

            try { await Task.Delay(250, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
        }
    }

    private static bool IsUsableStackDirectory(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) &&
        File.Exists(Path.Combine(path, "stack.json"));

    private static string Tail(string value, int maxChars) =>
        value.Length <= maxChars ? value : value[^maxChars..];

    private static string CleanConsoleOutput(string value)
    {
        string cleaned = BareAnsiColor.Replace(AnsiEscape.Replace(value, string.Empty), string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace('\b', ' ');
        return string.Concat(cleaned.Where(character => !char.IsControl(character) || character is '\n' or '\t'))
            .Trim();
    }
}
