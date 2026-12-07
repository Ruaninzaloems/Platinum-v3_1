using System.Text.Json.Serialization;
using Platinum.Leave.Api;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Api.Endpoints;
using Platinum.Leave.Api.Operations;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.ApprovalWorkflows;
using Platinum.Leave.Application.BulkUploads;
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
using Platinum.Leave.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<Platinum.Leave.Api.Auth.ConfiguredDatabase>();
builder.Services.AddPlatinumAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddScoped<LeaveSetupService>();
builder.Services.AddScoped<Platinum.Leave.Application.Permissions.LeavePermissionService>();
builder.Services.AddScoped<PositionApprovalService>();
builder.Services.AddScoped<ApprovalWorkflowService>();
builder.Services.AddScoped<ApprovalRoutingDataLoader>();
builder.Services.AddScoped<IApprovalSubjects, ApprovalSubjects>();
builder.Services.AddScoped<ApprovalEngine>();
builder.Services.AddScoped<ApprovalRetryTrigger>();
builder.Services.AddScoped<Platinum.Leave.Application.Workspace.WorkspaceService>();
builder.Services.AddSingleton<ApprovalRetrySchedule>();
builder.Services.AddSingleton<Platinum.Leave.Api.Operations.OperationProgressStore>();
builder.Services.AddScoped<Platinum.Leave.Application.Abstractions.IOperationProgress, Platinum.Leave.Api.Operations.HttpOperationProgress>();
// Final approval posts to the ledger through the posting handler; ApprovalProcessing:SubmissionEnabled switches processing on.
builder.Services.AddScoped<IApprovalPostingHandler, LeavePostingHandler>();
builder.Services.AddScoped<IApprovalPostingHandler, Platinum.Leave.Application.SchemeChanges.SchemeChangePostingHandler>();
builder.Services.AddSingleton(builder.Configuration.GetSection(ApprovalProcessingOptions.SectionName).Get<ApprovalProcessingOptions>() ?? new ApprovalProcessingOptions());
builder.Services.AddScoped<LeaveTypeService>();
builder.Services.AddScoped<LeaveSchemeService>();
builder.Services.AddScoped<Platinum.Leave.Application.Configuration.LegacyConversion.LegacyConversionService>();
builder.Services.AddScoped<Platinum.Leave.Application.Configuration.LegacyConversion.OpeningBalanceConversionService>();
builder.Services.AddScoped<LeaveReasonService>();
builder.Services.AddScoped<PublicHolidayService>();
builder.Services.AddScoped<PublicHolidayCalendar>();
builder.Services.AddScoped<LeaveDayService>();
builder.Services.AddScoped<FinancialYearGuard>();
builder.Services.AddScoped<LeaveCaptureService>();
builder.Services.AddScoped<LeaveDocumentService>();
builder.Services.AddScoped<LeaveCalendarService>();
builder.Services.AddScoped<LeaveRosterService>();
builder.Services.AddScoped<Platinum.Leave.Application.Reports.LeaveRegisterService>();
builder.Services.AddScoped<Platinum.Leave.Application.Reports.LeaveReportsService>();
builder.Services.AddScoped<LeaveAdjustmentService>();
builder.Services.AddScoped<LeaveSubmissionService>();
builder.Services.AddScoped<EmployeeLeaveSchemeService>();
builder.Services.AddScoped<EmployeeAssignmentService>();
builder.Services.AddScoped<EmployeeExtraLeaveTypeService>();
builder.Services.AddScoped<EmployeeCycleStartService>();
builder.Services.AddScoped<EmployeeSchemeImportService>();
builder.Services.AddScoped<EmployeeLegacyConversionService>();
builder.Services.AddScoped<TransactionUploadService>();
builder.Services.AddScoped<Platinum.Leave.Application.Accruals.AccrualRunService>();
builder.Services.AddScoped<Platinum.Leave.Application.Accruals.CycleEndService>();
builder.Services.AddScoped<Platinum.Leave.Application.Accruals.TerminationService>();
builder.Services.AddScoped<Platinum.Leave.Application.SchemeChanges.SchemeChangeChecks>();
builder.Services.AddScoped<Platinum.Leave.Application.SchemeChanges.SchemeChangeLeaveGuard>();
builder.Services.AddScoped<Platinum.Leave.Application.SchemeChanges.SchemeChangeClosingService>();
builder.Services.AddScoped<Platinum.Leave.Application.SchemeChanges.SchemeChangeService>();
builder.Services.AddSingleton(builder.Configuration.GetSection(Platinum.Leave.Application.Accruals.AccrualProcessingOptions.SectionName).Get<Platinum.Leave.Application.Accruals.AccrualProcessingOptions>() ?? new Platinum.Leave.Application.Accruals.AccrualProcessingOptions());
// Detects EMS final runs and posts accruals while AccrualProcessing:Enabled is on (off by default).
builder.Services.AddHostedService<AccrualWorker>();
var notificationOptions = builder.Configuration.GetSection(Platinum.Leave.Application.Notifications.NotificationOptions.SectionName).Get<Platinum.Leave.Application.Notifications.NotificationOptions>() ?? new Platinum.Leave.Application.Notifications.NotificationOptions();
notificationOptions.IsProductionEnvironment = builder.Environment.IsProduction();
builder.Services.AddSingleton(notificationOptions);
builder.Services.AddScoped<Platinum.Leave.Application.Notifications.INotificationRoutingSource, Platinum.Leave.Application.Notifications.NotificationRoutingSource>();
builder.Services.AddScoped<Platinum.Leave.Application.Notifications.NotificationService>();
// Generates and sends email/SMS notifications while Notifications:Enabled is on (off by default; see docs/notifications.md).
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddScoped<EntitlementChangeGate>();
builder.Services.AddScoped<ISchemeExtrasReconciliation, SchemeExtrasReconciliation>();
builder.Services.AddLeaveInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseClientDisconnects();
app.UseStatusCodePages();
// The Angular build in wwwroot (deployments only; ng serve proxies /api in development). Public, so before auth.
app.UseClientAppFiles();
app.UsePlatinumAuthentication();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapAuthEndpoints();
app.MapOperationProgressEndpoints();
app.MapSystemEndpoints();
app.MapLeaveSetupEndpoints();
app.MapLeavePermissionEndpoints();
app.MapPositionApprovalEndpoints();
app.MapApprovalWorkflowEndpoints();
app.MapAccrualRunEndpoints();
app.MapLeaveRegisterEndpoints();
app.MapLeaveReportEndpoints();
app.MapApprovalEndpoints();
app.MapWorkspaceEndpoints();
app.MapLeaveTypeEndpoints();
app.MapLeaveSchemeEndpoints();
app.MapLegacyConversionEndpoints();
app.MapOpeningBalanceConversionEndpoints();
app.MapLeaveReasonEndpoints();
app.MapPublicHolidayEndpoints();
app.MapEmployeeLeaveSchemeEndpoints();
app.MapEmployeeCycleStartEndpoints();
app.MapEmployeeSchemeImportEndpoints();
app.MapEmployeeLegacyConversionEndpoints();
app.MapBulkUploadEndpoints();
app.MapLeaveCaptureEndpoints();
app.MapLeaveCalendarEndpoints();
app.MapLeaveAdjustmentEndpoints();
app.MapSchemeChangeEndpoints();

// Last: client page links (never /api) return index.html.
app.MapClientAppFallback();

app.Run();

/// <summary>Entry point; public so integration tests can host the API.</summary>
public partial class Program;
