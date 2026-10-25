using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace PersonalRSS.Web;

/// <summary>Controls only the signed-in user's task for this Windows checkout.</summary>
public sealed class StartupControlService(IWebHostEnvironment environment)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string script = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "..", "scripts", "Startup-PersonalRSS.ps1"));

    public async Task<StartupStatus> RunAsync(StartupSettings? settings, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(script))
            return new(false, false, false, true, false, null, null, "Startup controls are available for the Windows installation. Use your host's startup settings for other deployments.");
        await gate.WaitAsync(ct);
        try
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Action", settings is null ? "Status" : "Configure", "-WebRoot", environment.ContentRootPath })
                info.ArgumentList.Add(argument);
            if (settings is not null)
            {
                info.ArgumentList.Add("-StartAtSignIn");
                info.ArgumentList.Add(settings.StartAtSignIn ? "true" : "false");
                info.ArgumentList.Add("-RestartOnFailure");
                info.ArgumentList.Add(settings.RestartOnFailure ? "true" : "false");
            }
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not open Windows startup settings.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                throw new InvalidOperationException("Windows startup settings timed out. Reopen Startup to check their current state.");
            }
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Windows could not update PersonalRSS startup settings." : error.Trim()[..Math.Min(error.Trim().Length, 1200)]);
            return JsonSerializer.Deserialize<StartupStatus>(output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidOperationException("Windows returned no startup status.");
        }
        finally { gate.Release(); }
    }

    // OS changes are available only from the local UI, with an explicit same-origin
    // request. This also rejects cross-site forms and DNS-rebinding hostnames.
    public static bool IsLocalRequest(HttpRequest request, bool writing)
    {
        var address = request.HttpContext.Connection.RemoteIpAddress;
        if (address is null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)) return false;
        var host = request.Host.Host;
        if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && (!IPAddress.TryParse(host, out var hostAddress) || !IPAddress.IsLoopback(hostAddress))) return false;
        if (!writing) return true;
        return request.Headers["X-PersonalRSS-Startup"] == "1"
            && Uri.TryCreate(request.Headers.Origin.ToString(), UriKind.Absolute, out var origin)
            && origin.GetLeftPart(UriPartial.Authority).Equals($"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record StartupSettings(bool StartAtSignIn, bool RestartOnFailure);
public sealed record StartupStatus(bool Supported, bool Installed, bool StartAtSignIn, bool RestartOnFailure, bool Supervising, string? LastEvent, string? LastEventAt, string? Error, string? LastExit = null, string? LastExitAt = null);
