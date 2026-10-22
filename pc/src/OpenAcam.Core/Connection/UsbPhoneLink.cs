using System.Net.Sockets;
using OpenAcam.Core.Adb;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Connection;

/// <summary>A <see cref="PhoneConnection"/> over USB: owns the adb forward and removes it when disposed.</summary>
public sealed class UsbPhoneLink : IPhoneLink
{
    private const int MaxAttempts = 8;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly AdbClient adb;
    private readonly int port;

    private UsbPhoneLink(AdbClient adb, string serial, int port, PhoneConnection connection)
    {
        this.adb = adb;
        Serial = serial;
        this.port = port;
        Connection = connection;
    }

    public PhoneTransport Transport => PhoneTransport.Usb;

    public string Serial { get; }

    public PhoneConnection Connection { get; }

    /// <summary>
    /// Connects to the phone app, opening it and starting its server when it is not listening yet
    /// (the app can take a moment to start, and EMUI sometimes ignores the first launch request).
    /// </summary>
    /// <exception cref="PhoneException">With a code from <see cref="ErrorCodes"/>.</exception>
    public static async Task<UsbPhoneLink> ConnectAsync(AdbClient adb, string serial, string clientName, CancellationToken cancellationToken)
    {
        var port = await adb.ForwardAsync(serial, ProtocolConstants.AdbSocket, cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var connection = await PhoneConnection.ConnectAsync("127.0.0.1", port, clientName, cancellationToken)
                        .ConfigureAwait(false);
                    return new UsbPhoneLink(adb, serial, port, connection);
                }
                catch (Exception e) when (IsServerMissing(e, cancellationToken))
                {
                    if (attempt == MaxAttempts)
                    {
                        throw new PhoneException(ErrorCodes.ServerNotResponding, $"The phone app did not answer: {e.Message}");
                    }
                    if (attempt is 1 or 4) await adb.StartPhoneServerAsync(serial, cancellationToken).ConfigureAwait(false);
                    await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            await adb.RemoveForwardAsync(serial, port, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Connection.DisposeAsync().ConfigureAwait(false);
        try
        {
            await adb.RemoveForwardAsync(Serial, port, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The phone may be unplugged already; the forward dies with it.
        }
    }

    /// <summary>
    /// adb accepts the local connection even when nothing listens on the phone, then closes it; a phone
    /// that is still starting may also let the handshake time out.
    /// </summary>
    private static bool IsServerMissing(Exception e, CancellationToken cancellationToken) =>
        e is IOException or SocketException or TimeoutException
        || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
