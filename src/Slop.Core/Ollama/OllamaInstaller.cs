using System.Diagnostics;
using Slop.Core.Common;

namespace Slop.Core.Ollama;

public sealed record InstallProgress(string Stage, long CompletedBytes, long TotalBytes);

/// <summary>Downloads the official Ollama installer, checks its signature and runs it.</summary>
public sealed class OllamaInstaller(HttpClient http, string dataFolder, ActivityLog log)
{
    private const string DownloadUrl = "https://ollama.com/download/OllamaSetup.exe";
    private const string ExpectedPublisher = "Ollama";
    private const int BufferSize = 1 << 20;

    public async Task InstallAsync(IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(dataFolder, "downloads");
        Directory.CreateDirectory(folder);
        var installer = Path.Combine(folder, "OllamaSetup.exe");
        try
        {
            log.Add(ActivityLog.Command, "Скачивание " + DownloadUrl);
            await DownloadAsync(installer, progress, cancellationToken);

            progress.Report(new InstallProgress("Проверка подписи", 0, 0));
            await VerifySignatureAsync(installer, cancellationToken);

            progress.Report(new InstallProgress("Установка", 0, 0));
            log.Add(ActivityLog.Command, "OllamaSetup.exe /SILENT /NORESTART");
            using var process = Process.Start(new ProcessStartInfo(installer, "/SILENT /NORESTART") { UseShellExecute = true })
                ?? throw new UserException("Не удалось запустить установщик Ollama.");
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
            {
                throw new UserException($"Установщик Ollama завершился с кодом {process.ExitCode}.");
            }

            log.Add(ActivityLog.Info, "Ollama установлена");
        }
        finally
        {
            File.Delete(installer);
        }
    }

    private async Task DownloadAsync(string path, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = File.Create(path);

        var buffer = new byte[BufferSize];
        var completed = 0L;
        var read = await source.ReadAsync(buffer, cancellationToken);
        while (read > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            completed += read;
            progress.Report(new InstallProgress("Скачивание", completed, total));
            read = await source.ReadAsync(buffer, cancellationToken);
        }
    }

    internal static async Task VerifySignatureAsync(string path, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(
            "$s = Get-AuthenticodeSignature -LiteralPath $env:SLOP_FILE; \"$($s.Status)|$($s.SignerCertificate.Subject)\"");
        startInfo.Environment["SLOP_FILE"] = path;

        // PowerShell 7 puts its own modules here, and Windows PowerShell cannot load them.
        startInfo.Environment.Remove("PSModulePath");

        using var process = Process.Start(startInfo) ?? throw new UserException("Не удалось проверить подпись установщика.");
        var output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        var isTrusted = output.StartsWith("Valid|", StringComparison.Ordinal)
            && output.Contains(ExpectedPublisher, StringComparison.OrdinalIgnoreCase);
        if (!isTrusted)
        {
            throw new UserException("Подпись установщика Ollama не прошла проверку, установка отменена.");
        }
    }
}
