using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Discovery;

/// <summary>A phone that answered the mDNS browse, with the TXT fields of docs/protocol.md "WiFi pairing".</summary>
public sealed record DiscoveredPhone(string Name, IPAddress Address, int Port, string? PhoneId, string? Model, int? ProtocolVersion);

/// <summary>
/// Finds phones advertising <see cref="ProtocolConstants.MdnsServiceType"/>. It sends one-shot queries
/// (RFC 6762 section 5.1) from an ephemeral port on every IPv4 interface, so responders answer by unicast and
/// port 5353, which Windows itself uses, is never bound.
/// </summary>
public static class MdnsBrowser
{
    private const int MdnsPort = 5353;
    private static readonly IPEndPoint MulticastGroup = new(IPAddress.Parse("224.0.0.251"), MdnsPort);
    /// <summary>Queries are repeated because multicast is lossy over WiFi, more so with a sleeping phone.</summary>
    private static readonly TimeSpan[] QueryDelays = [TimeSpan.Zero, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(750)];

    /// <param name="knownAddresses">
    /// Addresses where phones were seen before. They are also asked directly: some phones (EMUI) drop multicast
    /// with the screen off even under a multicast lock, but still answer unicast.
    /// </param>
    public static async Task<IReadOnlyList<DiscoveredPhone>> BrowseAsync(
        IEnumerable<IPAddress> knownAddresses, TimeSpan duration, CancellationToken cancellationToken)
    {
        var queries = LocalAddresses().Select(local => QueryAsync(local, [MulticastGroup], duration, cancellationToken)).ToList();
        var known = knownAddresses.Distinct().Select(address => new IPEndPoint(address, MdnsPort)).ToList();
        if (known.Count > 0) queries.Add(QueryAsync(IPAddress.Any, known, duration, cancellationToken));
        var answers = await Task.WhenAll(queries).ConfigureAwait(false);
        return answers
            .SelectMany(phones => phones)
            .DistinctBy(phone => phone.PhoneId ?? phone.Address.ToString())
            .ToList();
    }

    /// <summary>Turns the records of one answer into phones. The answer's source address is the one reachable from here.</summary>
    internal static IEnumerable<DiscoveredPhone> Interpret(IReadOnlyList<DnsRecord> records, IPAddress source)
    {
        var suffix = "." + ProtocolConstants.MdnsServiceType;
        foreach (var pointer in records.OfType<PtrRecord>().Where(r => SameName(r.Name, ProtocolConstants.MdnsServiceType)))
        {
            var instance = pointer.Target;
            if (records.OfType<SrvRecord>().FirstOrDefault(r => SameName(r.Name, instance)) is not { } service) continue;
            var text = records.OfType<TxtRecord>().FirstOrDefault(r => SameName(r.Name, instance))?.Values;
            var name = instance.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? instance[..^suffix.Length] : instance;
            yield return new DiscoveredPhone(
                name,
                source,
                service.Port,
                Value(text, "id"),
                Value(text, "model"),
                int.TryParse(Value(text, "proto"), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null);
        }
    }

    /// <summary>Queries <paramref name="targets"/> from <paramref name="local"/> and collects the answers until the time is up.</summary>
    private static async Task<List<DiscoveredPhone>> QueryAsync(
        IPAddress local, IReadOnlyList<IPEndPoint> targets, TimeSpan duration, CancellationToken cancellationToken)
    {
        var found = new List<DiscoveredPhone>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        window.CancelAfter(duration);
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(local, 0));
            if (!local.Equals(IPAddress.Any))
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            }
            var query = DnsMessage.BuildQuery((ushort)Random.Shared.Next(1, ushort.MaxValue), ProtocolConstants.MdnsServiceType, DnsType.Ptr);
            var sending = SendQueriesAsync(socket, query, targets, window.Token);

            var buffer = new byte[9000];
            EndPoint anyone = new IPEndPoint(IPAddress.Any, 0);
            while (!window.IsCancellationRequested)
            {
                SocketReceiveFromResult answer;
                try
                {
                    answer = await socket.ReceiveFromAsync(buffer, SocketFlags.None, anyone, window.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // Windows reports ICMP "port unreachable" for earlier datagrams on the next receive.
                    continue;
                }
                try
                {
                    var records = DnsMessage.ParseRecords(buffer.AsSpan(0, answer.ReceivedBytes));
                    found.AddRange(Interpret(records, ((IPEndPoint)answer.RemoteEndPoint).Address));
                }
                catch (FormatException e)
                {
                    Trace.TraceInformation($"Ignoring a malformed mDNS answer from {answer.RemoteEndPoint}: {e.Message}");
                }
            }
            await sending.ConfigureAwait(false);
        }
        catch (SocketException e)
        {
            // An interface that cannot send multicast (some VPNs) must not hide phones on the others.
            Trace.TraceInformation($"mDNS browse from {local} failed: {e.Message}");
        }
        return found;
    }

    private static async Task SendQueriesAsync(Socket socket, byte[] query, IReadOnlyList<IPEndPoint> targets, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var delay in QueryDelays)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                foreach (var target in targets)
                {
                    try
                    {
                        await socket.SendToAsync(query, SocketFlags.None, target, cancellationToken).ConfigureAwait(false);
                    }
                    catch (SocketException e)
                    {
                        Trace.TraceInformation($"mDNS query to {target} failed: {e.Message}");
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static IEnumerable<IPAddress> LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Select(a => a.Address)
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
        .Distinct();

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Value(IReadOnlyDictionary<string, string>? text, string key) =>
        text is not null && text.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
}
