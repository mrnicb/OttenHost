using OttenHost.Services.RemoteAdmin;
using Xunit;

namespace OttenHost.Tests;

public sealed class SourceRconPacketTests
{
    [Fact]
    public void EncodeAndDecodePacket_RoundTripsCorrectly()
    {
        var bytes = SourceRconClient.EncodePacket(42, SourceRconClient.PacketTypeExecCommand, "SaveWorld");
        var ok = SourceRconClient.TryDecodePacket(bytes, out var id, out var type, out var body, out var consumed);

        Assert.True(ok);
        Assert.Equal(42, id);
        Assert.Equal(SourceRconClient.PacketTypeExecCommand, type);
        Assert.Equal("SaveWorld", body);
        Assert.Equal(bytes.Length, consumed);
    }
}
