using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PrintAgent.Models;

namespace PrintAgent.Services;

public sealed record LocalPrinter(string Name, string? Port, string? ExcludedReason)
{
    public bool Usable => ExcludedReason is null;
}

public static class PrinterDiscovery
{
    public static async Task<List<LocalPrinter>> GetPrinters(CancellationToken cancellationToken)
    {
        bool windows = OperatingSystem.IsWindows();
        ProcessStartInfo startInfo = new(windows ? "powershell.exe" : "/usr/bin/lpstat")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        if (windows)
        {
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add("$ErrorActionPreference = 'Stop'; [Console]::OutputEncoding = [Text.Encoding]::UTF8; ConvertTo-Json -Compress -InputObject @(Get-CimInstance Win32_Printer | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Name; Port = [string]$_.PortName; Offline = [bool]$_.WorkOffline; Status = [int]$_.PrinterStatus } })");
            startInfo.StandardOutputEncoding = Encoding.UTF8;
        }
        else
        {
            startInfo.ArgumentList.Add("-p");
            startInfo.Environment["LC_ALL"] = "C";
        }

        using Process process = Process.Start(startInfo)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Unable to check local printers.");

        List<LocalPrinter> printers = [];
        if (windows)
        {
            string json = (await output).Trim();
            if (json.Length == 0) return printers;
            using JsonDocument document = JsonDocument.Parse(json);
            foreach (JsonElement printer in document.RootElement.EnumerateArray())
            {
                string name = printer.GetProperty("Name").GetString()?.Trim() ?? string.Empty;
                if (name.Length == 0) continue;
                string port = printer.GetProperty("Port").GetString()?.Trim() ?? string.Empty;
                printers.Add(new(name, port, WindowsExclusion(port, printer.GetProperty("Offline").GetBoolean(), printer.GetProperty("Status").GetInt32())));
            }
        }
        else
        {
            foreach (string line in (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.StartsWith("printer ")) continue;
                string name = line[8..].Split(' ', 2)[0];
                printers.Add(new(name, null, line.Contains(" enabled ") ? null : "disabled in CUPS"));
            }
        }

        printers.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return printers;
    }

    private static string? WindowsExclusion(string port, bool offline, int status)
    {
        if (port.Equals("PORTPROMPT:", StringComparison.OrdinalIgnoreCase) || port.Equals("FILE:", StringComparison.OrdinalIgnoreCase))
            return $"file output port {port} opens a save dialog";
        if (offline) return "set to use printer offline";
        if (status == 6) return "stopped printing";
        if (status == 7) return "offline";
        return null;
    }

    public static string Summary(IReadOnlyCollection<LocalPrinter> printers)
    {
        if (printers.Count == 0) return "none installed";
        string usable = string.Join(", ", printers.Where(printer => printer.Usable).Select(printer => printer.Name));
        string excluded = string.Join(", ", printers.Where(printer => !printer.Usable).Select(printer => $"{printer.Name} ({printer.ExcludedReason})"));
        return $"usable: {(usable.Length == 0 ? "none" : usable)}; excluded: {(excluded.Length == 0 ? "none" : excluded)}";
    }

    public static async Task<string> BuildReport(string settingsPath, Func<int, CancellationToken, Task<List<PrintQueueItem>>> getPrintQueue, CancellationToken cancellationToken)
    {
        StringBuilder report = new();
        report.AppendLine(CultureInfo.InvariantCulture, $"PrintAgent printer check - {Environment.MachineName} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        (int? port, string portText) = ReadPort(settingsPath);
        report.AppendLine(CultureInfo.InvariantCulture, $"Medpointe port: {portText}");

        List<LocalPrinter>? printers = null;
        string? printersError = null;
        try
        {
            printers = await GetPrinters(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            printersError = exception.Message;
        }

        List<PrintQueueItem>? queue = null;
        if (port is null)
        {
            report.AppendLine("Medpointe server: not checked because the port is not configured.");
        }
        else
        {
            try
            {
                queue = await getPrintQueue(port.Value, cancellationToken);
                report.AppendLine("Medpointe server: OK.");
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                report.AppendLine(CultureInfo.InvariantCulture, $"Medpointe server: ERROR - {ServerError(exception)}");
            }
        }

        if (queue is not null)
        {
            report.AppendLine();
            report.AppendLine("Jobs waiting in Medpointe, by printer:");
            if (queue.Count == 0) report.AppendLine("  None.");
            foreach (IGrouping<string, PrintQueueItem> group in queue
                .GroupBy(item => item.Printer?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                string name = group.Key.Length == 0 ? "(no printer)" : group.Key;
                int count = group.Count();
                report.AppendLine(CultureInfo.InvariantCulture, $"  {name} - {count} {(count == 1 ? "job" : "jobs")} - {JobPrinterState(group.Key, printers)}");
            }
        }

        report.AppendLine();
        if (printers is null)
        {
            report.AppendLine(CultureInfo.InvariantCulture, $"Unable to list printers: {printersError}");
        }
        else
        {
            report.AppendLine("Usable printers. Medpointe jobs must use one of these names exactly:");
            AppendPrinters(report, printers.Where(printer => printer.Usable), "None. PrintAgent does not check the Medpointe queue until a printer is usable.");
            report.AppendLine();
            report.AppendLine("Excluded printers:");
            AppendPrinters(report, printers.Where(printer => !printer.Usable), "None.");
        }

        report.AppendLine();
        if (OperatingSystem.IsWindows())
        {
            string application = PdfApplication() ?? "none";
            report.AppendLine(MedpointeService.CanPrintPdf()
                ? $"PDF printing: available ({application})."
                : $"PDF printing: NOT available. The PDF application ({application}) cannot print to a specific printer. Set Adobe Acrobat Reader or another PDF application that supports it as the default for .pdf files.");
        }
        else
        {
            report.AppendLine("PDF printing: handled by CUPS (lp).");
        }

        return report.ToString();
    }

    private static string JobPrinterState(string name, List<LocalPrinter>? printers)
    {
        if (name.Length == 0) return "PrintAgent skips jobs without a printer";
        if (printers is null) return "unknown, local printers could not be listed";
        LocalPrinter? printer = printers.FirstOrDefault(printer => printer.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (printer is null) return "not installed on this computer";
        return printer.Usable ? "usable here" : $"excluded here: {printer.ExcludedReason}";
    }

    private static string ServerError(Exception exception)
    {
        if (exception is TaskCanceledException) return "no response within 15 seconds.";
        if (exception is HttpRequestException { StatusCode: not null } http) return $"the server answered HTTP {(int)http.StatusCode} ({http.StatusCode}).";
        if (exception is HttpRequestException) return exception.Message;
        if (exception is JsonException or InvalidOperationException or KeyNotFoundException) return "unexpected response from the server.";
        return exception.Message;
    }

    private static void AppendPrinters(StringBuilder report, IEnumerable<LocalPrinter> printers, string empty)
    {
        bool any = false;
        foreach (LocalPrinter printer in printers)
        {
            any = true;
            string port = string.IsNullOrEmpty(printer.Port) ? string.Empty : $" [port {printer.Port}]";
            string reason = printer.Usable ? string.Empty : $" - {printer.ExcludedReason}";
            report.AppendLine(CultureInfo.InvariantCulture, $"  {printer.Name}{port}{reason}");
        }
        if (!any) report.AppendLine(CultureInfo.InvariantCulture, $"  {empty}");
    }

    private static (int? Port, string Text) ReadPort(string settingsPath)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (!document.RootElement.TryGetProperty("MedpointePort", out JsonElement value)) return (null, "missing from appsettings.json");
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int port) && port is >= 1 and <= 65535) return (port, port.ToString(CultureInfo.InvariantCulture));
            return (null, $"{value.GetRawText()} (not configured; use 1-65535)");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, $"unable to read appsettings.json ({exception.Message})");
        }
    }

    private static string? PdfApplication()
    {
        if (!OperatingSystem.IsWindows()) return null;
        uint length = 0;
        if (AssocQueryString(0, 4, ".pdf", null, null, ref length) != 1 || length == 0) return null;
        char[] buffer = new char[length];
        if (AssocQueryString(0, 4, ".pdf", null, buffer, ref length) != 0) return null;
        return new string(buffer, 0, (int)Math.Max(0, length - 1));
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, [Out] char[]? output, ref uint length);
}
