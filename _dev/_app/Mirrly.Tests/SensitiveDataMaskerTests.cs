using Mirrly.Models;
using Xunit;

namespace Mirrly.Tests;

public sealed class SensitiveDataMaskerTests
{
    [Theory]
    [InlineData("192.168.1.42", "Endpoint ***.***.*.** active", "192.168.1.42")]
    [InlineData("10.0.0.1:5555", "Endpoint **.*.*.*:**** active", "10.0.0.1")]
    [InlineData("172.16.8.0/24", "Endpoint ***.**.*.*/** active", "172.16.8.0")]
    public void MasksIpv4AndCidrAddresses(string input, string expectedMasked, string forbiddenRaw)
    {
        var masked = SensitiveDataMasker.Mask($"Endpoint {input} active");
        Assert.Equal(expectedMasked, masked);
        Assert.DoesNotContain(forbiddenRaw, masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("fe80::1ff:fe23:4567:890a%eth0", "eth0")]
    [InlineData("2001:0db8:85a3:0000:0000:8a2e:0370:7334", "85a3")]
    [InlineData("[::ffff:192.0.2.128]:5555", "192.0.2.128")]
    [InlineData("::1", "::1")]
    public void MasksMultiFormatIpv6Addresses(string ipv6, string forbiddenSegment)
    {
        var input = $"Connect {ipv6} failed";
        var masked = SensitiveDataMasker.Mask(input);
        Assert.NotEqual(input, masked);
        Assert.DoesNotContain(forbiddenSegment, masked, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(masked, SensitiveDataMasker.Mask(masked));
    }

    [Theory]
    [InlineData("AA:BB:CC:DD:EE:FF", "Device mac=**:**:**:**:**:**")]
    [InlineData("aa-bb-cc-dd-ee-ff", "Device mac=**-**-**-**-**-**")]
    [InlineData("AA:BB:CC:FF:FE:DD:EE:FF", "Device mac=**:**:**:**:**:**:**:**")]
    public void MasksMacAndEui64Addresses(string mac, string expectedMasked)
    {
        var masked = SensitiveDataMasker.Mask($"Device mac={mac}");
        Assert.Equal(expectedMasked, masked);
    }

    [Fact]
    public void MasksFileSystemPathsQrAndSecretsIdempotently()
    {
        var samples = new[]
        {
            @"C:\Users\alice\AppData\Local\Mirrly\errors.log",
            @"\\fileserver\share\dump\trace.txt",
            "/home/alice/.config/adbkey",
            "WIFI:T:ADB;S:debug-xyz;P:123456;;",
            "adb pair 192.168.1.50:37123 654321",
            "[ro.serialno]: [R5CT1234567]",
            "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secret.sig",
            "\"token\":\"super-secret-value\"",
        };

        foreach (var sample in samples)
        {
            var first = SensitiveDataMasker.Mask(sample);
            var second = SensitiveDataMasker.Mask(first);
            Assert.NotEqual(sample, first);
            Assert.Equal(first, second);
        }
    }
}
