using System.Net;
using BackupPlatform.StorageProviders.Abstractions;

namespace BackupPlatform.UnitTests.Storage;

public sealed class OutboundAddressPolicyTests
{
    public static TheoryData<string, bool> Addresses => new()
    {
        { "127.0.0.1", true },
        { "127.255.255.254", true },
        { "10.0.0.1", true },
        { "10.0.0.5", true },
        { "10.1.2.3", true },
        { "172.16.0.1", true },
        { "172.16.5.5", true },
        { "172.16.9.9", true },
        { "172.31.255.255", true },
        { "192.168.1.1", true },
        { "169.254.169.254", true },
        { "100.64.0.1", true },
        { "0.0.0.0", true },
        { "192.88.99.1", true },
        { "192.0.2.1", true },
        { "203.0.113.9", true },
        { "224.0.0.1", true },
        { "::", true },
        { "::1", true },
        { "fe80::1", true },
        { "fc00::1", true },
        { "fd00::1", true },
        { "fd12:3456::1", true },
        { "ff02::1", true },
        { "::ffff:127.0.0.1", true },
        { "::ffff:10.0.0.1", true },
        { "::ffff:10.1.1.1", true },
        { "::ffff:10.1.2.3", true },
        { "::ffff:172.16.0.1", true },
        { "::ffff:192.168.1.1", true },
        { "::ffff:169.254.169.254", true },
        { "::ffff:100.64.0.1", true },
        { "64:ff9b::7f00:1", true },
        { "64:ff9b::a9fe:a9fe", true },
        { "64:ff9b::a00:1", true },
        { "64:ff9b:1::a00:1", true },
        { "2002:7f00:1::1", true },
        { "2002:7f00:1::", true },
        { "2002:c0a8:0101::1", true },
        { "2001:db8::1", true },
        { "3fff::1", true },
        { "5f00::1", true },
        { "8.8.8.8", false },
        { "1.1.1.1", false },
        { "93.184.216.34", false },
        { "172.32.0.1", false },
        { "2606:4700:4700::1111", false },
        { "::ffff:8.8.8.8", false },
        { "::ffff:93.184.216.34", false },
        { "64:ff9b::808:808", false }
    };

    [Theory]
    [MemberData(nameof(Addresses))]
    public void AddressesAreRestrictedOnlyOutsideThePublicInternet(string address, bool restricted) =>
        Assert.Equal(restricted, OutboundAddressPolicy.IsRestricted(IPAddress.Parse(address)));
}
