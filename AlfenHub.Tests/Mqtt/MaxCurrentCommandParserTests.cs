using AlfenHub.Infrastructure.Mqtt;
using Xunit;

namespace AlfenHub.Tests.Mqtt;

public class MaxCurrentCommandParserTests
{
    private const double Limit = 16;

    [Theory]
    [InlineData("16", 16f)]
    [InlineData("16.0", 16f)]
    [InlineData("0", 0f)]
    [InlineData("6.5", 6.5f)]
    [InlineData("0.0", 0f)]
    [InlineData("5", 5f)] // below 6 A is valid: it pauses charging
    [InlineData(" 10 ", 10f)]
    [InlineData("+8", 8f)]
    [InlineData("-0", 0f)]
    public void Accepts(string payload, float expected)
    {
        var result = MaxCurrentCommandParser.Parse(payload, Limit);

        Assert.True(result.IsAccepted);
        Assert.Equal(expected, result.Amperes);
        Assert.Null(result.Rejection);
    }

    [Theory]
    [InlineData("16.1")]
    [InlineData("32")]
    [InlineData("-0.1")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("16,5")] // a comma is not a decimal point
    [InlineData("1,6")]
    [InlineData("1e1")]
    [InlineData("0x10")]
    [InlineData("16 A")]
    [InlineData("{\"value\":16}")]
    public void Rejects(string payload)
    {
        var result = MaxCurrentCommandParser.Parse(payload, Limit);

        Assert.False(result.IsAccepted);
        Assert.Null(result.Amperes);
        Assert.False(string.IsNullOrWhiteSpace(result.Rejection));
    }

    [Fact]
    public void Rejects_ANullPayload()
    {
        Assert.False(MaxCurrentCommandParser.Parse(null, Limit).IsAccepted);
    }

    [Fact]
    public void TheLimitItselfIsAccepted_ForAFractionalLimitToo()
    {
        Assert.Equal(16.5f, MaxCurrentCommandParser.Parse("16.5", 16.5).Amperes);
        Assert.False(MaxCurrentCommandParser.Parse("16.6", 16.5).IsAccepted);
    }

    [Fact]
    public void TheReasonNamesTheLimit_WithAPoint()
    {
        var result = MaxCurrentCommandParser.Parse("20", 16.5);

        Assert.Equal("the value is above the limit of 16.5 A", result.Rejection);
    }

    [Fact]
    public void ParsesTheSame_WhateverTheMachinesLanguage()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            // Dutch (Belgium): the decimal separator is a comma.
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("nl-BE");

            Assert.Equal(6.5f, MaxCurrentCommandParser.Parse("6.5", Limit).Amperes);
            Assert.False(MaxCurrentCommandParser.Parse("6,5", Limit).IsAccepted);
            Assert.Equal(
                "the value is above the limit of 16.5 A",
                MaxCurrentCommandParser.Parse("20", 16.5).Rejection);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
