using PaymentsApi.Payments;

namespace PaymentsApi.Tests;

/// <summary>Request validation without a database (UI-T05).</summary>
public sealed class PaymentValidationTests
{
    [Theory]
    [Trait("Id", "UI-T05")]
    [Trait("Category", "Unit")]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-100)]
    public void Validate_AmountZeroOrLess_AmountError(double amount)
    {
        var errors = PaymentEndpoints.Validate(new CreatePayment((decimal)amount, "EUR"));

        errors.Keys.ShouldBe(["amount"]);
        errors["amount"].ShouldBe(["Amount must be greater than 0."]);
    }

    [Theory]
    [Trait("Id", "UI-T05")]
    [Trait("Category", "Unit")]
    [InlineData("XYZ")]
    [InlineData("eur")]
    [InlineData("EURO")]
    public void Validate_UnknownCurrency_CurrencyError(string currency)
    {
        var errors = PaymentEndpoints.Validate(new CreatePayment(10m, currency));

        errors.Keys.ShouldBe(["currency"]);
        errors["currency"].ShouldBe(["Currency must be one of EUR, GBP, KES, USD."]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Validate_MissingFields_BothRequired()
    {
        var errors = PaymentEndpoints.Validate(new CreatePayment(null, null));

        errors["amount"].ShouldBe(["Amount is required."]);
        errors["currency"].ShouldBe(["Currency is required."]);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(10.123)]
    [InlineData(1_000_000.01)]
    public void Validate_TooPreciseOrTooLarge_AmountError(double amount)
    {
        PaymentEndpoints.Validate(new CreatePayment((decimal)amount, "USD")).ShouldContainKey("amount");
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0.01, "EUR")]
    [InlineData(25, "USD")]
    [InlineData(1_000_000, "KES")]
    public void Validate_ValidPayment_NoErrors(double amount, string currency)
    {
        PaymentEndpoints.Validate(new CreatePayment((decimal)amount, currency)).ShouldBeEmpty();
    }
}
