using BankOps.Modules.Identity.Domain;

namespace BankOps.Modules.Identity.Tests;

public sealed class BranchTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("")]
    [InlineData("IS")]
    [InlineData("IST0011234")]  // 10 karakter: sinirda, gecerli
    [InlineData("IST00112345")] // 11 karakter: sinirin bir ustu
    public void Sube_kodu_uzunluk_sinirlari_uygulanir(string code)
    {
        var result = Branch.Create(code, "Test Sube", "Istanbul", Now);

        if (code.Trim().Length is >= 3 and <= 10)
        {
            result.IsSuccess.Should().BeTrue();
        }
        else
        {
            result.IsFailure.Should().BeTrue();
            result.Error.Code.Should().Be("identity.branch.invalid_code");
        }
    }

    [Fact]
    public void Sube_adi_zorunludur()
    {
        var result = Branch.Create("IST001", "   ", "Istanbul", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.branch.invalid_name");
    }

    [Fact]
    public void Sube_kodu_buyuk_harfe_normallestirilir()
    {
        var result = Branch.Create("  ist001 ", " Kadikoy ", " Istanbul ", Now);

        result.IsSuccess.Should().BeTrue();
        result.Value.Code.Should().Be("IST001");
        result.Value.Name.Should().Be("Kadikoy");
        result.Value.City.Should().Be("Istanbul");
        result.Value.IsActive.Should().BeTrue();
    }
}
