using System.Diagnostics;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Adb;

/// <summary>Runs adb commands. Every command has a timeout, so a stuck adb never blocks the app.</summary>
public sealed class AdbClient(string adbPath)
{
    private const string PhonePackage = "dev.openacam";
    private const string PhoneActivity = PhonePackage + "/.ui.MainActivity";
    private const string StartServerExtra = "dev.openacam.extra.START_SERVER";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);
    /// <summary>Copying the APK takes seconds, but some phones (EMUI, MIUI) ask the user to confirm the install.</summary>
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(2);
    private readonly SemaphoreSlim serverStart = new(1, 1);
    private bool serverStarted;

    public string AdbPath { get; } = adbPath;

    public async Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["devices", "-l"], cancellationToken).ConfigureAwait(false);
        return AdbOutputParser.ParseDevices(result.Output);
    }

    /// <summary>Forwards a free local TCP port to <paramref name="remote"/> on the phone and returns the port.</summary>
    public async Task<int> ForwardAsync(string serial, string remote, CancellationToken cancellationToken)
    {
        var result = await RunAsync(["-s", serial, "forward", "tcp:0", remote], cancellationToken).ConfigureAwait(false);
        result.ThrowOnFailure("forward");
        return AdbOutputParser.ParseForwardPort(result.Output);
    }

    public async Task RemoveForwardAsync(string serial, int port, CancellationToken cancellationToken)
    {
        await RunAsync(["-s", serial, "forward", "--remove", $"tcp:{port}"], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens the phone app and asks it to start its stream server.</summary>
    /// <exception cref="PhoneException">With <see cref="ErrorCodes.AppNotInstalled"/> when the app is missing.</exception>
    public async Task StartPhoneServerAsync(string serial, CancellationToken cancellationToken)
    {
        var result = await RunAsync(
            ["-s", serial, "shell", "am", "start", "-n", PhoneActivity, "--ez", StartServerExtra, "true"],
            cancellationToken).ConfigureAwait(false);
        var output = result.Output + result.Error;
        if (output.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
        {
            throw new PhoneException(ErrorCodes.AppNotInstalled, $"{PhonePackage} is not installed on {serial}");
        }
        result.ThrowOnFailure("am start");
    }

    /// <summary>Installs (or updates) the phone app from <paramref name="apkPath"/>.</summary>
    /// <exception cref="PhoneException">
    /// <see cref="ErrorCodes.InstallIncompatible"/> when the phone has the app signed with another key,
    /// <see cref="ErrorCodes.InstallFailed"/> otherwise.
    /// </exception>
    public async Task InstallAppAsync(string serial, string apkPath, CancellationToken cancellationToken)
    {
        var result = await RunAsync(["-s", serial, "install", "-r", apkPath], cancellationToken, InstallTimeout).ConfigureAwait(false);
        var output = result.Output + result.Error;
        if (result.ExitCode == 0 && output.Contains("Success", StringComparison.Ordinal)) return;
        var failure = AdbOutputParser.ParseInstallFailure(output);
        throw failure == "INSTALL_FAILED_UPDATE_INCOMPATIBLE"
            ? new PhoneException(ErrorCodes.InstallIncompatible, $"{PhonePackage} on {serial} is signed with another key")
            : new PhoneException(ErrorCodes.InstallFailed, failure ?? output.Trim());
    }

    private Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        RunAsync(arguments, cancellationToken, CommandTimeout);

    private async Task<AdbResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken, TimeSpan commandTimeout)
    {
        await EnsureServerStartedAsync(cancellationToken).ConfigureAwait(false);
        var startInfo = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Cannot start adb");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(commandTimeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return new AdbResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new TimeoutException($"adb {string.Join(' ', arguments)} timed out");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    /// <summary>
    /// Starts the adb daemon once, without redirected output. A daemon spawned by a command whose output
    /// is redirected inherits the pipes, so reading that command's output would never finish.
    /// </summary>
    private async Task EnsureServerStartedAsync(CancellationToken cancellationToken)
    {
        if (serverStarted) return;
        await serverStart.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (serverStarted) return;
            var startInfo = new ProcessStartInfo(AdbPath, "start-server") { UseShellExecute = false, CreateNoWindow = true };
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Cannot start adb");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(CommandTimeout);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            serverStarted = true;
        }
        finally
        {
            serverStart.Release();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    private sealed record AdbResult(int ExitCode, string Output, string Error)
    {
        public void ThrowOnFailure(string command)
        {
            if (ExitCode != 0) throw new InvalidOperationException($"adb {command} failed: {(Error + Output).Trim()}");
        }
    }
}
