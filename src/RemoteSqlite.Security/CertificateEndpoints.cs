using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace RemoteSqlite.Security;

/// <summary>DNS names and IP addresses that a server certificate must cover.</summary>
public sealed record CertificateEndpoints(
    IReadOnlyList<string> DnsNames,
    IReadOnlyList<IPAddress> Addresses)
{
    /// <summary>Local profile: the names normally used to reach the admin console.</summary>
    public static CertificateEndpoints Local { get; } = new(
        new[] { "localhost" },
        new[] { IPAddress.Loopback, IPAddress.IPv6Loopback });

    /// <summary>Builds endpoints from the configured Kestrel bind address.</summary>
    public static CertificateEndpoints FromBindAddress(string bindAddress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bindAddress);

        if (IPAddress.TryParse(bindAddress, out IPAddress? address))
        {
            bool isLocal = IPAddress.IsLoopback(address);
            return new CertificateEndpoints(
                isLocal ? new[] { "localhost" } : Array.Empty<string>(),
                isLocal
                    ? new[] { address, IPAddress.Loopback, IPAddress.IPv6Loopback }
                    : new[] { address });
        }

        return new CertificateEndpoints(new[] { bindAddress }, Array.Empty<IPAddress>());
    }

    public IReadOnlyList<string> Describe() =>
        DnsNames.Select(name => $"DNS:{name}")
            .Concat(Addresses.Select(address => $"IP:{address}"))
            .ToArray();
}
