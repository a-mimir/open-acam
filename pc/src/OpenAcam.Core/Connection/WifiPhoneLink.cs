using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Connection;

/// <summary>
/// How to authenticate a WiFi session (docs/protocol.md "WiFi pairing"). A paired phone has a
/// <see cref="Fingerprint"/> and a <see cref="Token"/>; a first pairing sends the <see cref="Pin"/> instead.
/// </summary>
public sealed record WifiCredentials(string? Fingerprint = null, string? Token = null, string? Pin = null);

/// <summary>A <see cref="PhoneConnection"/> over WiFi: TLS to the phone, with its certificate pinned once paired.</summary>
public sealed class WifiPhoneLink : IPhoneLink
{
    /// <summary>Covers the TCP connect and the TLS handshake; the phone's keystore can be slow to sign the first time.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private WifiPhoneLink(string host, string fingerprint, PhoneConnection connection)
    {
        Host = host;
        Fingerprint = fingerprint;
        Connection = connection;
    }

    public PhoneTransport Transport => PhoneTransport.Wifi;

    public PhoneConnection Connection { get; }

    public string Host { get; }

    /// <summary>SHA-256 of the phone's certificate, uppercase hex. Stored when pairing and pinned afterwards.</summary>
    public string Fingerprint { get; }

    /// <exception cref="PhoneException">
    /// <see cref="ErrorCodes.WifiUnreachable"/>, <see cref="ErrorCodes.CertificateChanged"/>, or a code sent by
    /// the phone such as <see cref="ErrorCodes.PinRequired"/> and <see cref="ErrorCodes.InvalidPin"/>.
    /// </exception>
    public static async Task<WifiPhoneLink> ConnectAsync(
        string host, int port, string clientName, WifiCredentials credentials, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ConnectTimeout);

        var socket = PhoneConnection.CreateSocket();
        try
        {
            await socket.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            socket.Dispose();
            throw new PhoneException(ErrorCodes.WifiUnreachable, $"Cannot reach {host}:{port}: {e.Message}");
        }

        string? seen = null;
        var tls = new SslStream(new NetworkStream(socket, ownsSocket: true), leaveInnerStreamOpen: false, (_, certificate, _, _) =>
        {
            // The certificate is self-signed: trust comes from pinning, not from a CA.
            if (certificate is null) return false;
            seen = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
            return credentials.Fingerprint is null || string.Equals(seen, credentials.Fingerprint, StringComparison.OrdinalIgnoreCase);
        });
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "OpenACam",
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is AuthenticationException or IOException
            || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            if (seen is not null && credentials.Fingerprint is not null && !string.Equals(seen, credentials.Fingerprint, StringComparison.OrdinalIgnoreCase))
            {
                throw new PhoneException(ErrorCodes.CertificateChanged, $"The phone at {host} presented certificate {seen}, expected {credentials.Fingerprint}");
            }
            throw new PhoneException(ErrorCodes.WifiUnreachable, $"TLS handshake with {host}:{port} failed: {e.Message}");
        }
        catch
        {
            await tls.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        var hello = new HelloRequest(ProtocolConstants.Version, clientName, credentials.Pin, credentials.Pin is null ? credentials.Token : null);
        var connection = await PhoneConnection.OpenAsync(tls, hello, cancellationToken).ConfigureAwait(false);
        return new WifiPhoneLink(host, seen!, connection);
    }

    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
