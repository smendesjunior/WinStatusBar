using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public class DashboardReadingTests
{
    private static readonly Uri Billing = new("https://api.openai.com/v1/dashboard/billing/credit_grants");
    private static readonly Uri Usage = new("https://api.openai.com/v1/dashboard/organization/usage/completions");
    private static readonly Uri Costs = new("https://api.openai.com/v1/dashboard/organization/costs");
    private const string Tokens = """{"data":[{"start_time":1793923200,"results":[{"input_tokens":125}]}]}""";
    private const string Charges = """{"data":[{"start_time":1793923200,"results":[{"amount":{"value":2.50},"organization_name":"Equipe"}]}]}""";
    private const string Credit = """{"total_available":12.34}""";

    [Fact]
    public void BalanceIsReadyEvenWhenUsageIsUnavailable()
    {
        var reading = new DashboardReading();
        var result = reading.Observe(Billing, Credit);
        Assert.NotNull(result);
        Assert.Equal(12.34m, result.Balance);
        Assert.Empty(result.Days);
        Assert.Null(result.Account);
        Assert.True(reading.HasCredit);
        Assert.False(reading.Complete);
        Assert.Throws<InvalidOperationException>(() => reading.Observe(Usage, """{"data":[],"has_more":true}"""));
        Assert.False(reading.Complete);
    }

    [Fact]
    public void MissingOrUntrustedDataNeverBecomesAZeroBalance()
    {
        var reading = new DashboardReading();
        Assert.Null(reading.Observe(new Uri("https://example.org" + Billing.AbsolutePath), Credit));
        Assert.Null(reading.Observe(new Uri("http://api.openai.com" + Billing.AbsolutePath), Credit));
        Assert.Throws<FormatException>(() => reading.Observe(Billing, "{}"));
        Assert.False(reading.HasCredit);
        Assert.Equal(0m, reading.Observe(Billing, """{"total_available":0}""")?.Balance);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyMatchingReportsProduceACompleteSnapshot(bool balanceFirst)
    {
        var reading = new DashboardReading();
        if (balanceFirst) Assert.NotNull(reading.Observe(Billing, Credit));
        Assert.Null(reading.Observe(Costs, Charges));
        Assert.False(reading.Complete);
        if (!balanceFirst) Assert.Null(reading.Observe(Usage, Tokens));
        var snapshot = balanceFirst ? reading.Observe(Usage, Tokens) : reading.Observe(Billing, Credit);
        Assert.True(reading.Complete);
        Assert.NotNull(snapshot);
        Assert.Equal("Equipe", snapshot.Account);
        Assert.Equal(12.34m, snapshot.Balance);
        var day = Assert.Single(snapshot.Days);
        Assert.Equal(2.50m, day.Cost);
        Assert.Equal(125, day.Input);
        var next = new DashboardReading().Observe(Billing, Credit);
        Assert.Empty(next!.Days);
        Assert.Null(next.Account);
    }
}
