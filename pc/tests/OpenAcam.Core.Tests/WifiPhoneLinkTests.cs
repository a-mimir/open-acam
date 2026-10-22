using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OpenAcam.Core.Connection;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

/// <summary>Runs the WiFi link against an in-process TLS server that plays the phone.</summary>
public sealed class WifiPhoneLinkTests : IDisposable
{
    private static readonly CancellationToken Timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    private readonly X509Certificate2 certificate = CreateCertificate();
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);

    public WifiPhoneLinkTests() => listener.Start();

    private int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    private string Fingerprint => Convert.ToHexString(SHA256.HashData(certificate.RawData));

    [Fact]
    public async Task FirstPairingSendsThePinAndReportsTheFingerprint()
    {
        var phone = ServeOnceAsync(hello => new HelloAck(1, "0.1.0", "HUAWEI", "STK-LX3", 29, "phone-1", "token-1"));

        await using var link = await WifiPhoneLink.ConnectAsync("127.0.0.1", Port, "PC", new WifiCredentials(Pin: "123456"), Timeout);

        var hello = await phone;
        Assert.Equal("123456", hello.Pin);
        Assert.Null(hello.Token);
        Assert.Equal(Fingerprint, link.Fingerprint);
        Assert.Equal("token-1", link.Connection.Phone.PairingToken);
    }

    [Fact]
    public async Task PairedPhonesGetTheTokenWhenTheCertificateMatches()
    {
        var phone = ServeOnceAsync(hello => new HelloAck(1, "0.1.0", "HUAWEI", "STK-LX3", 29, "phone-1"));

        await using var link = await WifiPhoneLink.ConnectAsync(
            "127.0.0.1", Port, "PC", new WifiCredentials(Fingerprint.ToLowerInvariant(), Token: "token-1"), Timeout);

        var hello = await phone;
        Assert.Equal("token-1", hello.Token);
        Assert.Null(hello.Pin);
    }

    [Fact]
    public async Task RefusesAPhoneWhoseCertificateChanged()
    {
        _ = ServeOnceAsync(hello => throw new InvalidOperationException("The client must not get this far"));
        var credentials = new WifiCredentials(new string('A', 64), Token: "token-1");

        var error = await Assert.ThrowsAsync<PhoneException>(() => WifiPhoneLink.ConnectAsync("127.0.0.1", Port, "PC", credentials, Timeout));

        Assert.Equal(ErrorCodes.CertificateChanged, error.Code);
    }

    [Fact]
    public async Task ReportsPhoneErrors()
    {
        _ = ServeOnceAsync(_ => null);

        var error = await Assert.ThrowsAsync<PhoneException>(() => WifiPhoneLink.ConnectAsync("127.0.0.1", Port, "PC", new WifiCredentials(), Timeout));

        Assert.Equal(ErrorCodes.PinRequired, error.Code);
    }

    [Fact]
    public async Task ReportsUnreachablePhones()
    {
        listener.Stop();

        var error = await Assert.ThrowsAsync<PhoneException>(() => WifiPhoneLink.ConnectAsync("127.0.0.1", Port, "PC", new WifiCredentials(), Timeout));

        Assert.Equal(ErrorCodes.WifiUnreachable, error.Code);
    }

    public void Dispose()
    {
        listener.Stop();
        certificate.Dispose();
    }

    /// <summary>Accepts one client, reads its HELLO and answers with <paramref name="reply"/> (null: pin_required).</summary>
    private async Task<HelloRequest> ServeOnceAsync(Func<HelloRequest, HelloAck?> reply)
    {
        using var client = await listener.AcceptTcpClientAsync(Timeout);
        await using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(certificate);
        }
        catch (AuthenticationException)
        {
            // The client refused the certificate.
            return null!;
        }
        var hello = (await new MessageReader(tls).ReadAsync(Timeout)).ReadJson<HelloRequest>();
        var answer = reply(hello) is { } ack
            ? Message.Json(MessageType.HelloAck, ack)
            : Message.Json(MessageType.Error, new ErrorMessage(ErrorCodes.PinRequired, "Enter the PIN"));
        await tls.WriteAsync(MessageCodec.Encode(answer), Timeout);
        // Keep the connection open until the client is done with it.
        try
        {
            await tls.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, Timeout);
        }
        catch (IOException)
        {
        }
        return hello;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=OpenACam", key, HashAlgorithmName.SHA256);
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // SChannel cannot serve with an ephemeral key; a PFX round trip gives it a usable one.
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }
}
