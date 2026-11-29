namespace DiAvto.Application.Public;

public sealed record CreditCalculatorSettings(
    decimal AnnualRatePercent,
    decimal MinDownPaymentPercent,
    decimal MaxDownPaymentPercent,
    int MinTermMonths,
    int MaxTermMonths,
    int DefaultTermMonths,
    decimal MinAmount,
    decimal MaxAmount,
    string FormulaNote)
{
    public static CreditCalculatorSettings Default { get; } = new(
        18m,
        10m,
        70m,
        12,
        60,
        36,
        500_000m,
        10_000_000m,
        "Аннуитетный платёж: P × r / (1 − (1 + r)⁻ⁿ), где P — сумма кредита, r — месячная ставка, n — срок в месяцах.");
}

public interface ICreditCalculatorSettingsService
{
    Task<CreditCalculatorSettings> GetAsync(CancellationToken cancellationToken = default);
}
