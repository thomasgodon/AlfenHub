using AlfenHub.Infrastructure.Knx;
using AlfenHub.Tests.TestData;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AlfenHub.Tests.Infrastructure;

public class KnxBuildingBusTests
{
    [Fact]
    public async Task Constructor_WithEmptyOptions_DoesNotThrow()
    {
        // What the options look like when the whole KnxOptions section is absent from the configuration.
        var options = Options.Create(new KnxOptions());

        await using var bus = new KnxBuildingBus(NullLogger<KnxBuildingBus>.Instance, new FakeSender(), options);

        Assert.Equal("KNX", bus.Name);
        Assert.False(bus.IsSwitchedOn);
        Assert.False(bus.IsEnabled);
        Assert.False(bus.IsConnected);
    }
}
