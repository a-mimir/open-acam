using System.Net;
using OpenAcam.Core.Discovery;
using OpenAcam.Core.Protocol;

namespace OpenAcam.Core.Tests;

public class MdnsTests
{
    /// <summary>A legacy unicast answer captured from the reference phone (Android 10 NsdManager).</summary>
    private static readonly byte[] PhoneAnswer = Convert.FromHexString(
        "123484000001000100000004095F6F70656E6163616D045F746370056C6F63616C00000C0001C00C000C00010000000A" +
        "0013104F70656E4143616D2053544B2D4C5833C00CC032002100010000000A001000000000BAB807416E64726F6964C0" +
        "1BC032001000010000000A003E2769643D33666330653363332D656632612D346237622D623234662D36353665353137" +
        "35326635330D6D6F64656C3D53544B2D4C58330770726F746F3D31C057000100010000000A0004C0A80108C057001C00" +
        "010000000A0010FE80000000000000B97A0F41A4BFE16F");

    [Fact]
    public void QueriesAskForThePtrRecordOfTheService()
    {
        var query = DnsMessage.BuildQuery(0x1234, ProtocolConstants.MdnsServiceType, DnsType.Ptr);

        var expected = Convert.FromHexString(
            "123400000001000000000000" + "095F6F70656E6163616D045F746370056C6F63616C00" + "000C0001");
        Assert.Equal(expected, query);
    }

    [Fact]
    public void ReadsTheRecordsOfARealAnswer()
    {
        var records = DnsMessage.ParseRecords(PhoneAnswer);

        var pointer = Assert.Single(records.OfType<PtrRecord>());
        Assert.Equal("_openacam._tcp.local", pointer.Name);
        Assert.Equal("OpenACam STK-LX3._openacam._tcp.local", pointer.Target);
        var service = Assert.Single(records.OfType<SrvRecord>());
        Assert.Equal(ProtocolConstants.WifiPort, service.Port);
        Assert.Equal("Android.local", service.Target);
        var text = Assert.Single(records.OfType<TxtRecord>());
        Assert.Equal("3fc0e3c3-ef2a-4b7b-b24f-656e51752f53", text.Values["id"]);
        Assert.Equal("STK-LX3", text.Values["MODEL"]);
    }

    [Fact]
    public void TurnsAnAnswerIntoAPhone()
    {
        var source = IPAddress.Parse("192.168.1.8");

        var phone = Assert.Single(MdnsBrowser.Interpret(DnsMessage.ParseRecords(PhoneAnswer), source));

        Assert.Equal(
            new DiscoveredPhone("OpenACam STK-LX3", source, 47800, "3fc0e3c3-ef2a-4b7b-b24f-656e51752f53", "STK-LX3", 1),
            phone);
    }

    [Fact]
    public void IgnoresOtherServices()
    {
        var records = new DnsRecord[]
        {
            new PtrRecord("_googlecast._tcp.local", "TV._googlecast._tcp.local"),
            new SrvRecord("TV._googlecast._tcp.local", "tv.local", 8009),
        };

        Assert.Empty(MdnsBrowser.Interpret(records, IPAddress.Loopback));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(100)]
    [InlineData(200)]
    public void RejectsTruncatedAnswers(int length)
    {
        Assert.Throws<FormatException>(() => DnsMessage.ParseRecords(PhoneAnswer.AsSpan(0, length)));
    }

    [Fact]
    public void RejectsCompressionLoops()
    {
        // One answer whose name is a pointer to itself.
        var message = Convert.FromHexString("000084000000000100000000" + "C00C");

        Assert.Throws<FormatException>(() => DnsMessage.ParseRecords(message));
    }
}
