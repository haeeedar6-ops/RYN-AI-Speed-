using System.ComponentModel;
using System.Diagnostics;

namespace RynSpeed.VPN;

/// <summary>
/// Real tunnel through the official "WireGuard for Windows" tunnel service (needs it installed and one UAC prompt per
/// connect/disconnect). With AllowedIPs = 0.0.0.0/0, ::/0 WireGuard itself blocks traffic outside the tunnel
/// (its built-in kill switch).
/// </summary>
public sealed class WindowsWireGuardService
{
    public const string TunnelName = "ryn0";
    private const int UacCancelled = 1223;

    public static string? FindWireGuardExe()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Path.Combine(Environment.GetFolderPath(folder), "WireGuard", "wireguard.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public static bool IsUacCancelled(Exception ex) => ex is Win32Exception { NativeErrorCode: UacCancelled };

    public async Task ConnectAsync(string configText, CancellationToken ct)
    {
        var exe = FindWireGuardExe() ?? throw new FileNotFoundException("WIREGUARD_NOT_INSTALLED");
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RYN-AI-Speed", "tmp");
        Directory.CreateDirectory(dir);
        var conf = Path.Combine(dir, TunnelName + ".conf");

        // The path is placed inside a cmd.exe command line: refuse anything cmd would interpret.
        if (conf.IndexOfAny(['&', '^', '%', '!', '"']) >= 0)
            throw new InvalidOperationException("Unsupported characters in the user profile path.");

        await File.WriteAllTextAsync(conf, configText, ct).ConfigureAwait(false);
        try
        {
            // One elevated cmd: remove an old tunnel (ignore errors), then install and start the new one.
            var args = $"/c \"\"{exe}\" /uninstalltunnelservice {TunnelName} >nul 2>&1 & \"{exe}\" /installtunnelservice \"{conf}\"\"";
            var code = await RunElevatedAsync("cmd.exe", args, ct).ConfigureAwait(false);
            if (code != 0) throw new InvalidOperationException($"WireGuard exited with code {code}");
        }
        finally
        {
            TryDelete(conf); // the plain-text key must not stay on disk
        }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        var exe = FindWireGuardExe() ?? throw new FileNotFoundException("WIREGUARD_NOT_INSTALLED");
        var args = $"/c \"\"{exe}\" /uninstalltunnelservice {TunnelName}\"";
        await RunElevatedAsync("cmd.exe", args, ct).ConfigureAwait(false);
    }

    /// <summary>True while the tunnel service is running (no elevation needed to ask).</summary>
    public static bool IsUp()
    {
        try
        {
            var info = new ProcessStartInfo("sc.exe", "query WireGuardTunnel$" + TunnelName)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(info);
            if (process is null) return false;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            return output.Contains("RUNNING", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task<int> RunElevatedAsync(string file, string args, CancellationToken ct)
    {
        var info = new ProcessStartInfo(file, args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the process.");
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return process.ExitCode;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}

/// <summary>Real end-to-end check: asks Cloudflare which IP/country our traffic currently exits from.</summary>
public static class PublicIpProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };

    public static async Task<ExitInfo?> ProbeAsync(CancellationToken ct)
    {
        try
        {
            var body = await Http.GetStringAsync("https://1.1.1.1/cdn-cgi/trace", ct).ConfigureAwait(false);
            return TraceParser.Parse(body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }
}

public enum VpnPhase
{
    Disconnected,
    Connecting,
    Connected,
    Failed
}

/// <summary>
/// Connect / auto-connect / disconnect. "Connected" is only reported after a REAL request through the tunnel
/// succeeded (plan rule: never claim a VPN connection without a real connection test).
/// </summary>
public sealed class VpnConnectionController(VpnProfileStore store, WindowsWireGuardService wireGuard) : IDisposable
{
    private const int MaxAutoAttempts = 4;
    private const int VerifyAttempts = 4;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public VpnPhase Phase { get; private set; } = VpnPhase.Disconnected;
    public VpnProfileInfo? Current { get; private set; }

    /// <summary>NOT_INSTALLED, ADMIN_DENIED, NO_PROFILE_FILE, TEST_FAILED, NO_SERVERS or ERROR (UI translates).</summary>
    public string FailureCode { get; private set; } = string.Empty;
    public string FailureDetail { get; private set; } = string.Empty;
    public string? Ip { get; private set; }
    public string? ExitCountry { get; private set; }
    public long LatencyMs { get; private set; }
    public bool IpUnchanged { get; private set; }

    public event Action? Changed;

    public void RestoreIfUp()
    {
        if (!WindowsWireGuardService.IsUp()) return;
        Phase = VpnPhase.Connected;
        Current = null;
        Changed?.Invoke();
    }

    public async Task<bool> ConnectAsync(VpnProfileInfo profile, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ConnectLockedAsync(profile, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Tries the servers one by one (up to four) and keeps the first that really works.</summary>
    public async Task<bool> ConnectAutoAsync(IReadOnlyList<VpnProfileInfo> profiles, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (profiles.Count == 0)
            {
                Fail("NO_SERVERS", string.Empty);
                return false;
            }
            foreach (var profile in profiles.Take(MaxAutoAttempts))
            {
                if (await ConnectLockedAsync(profile, ct).ConfigureAwait(false)) return true;
                if (FailureCode is "NOT_INSTALLED" or "ADMIN_DENIED") return false; // retrying other servers cannot help
            }
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try
            {
                await wireGuard.DisconnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The tunnel is still up if the user declined the UAC prompt: keep the real state.
                FailureCode = WindowsWireGuardService.IsUacCancelled(ex) ? "ADMIN_DENIED" : "ERROR";
                FailureDetail = ex.Message;
                Changed?.Invoke();
                return;
            }
            Phase = VpnPhase.Disconnected;
            Current = null;
            Ip = null;
            ExitCountry = null;
            FailureCode = string.Empty;
            Changed?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> ConnectLockedAsync(VpnProfileInfo profile, CancellationToken ct)
    {
        Phase = VpnPhase.Connecting;
        Current = profile;
        FailureCode = string.Empty;
        FailureDetail = string.Empty;
        Changed?.Invoke();

        var before = await PublicIpProbe.ProbeAsync(ct).ConfigureAwait(false);
        var config = store.ReadConfig(profile.Id);
        if (config is null)
        {
            Fail("NO_PROFILE_FILE", string.Empty);
            return false;
        }

        try
        {
            await wireGuard.ConnectAsync(config, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            Fail("NOT_INSTALLED", string.Empty);
            return false;
        }
        catch (Exception ex)
        {
            Fail(WindowsWireGuardService.IsUacCancelled(ex) ? "ADMIN_DENIED" : "ERROR", ex.Message);
            return false;
        }

        var timer = Stopwatch.StartNew();
        ExitInfo? exit = null;
        for (var attempt = 0; attempt < VerifyAttempts && exit is null; attempt++)
        {
            exit = await PublicIpProbe.ProbeAsync(ct).ConfigureAwait(false);
            if (exit is null) await Task.Delay(1500, ct).ConfigureAwait(false);
        }
        timer.Stop();

        if (exit is null)
        {
            try
            {
                await wireGuard.DisconnectAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // we still report the failed test below
            }
            Fail("TEST_FAILED", string.Empty);
            return false;
        }

        Ip = exit.Ip;
        ExitCountry = exit.CountryCode;
        LatencyMs = timer.ElapsedMilliseconds;
        IpUnchanged = before is not null && before.Ip == exit.Ip;
        Phase = VpnPhase.Connected;
        Changed?.Invoke();
        return true;
    }

    private void Fail(string code, string detail)
    {
        Phase = VpnPhase.Failed;
        FailureCode = code;
        FailureDetail = detail;
        Changed?.Invoke();
    }

    public void Dispose() => _gate.Dispose();
}
