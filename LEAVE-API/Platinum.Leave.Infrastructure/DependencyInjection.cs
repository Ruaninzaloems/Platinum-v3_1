using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.ApprovalWorkflows;
using Platinum.Leave.Application.Authentication;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveReasons;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.PositionApprovals;
using Platinum.Leave.Infrastructure.Authentication;
using Platinum.Leave.Infrastructure.Persistence;
using Platinum.Leave.Infrastructure.Persistence.ApprovalRouting;
using Platinum.Leave.Infrastructure.Persistence.ApprovalWorkflows;
using Platinum.Leave.Infrastructure.Persistence.Employees;
using Platinum.Leave.Infrastructure.Persistence.LeaveAdjustments;
using Platinum.Leave.Infrastructure.Persistence.LeaveRequests;
using Platinum.Leave.Infrastructure.Persistence.Lookups;
using Platinum.Leave.Infrastructure.Persistence.PositionApprovals;
using Platinum.Leave.Infrastructure.Persistence.Repositories;
using Platinum.Leave.Infrastructure.Persistence.Users;

namespace Platinum.Leave.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddLeaveInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var connectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{DatabaseOptions.ConnectionStringName}' is not configured. " +
                $"Set ConnectionStrings:{DatabaseOptions.ConnectionStringName} (for development use dotnet user-secrets).");
        }

        services.AddDbContext<PlatinumLeaveDbContext>((serviceProvider, builder) =>
            DatabaseProviderConfigurator.Configure(
                builder,
                serviceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value,
                connectionString));

        services.AddScoped<DatabaseStatusService>();
        services.AddScoped<ILeaveSetupRepository, LeaveSetupRepository>();
        services.AddScoped<ILeaveTypeRepository, LeaveTypeRepository>();
        services.AddScoped<ILeaveTypeLookups, LeaveTypeLookups>();
        services.AddScoped<ILeaveTypeUsage, LeaveTypeUsage>();
        services.AddScoped<LeaveSchemeRepository>();
        services.AddScoped<ILeaveSchemeRepository>(provider => provider.GetRequiredService<LeaveSchemeRepository>());
        services.AddScoped<ILeaveTypeSchemeLinks>(provider => provider.GetRequiredService<LeaveSchemeRepository>());
        services.AddScoped<Application.Configuration.LegacyConversion.ILegacyConversionStore, Persistence.LegacyConversion.LegacyConversionStore>();
        services.AddScoped<ILeaveSchemeUsage, LeaveSchemeUsage>();
        services.AddScoped<ILeaveTypeExtras>(provider => provider.GetRequiredService<EmployeeAssignmentRepository>());
        services.AddScoped<IConditionOfServiceLookup, ConditionOfServiceLookup>();
        services.AddScoped<ILeaveReasonRepository, LeaveReasonRepository>();
        services.AddScoped<SqlPositionStructureLock>();
        services.AddScoped<IPositionApprovalRepository, PositionApprovalRepository>();
        services.AddScoped<IApprovalWorkflowRepository, ApprovalWorkflowRepository>();
        services.AddScoped<IApprovalRepository, ApprovalRepository>();
        services.AddScoped<IEmployeeBalanceLock, SqlEmployeeBalanceLock>();
        services.AddScoped<Application.Workspace.IEmployeePositionDirectory, EmployeePositionDirectory>();
        services.AddScoped<IEmployeeLeaveDataReader, EmployeeLeaveDataReader>();
        services.AddScoped<IEmployeeCycleStartRepository, EmployeeCycleStartRepository>();
        services.AddScoped<IWorkScheduleReader, WorkScheduleReader>();
        services.AddScoped<ICalendarDirectory, CalendarDirectory>();
        services.AddScoped<Application.Reports.ILeaveRegisterReader, Persistence.Reports.LeaveRegisterReader>();
        services.AddScoped<Application.Reports.ILeaveReportsReader, Persistence.Reports.LeaveReportsReader>();
        services.AddScoped<ILeaveAdjustmentRepository, LeaveAdjustmentRepository>();
        services.AddScoped<ILeaveLedgerWriter, LeaveLedgerWriter>();
        services.AddScoped<ILeaveProcessingModeReader, LeaveProcessingModeReader>();
        services.AddScoped<IFinancialYearSettingsReader, FinancialYearSettingsReader>();
        services.AddScoped<IEntitlementLock, SqlEntitlementLock>();
        services.AddScoped<EmployeeAssignmentRepository>();
        services.AddScoped<IEmployeeAssignmentRepository>(provider => provider.GetRequiredService<EmployeeAssignmentRepository>());
        services.AddScoped<ILeaveSchemeAssignments>(provider => provider.GetRequiredService<EmployeeAssignmentRepository>());
        services.AddScoped<IEmployeeExtraRepository>(provider => provider.GetRequiredService<EmployeeAssignmentRepository>());
        services.AddScoped<IEntitlementUsers>(provider => provider.GetRequiredService<EmployeeAssignmentRepository>());
        services.AddScoped<IEmployeeLeaveUsage, LeaveEmployeeUsage>();
        services.AddScoped<ILeaveRequestRepository, LeaveRequestRepository>();
        services.AddScoped<ILeaveBalanceReader, LeaveBalanceReader>();
        services.AddScoped<Application.Accruals.IAccrualRunRepository, Persistence.Accruals.AccrualRunRepository>();
        services.AddScoped<Application.Accruals.IPayrollRunReader, Persistence.Accruals.PayrollRunReader>();
        services.AddScoped<Application.Accruals.ICycleEndRepository, Persistence.Accruals.CycleEndRepository>();
        services.AddScoped<Application.Accruals.ITerminationRepository, Persistence.Accruals.TerminationRepository>();
        services.AddScoped<Application.SchemeChanges.ISchemeChangeRepository, Persistence.SchemeChanges.SchemeChangeRepository>();
        services.AddScoped<IUserEmployeeLink, UserEmployeeLink>();
        services.AddScoped<Application.Authorization.IUserPermissionReader, UserPermissionReader>();
        services.AddScoped<Application.Permissions.ILeaveRolePermissionRepository, LeaveRolePermissionRepository>();
        services.AddScoped<Application.BulkUploads.IUploadBatchRepository, Persistence.BulkUploads.UploadBatchRepository>();
        services.AddScoped<ILeaveDocumentRepository, LeaveDocumentRepository>();
        services.AddOptions<DocumentStorageOptions>().Bind(configuration.GetSection(DocumentStorageOptions.SectionName));
        services.AddScoped<IDocumentStorage, FileShareDocumentStorage>();
        services.AddSingleton(configuration.GetSection(LeaveDocumentOptions.SectionName).Get<LeaveDocumentOptions>() ?? new LeaveDocumentOptions());
        services.AddScoped<IPublicHolidayRepository, PublicHolidayRepository>();
        services.AddScoped<IHolidayDescriptionStorage, HolidayDescriptionStorage>();
        services.AddScoped<Application.Notifications.INotificationStore, Persistence.Notifications.NotificationStore>();
        services.AddScoped<Application.Notifications.INotificationDirectory, Persistence.Notifications.NotificationDirectory>();
        services.AddScoped<Application.Notifications.INotificationSubjectReader, Persistence.Notifications.NotificationSubjectReader>();
        services.AddScoped<Notifications.CommunicationSettings>();
        services.AddScoped<Application.Notifications.IEmailSender, Notifications.SmtpEmailSender>();
        services.AddScoped<Application.Notifications.ISmsSender, Notifications.SmsPortalSender>();
        services.AddHttpClient(Notifications.SmsPortalSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IUserCredentialStore, UserCredentialStore>();
        services.AddSingleton<IPasswordVerifier, EmsPasswordVerifier>();

        return services;
    }
}
