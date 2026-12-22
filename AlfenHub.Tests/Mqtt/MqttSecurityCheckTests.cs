using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class MqttSecurityCheckTests
{
    [Theory]
    [InlineData("broker.example.lan")]
    [InlineData("192.0.2.10")]
    [InlineData("mosquitto")] // a compose service name: the hub cannot tell it is the same host
    [InlineData("172.17.0.1")] // the Docker bridge address: same
    public void Warns_ForAPasswordSentUnencryptedToAnotherMachine(string host)
    {
        var warning = MqttSecurityCheck.GetWarning(new MqttOptions { Host = host, Password = "secret" });

        Assert.NotNull(warning);
        Assert.Contains(host, warning);
        Assert.DoesNotContain("secret", warning);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("[::1]")]
    [InlineData("host.docker.internal")]
    public void DoesNotWarn_ForTheHubsOwnMachine(string host)
    {
        Assert.Null(MqttSecurityCheck.GetWarning(new MqttOptions { Host = host, Password = "secret" }));
    }

    [Fact]
    public void DoesNotWarn_WithTls()
    {
        Assert.Null(MqttSecurityCheck.GetWarning(
            new MqttOptions { Host = "broker.example.lan", Password = "secret", UseTls = true }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void DoesNotWarn_WithoutAPassword(string? password)
    {
        Assert.Null(MqttSecurityCheck.GetWarning(
            new MqttOptions { Host = "broker.example.lan", Username = "alfenhub", Password = password }));
    }
}
