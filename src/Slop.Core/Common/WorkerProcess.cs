using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Slop.Core.Ollama;

namespace Slop.Core.Common;

/// <summary>
/// Starts this program again as a helper without a window and reads its answers, one JSON per line.
/// Codecs and video drivers fail now and then; there they end only the helper, not the app.
/// </summary>
internal sealed class WorkerProcess(string programPath) : IDisposable
{
    private readonly ChildProcessJob _job = new();

    public void Dispose() => _job.Dispose();

    /// <returns>Exit code of the helper; 0 means success.</returns>
    public async Task<int> RunAsync<T>(IReadOnlyList<string> arguments, Action<T> onMessage, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(programPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new UserException("Не удалось запустить чтение файла.");
        _job.Add(process);
        try
        {
            var line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            while (line != null)
            {
                var message = JsonSerializer.Deserialize<T>(line, Json.App);
                if (message != null)
                {
                    onMessage(message);
                }

                line = await process.StandardOutput.ReadLineAsync(cancellationToken);
            }

            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
