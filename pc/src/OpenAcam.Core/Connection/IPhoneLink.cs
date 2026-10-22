namespace OpenAcam.Core.Connection;

public enum PhoneTransport
{
    Usb,
    Wifi,
}

/// <summary>A <see cref="PhoneConnection"/> plus whatever carries it; disposing the link closes both.</summary>
public interface IPhoneLink : IAsyncDisposable
{
    PhoneTransport Transport { get; }

    PhoneConnection Connection { get; }
}
