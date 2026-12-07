using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Application.Configuration;

/// <summary>
/// The municipality's financial year start month, from AAAA_ConfigSettings KeyName 'FinYearStartMonth' (EMS-wide;
/// 7 = July). A missing or invalid value means <see cref="FinancialYearLock.DefaultStartMonth"/>.
/// </summary>
public interface IFinancialYearSettingsReader
{
    Task<int> GetStartMonthAsync(CancellationToken cancellationToken);
}

/// <summary>The prior financial year lock for leave transactions (Leave Setup + EMS financial year).</summary>
public sealed class FinancialYearGuard(ILeaveSetupRepository setup, IFinancialYearSettingsReader settings, TimeProvider timeProvider)
{
    /// <summary>The earliest date leave transactions may be dated on today, or null when Leave Setup is missing.</summary>
    public async Task<DateOnly?> EarliestOpenDateAsync(CancellationToken cancellationToken)
    {
        if (await setup.GetAsync(cancellationToken) is not { } leaveSetup)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
        return FinancialYearLock.EarliestOpenDate(today, await settings.GetStartMonthAsync(cancellationToken), leaveSetup.PriorFinancialYearProcessingMonths);
    }
}
