using System.Text.Json.Serialization;
using DiAvto.Application.Pricing;

namespace DiAvto.Application.Search;

/// <summary>
/// Снимок бюджета поиска: сколько клиент готов потратить, сколько уходит на
/// сопутствующие расходы и сколько остаётся на автомобиль.
/// Сохраняется в <c>SearchRequest.CriteriaJson</c>, чтобы результаты можно было
/// показать даже после изменения тарифов.
/// </summary>
public sealed class SearchBudgetPlan
{
    public PriceCurrency Currency { get; set; }

    /// <summary>Валюта источника, в которой считается остаток на автомобиль (CNY / JPY / KRW).</summary>
    public string LocalCurrency { get; set; } = "CNY";

    public decimal? BudgetFromRub { get; set; }
    public decimal? BudgetToRub { get; set; }

    /// <summary>Бюджет в валюте источника (для Китая — юани, Японии — иены, Кореи — воны).</summary>
    public decimal? BudgetFromLocal { get; set; }
    public decimal? BudgetToLocal { get; set; }

    public decimal ExpensesRub { get; set; }
    public decimal? ExpensesLocal { get; set; }

    public decimal? CarBudgetFromRub { get; set; }
    public decimal? CarBudgetToRub { get; set; }
    public decimal? CarBudgetFromLocal { get; set; }
    public decimal? CarBudgetToLocal { get; set; }

    public decimal ExchangeRate { get; set; }
    public decimal MarkupPercent { get; set; }

    public List<ImportCostLine> Lines { get; set; } = [];

    // Исторические имена для китайских бюджетов (совместимость со старыми снимками CriteriaJson).
    public decimal? BudgetFromCny
    {
        get => LocalCurrency == "CNY" ? BudgetFromLocal : null;
        set { if (value is not null) BudgetFromLocal = value; }
    }

    public decimal? BudgetToCny
    {
        get => LocalCurrency == "CNY" ? BudgetToLocal : null;
        set { if (value is not null) BudgetToLocal = value; }
    }

    public decimal? ExpensesCny
    {
        get => LocalCurrency == "CNY" ? ExpensesLocal : null;
        set { if (value is not null) ExpensesLocal = value; }
    }

    public decimal? CarBudgetFromCny
    {
        get => LocalCurrency == "CNY" ? CarBudgetFromLocal : null;
        set { if (value is not null) CarBudgetFromLocal = value; }
    }

    public decimal? CarBudgetToCny
    {
        get => LocalCurrency == "CNY" ? CarBudgetToLocal : null;
        set { if (value is not null) CarBudgetToLocal = value; }
    }

    [JsonIgnore]
    public bool HasBudgetFrom => BudgetFromRub is not null || BudgetFromLocal is not null || BudgetFromCny is not null;

    [JsonIgnore]
    public bool HasBudgetTo => BudgetToRub is not null || BudgetToLocal is not null || BudgetToCny is not null;

    [JsonIgnore]
    public bool HasBudget => HasBudgetFrom || HasBudgetTo;

    [JsonIgnore]
    public bool HasBudgetRange => HasBudgetFrom && HasBudgetTo;

    [JsonIgnore]
    public bool IsTooLow =>
        (BudgetToRub is not null && (CarBudgetToRub ?? 0m) <= 0m) ||
        (BudgetToLocal is not null && (CarBudgetToLocal ?? 0m) <= 0m) ||
        (BudgetToCny is not null && (CarBudgetToCny ?? 0m) <= 0m);
}

public static class SearchBudgetPlanner
{
    /// <summary>
    /// Считает бюджет «под ключ» по актуальной модели расходов.
    /// Стоимость автомобиля находится обратным расчётом из бюджета.
    /// </summary>
    /// <param name="localCurrency">Валюта источника (CNY / JPY / KRW). Если не задана, определяется по выбранной валюте бюджета.</param>
    public static SearchBudgetPlan Build(
        decimal? budgetFrom,
        decimal? budgetTo,
        PriceCurrency currency,
        ImportPricingParameters template,
        string? localCurrency = null)
    {
        var local = string.IsNullOrWhiteSpace(localCurrency)
            ? SourceCurrencies.LocalCurrency(currency)
            : localCurrency.Trim().ToUpperInvariant();

        var localRate = template.Rates.RateFor(local);
        if (localRate <= 0m)
        {
            throw new InvalidOperationException($"Курс {local}/RUB недоступен для пересчёта бюджета.");
        }

        // Бюджет в валюте источника или в рублях. Для не-рублёвой валюты,
        // отличной от валюты источника, пересчитываем через рубль.
        var budgetCurrency = currency == PriceCurrency.Rub ? "RUB" : SourceCurrencies.ToCurrencyCode(currency);
        decimal? ToRub(decimal? amount)
        {
            if (amount is null)
            {
                return null;
            }

            var rate = budgetCurrency == "RUB" ? 1m : template.Rates.RateFor(budgetCurrency);
            if (rate <= 0m)
            {
                throw new InvalidOperationException($"Курс {budgetCurrency}/RUB недоступен для пересчёта бюджета.");
            }

            return amount.Value * rate;
        }

        var budgetFromRub = ToRub(budgetFrom);
        var budgetToRub = ToRub(budgetTo);

        var plan = new SearchBudgetPlan
        {
            Currency = currency,
            LocalCurrency = local,
            ExchangeRate = localRate,
            MarkupPercent = 0m
        };

        if (budgetCurrency == "RUB")
        {
            plan.BudgetFromRub = budgetFromRub;
            plan.BudgetToRub = budgetToRub;
            plan.BudgetFromLocal = budgetFromRub is null
                ? null
                : PricingCalculator.TryRubToCurrency(budgetFromRub.Value, localRate, 0m);
            plan.BudgetToLocal = budgetToRub is null
                ? null
                : PricingCalculator.TryRubToCurrency(budgetToRub.Value, localRate, 0m);
        }
        else if (string.Equals(budgetCurrency, local, StringComparison.OrdinalIgnoreCase))
        {
            plan.BudgetFromLocal = budgetFrom;
            plan.BudgetToLocal = budgetTo;
            plan.BudgetFromRub = budgetFromRub;
            plan.BudgetToRub = budgetToRub;
        }
        else
        {
            // Бюджет задан в другой локальной валюте — показываем его в рублях,
            // а остаток на автомобиль считаем в валюте источника.
            plan.BudgetFromRub = budgetFromRub;
            plan.BudgetToRub = budgetToRub;
            plan.BudgetFromLocal = budgetFromRub is null
                ? null
                : PricingCalculator.TryRubToCurrency(budgetFromRub.Value, localRate, 0m);
            plan.BudgetToLocal = budgetToRub is null
                ? null
                : PricingCalculator.TryRubToCurrency(budgetToRub.Value, localRate, 0m);
        }

        var breakdownFrom = budgetFromRub is null
            ? null
            : ImportBudgetSolver.SolveMaxCarPriceRub(budgetFromRub.Value, template);

        var breakdownTo = budgetToRub is null
            ? null
            : ImportBudgetSolver.SolveMaxCarPriceRub(budgetToRub.Value, template);

        var display = breakdownTo ?? breakdownFrom;
        if (display is not null)
        {
            plan.Lines = display.Lines
                .Where(x => !string.Equals(x.Title, "Автомобиль", StringComparison.Ordinal))
                .ToList();
            plan.ExpensesRub = display.ExpensesRub;
            plan.ExpensesLocal = PricingCalculator.TryRubToCurrency(display.ExpensesRub, localRate, 0m);
        }

        if (breakdownFrom is not null)
        {
            plan.CarBudgetFromRub = breakdownFrom.CarPriceRub;
            plan.CarBudgetFromLocal = PricingCalculator.TryRubToCurrency(breakdownFrom.CarPriceRub, localRate, 0m);
        }

        if (breakdownTo is not null)
        {
            plan.CarBudgetToRub = breakdownTo.CarPriceRub;
            plan.CarBudgetToLocal = PricingCalculator.TryRubToCurrency(breakdownTo.CarPriceRub, localRate, 0m);
        }

        return plan;
    }
}
