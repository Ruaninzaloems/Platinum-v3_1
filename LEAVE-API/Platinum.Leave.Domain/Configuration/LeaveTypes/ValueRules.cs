namespace Platinum.Leave.Domain.Configuration.LeaveTypes;

/// <summary>Storage limits of the Leave_Type / Leave_TypeRule columns, shared by the validators.</summary>
public static class ValueRules
{
    public const int DescriptionMaxLength = 100;

    /// <summary>Largest value of a decimal(9,2) column.</summary>
    public const decimal MaxAmount = 9_999_999.99m;

    /// <summary>Largest value of a decimal(9,4) column (AccrualAmount).</summary>
    public const decimal MaxAccrualAmount = 99_999.9999m;

    /// <summary>Largest value of a smallint column.</summary>
    public const int MaxSmallInt = short.MaxValue;

    /// <summary>Largest value of the tinyint DeductionPriority column.</summary>
    public const int MaxDeductionPriority = byte.MaxValue;

    /// <summary>Open-ended EndDate, the EMS convention.</summary>
    public static readonly DateOnly OpenEndDate = new(9999, 12, 31);

    public static bool HasAtMostDecimals(decimal value, int decimals) => decimal.Round(value, decimals) == value;

    internal static void Required<T>(List<FieldError> errors, string field, string label, T? value)
        where T : struct
    {
        if (value is null)
        {
            errors.Add(new(field, $"{label} is required."));
        }
    }

    internal static void Defined<TEnum>(List<FieldError> errors, string field, string label, TEnum? value)
        where TEnum : struct, Enum
    {
        if (value is null)
        {
            errors.Add(new(field, $"{label} is required."));
        }
        else if (!Enum.IsDefined(value.Value))
        {
            errors.Add(new(field, $"{label} is not a valid option."));
        }
    }

    /// <summary>Non-negative (or positive) amount with at most <paramref name="decimals"/> places, within the column range.</summary>
    internal static void Amount(
        List<FieldError> errors,
        string field,
        string label,
        decimal? value,
        bool positive = false,
        int decimals = 2,
        decimal max = MaxAmount)
    {
        if (value is not decimal amount)
        {
            return;
        }

        if (positive ? amount <= 0 : amount < 0)
        {
            errors.Add(new(field, positive ? $"{label} must be greater than 0." : $"{label} cannot be negative."));
        }
        else if (amount > max)
        {
            errors.Add(new(field, $"{label} cannot exceed {max:#,##0.####}."));
        }
        else if (!HasAtMostDecimals(amount, decimals))
        {
            errors.Add(new(field, $"{label} can have at most {decimals} decimal places."));
        }
    }

    /// <summary>Whole number from <paramref name="min"/> up to the smallint maximum.</summary>
    internal static void Count(List<FieldError> errors, string field, string label, int? value, int min)
    {
        if (value is int count && (count < min || count > MaxSmallInt))
        {
            errors.Add(new(field, $"{label} must be between {min} and {MaxSmallInt}."));
        }
    }

    internal static void Description(List<FieldError> errors, string field, string label, string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            errors.Add(new(field, $"{label} is required."));
        }
        else if (trimmed.Length > DescriptionMaxLength)
        {
            errors.Add(new(field, $"{label} cannot be longer than {DescriptionMaxLength} characters."));
        }
    }

    internal static void Period(List<FieldError> errors, DateOnly? start, DateOnly? end, string what)
    {
        if (start is null)
        {
            errors.Add(new("StartDate", "Start Date is required."));
        }
        else if (end is DateOnly endDate && endDate < start)
        {
            errors.Add(new("EndDate", $"End Date cannot be before the {what} Start Date."));
        }
    }
}
