using WinStatusBar.Core.Ai;
using Xunit;

namespace WinStatusBar.Tests;

public class MicrosoftCreditsTextTests
{
    [Fact]
    public void ReadsRemainingTotalAndUsed()
    {
        var c = MicrosoftCreditsText.Parse("Alterar plano de assinatura\nSaldo de crédito de IA\nSua assinatura inclui créditos de IA que são recarregados no início de cada mês\nTotal restante\n42\n / 60 créditos\n18 usado\nAcompanhe o uso")!;
        Assert.Equal(42, c.Remaining);
        Assert.Equal(60, c.Total);
        Assert.Equal(18, c.Used);
    }

    [Fact]
    public void ReadsPlanFromTheSubscriptionsList()
    {
        var c = MicrosoftCreditsText.Parse("Assinaturas\nGerenciar: Microsoft 365 Family\nÉ renovada em 20/11/2026")!;
        Assert.Equal("Microsoft 365 Family", c.Plan);
        Assert.Null(c.Total);
    }

    [Fact]
    public void PageWithoutCreditsIsNull() => Assert.Null(MicrosoftCreditsText.Parse("Entrar\nConta da Microsoft"));

    [Theory]
    [InlineData("Storage\n25/60 credits")]
    [InlineData("AI credits\nStorage\n25/60 credits")]
    [InlineData("AI credit balance\n-2/60 credits")]
    [InlineData("AI credit balance\n1.5/60 credits")]
    [InlineData("AI credit balance\n61/60 credits")]
    [InlineData("AI credit balance\n5/60 credits\n10 used")]
    [InlineData("AI credit balance\n5/60 credits\n10/60 credits")]
    [InlineData("AI credit balance\n2/60 credits\nAI credits\n2/60 credits")]
    [InlineData("AI credit balance\n2147483648/2147483649 credits")]
    [InlineData("Saldo de crédito de IA\n0/0 créditos")]
    public void AmbiguousBalanceIsNotPublished(string text) => Assert.Null(MicrosoftCreditsText.Parse(text)?.Remaining);

    [Fact]
    public void AcceptsEmptyConfirmedBalanceOnlyFromServices()
    {
        Assert.Equal(0, MicrosoftCreditsText.Parse("AI credit balance\n0/60 credits\n60 used")?.Remaining);
        Assert.True(MicrosoftCreditsText.IsSource("https://account.microsoft.com/services/microsoft365/details"));
        Assert.False(MicrosoftCreditsText.IsSource("https://account.microsoft.com.example.org/services"));
        Assert.False(MicrosoftCreditsText.IsSource("https://account.microsoft.com/login"));
    }
}
