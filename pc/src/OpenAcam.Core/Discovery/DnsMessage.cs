using System.Buffers.Binary;
using System.Text;

namespace OpenAcam.Core.Discovery;

internal enum DnsType : ushort
{
    Ptr = 12,
    Txt = 16,
    Srv = 33,
}

internal abstract record DnsRecord(string Name);

internal sealed record PtrRecord(string Name, string Target) : DnsRecord(Name);

internal sealed record SrvRecord(string Name, string Target, int Port) : DnsRecord(Name);

/// <summary>TXT key/value pairs (RFC 6763 section 6); keys are case-insensitive.</summary>
internal sealed record TxtRecord(string Name, IReadOnlyDictionary<string, string> Values) : DnsRecord(Name);

/// <summary>
/// The parts of the DNS wire format (RFC 1035) that DNS-SD browsing needs: building a query and reading the
/// PTR, SRV and TXT records of an answer. Other record types are skipped.
/// </summary>
internal static class DnsMessage
{
    private const int HeaderSize = 12;
    private const ushort ClassIn = 1;
    /// <summary>More compression pointers than this means a pointer loop.</summary>
    private const int MaxPointers = 32;

    public static byte[] BuildQuery(ushort id, string name, DnsType type)
    {
        var bytes = new List<byte>(HeaderSize + name.Length + 6);
        AppendUInt16(bytes, id);
        AppendUInt16(bytes, 0); // standard query
        AppendUInt16(bytes, 1); // one question
        AppendUInt16(bytes, 0);
        AppendUInt16(bytes, 0);
        AppendUInt16(bytes, 0);
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var encoded = Encoding.UTF8.GetBytes(label);
            if (encoded.Length > 63) throw new ArgumentException($"DNS label too long: {label}", nameof(name));
            bytes.Add((byte)encoded.Length);
            bytes.AddRange(encoded);
        }
        bytes.Add(0);
        AppendUInt16(bytes, (ushort)type);
        AppendUInt16(bytes, ClassIn);
        return [.. bytes];
    }

    /// <summary>Reads the answer, authority and additional sections.</summary>
    /// <exception cref="FormatException">When the message is truncated or malformed.</exception>
    public static IReadOnlyList<DnsRecord> ParseRecords(ReadOnlySpan<byte> message)
    {
        if (message.Length < HeaderSize) throw new FormatException("DNS message shorter than its header");
        int questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);
        int records = BinaryPrimitives.ReadUInt16BigEndian(message[6..])
            + BinaryPrimitives.ReadUInt16BigEndian(message[8..])
            + BinaryPrimitives.ReadUInt16BigEndian(message[10..]);

        var offset = HeaderSize;
        for (var i = 0; i < questions; i++)
        {
            ReadName(message, ref offset);
            offset += 4; // type and class
        }

        var result = new List<DnsRecord>();
        for (var i = 0; i < records; i++)
        {
            var name = ReadName(message, ref offset);
            if (offset + 10 > message.Length) throw new FormatException("Truncated DNS record");
            var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(message[offset..]);
            int dataLength = BinaryPrimitives.ReadUInt16BigEndian(message[(offset + 8)..]);
            var dataStart = offset + 10;
            if (dataStart + dataLength > message.Length) throw new FormatException("Truncated DNS record data");
            var data = message.Slice(dataStart, dataLength);
            offset = dataStart + dataLength;

            switch (type)
            {
                case DnsType.Ptr:
                    var ptrOffset = dataStart;
                    result.Add(new PtrRecord(name, ReadName(message, ref ptrOffset)));
                    break;
                case DnsType.Srv when dataLength >= 7:
                    var targetOffset = dataStart + 6;
                    result.Add(new SrvRecord(name, ReadName(message, ref targetOffset), BinaryPrimitives.ReadUInt16BigEndian(data[4..])));
                    break;
                case DnsType.Txt:
                    result.Add(new TxtRecord(name, ReadText(data)));
                    break;
            }
        }
        return result;
    }

    /// <summary>Reads a possibly compressed name; labels are joined with dots.</summary>
    private static string ReadName(ReadOnlySpan<byte> message, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var pointers = 0;
        while (true)
        {
            if (position >= message.Length) throw new FormatException("DNS name runs past the message");
            int length = message[position];
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= message.Length) throw new FormatException("Truncated DNS name pointer");
                if (pointers++ == 0) offset = position + 2;
                if (pointers > MaxPointers) throw new FormatException("DNS name pointer loop");
                position = ((length & 0x3F) << 8) | message[position + 1];
                continue;
            }
            if ((length & 0xC0) != 0) throw new FormatException($"Unsupported DNS label type 0x{length:X2}");
            position++;
            if (length == 0) break;
            if (position + length > message.Length) throw new FormatException("DNS label runs past the message");
            labels.Add(Encoding.UTF8.GetString(message.Slice(position, length)));
            position += length;
        }
        if (pointers == 0) offset = position;
        return string.Join('.', labels);
    }

    private static Dictionary<string, string> ReadText(ReadOnlySpan<byte> data)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        while (position < data.Length)
        {
            int length = data[position++];
            if (position + length > data.Length) throw new FormatException("TXT string runs past the record");
            var entry = Encoding.UTF8.GetString(data.Slice(position, length));
            position += length;
            var separator = entry.IndexOf('=');
            var key = separator < 0 ? entry : entry[..separator];
            // RFC 6763 section 6.4: only the first occurrence of a key counts.
            if (key.Length > 0) values.TryAdd(key, separator < 0 ? "" : entry[(separator + 1)..]);
        }
        return values;
    }

    private static void AppendUInt16(List<byte> bytes, ushort value)
    {
        bytes.Add((byte)(value >> 8));
        bytes.Add((byte)value);
    }
}
