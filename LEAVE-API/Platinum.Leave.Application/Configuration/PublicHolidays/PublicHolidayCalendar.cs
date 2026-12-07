using Platinum.Leave.Domain.Configuration.PublicHolidays;

namespace Platinum.Leave.Application.Configuration.PublicHolidays;

/// <summary>
/// The single V2 source of public holiday dates: configured Const_Holiday rows resolved with
/// <see cref="PublicHolidayResolver"/> (including observed Mondays). V2 never reads the legacy
/// Payroll_EmployeeCalander flags. Leave day counting in the V2 leave phase must use this service.
/// </summary>
public sealed class PublicHolidayCalendar(IPublicHolidayRepository repository)
{
    /// <summary>Distinct public holiday dates within the inclusive range, in date order.</summary>
    public async Task<IReadOnlyList<ResolvedHoliday>> GetHolidaysAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (to < from)
        {
            throw new ArgumentException("The range end cannot be before its start.", nameof(to));
        }

        return PublicHolidayResolver.Resolve(await repository.GetAllAsync(cancellationToken), from, to);
    }
}
