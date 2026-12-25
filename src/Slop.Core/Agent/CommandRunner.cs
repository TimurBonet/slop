using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Slop.Core.Agent;

/// <summary>Runs one PowerShell command without a window and returns what it printed.</summary>
public static partial class CommandRunner
{
    private const string UseUtf8 = "[Console]::OutputEncoding=[Text.Encoding]::UTF8;$OutputEncoding=[Text.Encoding]::UTF8;";
    private const int MaxOutputLength = 200_000;

    public static async Task<string> RunAsync(string command, string folder, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(UseUtf8 + command);

        // PowerShell 7 puts its own modules here, and Windows PowerShell cannot load them.
        startInfo.Environment.Remove("PSModulePath");

        using var process = Process.Start(startInfo) ?? throw new ToolException("PowerShell did not start.");
        var output = new StringBuilder();
        process.OutputDataReceived += (_, line) => Append(output, line.Data);
        process.ErrorDataReceived += (_, line) => Append(output, line.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Commands that ask a question get an empty answer instead of waiting forever.
        process.StandardInput.Close();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancellationToken.ThrowIfCancellationRequested();
            return Read(output) + $"\n[stopped: the command did not finish in {timeout.TotalSeconds:0} seconds]";
        }

        return $"{Read(output)}\n[exit code: {process.ExitCode}]".TrimStart();
    }

    /// <summary>Tells the user what to look at before allowing the command. Empty when nothing stands out.</summary>
    public static string WarningFor(string command)
    {
        if (DeletePattern().IsMatch(command))
        {
            return "Команда удаляет или перезаписывает данные.";
        }

        if (SystemPattern().IsMatch(command))
        {
            return "Команда меняет настройки системы, процессы или программы.";
        }

        return NetworkPattern().IsMatch(command)
            ? "Команда обращается в интернет или запускает скачанный код."
            : "";
    }

    private static void Append(StringBuilder output, string? line)
    {
        if (line == null)
        {
            return;
        }

        lock (output)
        {
            if (output.Length < MaxOutputLength)
            {
                output.AppendLine(line);
            }
        }
    }

    private static string Read(StringBuilder output)
    {
        lock (output)
        {
            return output.ToString().TrimEnd();
        }
    }

    [GeneratedRegex(@"\b(remove-item|clear-content|clear-recyclebin|rm|del|erase|rd|rmdir|ri|format(-volume)?|diskpart|cipher|move-item)\b|git\s+(reset\s+--hard|clean|push\s+.*(-f|--force))|\[IO\.(File|Directory)\]::Delete", RegexOptions.IgnoreCase)]
    private static partial Regex DeletePattern();

    [GeneratedRegex(@"\b(reg(\.exe)?\s+(add|delete|import)|set-itemproperty|new-itemproperty|set-executionpolicy|stop-computer|restart-computer|shutdown|stop-process|taskkill|sc(\.exe)?\s|stop-service|set-service|bcdedit|schtasks|register-scheduledtask|net\s+user|icacls|takeown|winget|choco|msiexec|start-process)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SystemPattern();

    [GeneratedRegex(@"\b(invoke-webrequest|invoke-restmethod|iwr|irm|curl|wget|iex|invoke-expression|start-bitstransfer|downloadstring|downloadfile|git\s+(push|clone|pull|fetch))\b", RegexOptions.IgnoreCase)]
    private static partial Regex NetworkPattern();
}
