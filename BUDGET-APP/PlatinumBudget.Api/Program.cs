using Microsoft.EntityFrameworkCore;
using PlatinumBudget.Api.Data;
using PlatinumBudget.Api.Integrations.ExternalBilling;
using PlatinumBudget.Api.Services;

// ---------- Global App Settings (../.env) ----------
// Loads the monorepo-root .env (see .env.example) into this process's
// environment before configuration binds. A real environment variable
// (Azure App Setting, CI, an explicit export) always wins.
static void LoadRootEnv()
{
    var envPath = Path.Combine(Directory.GetCurrentDirectory(), "..", ".env");
    if (!File.Exists(envPath)) return;
    foreach (var line in File.ReadAllLines(envPath))
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
        var idx = trimmed.IndexOf('=');
        if (idx <= 0) continue;
        var key = trimmed[..idx].Trim();
        var value = trimmed[(idx + 1)..].Trim();
        if (Environment.GetEnvironmentVariable(key) is null)
            Environment.SetEnvironmentVariable(key, value);
    }
}
LoadRootEnv();

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers().AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Platinum Budget Management API", Version = "v1" });
});

// BUDGET_DATABASE_URL (the global .env's collision-safe name for this module,
// checked first so this never accidentally picks up another module's
// DATABASE_URL when all are loaded from the same shared file) takes
// priority; falls back to the generic DATABASE_URL, then to
// ConnectionStrings:BudgetDb in appsettings (Development only — mirrors
// OVERTIME-API's pattern) so local dev doesn't need any env var set at all.
var databaseUrl = Environment.GetEnvironmentVariable("BUDGET_DATABASE_URL")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? builder.Configuration.GetConnectionString("BudgetDb")
    ?? "";
string connectionString;
if (databaseUrl.StartsWith("postgresql://") || databaseUrl.StartsWith("postgres://"))
{
    var uri = new Uri(databaseUrl);
    var userInfo = uri.UserInfo.Split(':', 2);
    var host = uri.Host;
    var port = uri.Port > 0 ? uri.Port : 5432;
    var database = uri.AbsolutePath.TrimStart('/');
    var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
    var sslMode = query["sslmode"] ?? "disable";
    connectionString = $"Host={host};Port={port};Database={database};Username={Uri.UnescapeDataString(userInfo[0])};Password={Uri.UnescapeDataString(userInfo.Length > 1 ? userInfo[1] : "")};SSL Mode={sslMode switch { "disable" => "Disable", "require" => "Require", "prefer" => "Prefer", "verify-full" => "Require", "verify-ca" => "Require", _ => "Prefer" }};Trust Server Certificate=true";
}
else
{
    connectionString = databaseUrl;
}
builder.Services.AddDbContext<BudgetDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<PlanningSpService>();
builder.Services.AddScoped<BudgetVersionService>();
builder.Services.AddScoped<BudgetStringService>();
builder.Services.AddScoped<ValidationService>();
builder.Services.AddScoped<VirementService>();
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<AiInsightsService>();
builder.Services.AddScoped<TariffModellingService>();
builder.Services.AddScoped<RevenueProjectionService>();
builder.Services.AddScoped<RebateProjectionService>();
builder.Services.AddScoped<BillingBudgetStringService>();
builder.Services.AddScoped<ExpenditureModellingService>();
builder.Services.AddScoped<ExpenditureProjectionService>();
builder.Services.AddScoped<CreditorLiabilityService>();
builder.Services.AddScoped<CreditorsBudgetStringService>();
builder.Services.AddScoped<HrPayrollCalculationService>();
builder.Services.AddScoped<StatutoryDeductionService>();
builder.Services.AddScoped<DefinedBenefitService>();
builder.Services.AddScoped<PayrollScenarioService>();
builder.Services.AddScoped<HrPayrollBudgetStringService>();
builder.Services.AddScoped<EmsProjectService>();
builder.Services.AddScoped<EmsBudgetVersionService>();
builder.Services.AddScoped<EmsBudgetConsumptionService>();
builder.Services.AddScoped<EmsVirementService>();
builder.Services.AddScoped<EmsNTValidationService>();
builder.Services.AddScoped<CostReflectiveTariffService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IActorProvider, HttpSessionActorProvider>();
builder.Services.AddExternalBilling(builder.Configuration);
builder.Services.AddHttpClient();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader();
    });
});

var app = builder.Build();

// Run schema init + (idempotent) seeding in the BACKGROUND so the HTTP port binds
// immediately. On Azure App Service the platform health-probes the listening port right after
// start; doing EnsureCreated + dozens of CREATE TABLE + streaming the 164MB
// SeedSystemConstants.sql BEFORE app.Run() delayed the bind past the startup window, so the
// site returned 503 "Application Error". The DB is provisioned idempotently (CREATE TABLE IF
// NOT EXISTS + per-table seed skips), so deferring this work is safe; any failure is logged
// and never crashes the API (the original block was un-guarded and would take the boot down).
_ = Task.Run(async () =>
{
  try
  {
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<BudgetDbContext>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""Projects"" ADD COLUMN IF NOT EXISTS ""IsRegistered"" BOOLEAN NOT NULL DEFAULT FALSE;");
    await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""Projects"" ADD COLUMN IF NOT EXISTS ""FinancialYear"" TEXT;");
    await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""Projects"" ADD COLUMN IF NOT EXISTS ""SingleMultiYear"" TEXT;");
    await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""Projects"" ADD COLUMN IF NOT EXISTS ""ProjectTypeName"" TEXT;");
    await db.Database.ExecuteSqlRawAsync(@"ALTER TABLE ""Projects"" ADD COLUMN IF NOT EXISTS ""CostingProject"" BOOLEAN NOT NULL DEFAULT FALSE;");

    var createCreditorsTablesSql = @"
        CREATE TABLE IF NOT EXISTS ""ExpenditureCategories"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Code"" TEXT NOT NULL,
            ""Name"" TEXT NOT NULL,
            ""Type"" TEXT NOT NULL DEFAULT 'EmployeeCosts',
            ""Department"" TEXT,
            ""MeasurementUnit"" TEXT NOT NULL DEFAULT '',
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_ExpenditureCategories_Code"" ON ""ExpenditureCategories"" (""Code"");
        CREATE TABLE IF NOT EXISTS ""CostItems"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""ExpenditureCategoryId"" INTEGER NOT NULL REFERENCES ""ExpenditureCategories""(""Id""),
            ""Name"" TEXT NOT NULL,
            ""ItemType"" TEXT NOT NULL DEFAULT 'Recurring',
            ""BasicCost"" NUMERIC NOT NULL DEFAULT 0,
            ""UnitRate"" NUMERIC NOT NULL DEFAULT 0,
            ""VatIndicator"" TEXT NOT NULL DEFAULT 'StandardRated',
            ""BlockStart"" NUMERIC,
            ""BlockEnd"" NUMERIC,
            ""EffectiveFrom"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""EffectiveTo"" TIMESTAMP WITH TIME ZONE,
            ""IsApproved"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""SupplierName"" TEXT,
            ""SupplierVatNumber"" TEXT,
            ""ContractReference"" TEXT,
            ""IsVariabilityFlagged"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""VariabilityType"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ModifiedBy"" TEXT,
            ""ModifiedOn"" TIMESTAMP WITH TIME ZONE
        );
        CREATE TABLE IF NOT EXISTS ""ExpenditureScenarios"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Name"" TEXT NOT NULL,
            ""Description"" TEXT,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""Status"" TEXT NOT NULL DEFAULT 'Draft',
            ""BaseInflationPercent"" NUMERIC NOT NULL DEFAULT 0,
            ""DemandAdjustmentPercent"" NUMERIC,
            ""Justification"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ApprovedBy"" TEXT,
            ""ApprovedOn"" TIMESTAMP WITH TIME ZONE
        );
        CREATE TABLE IF NOT EXISTS ""ExpenditureScenarioLines"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""ExpenditureScenarioId"" INTEGER NOT NULL REFERENCES ""ExpenditureScenarios""(""Id"") ON DELETE CASCADE,
            ""ExpenditureCategoryId"" INTEGER NOT NULL REFERENCES ""ExpenditureCategories""(""Id"") ON DELETE RESTRICT,
            ""BaseCostItemId"" INTEGER REFERENCES ""CostItems""(""Id""),
            ""CurrentUnitRate"" NUMERIC NOT NULL DEFAULT 0,
            ""CurrentBasicCost"" NUMERIC NOT NULL DEFAULT 0,
            ""ProjectedUnitRate"" NUMERIC NOT NULL DEFAULT 0,
            ""ProjectedBasicCost"" NUMERIC NOT NULL DEFAULT 0,
            ""InflationPercent"" NUMERIC NOT NULL DEFAULT 0,
            ""DemandAdjustmentPercent"" NUMERIC NOT NULL DEFAULT 0,
            ""CurrentExpenditure"" NUMERIC NOT NULL DEFAULT 0,
            ""ProjectedExpenditure"" NUMERIC NOT NULL DEFAULT 0,
            ""VarianceAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""VariancePercent"" NUMERIC NOT NULL DEFAULT 0,
            ""IsMaterialShift"" BOOLEAN NOT NULL DEFAULT FALSE
        );
        CREATE TABLE IF NOT EXISTS ""CreditorCategories"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Name"" TEXT NOT NULL,
            ""Type"" TEXT NOT NULL DEFAULT 'Current',
            ""PaymentTermDays"" INTEGER NOT NULL DEFAULT 30,
            ""InterestRate"" NUMERIC,
            ""ChargesInterest"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""InterestCalculationMethod"" TEXT,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE TABLE IF NOT EXISTS ""CreditorCategoryItems"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""CreditorCategoryId"" INTEGER NOT NULL REFERENCES ""CreditorCategories""(""Id"") ON DELETE CASCADE,
            ""ExpenditureCategoryId"" INTEGER NOT NULL REFERENCES ""ExpenditureCategories""(""Id"") ON DELETE CASCADE,
            ""PaymentRate30Days"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentRate60Days"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentRate90Days"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentRateOver90Days"" NUMERIC NOT NULL DEFAULT 0,
            UNIQUE (""CreditorCategoryId"", ""ExpenditureCategoryId"")
        );
        CREATE TABLE IF NOT EXISTS ""ExpenditureProjections"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""BudgetVersionId"" INTEGER REFERENCES ""BudgetVersions""(""Id""),
            ""ExpenditureCategoryId"" INTEGER NOT NULL REFERENCES ""ExpenditureCategories""(""Id"") ON DELETE RESTRICT,
            ""CostItemId"" INTEGER REFERENCES ""CostItems""(""Id""),
            ""ExpenditureScenarioId"" INTEGER REFERENCES ""ExpenditureScenarios""(""Id""),
            ""UnitRate"" NUMERIC NOT NULL DEFAULT 0,
            ""BasicCost"" NUMERIC NOT NULL DEFAULT 0,
            ""GrossExpenditure"" NUMERIC NOT NULL DEFAULT 0,
            ""VatAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""NetExpenditure"" NUMERIC NOT NULL DEFAULT 0,
            ""Year1Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year2Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year3Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""M1"" NUMERIC NOT NULL DEFAULT 0, ""M2"" NUMERIC NOT NULL DEFAULT 0,
            ""M3"" NUMERIC NOT NULL DEFAULT 0, ""M4"" NUMERIC NOT NULL DEFAULT 0,
            ""M5"" NUMERIC NOT NULL DEFAULT 0, ""M6"" NUMERIC NOT NULL DEFAULT 0,
            ""M7"" NUMERIC NOT NULL DEFAULT 0, ""M8"" NUMERIC NOT NULL DEFAULT 0,
            ""M9"" NUMERIC NOT NULL DEFAULT 0, ""M10"" NUMERIC NOT NULL DEFAULT 0,
            ""M11"" NUMERIC NOT NULL DEFAULT 0, ""M12"" NUMERIC NOT NULL DEFAULT 0,
            ""Status"" TEXT NOT NULL DEFAULT 'Draft',
            ""ScoaItemId"" INTEGER REFERENCES ""ScoaItems""(""Id""),
            ""ScoaFundId"" INTEGER REFERENCES ""ScoaFunds""(""Id""),
            ""ScoaFunctionId"" INTEGER REFERENCES ""ScoaFunctions""(""Id""),
            ""ScoaRegionId"" INTEGER REFERENCES ""ScoaRegions""(""Id""),
            ""ScoaCostingId"" INTEGER REFERENCES ""ScoaCostings""(""Id""),
            ""ApprovedBy"" TEXT,
            ""ApprovedOn"" TIMESTAMP WITH TIME ZONE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ModifiedBy"" TEXT,
            ""ModifiedOn"" TIMESTAMP WITH TIME ZONE
        );
        CREATE TABLE IF NOT EXISTS ""CreditorLiabilities"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ExpenditureCategoryId"" INTEGER NOT NULL REFERENCES ""ExpenditureCategories""(""Id"") ON DELETE RESTRICT,
            ""CreditorCategoryId"" INTEGER REFERENCES ""CreditorCategories""(""Id""),
            ""LiabilityType"" TEXT NOT NULL DEFAULT '',
            ""OpeningBalance"" NUMERIC NOT NULL DEFAULT 0,
            ""ProjectedExpenditure"" NUMERIC NOT NULL DEFAULT 0,
            ""ProjectedPayments"" NUMERIC NOT NULL DEFAULT 0,
            ""ClosingBalance"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentRate"" NUMERIC NOT NULL DEFAULT 0,
            ""ContraBankAccount"" TEXT,
            ""IsPriorYearLiability"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""Year1Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year2Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year3Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""ScoaItemId"" INTEGER REFERENCES ""ScoaItems""(""Id""),
            ""ScoaFundId"" INTEGER REFERENCES ""ScoaFunds""(""Id""),
            ""ScoaFunctionId"" INTEGER REFERENCES ""ScoaFunctions""(""Id""),
            ""ScoaRegionId"" INTEGER REFERENCES ""ScoaRegions""(""Id""),
            ""Status"" TEXT NOT NULL DEFAULT 'Draft',
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE TABLE IF NOT EXISTS ""CreditorPaymentArrangements"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""CreditorName"" TEXT NOT NULL,
            ""ReferenceNumber"" TEXT NOT NULL,
            ""TotalOutstanding"" NUMERIC NOT NULL DEFAULT 0,
            ""InstalmentAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentIntervalDays"" INTEGER NOT NULL DEFAULT 30,
            ""RemainingBalance"" NUMERIC NOT NULL DEFAULT 0,
            ""InterestRate"" NUMERIC,
            ""ArrangementStatus"" TEXT NOT NULL DEFAULT 'Active',
            ""StartDate"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""EndDate"" TIMESTAMP WITH TIME ZONE,
            ""ExpenditureCategoryId"" INTEGER REFERENCES ""ExpenditureCategories""(""Id""),
            ""ScoaItemId"" INTEGER REFERENCES ""ScoaItems""(""Id""),
            ""ScoaFunctionId"" INTEGER REFERENCES ""ScoaFunctions""(""Id""),
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE TABLE IF NOT EXISTS ""ForecastAssumptions"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Name"" TEXT NOT NULL,
            ""AssumptionType"" TEXT NOT NULL DEFAULT 'CPI',
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""Year1Value"" NUMERIC NOT NULL DEFAULT 0,
            ""Year2Value"" NUMERIC NOT NULL DEFAULT 0,
            ""Year3Value"" NUMERIC NOT NULL DEFAULT 0,
            ""Category"" TEXT,
            ""Justification"" TEXT,
            ""Version"" INTEGER NOT NULL DEFAULT 1,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ModifiedBy"" TEXT,
            ""ModifiedOn"" TIMESTAMP WITH TIME ZONE
        );
        CREATE TABLE IF NOT EXISTS ""CreditorsBudgetApprovals"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""EntityType"" TEXT NOT NULL,
            ""EntityId"" INTEGER NOT NULL,
            ""ApprovalType"" TEXT NOT NULL DEFAULT 'Submit',
            ""Stage"" INTEGER NOT NULL DEFAULT 1,
            ""Decision"" TEXT NOT NULL DEFAULT 'Pending',
            ""Comment"" TEXT,
            ""DecidedBy"" TEXT NOT NULL DEFAULT '',
            ""DecidedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
    ";
    await db.Database.ExecuteSqlRawAsync(createCreditorsTablesSql);

    var createHrPayrollTablesSql = @"
        CREATE TABLE IF NOT EXISTS ""PostEstablishments"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""PostCode"" TEXT NOT NULL,
            ""Title"" TEXT NOT NULL,
            ""Department"" TEXT,
            ""JobLevel"" TEXT,
            ""SalaryGrade"" INTEGER,
            ""SalaryNotch"" INTEGER,
            ""EmploymentType"" TEXT NOT NULL DEFAULT 'Permanent',
            ""Status"" TEXT NOT NULL DEFAULT 'Vacant',
            ""IsFunded"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""FundingSource"" TEXT,
            ""PlannedStartDate"" TIMESTAMP WITH TIME ZONE,
            ""PriorityStatus"" TEXT NOT NULL DEFAULT 'NotRanked',
            ""RankingScore"" NUMERIC NOT NULL DEFAULT 0,
            ""RecruitmentStrategy"" TEXT,
            ""JobDescription"" TEXT,
            ""BargainingUnit"" TEXT,
            ""EmployeeCategory"" TEXT,
            ""AnnualSalary"" NUMERIC NOT NULL DEFAULT 0,
            ""TotalCostToMunicipality"" NUMERIC NOT NULL DEFAULT 0,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""ScoaCostingCode"" TEXT,
            ""ModifiedBy"" TEXT,
            ""ModifiedOn"" TIMESTAMP WITH TIME ZONE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PostEstablishments_PostCode"" ON ""PostEstablishments"" (""PostCode"");

        CREATE TABLE IF NOT EXISTS ""SalaryStructures"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Grade"" INTEGER NOT NULL,
            ""Notch"" INTEGER NOT NULL,
            ""AnnualAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""HourlyRate"" NUMERIC,
            ""EffectiveDate"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""BargainingUnit"" TEXT,
            ""EmployeeCategory"" TEXT,
            ""JobLevel"" TEXT,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_SalaryStructures_Grade_Notch"" ON ""SalaryStructures"" (""Grade"", ""Notch"");

        CREATE TABLE IF NOT EXISTS ""SalaryIncreases"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""EmployeeCategory"" TEXT,
            ""BargainingUnit"" TEXT,
            ""PostLevel"" TEXT,
            ""IncreasePercentage"" NUMERIC NOT NULL DEFAULT 0,
            ""EffectiveDate"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""IsNotchProgression"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""IsLocked"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""ApprovedBy"" TEXT,
            ""ApprovedOn"" TIMESTAMP WITH TIME ZONE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""TemporaryContracts"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""EmployeeName"" TEXT NOT NULL,
            ""PostCode"" TEXT,
            ""Department"" TEXT,
            ""JobTitle"" TEXT,
            ""ContractStartDate"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""ContractEndDate"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""RemunerationType"" TEXT NOT NULL DEFAULT 'Monthly',
            ""Rate"" NUMERIC NOT NULL DEFAULT 0,
            ""CalculatedBudget"" NUMERIC NOT NULL DEFAULT 0,
            ""ContractStatus"" TEXT,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""CouncillorPositions"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""PositionTitle"" TEXT NOT NULL,
            ""CouncillorType"" TEXT NOT NULL DEFAULT 'FullTime',
            ""NumberOfPositions"" INTEGER NOT NULL DEFAULT 1,
            ""BasicSalary"" NUMERIC NOT NULL DEFAULT 0,
            ""TravelAllowance"" NUMERIC NOT NULL DEFAULT 0,
            ""CellphoneAllowance"" NUMERIC NOT NULL DEFAULT 0,
            ""MedicalContribution"" NUMERIC NOT NULL DEFAULT 0,
            ""OtherBenefits"" NUMERIC NOT NULL DEFAULT 0,
            ""TotalRemuneration"" NUMERIC NOT NULL DEFAULT 0,
            ""AnticipatedIncreasePercent"" NUMERIC NOT NULL DEFAULT 0,
            ""AdjustedTotalRemuneration"" NUMERIC NOT NULL DEFAULT 0,
            ""GazettedUpperLimit"" NUMERIC NOT NULL DEFAULT 0,
            ""ExceedsUpperLimit"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""WardCommitteeBudgets"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""WardNumber"" INTEGER NOT NULL,
            ""WardName"" TEXT,
            ""Region"" TEXT,
            ""NumberOfMembers"" INTEGER NOT NULL DEFAULT 10,
            ""NumberOfMeetings"" INTEGER NOT NULL DEFAULT 12,
            ""RatePerMeeting"" NUMERIC NOT NULL DEFAULT 0,
            ""AnticipatedRateIncreasePercent"" NUMERIC NOT NULL DEFAULT 0,
            ""AdjustedRatePerMeeting"" NUMERIC NOT NULL DEFAULT 0,
            ""TotalEstimatedCost"" NUMERIC NOT NULL DEFAULT 0,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""VariableBenefitHours"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Department"" TEXT,
            ""BenefitType"" TEXT NOT NULL DEFAULT 'Overtime',
            ""EstimatedHours"" NUMERIC NOT NULL DEFAULT 0,
            ""AverageRate"" NUMERIC NOT NULL DEFAULT 0,
            ""CalculatedCost"" NUMERIC NOT NULL DEFAULT 0,
            ""HistoricalHours"" NUMERIC,
            ""HistoricalCost"" NUMERIC,
            ""VariancePercent"" NUMERIC,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""TravelRequirements"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Department"" TEXT,
            ""ProjectReference"" TEXT,
            ""Destination"" TEXT,
            ""PurposeOfTravel"" TEXT,
            ""NumberOfOfficials"" INTEGER NOT NULL DEFAULT 1,
            ""NumberOfTrips"" INTEGER NOT NULL DEFAULT 1,
            ""EstimatedKilometres"" NUMERIC NOT NULL DEFAULT 0,
            ""AccommodationNights"" INTEGER NOT NULL DEFAULT 0,
            ""TravelDuration"" INTEGER NOT NULL DEFAULT 0,
            ""TransportMode"" TEXT NOT NULL DEFAULT 'OwnVehicle',
            ""EstimatedCost"" NUMERIC NOT NULL DEFAULT 0,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaProjectCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""TravelStandardRates"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""RateType"" TEXT NOT NULL,
            ""Classification"" TEXT NOT NULL DEFAULT 'Local',
            ""EmployeeLevel"" TEXT,
            ""RateAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""EffectiveDate"" TIMESTAMP WITH TIME ZONE NOT NULL,
            ""PolicyReference"" TEXT,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""StatutoryDeductions"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""DeductionType"" TEXT NOT NULL,
            ""CalculationMethod"" TEXT NOT NULL DEFAULT 'Percentage',
            ""Rate"" NUMERIC NOT NULL DEFAULT 0,
            ""Threshold"" NUMERIC,
            ""EmployerContributionRate"" NUMERIC,
            ""Description"" TEXT,
            ""IsActive"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_StatutoryDeductions_DeductionType"" ON ""StatutoryDeductions"" (""DeductionType"");

        CREATE TABLE IF NOT EXISTS ""PayrollLiabilities"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""LiabilityType"" TEXT NOT NULL,
            ""Department"" TEXT,
            ""EmployeeContribution"" NUMERIC NOT NULL DEFAULT 0,
            ""EmployerContribution"" NUMERIC NOT NULL DEFAULT 0,
            ""TotalLiability"" NUMERIC NOT NULL DEFAULT 0,
            ""PaymentPeriod"" TEXT,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""DefinedBenefitObligations"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""BenefitType"" TEXT NOT NULL DEFAULT 'PostRetirementMedical',
            ""Department"" TEXT,
            ""OpeningBalance"" NUMERIC NOT NULL DEFAULT 0,
            ""ServiceCost"" NUMERIC NOT NULL DEFAULT 0,
            ""InterestCost"" NUMERIC NOT NULL DEFAULT 0,
            ""BenefitPayments"" NUMERIC NOT NULL DEFAULT 0,
            ""ActuarialGainLoss"" NUMERIC NOT NULL DEFAULT 0,
            ""ClosingBalance"" NUMERIC NOT NULL DEFAULT 0,
            ""CurrentPortion"" NUMERIC NOT NULL DEFAULT 0,
            ""NonCurrentPortion"" NUMERIC NOT NULL DEFAULT 0,
            ""DiscountRate"" NUMERIC NOT NULL DEFAULT 0,
            ""InflationRate"" NUMERIC NOT NULL DEFAULT 0,
            ""SalaryGrowthRate"" NUMERIC NOT NULL DEFAULT 0,
            ""MortalityRate"" NUMERIC,
            ""TurnoverRate"" NUMERIC,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""LongServiceAwards"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Department"" TEXT,
            ""MilestoneYears"" INTEGER NOT NULL DEFAULT 10,
            ""BenefitAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""EligibleEmployees"" INTEGER NOT NULL DEFAULT 0,
            ""EstimatedPayments"" NUMERIC NOT NULL DEFAULT 0,
            ""CurrentPortion"" NUMERIC NOT NULL DEFAULT 0,
            ""NonCurrentPortion"" NUMERIC NOT NULL DEFAULT 0,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""PerformanceBonuses"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Department"" TEXT,
            ""EmployeeCategory"" TEXT,
            ""BonusPercentage"" NUMERIC NOT NULL DEFAULT 0,
            ""QualifyingEmployees"" INTEGER NOT NULL DEFAULT 0,
            ""AverageSalary"" NUMERIC NOT NULL DEFAULT 0,
            ""EstimatedTotalCost"" NUMERIC NOT NULL DEFAULT 0,
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""PayrollScenarios"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Name"" TEXT NOT NULL,
            ""Description"" TEXT,
            ""SalaryIncreasePercent"" NUMERIC NOT NULL DEFAULT 0,
            ""VacancyFillingPercent"" NUMERIC NOT NULL DEFAULT 0,
            ""BenefitAdjustmentPercent"" NUMERIC NOT NULL DEFAULT 0,
            ""OvertimeAdjustmentPercent"" NUMERIC,
            ""TravelAdjustmentPercent"" NUMERIC,
            ""TotalBaselineCost"" NUMERIC NOT NULL DEFAULT 0,
            ""TotalScenarioCost"" NUMERIC NOT NULL DEFAULT 0,
            ""VarianceAmount"" NUMERIC NOT NULL DEFAULT 0,
            ""VariancePercent"" NUMERIC NOT NULL DEFAULT 0,
            ""Status"" TEXT NOT NULL DEFAULT 'Draft',
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ApprovedBy"" TEXT,
            ""ApprovedOn"" TIMESTAMP WITH TIME ZONE
        );

        CREATE TABLE IF NOT EXISTS ""PayrollBudgetLines"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""Department"" TEXT,
            ""CostCategory"" TEXT NOT NULL DEFAULT 'BasicSalary',
            ""SubCategory"" TEXT,
            ""Year1Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year2Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""Year3Amount"" NUMERIC NOT NULL DEFAULT 0,
            ""M1"" NUMERIC NOT NULL DEFAULT 0,
            ""M2"" NUMERIC NOT NULL DEFAULT 0,
            ""M3"" NUMERIC NOT NULL DEFAULT 0,
            ""M4"" NUMERIC NOT NULL DEFAULT 0,
            ""M5"" NUMERIC NOT NULL DEFAULT 0,
            ""M6"" NUMERIC NOT NULL DEFAULT 0,
            ""M7"" NUMERIC NOT NULL DEFAULT 0,
            ""M8"" NUMERIC NOT NULL DEFAULT 0,
            ""M9"" NUMERIC NOT NULL DEFAULT 0,
            ""M10"" NUMERIC NOT NULL DEFAULT 0,
            ""M11"" NUMERIC NOT NULL DEFAULT 0,
            ""M12"" NUMERIC NOT NULL DEFAULT 0,
            ""Status"" TEXT NOT NULL DEFAULT 'Draft',
            ""FinancialYearId"" INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id""),
            ""ScoaItemCode"" TEXT,
            ""ScoaFundCode"" TEXT,
            ""ScoaFunctionCode"" TEXT,
            ""ScoaRegionCode"" TEXT,
            ""ScoaCostingCode"" TEXT,
            ""CreatedBy"" TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""HrPayrollBudgetApprovals"" (
            ""Id"" SERIAL PRIMARY KEY,
            ""EntityType"" TEXT NOT NULL,
            ""EntityId"" INTEGER NOT NULL,
            ""Decision"" TEXT NOT NULL DEFAULT 'Submitted',
            ""Comments"" TEXT,
            ""ApprovedBy"" TEXT NOT NULL DEFAULT '',
            ""ApprovedAt"" TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );
    ";
    await db.Database.ExecuteSqlRawAsync(createHrPayrollTablesSql);


      // ===== EMS Budget Database Tables (from Budget_DB_Table_Scheme_1772736315958.sql) =====
      var createEmsTablesSql = @"
          CREATE TABLE IF NOT EXISTS ""Const_BudgetAdjustmentType_Sys"" (
            ""AdjustmentType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentTypeDesc"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DisplayOrder"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierId"" VARCHAR(10)
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetConsumptionProcess_Sys"" (
            ""BudgetConsumptionProcess_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""BudgetConsumptionProcessDesc"" VARCHAR(500) NOT NULL,
            ""BudgetConsumptionProcessEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetLayout_Sys"" (
            ""BudgetLayout_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetLayoutDesc"" VARCHAR(100) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetSplitOptions"" (
            ""BudgetSplit_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetSplitDesc"" VARCHAR(200) NOT NULL,
            ""DivideBy_ID"" INTEGER NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetTransactionType_sys"" (
            ""BudgetTransactionType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetTransDesc"" VARCHAR(100),
            ""Enabled"" BOOLEAN,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetValidationRule_Sys"" (
            ""BudgetValidationRule_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetValidationRuleDesc"" VARCHAR(255) NOT NULL,
            ""BudgetValidationRuleApplicableOverallBudget"" BOOLEAN NOT NULL,
            ""BudgetValidationRuleEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_Department"" (
            ""Department_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DepartmentDesc"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DepartmentCode"" VARCHAR(50),
            ""StartDate"" TIMESTAMP,
            ""EndDate"" TIMESTAMP,
            ""VatApportionment"" INTEGER,
            ""ManagerPositionID"" INTEGER,
            ""ManagerStartDate"" TIMESTAMP,
            ""ManagerEndDate"" TIMESTAMP,
            ""FinYear"" VARCHAR(9)
        );
        CREATE TABLE IF NOT EXISTS ""Const_Division"" (
            ""Division_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DivisionDesc"" VARCHAR(200) NOT NULL,
            ""DivisionCode"" VARCHAR(50),
            ""DepartmentID"" INTEGER NOT NULL,
            ""DivisionParentID"" INTEGER,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""SCOAFunctionID"" INTEGER,
            ""HRPayrollSCOAFundID"" INTEGER,
            ""StartDate"" TIMESTAMP,
            ""EndDate"" TIMESTAMP,
            ""RegionID"" INTEGER,
            ""ProjectID"" INTEGER,
            ""ManagerPositionID"" INTEGER,
            ""ManagerStartDate"" TIMESTAMP,
            ""ManagerEndDate"" TIMESTAMP,
            ""ConditionOfServiceID"" INTEGER,
            ""DirectorateLevel"" BOOLEAN,
            ""FinYear"" VARCHAR(9)
        );
        CREATE TABLE IF NOT EXISTS ""Const_FunderType"" (
            ""Funder_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FunderName"" VARCHAR(100),
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_FundingSource"" (
            ""FundingSource_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FundingSourceDesc"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_FundManagement"" (
            ""DocumentType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DocumentTypeDesc"" VARCHAR(250) NOT NULL,
            ""FinancialYear"" VARCHAR(250) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""IsEditable"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_FundSourceChange"" (
            ""FundSourceChange_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FundSourceChangeDesc"" VARCHAR(500) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_GrantType"" (
            ""GrantTypeID"" SERIAL NOT NULL PRIMARY KEY,
            ""Name"" VARCHAR(100) NOT NULL,
            ""Description"" VARCHAR(500)
        );
        CREATE TABLE IF NOT EXISTS ""Const_KPIGroup"" (
            ""KPIGroup_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""KPIGroupName"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_KPIGroupDetail"" (
            ""KPIGroupDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""KPIGroupID"" INTEGER NOT NULL,
            ""KPIGroupName"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_NationalKPA_Sys"" (
            ""NKPA_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""NKPANumber"" INTEGER NOT NULL,
            ""NKPADesc"" VARCHAR(200) NOT NULL,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanAdjustmentReason_sys"" (
            ""AdjustmentReason_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""Number"" INTEGER NOT NULL,
            ""AdjustmentReason"" TEXT NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Lockdown"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""Reference"" VARCHAR(100) NOT NULL,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanAdjustmentType_sys"" (
            ""AdjustmentType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""Number"" INTEGER NOT NULL,
            ""AdjustmentType"" TEXT NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Lockdown"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanCapitalOperationalTypes_sys"" (
            ""Type_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""TypeName"" VARCHAR(50),
            ""TypeValue"" INTEGER,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""SortOrder"" INTEGER,
            ""StatusID"" INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanNetAssetItems"" (
            ""NetAssetItems_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""NTSCOAID"" UUID,
            ""SCOADesc"" VARCHAR(600),
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanNTValidations"" (
            ""NTValidation_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaItemId"" INTEGER NOT NULL,
            ""ScoaFunctionId"" INTEGER,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAFundCapital"" (
            ""SCOAFundCapital_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaFundId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAFundOperational"" (
            ""SCOAFundOperational_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaFundId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAItemAssetFBS"" (
            ""SCOAItemAssetFBS_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaItemId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""CreditDebit"" VARCHAR(6),
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAItemGainOR"" (
            ""SCOAItemGainOR_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaItemId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""CreditDebit"" VARCHAR(6),
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAItemLossOE"" (
            ""SCOAItemLossOE_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaItemId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""CreditDebit"" VARCHAR(6),
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAItemRevenueFBS"" (
            ""SCOAItemRevenueFBS_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaItemId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""BudgetType"" INTEGER,
            ""CreditDebit"" VARCHAR(6),
            ""FinYear"" VARCHAR(9),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanSCOAProjectFBS"" (
            ""SCOAProjectFBS_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaId"" INTEGER NOT NULL,
            ""IsEnable"" BOOLEAN,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FinYear"" VARCHAR(9)
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanVirementRules_sys"" (
            ""VirementRule_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""Priority"" INTEGER NOT NULL,
            ""VirementDesc"" VARCHAR(200) NOT NULL,
            ""VirementDefinition"" TEXT NOT NULL,
            ""VirementRuleDesc"" VARCHAR(500) NOT NULL,
            ""BusinessRule"" TEXT NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Option"" BOOLEAN NOT NULL,
            ""Lockdown"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER,
            ""VirementPolicyVersionID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSAnnualField_Detail"" (
            ""AnnualFieldDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AnnualFieldHeaderID"" INTEGER NOT NULL,
            ""DataTypeID"" INTEGER NOT NULL,
            ""AnnualFieldDesc"" VARCHAR(200) NOT NULL,
            ""AnnualFieldOrderID"" INTEGER NOT NULL,
            ""AnnualFieldEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSAnnualField_Header"" (
            ""AnnualFieldHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(10) NOT NULL,
            ""AnnualFieldSubmitted"" BOOLEAN NOT NULL,
            ""DataCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSCoreCompetencyRequirement"" (
            ""CoreCompetencyRequirement_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""CoreCompetencyRequirementTypeID"" INTEGER NOT NULL,
            ""CoreCompetencyRequirementDesc"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""CoreCompetencyRequirement"" VARCHAR(255)
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSCoreCompetencyRequirementType_sys"" (
            ""CoreCompetencyRequirementType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""CoreCompetencyRequirementTypeDesc"" VARCHAR(200) NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSDataType_Sys"" (
            ""DataType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DataTypeName"" VARCHAR(200) NOT NULL,
            ""DataTypeDesc"" VARCHAR(500) NOT NULL,
            ""DataTypeEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSDepartmentNKPAWeighting_Detail"" (
            ""DepartmentNKPAWeightingDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DepartmentNKPAWeightingHeaderID"" INTEGER NOT NULL,
            ""NationalKPADetailID"" INTEGER NOT NULL,
            ""Weighting"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSDepartmentNKPAWeighting_Header"" (
            ""DepartmentNKPAWeightingHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""DepartmentID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSIndicatorCustomField_Detail"" (
            ""CustomFieldDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""CustomFieldHeaderID"" INTEGER NOT NULL,
            ""DataTypeID"" INTEGER NOT NULL,
            ""CustomFieldDesc"" VARCHAR(200) NOT NULL,
            ""CustomFieldOrderID"" INTEGER NOT NULL,
            ""CustomFieldEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSIndicatorCustomField_Header"" (
            ""CustomFieldHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(10) NOT NULL,
            ""CustomFieldSubmitted"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSIndicatorProgress"" (
            ""Progress_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProgressDesc"" TEXT NOT NULL,
            ""ProgressEnabled"" BOOLEAN NOT NULL,
            ""ProgressDisplayOrder"" INTEGER NOT NULL,
            ""ProgressTargetExceeded"" BOOLEAN NOT NULL,
            ""ProgressTargetMet"" BOOLEAN NOT NULL,
            ""ProgressColourR"" INTEGER NOT NULL,
            ""ProgressColourG"" INTEGER NOT NULL,
            ""ProgressColourB"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""ProgressDescFull"" TEXT
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSIndicatorQuarterlySubmissionDeadline"" (
            ""KpiSubmissionDeadline_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""ResponsiblePostDeadlineQ1"" TIMESTAMP NOT NULL,
            ""ResponsiblePostDeadlineQ2"" TIMESTAMP NOT NULL,
            ""ResponsiblePostDeadlineQ3"" TIMESTAMP NOT NULL,
            ""ResponsiblePostDeadlineQ4"" TIMESTAMP NOT NULL,
            ""CustodianPostDeadlineQ1"" TIMESTAMP NOT NULL,
            ""CustodianPostDeadlineQ2"" TIMESTAMP NOT NULL,
            ""CustodianPostDeadlineQ3"" TIMESTAMP NOT NULL,
            ""CustodianPostDeadlineQ4"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSIndicatorUnitMeasure"" (
            ""UnitMeasure_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""DataTypeID"" INTEGER NOT NULL,
            ""UnitMeasureDesc"" VARCHAR(200) NOT NULL,
            ""UnitMeasureEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSMidYearField_Detail"" (
            ""MidYearFieldDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""MidYearFieldHeaderID"" INTEGER NOT NULL,
            ""DataTypeID"" INTEGER NOT NULL,
            ""MidYearFieldDesc"" VARCHAR(200) NOT NULL,
            ""MidYearFieldOrderID"" INTEGER NOT NULL,
            ""MidYearFieldEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSMidYearField_Header"" (
            ""MidYearFieldHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(10) NOT NULL,
            ""MidYearFieldSubmitted"" BOOLEAN NOT NULL,
            ""DataCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSOrganisationNKPAWeighting_Detail"" (
            ""OrganisationNKPAWeightingDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""OrganisationNKPAWeightingHeaderID"" INTEGER NOT NULL,
            ""NationalKPADetailID"" INTEGER NOT NULL,
            ""Weighting"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSOrganisationNKPAWeighting_Header"" (
            ""OrganisationNKPAWeightingHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSPostCoreCompetencyRequirement_Detail"" (
            ""PostCoreCompetencyRequirementDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""PostCoreCompetencyRequirementHeaderID"" INTEGER NOT NULL,
            ""CoreCompetencyRequirementID"" INTEGER NOT NULL,
            ""Weighting"" DECIMAL(16, 2) NOT NULL,
            ""Assigned"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSPostCoreCompetencyRequirement_Header"" (
            ""PostCoreCompetencyRequirementHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""JobProfileID"" INTEGER NOT NULL,
            ""Submitted"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PMSScorecardType"" (
            ""ScorecardType_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScorecardTypeDesc"" VARCHAR(200) NOT NULL,
            ""ScorecardTypeEnabled"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Costing_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(100),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(200),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(20) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Function_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(200),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(200),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(20) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Funds_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(200),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(100),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(20) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Project_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(200),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(100),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(10) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Regional_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(200),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(100),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(10) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Structure"" (
            ""ScoaID"" SERIAL NOT NULL PRIMARY KEY,
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""TableID"" INTEGER,
            ""TableName"" VARCHAR(50),
            ""PostingLevel"" VARCHAR(6),
            ""BreakDownAllowed"" VARCHAR(6),
            ""ScoaDesc"" VARCHAR(2000),
            ""ScoaShortDesc"" VARCHAR(400),
            ""ScoaParentID"" INTEGER,
            ""VoteTypeID"" INTEGER,
            ""DebitCreditID"" INTEGER,
            ""VatIndicatorID"" INTEGER,
            ""VatApportionment"" INTEGER,
            ""CapitalTimePeriodID"" INTEGER,
            ""IsCapexVote"" BOOLEAN,
            ""IsControlVote"" BOOLEAN,
            ""ParentID"" INTEGER,
            ""NTVatStatus"" VARCHAR(100),
            ""NTSCOAFile"" VARCHAR(200),
            ""NTScoaLevel"" VARCHAR(200),
            ""NTExcelRowNumber"" VARCHAR(100),
            ""NTPrinciple"" VARCHAR(1000),
            ""NTApplicableTo"" VARCHAR(1000),
            ""NTPostingLevelDescription"" VARCHAR(1000),
            ""NTScoaID"" UUID,
            ""NTParentScoaId"" UUID,
            ""DefinitionDescription"" VARCHAR(3000),
            ""Enabled"" BOOLEAN NOT NULL,
            ""Version"" VARCHAR(20) NOT NULL,
            ""NTGFSCode"" VARCHAR(50)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Activity"" (
            ""Activity_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""IDPItemID"" INTEGER NOT NULL,
            ""ActivityDesc"" TEXT,
            ""ActivityStatusID"" INTEGER NOT NULL,
            ""ActivityStartDate"" TIMESTAMP NOT NULL,
            ""ActivityEndDate"" TIMESTAMP NOT NULL,
            ""ResponsiblePersonID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ItemID"" INTEGER,
            ""DivisionID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ActivityProgress"" (
            ""ActivityProgress_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ActivityID"" INTEGER NOT NULL,
            ""ProgressPercent"" DECIMAL(16, 2) NOT NULL,
            ""ProgressComment"" VARCHAR(500) NOT NULL,
            ""ProgressCaptureDate"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjBudgetTemp"" (
            ""IDCount"" INTEGER NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER,
            ""DivisionID"" INTEGER,
            ""SingleMulti"" VARCHAR(10),
            ""DebitCredit"" VARCHAR(10),
            ""CapitalOperational"" INTEGER,
            ""ScoaItem"" VARCHAR(200),
            ""ScoaFund"" VARCHAR(200),
            ""ScoaFunction"" VARCHAR(200),
            ""ScoaCosting"" VARCHAR(200),
            ""ScoaProject"" VARCHAR(200),
            ""ScoaRegion"" VARCHAR(200),
            ""AdjustmentTypeID"" INTEGER,
            ""BudgetMonth1"" DECIMAL(18, 2),
            ""BudgetMonth2"" DECIMAL(18, 2),
            ""BudgetMonth3"" DECIMAL(18, 2),
            ""BudgetMonth4"" DECIMAL(18, 2),
            ""BudgetMonth5"" DECIMAL(18, 2),
            ""BudgetMonth6"" DECIMAL(18, 2),
            ""BudgetMonth7"" DECIMAL(18, 2),
            ""BudgetMonth8"" DECIMAL(18, 2),
            ""BudgetMonth9"" DECIMAL(18, 2),
            ""BudgetMonth10"" DECIMAL(18, 2),
            ""BudgetMonth11"" DECIMAL(18, 2),
            ""BudgetMonth12"" DECIMAL(18, 2),
            ""BudgetY1"" DECIMAL(18, 2),
            ""BudgetY2"" DECIMAL(18, 2),
            ""BudgetY3"" DECIMAL(18, 2),
            ""PlanProjectItemId"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""IDCountItem"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Adjustment"" (
            ""AdjustmentBudget_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""FromProjectId"" INTEGER NOT NULL,
            ""ToProjectId"" INTEGER NOT NULL,
            ""FromSCOAProjectID"" INTEGER,
            ""ToSCOAProjectID"" INTEGER,
            ""FromSCOAFunctionId"" INTEGER,
            ""ToSCOAFunctionId"" INTEGER,
            ""FromDivisionId"" INTEGER,
            ""ToDivisionId"" INTEGER,
            ""FromSCOAFundID"" INTEGER,
            ""ToSCOAFundID"" INTEGER,
            ""FromSCOARegion"" INTEGER,
            ""ToSCOARegion"" INTEGER,
            ""FromSCOAItem"" INTEGER,
            ""ToSCOAItem"" INTEGER,
            ""ReasonForAdjustment"" INTEGER,
            ""TypeOfAdjustment"" INTEGER NOT NULL,
            ""FromAvailableFund"" DECIMAL(16, 2),
            ""FromAdjustmentAmount"" DECIMAL(16, 2),
            ""FromNewAvailableBudget"" DECIMAL(16, 2),
            ""ToAvailableFund"" DECIMAL(16, 2),
            ""ToAdjustmentAmount"" DECIMAL(16, 2),
            ""ToNewAvailableBudget"" DECIMAL(16, 2),
            ""AdjustmentReferenceNumber"" VARCHAR(20),
            ""VersionNumber"" INTEGER,
            ""Status"" INTEGER,
            ""TransferBy"" INTEGER NOT NULL,
            ""TransferOn"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FromCapitalOperation"" INTEGER,
            ""ToCapitalOperation"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentApprovalRejections"" (
            ""AdjustmentApprovalRejectionId"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentBudgetId"" INTEGER,
            ""IsApproved"" BOOLEAN,
            ""ApprovedBy"" INTEGER,
            ""ApprovedOn"" TIMESTAMP,
            ""ApprovalRejectionFileName"" VARCHAR(500),
            ""IsRejected"" BOOLEAN,
            ""RejectReason"" TEXT,
            ""RejectedBy"" INTEGER,
            ""RejectedOn"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentBudgetApproval"" (
            ""AdjustmentBudgetApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsInitializeAdjustmentBudget"" BOOLEAN,
            ""ApprovedAdjustmentBudgetFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""CouncilApprovedDate"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER,
            ""IsCouncilApproved"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentBudgetPolicyApproval"" (
            ""AdjustmentBudgetPolicyApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsApprovedAdjustmentBudgetPolicy"" BOOLEAN,
            ""ApprovedAdjustmentBudgetPolicyFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""AdjustmentVersionId"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER,
            ""IsAdjustmentFinalApproved"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentBudgetVersion"" (
            ""AdjustmentBudgetVersion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""VersionNumber"" VARCHAR(20) NOT NULL,
            ""VersionName"" VARCHAR(500) NOT NULL,
            ""Comments"" VARCHAR(500) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentBudgetVersionDetail"" (
            ""AdjustmentBudgetVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentBudgetVersionID"" INTEGER NOT NULL,
            ""ProjectID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(18),
            ""IDPItemID"" INTEGER NOT NULL,
            ""CapitalOperation"" INTEGER NOT NULL,
            ""ScoaProjectID"" INTEGER NOT NULL,
            ""SCOACostingID"" INTEGER NOT NULL,
            ""ProjectTypeID"" INTEGER,
            ""PlanProjectItemID"" INTEGER NOT NULL,
            ""ProjectItemID"" INTEGER,
            ""SCOAItemID"" INTEGER NOT NULL,
            ""SCOAFundId"" INTEGER NOT NULL,
            ""BudgetAmount"" DECIMAL(16, 2),
            ""BudgetAmountCurP1"" DECIMAL(16, 2),
            ""BudgetAmountCurP2"" DECIMAL(16, 2),
            ""SCOAFunctionId"" INTEGER NOT NULL,
            ""SCOARegionId"" INTEGER NOT NULL,
            ""DivisionId"" INTEGER NOT NULL,
            ""BudgetSplitID"" INTEGER,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""ModificationNumber"" INTEGER,
            ""IsItemLocked"" BOOLEAN,
            ""CreditDebit"" VARCHAR(6),
            ""AdjutmentType"" INTEGER,
            ""LegislativeReasonAdjustment"" INTEGER,
            ""ReasonForAdjustment"" TEXT,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""GRAPClassification"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentBudgetVersionMonths"" (
            ""AdjustmentBudgetVersionMonth_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentBudgetVersionID"" INTEGER NOT NULL,
            ""AdjustmentProjectItemMonth_ID"" INTEGER,
            ""PlanAdjustmentProjectItemID"" INTEGER NOT NULL,
            ""MonthID"" INTEGER NOT NULL,
            ""UnitQuantity"" DECIMAL(16, 2) NOT NULL,
            ""UnitPrice"" DECIMAL(16, 2) NOT NULL,
            ""CaptureID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingBudgetVersion"" (
            ""AdjustmentFundingBudgetVersion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""VersionNumber"" VARCHAR(20) NOT NULL,
            ""VersionName"" VARCHAR(500) NOT NULL,
            ""Comments"" VARCHAR(500) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingBudgetVersionDetails"" (
            ""AdjustmentFundingBudgetVersionDetail_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentFundingBudgetVersionId"" INTEGER NOT NULL,
            ""AdjustmentFundingSourceBudgetDetail_ID"" INTEGER NOT NULL,
            ""AdjustmentFundingSourceBudgetHeaderID"" INTEGER NOT NULL,
            ""FinancialYear"" VARCHAR(9),
            ""FundingSourceID"" INTEGER,
            ""ScoaID"" INTEGER NOT NULL,
            ""FundingSourceBudget"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""UploadedDocument"" VARCHAR(255)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingSourceBudget_Detail"" (
            ""AdjustmentFundingSourceBudgetDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentFundingSourceBudgetHeaderID"" INTEGER NOT NULL,
            ""AdjustmentFundingSourceID"" INTEGER,
            ""ScoaID"" INTEGER NOT NULL,
            ""FundingSourceBudget"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""IsHidden"" BOOLEAN,
            ""UploadedDocument"" VARCHAR(255),
            ""RefFundingSourceDetailId"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingSourceBudget_Header"" (
            ""AdjustmentFundingSourceBudgetHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""Submitted"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""RefFundingSourceHeaderId"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingSourceChanges"" (
            ""PlanAdjustmentFundingSourceChange_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentFundingSourceDetailsID"" INTEGER NOT NULL,
            ""FundSourceChangeID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentFundingSourceDocs"" (
            ""AdjustmentFundingSourceDocs_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""SupportingDocsID"" INTEGER,
            ""AdjustmentFundingSourceBudgetDetailID"" INTEGER,
            ""ScoaID"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""RefFundingSourceDocsID"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentPolicyApproval"" (
            ""AdjustmentPolicyApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsApprovedAdjustmentPolicy"" BOOLEAN,
            ""ApprovedAdjustmentPolicyFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProject"" (
            ""AdjustmentProject_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProject_ID"" INTEGER,
            ""AdjustmentProjectName"" VARCHAR(500) NOT NULL,
            ""AdjustmentProjectDesc"" VARCHAR(500) NOT NULL,
            ""ProjectManagerID"" INTEGER,
            ""SupplyChainOfficialID"" INTEGER,
            ""CapitalOperation"" INTEGER,
            ""CostEstimate"" DECIMAL(16, 2) NOT NULL,
            ""ScoaProjectID"" INTEGER NOT NULL,
            ""EstimatedStartDate"" TIMESTAMP,
            ""EstimatedEndDate"" TIMESTAMP,
            ""ProjectStatus"" INTEGER NOT NULL,
            ""CommencementDate"" TIMESTAMP,
            ""FinYear"" VARCHAR(9),
            ""ProjectDetailDesc"" VARCHAR(500),
            ""ProjectCategoryID"" INTEGER,
            ""ProjectImplementAgentID"" INTEGER,
            ""Longitude"" VARCHAR(200),
            ""Latitude"" VARCHAR(200),
            ""ProgrammeManagerID"" INTEGER,
            ""FinancialControllerID"" INTEGER,
            ""ProjectTypeID"" INTEGER,
            ""EstimatedDuration"" INTEGER,
            ""ProjectDistinctionID"" INTEGER,
            ""IsDeleted"" BOOLEAN,
            ""HistoricalProjectCode"" VARCHAR(100),
            ""ProjectParentID"" INTEGER,
            ""SingleMultiYear"" VARCHAR(5),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER,
            ""IsRecommended"" BOOLEAN,
            ""ProjectCode"" INTEGER,
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectCosting"" (
            ""AdjustmentProjectCosting_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectCostingID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ScoaCostingID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectDivisions"" (
            ""AdjustmentProjectDivision_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectDivisionID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""DivisionID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectFunctions"" (
            ""AdjustmentProjectFunction_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectFunctionID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ScoaFunctionID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectFund"" (
            ""AdjustmentProjectFund_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectFundID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ScoaFundID"" INTEGER NOT NULL,
            ""FundAmount"" DECIMAL(16, 2),
            ""FundReference"" VARCHAR(200),
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectFundYear"" (
            ""AdjustmentProjectFundYear_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectFundYearID"" INTEGER,
            ""AdjustmentProjectFundID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9) NOT NULL,
            ""YearFundAmount"" DECIMAL(16, 2) NOT NULL,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectIDP"" (
            ""AdjustmentProjectIDP_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectIDPID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ParentIDPItemID"" INTEGER NOT NULL,
            ""AdjustmentProjectIDPItemID"" INTEGER NOT NULL,
            ""Percentage"" DECIMAL(5, 2) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""Latitude"" DECIMAL(18, 8),
            ""Longitude"" DECIMAL(18, 8),
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectItem"" (
            ""PlanAdjustmentProjectItem_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferencePlanProjectItem_ID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ProjectItemID"" INTEGER,
            ""SCOAItemID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9) NOT NULL,
            ""ProjectFundYearID"" INTEGER,
            ""SCOAFundId"" INTEGER,
            ""BudgetAmount"" DECIMAL(16, 2),
            ""BudgetAmountCurP1"" DECIMAL(16, 2),
            ""BudgetAmountCurP2"" DECIMAL(16, 2),
            ""AdjustedBudgetAmount"" DECIMAL(16, 2),
            ""AdjustedBudgetAmountCurP1"" DECIMAL(16, 2),
            ""AdjustedBudgetAmountCurP2"" DECIMAL(16, 2),
            ""SCOAFunctionId"" INTEGER,
            ""SCOARegionId"" INTEGER,
            ""DivisionId"" INTEGER,
            ""BudgetSplitID"" INTEGER,
            ""VirementId"" INTEGER,
            ""HistoricalProjectCode"" VARCHAR(100),
            ""AdjustmentId"" INTEGER,
            ""ModificationNumber"" INTEGER,
            ""SCOACostingID"" INTEGER,
            ""IsItemLocked"" BOOLEAN,
            ""CreditDebit"" VARCHAR(6),
            ""AdjutmentType"" INTEGER,
            ""LegislativeReasonAdjustment"" INTEGER,
            ""ReasonForAdjustment"" TEXT,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER,
            ""GRAPClassification"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""IsActiveForSCM"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectItemDocs"" (
            ""AdjustmentProjectItemDocs_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectItemDocsID"" INTEGER,
            ""SupportingDocsID"" INTEGER,
            ""PlanAdjustmentProjectItemID"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectItemMonth"" (
            ""AdjustmentProjectItemMonth_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectItemMonthID"" INTEGER,
            ""PlanAdjustmentProjectItemID"" INTEGER NOT NULL,
            ""MonthID"" INTEGER NOT NULL,
            ""UnitQuantity"" DECIMAL(16, 2) NOT NULL,
            ""UnitPrice"" DECIMAL(16, 2) NOT NULL,
            ""CaptureID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""AdjustmentVersionId"" INTEGER,
            ""AdjustedUnitPrice"" DECIMAL(16, 2)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectRecommendation"" (
            ""AdjustmentProjectRecommendation_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentProjectId"" INTEGER,
            ""IsRecommend"" BOOLEAN,
            ""RecommendBy"" INTEGER,
            ""RecommendOn"" TIMESTAMP,
            ""IsRejected"" BOOLEAN,
            ""RejectReason"" TEXT,
            ""RejectedBy"" INTEGER,
            ""RejectedOn"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectRecommendUsers"" (
            ""AdjustmentProjectRecommendUser_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentProjectId"" INTEGER,
            ""UserId"" INTEGER,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentProjectRegions"" (
            ""AdjustmentProjectRegion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ReferenceProjectRegionID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""ScoaRegionID"" INTEGER NOT NULL,
            ""RegionPercent"" DECIMAL(16, 2),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""AdjustmentVersionId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_AdjustmentTrackChanges"" (
            ""AdjustmentTrackChanges_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""AdjustmentPlanProjectItem_ID"" INTEGER,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9),
            ""ProjectItemID"" INTEGER,
            ""SCOAItemID"" INTEGER,
            ""SCOAFunctionId"" INTEGER,
            ""SCOAFundId"" INTEGER,
            ""SCOARegionId"" INTEGER,
            ""DivisionId"" INTEGER,
            ""OriginalBudgetAmount"" DECIMAL(16, 2),
            ""OriginalBudgetAmountCurP1"" DECIMAL(16, 2),
            ""OriginalBudgetAmountCurP2"" DECIMAL(16, 2),
            ""RevisedBudgetAmount"" DECIMAL(16, 2),
            ""RevisedBudgetAmountCurP1"" DECIMAL(16, 2),
            ""RevisedBudgetAmountCurP2"" DECIMAL(16, 2),
            ""Comment"" TEXT,
            ""CommentFor"" VARCHAR(50),
            ""IsProjectDeleted"" BOOLEAN,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentExportImportVersion_Header"" (
            ""BudgetAdjustmentExportImportVersionHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentExportImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""AdjustmentVersionID"" INTEGER NOT NULL,
            ""StatusID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""IsProjectRegistered"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentExportVersion_Detail"" (
            ""BudgetAdjustmentExportVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""FinYear1"" VARCHAR(50) NOT NULL,
            ""FinYear2"" VARCHAR(50) NOT NULL,
            ""FinYear3"" VARCHAR(50) NOT NULL,
            ""AdjustmentVersionID"" INTEGER NOT NULL,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""IDPItem"" TEXT NOT NULL,
            ""ProjectID"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""SingleMultiYear"" VARCHAR(5),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""SCOAProjectCode"" VARCHAR(200) NOT NULL,
            ""SCOAProject"" VARCHAR(4000) NOT NULL,
            ""SCOAFunctionCode"" VARCHAR(200) NOT NULL,
            ""SCOAFunction"" VARCHAR(4000) NOT NULL,
            ""MSCDepartmentCode"" VARCHAR(50) NOT NULL,
            ""MSCDepartment"" VARCHAR(200) NOT NULL,
            ""MSCDivisionCode"" VARCHAR(50) NOT NULL,
            ""MSCDivision"" VARCHAR(200) NOT NULL,
            ""MunicipalClassification"" VARCHAR(600) NOT NULL,
            ""SCOAFundCode"" VARCHAR(200) NOT NULL,
            ""SCOAFund"" VARCHAR(4000) NOT NULL,
            ""SCOARegionCode"" VARCHAR(200) NOT NULL,
            ""SCOARegion"" VARCHAR(4000) NOT NULL,
            ""SCOACostingCode"" VARCHAR(200) NOT NULL,
            ""SCOACosting"" VARCHAR(4000) NOT NULL,
            ""SCOAItemCode"" VARCHAR(200) NOT NULL,
            ""SCOAItem"" VARCHAR(4000) NOT NULL,
            ""ItemDescription"" VARCHAR(500),
            ""CurrentBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear2"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear3"" DECIMAL(16, 2) NOT NULL,
            ""AvailableBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""SplitType"" VARCHAR(50) NOT NULL,
            ""M1"" DECIMAL(16, 2) NOT NULL,
            ""M2"" DECIMAL(16, 2) NOT NULL,
            ""M3"" DECIMAL(16, 2) NOT NULL,
            ""M4"" DECIMAL(16, 2) NOT NULL,
            ""M5"" DECIMAL(16, 2) NOT NULL,
            ""M6"" DECIMAL(16, 2) NOT NULL,
            ""M7"" DECIMAL(16, 2) NOT NULL,
            ""M8"" DECIMAL(16, 2) NOT NULL,
            ""M9"" DECIMAL(16, 2) NOT NULL,
            ""M10"" DECIMAL(16, 2) NOT NULL,
            ""M11"" DECIMAL(16, 2) NOT NULL,
            ""M12"" DECIMAL(16, 2) NOT NULL,
            ""CreditDebit"" VARCHAR(50) NOT NULL,
            ""AdjustmentType"" TEXT,
            ""LegislativeAdjustmentReason"" TEXT,
            ""ReasonForAdjustment"" TEXT,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""GRAPClassification"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentImportVersion_Detail"" (
            ""BudgetAdjustmentImportVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetAdjustmentImportVersionNumber"" INTEGER NOT NULL,
            ""FinYear1"" VARCHAR(50) NOT NULL,
            ""FinYear2"" VARCHAR(50) NOT NULL,
            ""FinYear3"" VARCHAR(50) NOT NULL,
            ""AdjustmentVersionID"" INTEGER NOT NULL,
            ""AdjustmentProjectID"" INTEGER NOT NULL,
            ""IDPItem"" TEXT NOT NULL,
            ""ProjectID"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""SingleMultiYear"" VARCHAR(5),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""SCOAProjectCode"" VARCHAR(200) NOT NULL,
            ""SCOAProject"" VARCHAR(4000) NOT NULL,
            ""SCOAFunctionCode"" VARCHAR(200) NOT NULL,
            ""SCOAFunction"" VARCHAR(4000) NOT NULL,
            ""MSCDepartmentCode"" VARCHAR(50) NOT NULL,
            ""MSCDepartment"" VARCHAR(200) NOT NULL,
            ""MSCDivisionCode"" VARCHAR(50) NOT NULL,
            ""MSCDivision"" VARCHAR(200) NOT NULL,
            ""MunicipalClassification"" VARCHAR(600) NOT NULL,
            ""SCOAFundCode"" VARCHAR(200) NOT NULL,
            ""SCOAFund"" VARCHAR(4000) NOT NULL,
            ""SCOARegionCode"" VARCHAR(200) NOT NULL,
            ""SCOARegion"" VARCHAR(4000) NOT NULL,
            ""SCOACostingCode"" VARCHAR(200) NOT NULL,
            ""SCOACosting"" VARCHAR(4000) NOT NULL,
            ""SCOAItemCode"" VARCHAR(200) NOT NULL,
            ""SCOAItem"" VARCHAR(4000) NOT NULL,
            ""ItemDescription"" VARCHAR(500),
            ""CurrentBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear2"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear3"" DECIMAL(16, 2) NOT NULL,
            ""AvailableBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""SplitType"" VARCHAR(50) NOT NULL,
            ""M1"" DECIMAL(16, 2) NOT NULL,
            ""M2"" DECIMAL(16, 2) NOT NULL,
            ""M3"" DECIMAL(16, 2) NOT NULL,
            ""M4"" DECIMAL(16, 2) NOT NULL,
            ""M5"" DECIMAL(16, 2) NOT NULL,
            ""M6"" DECIMAL(16, 2) NOT NULL,
            ""M7"" DECIMAL(16, 2) NOT NULL,
            ""M8"" DECIMAL(16, 2) NOT NULL,
            ""M9"" DECIMAL(16, 2) NOT NULL,
            ""M10"" DECIMAL(16, 2) NOT NULL,
            ""M11"" DECIMAL(16, 2) NOT NULL,
            ""M12"" DECIMAL(16, 2) NOT NULL,
            ""CreditDebit"" VARCHAR(50) NOT NULL,
            ""AdjustmentType"" TEXT,
            ""LegislativeAdjustmentReason"" TEXT,
            ""ReasonForAdjustment"" TEXT,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""GRAPClassification"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentImportVersion_DetailException"" (
            ""BudgetAdjustmentImportVersionException_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentImportVersionDetailID"" INTEGER NOT NULL,
            ""ExceptionDetail"" VARCHAR(1000) NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentImportVersion_File"" (
            ""BudgetAdjustmentImportVersionFile_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetAdjustmentImportVersionNumber"" INTEGER NOT NULL,
            ""BudgetAdjustmentImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""BudgetAdjustmentImportVersionFileNameSaved"" VARCHAR(250) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetAdjustmentImportVersion_OverallException"" (
            ""BudgetAdjustmentImportVersionException_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetAdjustmentExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetAdjustmentImportVersionNumber"" INTEGER NOT NULL,
            ""ExceptionDetail"" VARCHAR(1000) NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetConsumption"" (
            ""BudgetConsumption_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(9),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetTransactionTypeID"" INTEGER,
            ""ModuleID"" INTEGER,
            ""PK_TransactionID"" INTEGER,
            ""TransactionTableName"" VARCHAR(100),
            ""ConsumingTransactionAmount"" DECIMAL(18, 2),
            ""ConsumingTransactionAmountMultiyear"" DECIMAL(18, 2),
            ""AdjustedTansactionAmount"" DECIMAL(18, 2),
            ""AvailableBudget"" DECIMAL(18, 2),
            ""AvailableBudgetMultiyear"" DECIMAL(18, 2),
            ""ProcessingMonth"" INTEGER,
            ""BudgetConsumptionProcessID"" INTEGER,
            ""OriginalBudgetToDate"" DECIMAL(18, 2),
            ""AdjustedBudgetToDate"" DECIMAL(18, 2),
            ""CapturedExpenditureToDate"" DECIMAL(18, 2),
            ""CapturedExpenditureToDateMultiyear"" DECIMAL(18, 2),
            ""ReserveToDate"" DECIMAL(18, 2),
            ""ReserveToDateMultiyear"" DECIMAL(18, 2),
            ""CommitToDate"" DECIMAL(18, 2),
            ""ActualToDate"" DECIMAL(18, 2),
            ""CurrentlyConsumedAmount"" DECIMAL(18, 2),
            ""CurrentlyConsumedAmountMultiyear"" DECIMAL(18, 2),
            ""InitialLine"" VARCHAR(100),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetConsumption_Import"" (
            ""BudgetConsumption_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(9),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetTransactionTypeID"" INTEGER,
            ""ModuleID"" INTEGER,
            ""PK_TransactionID"" INTEGER,
            ""TransactionTableName"" VARCHAR(100),
            ""ConsumingTransactionAmount"" DECIMAL(18, 2),
            ""ConsumingTransactionAmountMultiyear"" DECIMAL(18, 2),
            ""AdjustedTansactionAmount"" DECIMAL(18, 2),
            ""AvailableBudget"" DECIMAL(18, 2),
            ""AvailableBudgetMultiyear"" DECIMAL(18, 2),
            ""ProcessingMonth"" INTEGER,
            ""BudgetConsumptionProcessID"" INTEGER,
            ""OriginalBudgetToDate"" DECIMAL(18, 2),
            ""AdjustedBudgetToDate"" DECIMAL(18, 2),
            ""CapturedExpenditureToDate"" DECIMAL(18, 2),
            ""CapturedExpenditureToDateMultiyear"" DECIMAL(18, 2),
            ""ReserveToDate"" DECIMAL(18, 2),
            ""ReserveToDateMultiyear"" DECIMAL(18, 2),
            ""CommitToDate"" DECIMAL(18, 2),
            ""ActualToDate"" DECIMAL(18, 2),
            ""CurrentlyConsumedAmount"" DECIMAL(18, 2),
            ""CurrentlyConsumedAmountMultiyear"" DECIMAL(18, 2),
            ""InitialLine"" VARCHAR(100),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetMigration"" (
            ""BudgetMigration_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FromFinYear"" VARCHAR(9),
            ""ToFinYear"" VARCHAR(9),
            ""IsBudgetMigrated"" BOOLEAN,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalExportImportVersion_Header"" (
            ""BudgetOriginalExportImportVersionHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalExportImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""OriginalVersionID"" INTEGER NOT NULL,
            ""ProjectStatusID"" INTEGER NOT NULL,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""StatusID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""IsProjectRegistered"" BOOLEAN,
            ""BudgetVersionID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalExportVersion_Detail"" (
            ""BudgetOriginalExportVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""FinYear1"" VARCHAR(50) NOT NULL,
            ""FinYear2"" VARCHAR(50) NOT NULL,
            ""FinYear3"" VARCHAR(50) NOT NULL,
            ""VersionID"" INTEGER NOT NULL,
            ""IDPItem"" TEXT NOT NULL,
            ""ProjectID"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""SingleMultiYear"" VARCHAR(5),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""SCOAProjectCode"" VARCHAR(200) NOT NULL,
            ""SCOAProject"" VARCHAR(4000) NOT NULL,
            ""SCOAFunctionCode"" VARCHAR(200) NOT NULL,
            ""SCOAFunction"" VARCHAR(4000) NOT NULL,
            ""MSCDepartmentCode"" VARCHAR(50) NOT NULL,
            ""MSCDepartment"" VARCHAR(200) NOT NULL,
            ""MSCDivisionCode"" VARCHAR(50) NOT NULL,
            ""MSCDivision"" VARCHAR(200) NOT NULL,
            ""MunicipalClassification"" VARCHAR(600) NOT NULL,
            ""SCOAFundCode"" VARCHAR(200) NOT NULL,
            ""SCOAFund"" VARCHAR(4000) NOT NULL,
            ""SCOARegionCode"" VARCHAR(200) NOT NULL,
            ""SCOARegion"" VARCHAR(4000) NOT NULL,
            ""SCOACostingCode"" VARCHAR(200) NOT NULL,
            ""SCOACosting"" VARCHAR(4000) NOT NULL,
            ""SCOAItemCode"" VARCHAR(200) NOT NULL,
            ""SCOAItem"" VARCHAR(4000) NOT NULL,
            ""ItemDescription"" VARCHAR(500),
            ""CurrentBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear2"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear3"" DECIMAL(16, 2) NOT NULL,
            ""SplitType"" VARCHAR(50) NOT NULL,
            ""M1"" DECIMAL(16, 2) NOT NULL,
            ""M2"" DECIMAL(16, 2) NOT NULL,
            ""M3"" DECIMAL(16, 2) NOT NULL,
            ""M4"" DECIMAL(16, 2) NOT NULL,
            ""M5"" DECIMAL(16, 2) NOT NULL,
            ""M6"" DECIMAL(16, 2) NOT NULL,
            ""M7"" DECIMAL(16, 2) NOT NULL,
            ""M8"" DECIMAL(16, 2) NOT NULL,
            ""M9"" DECIMAL(16, 2) NOT NULL,
            ""M10"" DECIMAL(16, 2) NOT NULL,
            ""M11"" DECIMAL(16, 2) NOT NULL,
            ""M12"" DECIMAL(16, 2) NOT NULL,
            ""CreditDebit"" VARCHAR(50) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""GRAPClassification"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN,
            ""ActiveForSCM"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalImportVersion_Detail"" (
            ""BudgetOriginalImportVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetOriginalImportVersionNumber"" INTEGER NOT NULL,
            ""FinYear1"" VARCHAR(50) NOT NULL,
            ""FinYear2"" VARCHAR(50) NOT NULL,
            ""FinYear3"" VARCHAR(50) NOT NULL,
            ""VersionID"" INTEGER NOT NULL,
            ""IDPItem"" TEXT NOT NULL,
            ""ProjectID"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""SingleMultiYear"" VARCHAR(5),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""SCOAProjectCode"" VARCHAR(200) NOT NULL,
            ""SCOAProject"" VARCHAR(4000) NOT NULL,
            ""SCOAFunctionCode"" VARCHAR(200) NOT NULL,
            ""SCOAFunction"" VARCHAR(4000) NOT NULL,
            ""MSCDepartmentCode"" VARCHAR(50) NOT NULL,
            ""MSCDepartment"" VARCHAR(200) NOT NULL,
            ""MSCDivisionCode"" VARCHAR(50) NOT NULL,
            ""MSCDivision"" VARCHAR(200) NOT NULL,
            ""MunicipalClassification"" VARCHAR(600) NOT NULL,
            ""SCOAFundCode"" VARCHAR(200) NOT NULL,
            ""SCOAFund"" VARCHAR(4000) NOT NULL,
            ""SCOARegionCode"" VARCHAR(200) NOT NULL,
            ""SCOARegion"" VARCHAR(4000) NOT NULL,
            ""SCOACostingCode"" VARCHAR(200) NOT NULL,
            ""SCOACosting"" VARCHAR(4000) NOT NULL,
            ""SCOAItemCode"" VARCHAR(200) NOT NULL,
            ""SCOAItem"" VARCHAR(4000) NOT NULL,
            ""ItemDescription"" VARCHAR(500),
            ""CurrentBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear2"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear3"" DECIMAL(16, 2) NOT NULL,
            ""SplitType"" VARCHAR(50) NOT NULL,
            ""M1"" DECIMAL(16, 2) NOT NULL,
            ""M2"" DECIMAL(16, 2) NOT NULL,
            ""M3"" DECIMAL(16, 2) NOT NULL,
            ""M4"" DECIMAL(16, 2) NOT NULL,
            ""M5"" DECIMAL(16, 2) NOT NULL,
            ""M6"" DECIMAL(16, 2) NOT NULL,
            ""M7"" DECIMAL(16, 2) NOT NULL,
            ""M8"" DECIMAL(16, 2) NOT NULL,
            ""M9"" DECIMAL(16, 2) NOT NULL,
            ""M10"" DECIMAL(16, 2) NOT NULL,
            ""M11"" DECIMAL(16, 2) NOT NULL,
            ""M12"" DECIMAL(16, 2) NOT NULL,
            ""CreditDebit"" VARCHAR(50) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""GRAPClassification"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN,
            ""DeleteItem"" BOOLEAN,
            ""ActiveForSCM"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalImportVersion_DetailException"" (
            ""BudgetOriginalImportVersionException_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalImportVersionDetailID"" INTEGER NOT NULL,
            ""ExceptionDetail"" VARCHAR(1000) NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalImportVersion_File"" (
            ""BudgetOriginalImportVersionFile_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetOriginalImportVersionNumber"" INTEGER NOT NULL,
            ""BudgetOriginalImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""BudgetOriginalImportVersionFileNameSaved"" VARCHAR(250) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetOriginalImportVersion_OverallException"" (
            ""BudgetOriginalImportVersionException_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetOriginalExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetOriginalImportVersionNumber"" INTEGER NOT NULL,
            ""ExceptionDetail"" VARCHAR(1000) NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetRegister"" (
            ""BudgetRegister_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""PlanProjectItemID"" INTEGER,
            ""BudgetTransactionTypeID"" INTEGER,
            ""ModuleID"" INTEGER,
            ""PK_TransactionID"" INTEGER,
            ""TransactionTableName"" VARCHAR(100),
            ""TransactionAmount"" DECIMAL(18, 2),
            ""AvailableBudget"" DECIMAL(18, 2),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FinYear"" VARCHAR(9)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetRegisterBackup"" (
            ""BudgetRegister_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""PlanProjectItemID"" INTEGER,
            ""BudgetTransactionTypeID"" INTEGER,
            ""ModuleID"" INTEGER,
            ""PK_TransactionID"" INTEGER,
            ""TransactionTableName"" VARCHAR(100),
            ""TransactionAmount"" DECIMAL(18, 2),
            ""AvailableBudget"" DECIMAL(18, 2),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FinYear"" VARCHAR(9)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetRollover"" (
            ""BudgetRollOver_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FromFinYear"" VARCHAR(9),
            ""ToFinYear"" VARCHAR(9),
            ""IsBudgetRollover"" BOOLEAN,
            ""BudgetRolloverFileName"" VARCHAR(150),
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetVersion"" (
            ""BudgetVersion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""VersionNumber"" VARCHAR(20) NOT NULL,
            ""VersionName"" VARCHAR(500) NOT NULL,
            ""Comments"" VARCHAR(500) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetVersionDetail"" (
            ""BudgetVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetVersionID"" INTEGER NOT NULL,
            ""ProjectID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(18),
            ""IDPItemID"" INTEGER NOT NULL,
            ""CapitalOperation"" INTEGER NOT NULL,
            ""ScoaProjectID"" INTEGER NOT NULL,
            ""SCOACostingID"" INTEGER NOT NULL,
            ""ProjectTypeID"" INTEGER,
            ""PlanProjectItemID"" INTEGER NOT NULL,
            ""ProjectItemID"" INTEGER,
            ""SCOAItemID"" INTEGER NOT NULL,
            ""SCOAFundId"" INTEGER NOT NULL,
            ""BudgetAmount"" DECIMAL(16, 2),
            ""BudgetAmountCurP1"" DECIMAL(16, 2),
            ""BudgetAmountCurP2"" DECIMAL(16, 2),
            ""SCOAFunctionId"" INTEGER NOT NULL,
            ""SCOARegionId"" INTEGER NOT NULL,
            ""DivisionId"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetVersionMonths"" (
            ""BudgetVersionMonth_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetVersionID"" INTEGER NOT NULL,
            ""ProjectItemMonth_ID"" INTEGER,
            ""PlanProjectItemID"" INTEGER NOT NULL,
            ""MonthID"" INTEGER NOT NULL,
            ""UnitQuantity"" DECIMAL(16, 2) NOT NULL,
            ""UnitPrice"" DECIMAL(16, 2) NOT NULL,
            ""CaptureID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetZeroExportImportVersion_Header"" (
            ""BudgetZeroExportImportVersionHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetZeroExportImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""ZeroVersionID"" INTEGER NOT NULL,
            ""ProjectStatusID"" INTEGER NOT NULL,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""StatusID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""IsProjectRegistered"" BOOLEAN,
            ""BudgetVersionID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetZeroImportVersion_Detail"" (
            ""BudgetZeroImportVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetZeroExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetZeroImportVersionNumber"" INTEGER NOT NULL,
            ""FinYear1"" VARCHAR(50) NOT NULL,
            ""FinYear2"" VARCHAR(50) NOT NULL,
            ""FinYear3"" VARCHAR(50) NOT NULL,
            ""VersionID"" INTEGER NOT NULL,
            ""IDPItem"" TEXT NOT NULL,
            ""ProjectID"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""ProjectName"" VARCHAR(500),
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""SingleMultiYear"" VARCHAR(5),
            ""PlanProjectItemID"" INTEGER,
            ""BudgetType"" VARCHAR(50) NOT NULL,
            ""SCOAProjectCode"" VARCHAR(200) NOT NULL,
            ""SCOAProject"" VARCHAR(4000) NOT NULL,
            ""SCOAFunctionCode"" VARCHAR(200) NOT NULL,
            ""SCOAFunction"" VARCHAR(4000) NOT NULL,
            ""MSCDepartmentCode"" VARCHAR(50) NOT NULL,
            ""MSCDepartment"" VARCHAR(200) NOT NULL,
            ""MSCDivisionCode"" VARCHAR(50) NOT NULL,
            ""MSCDivision"" VARCHAR(200) NOT NULL,
            ""MunicipalClassification"" VARCHAR(600) NOT NULL,
            ""SCOAFundCode"" VARCHAR(200) NOT NULL,
            ""SCOAFund"" VARCHAR(4000) NOT NULL,
            ""SCOARegionCode"" VARCHAR(200) NOT NULL,
            ""SCOARegion"" VARCHAR(4000) NOT NULL,
            ""SCOACostingCode"" VARCHAR(200) NOT NULL,
            ""SCOACosting"" VARCHAR(4000) NOT NULL,
            ""SCOAItemCode"" VARCHAR(200) NOT NULL,
            ""SCOAItem"" VARCHAR(4000) NOT NULL,
            ""ItemDescription"" VARCHAR(500),
            ""CurrentBudgetFinYear1"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear2"" DECIMAL(16, 2) NOT NULL,
            ""CurrentBudgetFinYear3"" DECIMAL(16, 2) NOT NULL,
            ""SplitType"" VARCHAR(50) NOT NULL,
            ""M1"" DECIMAL(16, 2) NOT NULL,
            ""M2"" DECIMAL(16, 2) NOT NULL,
            ""M3"" DECIMAL(16, 2) NOT NULL,
            ""M4"" DECIMAL(16, 2) NOT NULL,
            ""M5"" DECIMAL(16, 2) NOT NULL,
            ""M6"" DECIMAL(16, 2) NOT NULL,
            ""M7"" DECIMAL(16, 2) NOT NULL,
            ""M8"" DECIMAL(16, 2) NOT NULL,
            ""M9"" DECIMAL(16, 2) NOT NULL,
            ""M10"" DECIMAL(16, 2) NOT NULL,
            ""M11"" DECIMAL(16, 2) NOT NULL,
            ""M12"" DECIMAL(16, 2) NOT NULL,
            ""CreditDebit"" VARCHAR(50) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""GRAPClassification"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""CostingProject"" BOOLEAN,
            ""ActiveForSCM"" BOOLEAN,
            ""ZeroBudgetItemReason"" TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetZeroImportVersion_DetailException"" (
            ""BudgetZeroImportVersionException_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetZeroImportVersionDetailID"" INTEGER NOT NULL,
            ""ExceptionDetail"" VARCHAR(1000) NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_BudgetZeroImportVersion_File"" (
            ""BudgetZeroImportVersionFile_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""BudgetZeroExportImportVersionHeaderID"" INTEGER NOT NULL,
            ""BudgetZeroImportVersionNumber"" INTEGER NOT NULL,
            ""BudgetZeroImportVersionFileName"" VARCHAR(200) NOT NULL,
            ""BudgetZeroImportVersionFileNameSaved"" VARCHAR(250) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingBudgetVersion"" (
            ""FundingBudgetVersion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""VersionNumber"" VARCHAR(20) NOT NULL,
            ""VersionName"" VARCHAR(500) NOT NULL,
            ""Comments"" VARCHAR(500) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingBudgetVersionDetails"" (
            ""FundingBudgetVersionDetail_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FundingBudgetVersionId"" INTEGER NOT NULL,
            ""FundingSourceBudgetDetail_ID"" INTEGER NOT NULL,
            ""FundingSourceBudgetHeaderID"" INTEGER NOT NULL,
            ""FinancialYear"" VARCHAR(9),
            ""FundingSourceID"" INTEGER,
            ""ScoaID"" INTEGER NOT NULL,
            ""FundingSourceBudget"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""UploadedDocument"" VARCHAR(255)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingSourceBudget_Detail"" (
            ""FundingSourceBudgetDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FundingSourceBudgetHeaderID"" INTEGER NOT NULL,
            ""FundingSourceID"" INTEGER,
            ""ScoaID"" INTEGER NOT NULL,
            ""FundingSourceBudget"" DECIMAL(16, 2) NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""IsHidden"" BOOLEAN,
            ""UploadedDocument"" VARCHAR(255),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingSourceBudget_Header"" (
            ""FundingSourceBudgetHeader_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(50) NOT NULL,
            ""Submitted"" BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingSourceChanges"" (
            ""PlanFundingSourceChange_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FundingSourceDetailsID"" INTEGER NOT NULL,
            ""FundSourceChangeID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS ""Plan_FundingSourceDocs"" (
            ""FundingSourceDocs_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""SupportingDocsID"" INTEGER,
            ""FundingSourceBudgetDetailID"" INTEGER,
            ""ScoaID"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_GetApprovedVirementFromSP_Temp"" (
            ""Rownumber"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(9),
            ""VirementAmount"" DECIMAL(16, 2),
            ""ReasonForVirement"" TEXT,
            ""FirstApprover"" VARCHAR(200),
            ""SecondApprover"" VARCHAR(200),
            ""ThirdApprover"" VARCHAR(200),
            ""FileName"" VARCHAR(255),
            ""FromHistoricalProjectCode"" VARCHAR(100),
            ""FromProjectName"" VARCHAR(500),
            ""FromCapitalOperation"" INTEGER,
            ""FromScoaProjectID"" UUID,
            ""FromDivisionID"" INTEGER,
            ""FromSCOAFunctionID"" UUID,
            ""FromSCOARegionID"" UUID,
            ""FromSCOACostingID"" UUID,
            ""FromSCOAItemID"" UUID,
            ""FromScoaFundID"" UUID,
            ""FromProjectItemID"" INTEGER,
            ""ToHistoricalProjectCode"" VARCHAR(100),
            ""ToProjectName"" VARCHAR(500),
            ""ToCapitalOperation"" INTEGER,
            ""ToScoaProjectID"" UUID,
            ""ToDivisionID"" INTEGER,
            ""ToSCOAFunctionID"" UUID,
            ""ToSCOARegionID"" UUID,
            ""ToSCOACostingID"" UUID,
            ""ToSCOAItemID"" UUID,
            ""ToScoaFundID"" UUID,
            ""ToProjectItemID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_IDPMTREFApproval"" (
            ""IDPMTREFApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsInitializeIDPMTREF"" BOOLEAN,
            ""ApprovedIDPFileName"" VARCHAR(500),
            ""ApprovedMTREFFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_MTREFApproval"" (
            ""IDPMTREFApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsInitializeIDPMTREF"" BOOLEAN,
            ""ApprovedMTREFFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""CouncilApprovedDate"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_MTREFDraft"" (
            ""MTREFDarft_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsApprovedMTREFDraft"" BOOLEAN,
            ""ApprovedMTREFDraftFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Project"" (
            ""Project_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectName"" VARCHAR(500) NOT NULL,
            ""ProjectDesc"" VARCHAR(500) NOT NULL,
            ""ProjectManagerID"" INTEGER,
            ""SupplyChainOfficialID"" INTEGER,
            ""CapitalOperation"" INTEGER,
            ""CostEstimate"" DECIMAL(16, 2) NOT NULL,
            ""ScoaProjectID"" INTEGER NOT NULL,
            ""EstimatedStartDate"" TIMESTAMP,
            ""EstimatedEndDate"" TIMESTAMP,
            ""ProjectStatus"" INTEGER NOT NULL,
            ""CommencementDate"" TIMESTAMP,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FinYear"" VARCHAR(9),
            ""ProjectDetailDesc"" VARCHAR(500),
            ""ProjectCategoryID"" INTEGER,
            ""ProjectImplementAgentID"" INTEGER,
            ""Longitude"" VARCHAR(200),
            ""Latitude"" VARCHAR(200),
            ""ProgrammeManagerID"" INTEGER,
            ""FinancialControllerID"" INTEGER,
            ""ProjectTypeID"" INTEGER,
            ""EstimatedDuration"" INTEGER,
            ""ProjectDistinctionID"" INTEGER,
            ""IsDeleted"" BOOLEAN,
            ""HistoricalProjectCode"" VARCHAR(100),
            ""ProjectParentID"" INTEGER,
            ""SingleMultiYear"" VARCHAR(5),
            ""PreviousReferenceId"" INTEGER,
            ""ProjectCode"" INTEGER,
            ""CostingProject"" BOOLEAN
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Project_Beneficiaries"" (
            ""PlanProjectBeneficiary_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""PlanperHousehold"" INTEGER,
            ""ActperHousehold"" INTEGER,
            ""PlanperPeople"" INTEGER,
            ""ActperPeople"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Project_CashFlow"" (
            ""ProjectCashFlow_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectFundID"" INTEGER NOT NULL,
            ""ProjectID"" INTEGER NOT NULL,
            ""PeriodEnd"" TIMESTAMP NOT NULL,
            ""PlanDirect"" DECIMAL(16, 2),
            ""PlanIndirect"" DECIMAL(16, 2),
            ""RevDirect"" DECIMAL(16, 2),
            ""RevIndirect"" DECIMAL(16, 2),
            ""RevComment"" VARCHAR(200),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectDivisions"" (
            ""ProjectDivision_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""DivisionID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectScoaFunds"" (
            ""ProjectScoaFund_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaFundID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectScoaRegions"" (
            ""ProjectScoaRegion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaRegionID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectScoaItem"" (
            ""ProjectScoaItem_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaItemID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        -- Monorepo-only tables below (not in the standalone) - used by ProjectFundingController.cs; do not remove on future syncs.
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectFunctions"" (
            ""ProjectFunction_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaFunctionID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectFund"" (
            ""ProjectFund_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaFundID"" INTEGER NOT NULL,
            ""FundAmount"" DECIMAL(16, 2),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FundReference"" VARCHAR(200),
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectFundYear"" (
            ""ProjectFundYear_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectFundID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9) NOT NULL,
            ""YearFundAmount"" DECIMAL(16, 2) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectIDP"" (
            ""ProjectIDP_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ParentIDPItemID"" INTEGER NOT NULL,
            ""ProjectIDPItemID"" INTEGER NOT NULL,
            ""Percentage"" DECIMAL(5, 2) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""Latitude"" DECIMAL(18, 8),
            ""Longitude"" DECIMAL(18, 8),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectItem"" (
            ""PlanProjectItem_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ProjectItemID"" INTEGER,
            ""ProjectItemCode"" INTEGER,
            ""SCOAItemID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9) NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ProjectFundYearID"" INTEGER,
            ""SCOAFundId"" INTEGER,
            ""BudgetAmount"" DECIMAL(16, 2),
            ""BudgetAmountCurP1"" DECIMAL(16, 2),
            ""BudgetAmountCurP2"" DECIMAL(16, 2),
            ""SCOAFunctionId"" INTEGER,
            ""SCOARegionId"" INTEGER,
            ""DivisionId"" INTEGER,
            ""BudgetSplitID"" INTEGER,
            ""VirementId"" INTEGER,
            ""HistoricalProjectCode"" VARCHAR(100),
            ""AdjustmentId"" INTEGER,
            ""ModificationNumber"" INTEGER,
            ""SCOACostingID"" INTEGER,
            ""IsItemLocked"" BOOLEAN,
            ""CreditDebit"" VARCHAR(6),
            ""PreviousReferenceId"" INTEGER,
            ""GRAPClassification"" VARCHAR(4000),
            ""GRAPClassificationNote"" VARCHAR(4000),
            ""MainSegmentReporting"" VARCHAR(4000),
            ""SubSegmentReporting"" VARCHAR(4000),
            ""IsActiveForSCM"" BOOLEAN,
            ""ZeroBudgetItem"" BOOLEAN,
            ""ZeroBudgetItemReason"" TEXT
        );
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""PlanProjectItemCode"" INTEGER;
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectItemDocs"" (
            ""ProjectItemDocs_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""SupportingDocsID"" INTEGER,
            ""PlanProjectItemID"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectItemMonth"" (
            ""ProjectItemMonth_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""PlanProjectItemID"" INTEGER NOT NULL,
            ""MonthID"" INTEGER NOT NULL,
            ""UnitQuantity"" DECIMAL(16, 2) NOT NULL,
            ""UnitPrice"" DECIMAL(16, 2) NOT NULL,
            ""CaptureID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectJustification"" (
            ""PlanProjectJustification_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ProjectJustificationID"" INTEGER NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_ProjectRegions"" (
            ""ProjectRegion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""ProjectID"" INTEGER NOT NULL,
            ""ScoaRegionID"" INTEGER NOT NULL,
            ""RegionPercent"" DECIMAL(16, 2),
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_SupplementaryAdjustment"" (
            ""SupplementaryAdjustment_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""AdjustmentVersionId"" INTEGER,
            ""AdjustmentFundingVersionId"" INTEGER,
            ""IsSupplementaryAdjustment"" BOOLEAN,
            ""SupplementaryAdjustmentFileName"" VARCHAR(500),
            ""IsAdjustmentFinalApproved"" BOOLEAN,
            ""FinalApprovedBy"" INTEGER NOT NULL,
            ""FinalApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_TrackChanges"" (
            ""TrackChanges_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""PlanProjectItem_ID"" INTEGER,
            ""ProjectID"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(9),
            ""ProjectItemID"" INTEGER,
            ""SCOAItemID"" INTEGER,
            ""SCOAFunctionId"" INTEGER,
            ""SCOAFundId"" INTEGER,
            ""SCOARegionId"" INTEGER,
            ""DivisionId"" INTEGER,
            ""OriginalBudgetAmount"" DECIMAL(16, 2),
            ""OriginalBudgetAmountCurP1"" DECIMAL(16, 2),
            ""OriginalBudgetAmountCurP2"" DECIMAL(16, 2),
            ""RevisedBudgetAmount"" DECIMAL(16, 2),
            ""RevisedBudgetAmountCurP1"" DECIMAL(16, 2),
            ""RevisedBudgetAmountCurP2"" DECIMAL(16, 2),
            ""Comment"" TEXT,
            ""CommentFor"" VARCHAR(50),
            ""IsProjectDeleted"" BOOLEAN,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_TrackChangesVirement"" (
            ""TrackChangesVirement_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""VirementId"" INTEGER NOT NULL,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""FromProjectId"" INTEGER NOT NULL,
            ""ToProjectId"" INTEGER NOT NULL,
            ""FromSCOAProjectID"" INTEGER,
            ""ToSCOAProjectID"" INTEGER,
            ""FromSCOAFunctionId"" INTEGER,
            ""ToSCOAFunctionId"" INTEGER,
            ""FromDivisionId"" INTEGER,
            ""ToDivisionId"" INTEGER,
            ""FromSCOAFundID"" INTEGER,
            ""ToSCOAFundID"" INTEGER,
            ""FromSCOARegion"" INTEGER,
            ""ToSCOARegion"" INTEGER,
            ""FromSCOAItem"" INTEGER,
            ""ToSCOAItem"" INTEGER,
            ""ReasonForVirement"" TEXT,
            ""FromAvailableFund"" DECIMAL(16, 2),
            ""FromVirementAmount"" DECIMAL(16, 2),
            ""FromNewAvailableBudget"" DECIMAL(16, 2),
            ""ToAvailableFund"" DECIMAL(16, 2),
            ""ToVirementAmount"" DECIMAL(16, 2),
            ""ToNewAvailableBudget"" DECIMAL(16, 2),
            ""VirementReferenceNumber"" VARCHAR(20),
            ""FromCapitalOperation"" INTEGER,
            ""ToCapitalOperation"" INTEGER,
            ""UploadedVirementDoc"" VARCHAR(255),
            ""IsNewItemAdded"" BOOLEAN,
            ""FromSCOACostingId"" INTEGER,
            ""ToSCOACostingId"" INTEGER,
            ""VirementStatus"" INTEGER,
            ""FromProjectItemId"" INTEGER,
            ""ToProjectItemId"" INTEGER,
            ""OriginalVirementAmount"" DECIMAL(16, 2),
            ""RevisedVirementAmount"" DECIMAL(16, 2),
            ""TransferBy"" INTEGER NOT NULL,
            ""TransferOn"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_TrackExceptions"" (
            ""TrackException_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(9),
            ""IsSCOAProject"" BOOLEAN,
            ""IsSCOAFunction"" BOOLEAN,
            ""IsSCOARegion"" BOOLEAN,
            ""IsSCOACosting"" BOOLEAN,
            ""IsSCOAFunding"" BOOLEAN,
            ""IsSCOAItemIR"" BOOLEAN,
            ""IsSCOAItemIE"" BOOLEAN,
            ""IsSCOAItemIA"" BOOLEAN,
            ""IsSCOAItemIL"" BOOLEAN,
            ""IsSCOAItemIZ"" BOOLEAN,
            ""IsSCOAItemLN"" BOOLEAN,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        -- ── User_UserDetail ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""User_UserDetail"" (
            ""User_ID""                 SERIAL PRIMARY KEY,
            ""UserName""                VARCHAR(100) NOT NULL,
            ""Password""                VARCHAR(100) NOT NULL,
            ""Company""                 VARCHAR(100),
            ""TelNo""                   VARCHAR(50),
            ""eMail""                   VARCHAR(100),
            ""FirstName""               VARCHAR(100) NOT NULL,
            ""LastName""                VARCHAR(100) NOT NULL,
            ""EmpID""                   INTEGER,
            ""DepartmentID""            INTEGER,
            ""Enabled""                 BOOLEAN NOT NULL DEFAULT TRUE,
            ""TotalLogin""              INTEGER,
            ""LastLoginDate""           TIMESTAMP,
            ""sendSMS""                 BOOLEAN,
            ""SuperUser""               BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured""            TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""              INTEGER NOT NULL DEFAULT 0,
            ""PasswordNeverExpire""     BOOLEAN NOT NULL DEFAULT FALSE,
            ""PasswordLastChangedDate"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""              INTEGER,
            ""DateModified""            TIMESTAMP,
            ""TemporaryPassword""       BOOLEAN,
            ""CashFloat""               NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""StartDate""               TIMESTAMP,
            ""EndDate""                 TIMESTAMP,
            ""HistoricUser""            VARCHAR(100),
            ""TransactionPassword""     VARCHAR(100),
            ""SignatureFilePath""       VARCHAR(255),
            ""SignatureUploadedOn""     TIMESTAMP,
            ""SignatureImage""          BYTEA,
            ""SignatureImageMimeType""  VARCHAR(50),
            CONSTRAINT ""IX_User_UserDetails"" UNIQUE (""UserName"")
        );

        -- Bootstrap placeholder system users (User_ID 1, 2) — several downstream seed inserts
        -- in this script hardcode CapturerID/ApproverID literals (e.g. 2) assuming a
        -- User_UserDetail row already exists. On a fresh database that row is never otherwise
        -- created here (real users come from the EMS/POS integration), so those inserts fail
        -- with an FK violation. Idempotent: only runs while the table is empty.
        INSERT INTO ""User_UserDetail"" (""UserName"", ""Password"", ""FirstName"", ""LastName"", ""SuperUser"")
        SELECT v.""UserName"", 'placeholder', 'System', 'Bootstrap', TRUE
        FROM (VALUES ('system.1'), ('system.2')) AS v(""UserName"")
        WHERE NOT EXISTS (SELECT 1 FROM ""User_UserDetail"");

        -- ── Const_VirementApprovalRangeHeader ────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_VirementApprovalRangeHeader"" (
            ""VirementApprovalHeader_ID"" SERIAL PRIMARY KEY,
            ""IsLocked""     BOOLEAN NOT NULL DEFAULT FALSE,
            ""CapturerID""   INTEGER NOT NULL REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateCaptured"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""   INTEGER REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateModified"" TIMESTAMP
        );
        INSERT INTO ""Const_VirementApprovalRangeHeader"" (""IsLocked"",""CapturerID"",""DateCaptured"")
        SELECT FALSE, 2, NOW()
        WHERE NOT EXISTS (SELECT 1 FROM ""Const_VirementApprovalRangeHeader"");

        -- ── Const_VirementApprovalRange ───────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_VirementApprovalRange"" (
            ""Range_ID""     SERIAL PRIMARY KEY,
            ""MinAmount""    NUMERIC(18,2) NOT NULL,
            ""MaxAmount""    NUMERIC(18,2) NOT NULL,
            ""CapturerID""   INTEGER NOT NULL REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateCaptured"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""   INTEGER REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateModified"" TIMESTAMP
        );

        -- ── Const_VirementApprovalRangeApprover ──────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_VirementApprovalRangeApprover"" (
            ""Approver_ID""  SERIAL PRIMARY KEY,
            ""RangeID""      INTEGER NOT NULL REFERENCES ""Const_VirementApprovalRange""(""Range_ID"") ON DELETE CASCADE,
            ""ApproverID""   INTEGER NOT NULL REFERENCES ""User_UserDetail""(""User_ID""),
            ""LevelID""      INTEGER NOT NULL,
            ""CapturerID""   INTEGER NOT NULL REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateCaptured"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""   INTEGER REFERENCES ""User_UserDetail""(""User_ID""),
            ""DateModified"" TIMESTAMP,
            UNIQUE (""RangeID"", ""LevelID"", ""ApproverID"")
        );
        -- Backfill unique constraint on existing tables (idempotent)
        DO $$ BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint
                WHERE conname = 'uq_virement_approver_range_level_user'
            ) THEN
                DELETE FROM ""Const_VirementApprovalRangeApprover""
                WHERE ""Approver_ID"" NOT IN (
                    SELECT MIN(""Approver_ID"")
                    FROM ""Const_VirementApprovalRangeApprover""
                    GROUP BY ""RangeID"", ""LevelID"", ""ApproverID""
                );
                ALTER TABLE ""Const_VirementApprovalRangeApprover""
                    ADD CONSTRAINT ""uq_virement_approver_range_level_user""
                    UNIQUE (""RangeID"", ""LevelID"", ""ApproverID"");
            END IF;
        END $$;

        CREATE TABLE IF NOT EXISTS ""Plan_VirementApprovalRejections"" (
            ""VirementApprovalRejectionId"" SERIAL NOT NULL PRIMARY KEY,
            ""VirementId"" INTEGER,
            ""IsApproved"" BOOLEAN,
            ""ApprovedBy"" INTEGER,
            ""ApprovedOn"" TIMESTAMP,
            ""IsRejected"" BOOLEAN,
            ""RejectReason"" TEXT,
            ""RejectedBy"" INTEGER,
            ""RejectedOn"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_VirementApprovalUsers"" (
            ""VirementApprovalUserId"" SERIAL NOT NULL PRIMARY KEY,
            ""VirementId"" INTEGER,
            ""UserId"" INTEGER,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Plan_VirementBudgetSplit"" (
            ""VirementBudgetSplit_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""VirementId"" INTEGER,
            ""AdjustmentId"" INTEGER,
            ""BudgetSplitId"" INTEGER,
            ""Month1Price"" DECIMAL(16, 2),
            ""Month2Price"" DECIMAL(16, 2),
            ""Month3Price"" DECIMAL(16, 2),
            ""Month4Price"" DECIMAL(16, 2),
            ""Month5Price"" DECIMAL(16, 2),
            ""Month6Price"" DECIMAL(16, 2),
            ""Month7Price"" DECIMAL(16, 2),
            ""Month8Price"" DECIMAL(16, 2),
            ""Month9Price"" DECIMAL(16, 2),
            ""Month10Price"" DECIMAL(16, 2),
            ""Month11Price"" DECIMAL(16, 2),
            ""Month12Price"" DECIMAL(16, 2),
            ""Month13Price"" DECIMAL(16, 2),
            ""Month14Price"" DECIMAL(16, 2),
            ""CaptureID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""TransferFromTo"" VARCHAR(10)
        );
        CREATE TABLE IF NOT EXISTS ""Plan_VirementPolicyApproval"" (
            ""VirementPolicyApproval_Id"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9),
            ""IsApprovedVirementPolicy"" BOOLEAN,
            ""ApprovedVirementPolicyFileName"" VARCHAR(500),
            ""ApprovedBy"" INTEGER NOT NULL,
            ""ApprovedDate"" TIMESTAMP NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_VirementPolicyVersion"" (
            ""VirementPolicyVersion_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(9) NOT NULL,
            ""VersionNumber"" VARCHAR(20) NOT NULL,
            ""VersionName"" VARCHAR(500) NOT NULL,
            ""Comments"" VARCHAR(500) NOT NULL,
            ""IsCouncilApprovedPolicy"" BOOLEAN,
            ""ApprovedVirementPolicyFileName"" VARCHAR(500),
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_VirementPolicyVersionDetail"" (
            ""VirementPolicyVersionDetail_ID"" SERIAL NOT NULL PRIMARY KEY,
            ""VirementPolicyVersionID"" INTEGER NOT NULL,
            ""VirementRule_ID"" INTEGER NOT NULL,
            ""Priority"" INTEGER NOT NULL,
            ""VirementDesc"" VARCHAR(200) NOT NULL,
            ""VirementDefinition"" TEXT NOT NULL,
            ""VirementRuleDesc"" VARCHAR(500) NOT NULL,
            ""BusinessRule"" TEXT NOT NULL,
            ""Enabled"" BOOLEAN NOT NULL,
            ""Option"" BOOLEAN NOT NULL,
            ""Lockdown"" BOOLEAN NOT NULL,
            ""FinYear"" VARCHAR(9),
            ""PreviousReferenceId"" INTEGER,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Plan_Virements"" (
            ""VirementId"" SERIAL NOT NULL PRIMARY KEY,
            ""FinYear"" VARCHAR(50) NOT NULL,
            ""FromProjectId"" INTEGER NOT NULL,
            ""ToProjectId"" INTEGER NOT NULL,
            ""FromSCOAProjectID"" INTEGER,
            ""ToSCOAProjectID"" INTEGER,
            ""FromSCOAFunctionId"" INTEGER,
            ""ToSCOAFunctionId"" INTEGER,
            ""FromDivisionId"" INTEGER,
            ""ToDivisionId"" INTEGER,
            ""FromSCOAFundID"" INTEGER,
            ""ToSCOAFundID"" INTEGER,
            ""FromSCOARegion"" INTEGER,
            ""ToSCOARegion"" INTEGER,
            ""FromSCOAItem"" INTEGER,
            ""ToSCOAItem"" INTEGER,
            ""ReasonForVirement"" TEXT,
            ""FromAvailableFund"" DECIMAL(16, 2),
            ""FromVirementAmount"" DECIMAL(16, 2),
            ""FromNewAvailableBudget"" DECIMAL(16, 2),
            ""ToAvailableFund"" DECIMAL(16, 2),
            ""ToVirementAmount"" DECIMAL(16, 2),
            ""ToNewAvailableBudget"" DECIMAL(16, 2),
            ""VirementReferenceNumber"" VARCHAR(20),
            ""TransferBy"" INTEGER NOT NULL,
            ""TransferOn"" TIMESTAMP NOT NULL,
            ""CapturerID"" INTEGER NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""FromCapitalOperation"" INTEGER,
            ""ToCapitalOperation"" INTEGER,
            ""UploadedVirementDoc"" VARCHAR(255),
            ""IsNewItemAdded"" BOOLEAN,
            ""FromSCOACostingId"" INTEGER,
            ""ToSCOACostingId"" INTEGER,
            ""FromProjectItemId"" INTEGER,
            ""ToProjectItemId"" INTEGER,
            ""VirementStatus"" INTEGER,
            ""FromUkey"" VARCHAR(100),
            ""FromPlanProjectItemID"" INTEGER,
            ""ToUkey"" VARCHAR(100),
            ""ToPlanProjectItemID"" INTEGER
        );
      ";
      await db.Database.ExecuteSqlRawAsync(createEmsTablesSql);

    var createConstTablesSql = @"
        CREATE TABLE IF NOT EXISTS ""Const_BudgetConsumptionProcess_Sys"" (
            ""BudgetConsumptionProcess_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""BudgetConsumptionProcessDesc"" TEXT,
            ""BudgetConsumptionProcessEnabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetSplitOptions"" (
            ""BudgetSplit_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""BudgetSplitDesc"" TEXT,
            ""DivideBy_ID"" INTEGER,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetTransactionType_sys"" (
            ""BudgetTransactionType_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""BudgetTransDesc"" TEXT,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP
        );
        CREATE TABLE IF NOT EXISTS ""Const_BudgetValidationRule_Sys"" (
            ""BudgetValidationRule_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""BudgetValidationRuleDesc"" TEXT,
            ""BudgetValidationRuleApplicableOverallBudget"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""BudgetValidationRuleEnabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanAdjustmentReason_sys"" (
            ""AdjustmentReason_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""Number"" INTEGER,
            ""AdjustmentReason"" TEXT,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""Lockdown"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""Reference"" TEXT,
            ""FinYear"" VARCHAR(20),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanAdjustmentType_sys"" (
            ""AdjustmentType_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""Number"" INTEGER,
            ""AdjustmentType"" TEXT,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""Lockdown"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(20),
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanCapitalOperationalTypes_sys"" (
            ""Type_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""TypeName"" TEXT,
            ""TypeValue"" INTEGER,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""SortOrder"" INTEGER,
            ""StatusID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_PlanVirementRules_sys"" (
            ""VirementRule_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""Priority"" INTEGER,
            ""VirementDesc"" TEXT,
            ""VirementDefinition"" TEXT,
            ""VirementRuleDesc"" TEXT,
            ""BusinessRule"" TEXT,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""Option"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""Lockdown"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(20),
            ""PreviousReferenceId"" INTEGER,
            ""VirementPolicyVersionID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_Status"" (
            ""Status_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""StatusDesc"" TEXT,
            ""UsedBy"" TEXT,
            ""Enabled"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_IDPLevelDescription_Detail"" (
            ""IDPLevelDescDetail_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""IDPLevelDescHeaderID"" INTEGER,
            ""IDPLevelNumber"" INTEGER,
            ""IDPLevelDesc"" TEXT,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_IDPLevelDescription_Header"" (
            ""IDPLevelDescHeader_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(20),
            ""IDPNumLevel"" INTEGER,
            ""IDPLevelDescSubmitted"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_IDPNationalKPA_Detail"" (
            ""NationalKPADetail_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""NationalKPAHeaderID"" INTEGER,
            ""NationalKPANumber"" INTEGER,
            ""NationalKPADesc"" TEXT,
            ""NationalKPAEnabled"" BOOLEAN,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_IDPNationalKPA_Header"" (
            ""NationalKPAHeader_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinancialYear"" VARCHAR(20),
            ""NationalKPASubmitted"" BOOLEAN,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""IDP_Item"" (
            ""Item_ID"" INTEGER NOT NULL PRIMARY KEY,
            ""ItemDesc"" TEXT,
            ""FinancialYear"" VARCHAR(20),
            ""ItemParentID"" INTEGER,
            ""IDPLevelNumber"" INTEGER,
            ""ItemOrderID"" INTEGER,
            ""CapturerID"" INTEGER,
            ""DateCaptured"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ActProjID"" INTEGER,
            ""isProj"" BOOLEAN,
            ""KpiID"" INTEGER,
            ""NationalKPADetailID"" INTEGER,
            ""IDPInitialized"" INTEGER,
            ""PreviousReferenceId"" INTEGER
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Function_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Funds_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Project_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Regional_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20)
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20),
            ""TableID"" INTEGER,
            ""TableName"" VARCHAR(100),
            ""VoteTypeID"" INTEGER,
            ""DebitCreditID"" BOOLEAN,
            ""VatIndicatorID"" INTEGER,
            ""VatApportionment"" BOOLEAN,
            ""CapitalTimePeriodID"" INTEGER,
            ""IsCapexVote"" BOOLEAN,
            ""IsControlVote"" BOOLEAN,
            ""DefinitionDescription"" TEXT
        );
        CREATE TABLE IF NOT EXISTS ""Const_SCOA_Costing_Structure_Consolidated"" (
            ""ScoaID"" INTEGER NOT NULL PRIMARY KEY,
            ""FinYear"" BIGINT,
            ""FinYearText"" VARCHAR(20),
            ""ScoaCode"" VARCHAR(100),
            ""LevelID"" INTEGER,
            ""PostingLevel"" VARCHAR(20),
            ""BreakDownAllowed"" VARCHAR(20),
            ""ScoaDesc"" TEXT,
            ""ScoaShortDesc"" TEXT,
            ""ScoaParentID"" INTEGER,
            ""ParentID"" BOOLEAN,
            ""NTGFSCode"" VARCHAR(100),
            ""NTVatStatus"" VARCHAR(50),
            ""NTSCOAFile"" VARCHAR(50),
            ""NTScoaLevel"" INTEGER,
            ""NTExcelRowNumber"" VARCHAR(50),
            ""NTPrinciple"" VARCHAR(100),
            ""NTApplicableTo"" VARCHAR(100),
            ""NTPostingLevelDescription"" TEXT,
            ""NTScoaID"" VARCHAR(50),
            ""NTParentScoaId"" VARCHAR(50),
            ""Enabled"" BOOLEAN,
            ""Version"" VARCHAR(20)
        );
    ";
    await db.Database.ExecuteSqlRawAsync(createConstTablesSql);

    // ─── Billing Budget Enhancement: four new tables + two new BudgetString columns ───
    await db.Database.ExecuteSqlRawAsync(@"
        -- BudgetString staging gate (BILB4)
        ALTER TABLE ""BudgetStrings"" ADD COLUMN IF NOT EXISTS ""IsPromoted"" BOOLEAN NOT NULL DEFAULT FALSE;
        ALTER TABLE ""BudgetStrings"" ADD COLUMN IF NOT EXISTS ""BillingBudgetStringBatchId"" INTEGER;

        -- Promote all pre-existing BillingBudget strings so they remain visible after the gate is active.
        -- SourceModule is stored as a string (HasConversion<string>()) so compare against the text value.
        UPDATE ""BudgetStrings"" SET ""IsPromoted"" = TRUE
        WHERE ""SourceModule"" = 'BillingBudget' AND ""IsPromoted"" = FALSE AND ""BillingBudgetStringBatchId"" IS NULL;

        CREATE TABLE IF NOT EXISTS ""BillingBudgetStringBatches"" (
            ""Id""               SERIAL PRIMARY KEY,
            ""BudgetVersionId""  INTEGER NOT NULL REFERENCES ""BudgetVersions""(""Id"") ON DELETE RESTRICT,
            ""FinancialYearId""  INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id"") ON DELETE RESTRICT,
            ""StringsGenerated"" INTEGER NOT NULL DEFAULT 0,
            ""StringsUpdated""   INTEGER NOT NULL DEFAULT 0,
            ""Warnings""         JSONB NOT NULL DEFAULT '[]',
            ""Status""           TEXT NOT NULL DEFAULT 'Draft',
            ""GeneratedBy""      TEXT NOT NULL DEFAULT 'system',
            ""GeneratedOn""      TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""SubmittedBy""      TEXT,
            ""SubmittedOn""      TIMESTAMP WITH TIME ZONE,
            ""ApprovedBy""       TEXT,
            ""ApprovedOn""       TIMESTAMP WITH TIME ZONE,
            ""RejectedBy""       TEXT,
            ""RejectedOn""       TIMESTAMP WITH TIME ZONE,
            ""Comment""          TEXT
        );

        CREATE TABLE IF NOT EXISTS ""CostReflectiveTariffModels"" (
            ""Id""                      SERIAL PRIMARY KEY,
            ""ServiceCategoryId""       INTEGER NOT NULL REFERENCES ""ServiceCategories""(""Id"") ON DELETE RESTRICT,
            ""FinancialYearId""         INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id"") ON DELETE RESTRICT,
            ""BaseYearCustomers""       INTEGER NOT NULL DEFAULT 0,
            ""NewYearCustomers""        INTEGER NOT NULL DEFAULT 0,
            ""BaseYearVolume""          NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""NewYearVolume""           NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""ReturnFlowPercent""       NUMERIC(5,2),
            ""WastewaterTreatedVolume"" NUMERIC(18,4),
            ""NetworkDemandKva""        NUMERIC(18,4),
            ""ExpenditureRequired""     NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""GrantAllocated""          NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""NetRevenueRequired""      NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""FixedCostPerCustomer""    NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""VariableCostPerUnit""     NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""TariffRevenueRequired""   NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""RevenueGap""             NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""IsAffordable""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""AffordabilityNote""      TEXT,
            ""Status""                 TEXT NOT NULL DEFAULT 'Draft',
            ""CreatedBy""              TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn""              TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ModifiedBy""             TEXT,
            ""ModifiedOn""             TIMESTAMP WITH TIME ZONE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_CostReflectiveTariffModels_Svc_FY""
            ON ""CostReflectiveTariffModels"" (""ServiceCategoryId"", ""FinancialYearId"");

        CREATE TABLE IF NOT EXISTS ""TariffImplementationPlans"" (
            ""Id""                        SERIAL PRIMARY KEY,
            ""CostReflectiveTariffModelId"" INTEGER NOT NULL REFERENCES ""CostReflectiveTariffModels""(""Id"") ON DELETE CASCADE,
            ""PhaseNumber""               INTEGER NOT NULL,
            ""PhaseYear""                 INTEGER NOT NULL,
            ""InterimTariff""             NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""TargetTariff""              NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""AffordabilityJustification"" TEXT NOT NULL DEFAULT '',
            ""CreatedBy""                TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn""                TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW()
        );

        CREATE TABLE IF NOT EXISTS ""PropertyRatesProjections"" (
            ""Id""                  SERIAL PRIMARY KEY,
            ""FinancialYearId""     INTEGER NOT NULL REFERENCES ""FinancialYears""(""Id"") ON DELETE RESTRICT,
            ""BudgetVersionId""     INTEGER REFERENCES ""BudgetVersions""(""Id""),
            ""ServiceCategoryId""   INTEGER NOT NULL REFERENCES ""ServiceCategories""(""Id"") ON DELETE RESTRICT,
            ""PropertyCategory""    TEXT NOT NULL DEFAULT 'Residential',
            ""NumberOfProperties""  INTEGER NOT NULL DEFAULT 0,
            ""AvgRatableValue""     NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""TariffRatePerThousand"" NUMERIC(18,6) NOT NULL DEFAULT 0,
            ""Exemptions""          NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""Rebates""             NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""GrossRevenue""        NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""NetRevenue""          NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""Year1Amount""         NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""Year2Amount""         NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""Year3Amount""         NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M1""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M2""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M3""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M4""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M5""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M6""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M7""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M8""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M9""                  NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M10""                 NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M11""                 NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""M12""                 NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""ScoaItemId""          INTEGER REFERENCES ""ScoaItems""(""Id""),
            ""ScoaFundId""          INTEGER REFERENCES ""ScoaFunds""(""Id""),
            ""ScoaFunctionId""      INTEGER REFERENCES ""ScoaFunctions""(""Id""),
            ""ScoaProjectId""       INTEGER REFERENCES ""ScoaProjects""(""Id""),
            ""ScoaRegionId""        INTEGER REFERENCES ""ScoaRegions""(""Id""),
            ""ScoaCostingId""       INTEGER REFERENCES ""ScoaCostings""(""Id""),
            ""ScoaMscId""           INTEGER REFERENCES ""ScoaMscs""(""Id""),
            ""Status""              TEXT NOT NULL DEFAULT 'Draft',
            ""ApprovedBy""          TEXT,
            ""ApprovedOn""          TIMESTAMP WITH TIME ZONE,
            ""ReturnedForCorrectionOn"" TIMESTAMP WITH TIME ZONE,
            ""CreatedBy""           TEXT NOT NULL DEFAULT 'system',
            ""CreatedOn""           TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT NOW(),
            ""ModifiedBy""          TEXT,
            ""ModifiedOn""          TIMESTAMP WITH TIME ZONE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PropertyRatesProjections_Key""
            ON ""PropertyRatesProjections"" (""FinancialYearId"", ""ServiceCategoryId"", ""PropertyCategory"")
            WHERE ""Status"" != 'Approved';
    ");

    // ── ScenarioComparisonSnapshot (MFMA §17 tariff scenario auditability) ──
    await db.Database.ExecuteSqlRawAsync(@"
        CREATE TABLE IF NOT EXISTS ""ScenarioComparisonSnapshots"" (
            ""Id""                      SERIAL PRIMARY KEY,
            ""TariffScenarioId""        INTEGER NOT NULL REFERENCES ""TariffScenarios""(""Id"") ON DELETE CASCADE,
            ""SnapshotOn""              TIMESTAMP NOT NULL DEFAULT NOW(),
            ""SnapshotBy""              VARCHAR(200) NOT NULL DEFAULT 'system',
            ""BaseIncreasePercentage""  NUMERIC(5,2) NOT NULL DEFAULT 0,
            ""TotalCurrentRevenue""     NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""TotalProjectedRevenue""   NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""TotalVariance""           NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""TotalVariancePercent""    NUMERIC(8,2)  NOT NULL DEFAULT 0,
            ""MaterialShiftCount""      INTEGER NOT NULL DEFAULT 0
        );

        CREATE INDEX IF NOT EXISTS ""IX_ScenarioComparisonSnapshots_ScenarioId""
            ON ""ScenarioComparisonSnapshots"" (""TariffScenarioId"");

        CREATE TABLE IF NOT EXISTS ""ScenarioComparisonSnapshotLines"" (
            ""Id""                          SERIAL PRIMARY KEY,
            ""ScenarioComparisonSnapshotId"" INTEGER NOT NULL
                REFERENCES ""ScenarioComparisonSnapshots""(""Id"") ON DELETE CASCADE,
            ""ServiceCategoryId""           INTEGER NOT NULL,
            ""ServiceCategoryName""         VARCHAR(200) NOT NULL DEFAULT '',
            ""CurrentUnitRate""             NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""CurrentBasicCharge""          NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""ProjectedUnitRate""           NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""ProjectedBasicCharge""        NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""CurrentRevenue""              NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""ProjectedRevenue""            NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""VarianceAmount""              NUMERIC(18,2) NOT NULL DEFAULT 0,
            ""VariancePercent""             NUMERIC(8,2)  NOT NULL DEFAULT 0,
            ""IsMaterialShift""             BOOLEAN NOT NULL DEFAULT FALSE
        );
    ");

    // ── ScenarioComparisonSnapshot schema upgrade: re-push archiving (idempotent) ──
    // IsArchived: marks a snapshot superseded by a subsequent push-to-draft.
    // ArchivedOn: timestamp when archiving occurred; NULL for the active snapshot.
    await db.Database.ExecuteSqlRawAsync(@"
        ALTER TABLE ""ScenarioComparisonSnapshots""
            ADD COLUMN IF NOT EXISTS ""IsArchived"" BOOLEAN NOT NULL DEFAULT FALSE;
        ALTER TABLE ""ScenarioComparisonSnapshots""
            ADD COLUMN IF NOT EXISTS ""ArchivedOn"" TIMESTAMP NULL;
    ");

    // ── BILB4-G: Stale-projection guard timestamps (idempotent) ──────────────
    // ReturnedForCorrectionOn is stamped when a projection transitions to
    // ReturnedForCorrection. ApproveBudgetStringBatch uses it to distinguish
    // projections returned after batch generation (genuine sources) from those
    // already returned before generation (never sources — safe to ignore).
    // RevenueProjections is EF-managed (EnsureCreated covers fresh installs).
    // PropertyRatesProjections is raw-SQL-created; the column is in the CREATE
    // TABLE above, but existing databases need this ALTER TABLE upgrade.
    await db.Database.ExecuteSqlRawAsync(@"
        ALTER TABLE ""RevenueProjections""
            ADD COLUMN IF NOT EXISTS ""ReturnedForCorrectionOn"" TIMESTAMP WITH TIME ZONE;
        ALTER TABLE ""PropertyRatesProjections""
            ADD COLUMN IF NOT EXISTS ""ReturnedForCorrectionOn"" TIMESTAMP WITH TIME ZONE;
    ");

    await db.Database.ExecuteSqlRawAsync(@"
        CREATE TABLE IF NOT EXISTS ""Const_ProjectType"" (
            ""ProjectType_ID"" SERIAL PRIMARY KEY,
            ""ProjectTypeDescrip"" VARCHAR(200),
            ""Enabled"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER,
            ""FinYear"" VARCHAR(20),
            ""PreviousReferenceId"" INTEGER
        );

        CREATE TABLE IF NOT EXISTS ""Const_ProjectItem"" (
            ""ProjectItem_ID"" SERIAL PRIMARY KEY,
            ""Code"" VARCHAR(200),
            ""Description"" VARCHAR(500),
            ""FinYear"" VARCHAR(20),
            ""Enabled"" BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID"" INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID"" INTEGER
        );

        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M1"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M2"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M3"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M4"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M5"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M6"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M7"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M8"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M9"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M10"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M11"" NUMERIC(18,2);
        ALTER TABLE ""Plan_ProjectItem"" ADD COLUMN IF NOT EXISTS ""M12"" NUMERIC(18,2);

        -- ── AAAA_ConfigSettings ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""AAAA_ConfigSettings"" (
            ""ConfigSetting_ID""          SERIAL PRIMARY KEY,
            ""KeyName""                   VARCHAR(100),
            ""KeyValue""                  VARCHAR(500),
            ""KeyDescription""            VARCHAR(500),
            ""Module""                    VARCHAR(100),
            ""DateCaptured""              TIMESTAMP,
            ""CapturerID""               INTEGER,
            ""perMuni_SetupRequirements"" BOOLEAN NOT NULL DEFAULT FALSE
        );
        ALTER TABLE ""Plan_VirementPolicyVersion"" ADD COLUMN IF NOT EXISTS ""IsLocked"" BOOLEAN NOT NULL DEFAULT FALSE;
        ALTER TABLE ""AAAA_ConfigSettings"" ADD COLUMN IF NOT EXISTS ""KeyDescription""            VARCHAR(500);
        ALTER TABLE ""AAAA_ConfigSettings"" ADD COLUMN IF NOT EXISTS ""Module""                    VARCHAR(100);
        ALTER TABLE ""AAAA_ConfigSettings"" ADD COLUMN IF NOT EXISTS ""DateCaptured""              TIMESTAMP;
        ALTER TABLE ""AAAA_ConfigSettings"" ADD COLUMN IF NOT EXISTS ""CapturerID""               INTEGER;
        ALTER TABLE ""AAAA_ConfigSettings"" ADD COLUMN IF NOT EXISTS ""perMuni_SetupRequirements"" BOOLEAN NOT NULL DEFAULT FALSE;
        INSERT INTO ""AAAA_ConfigSettings"" (""KeyName"", ""KeyValue"")
        SELECT 'MuniName', 'Demo Municipality'
        WHERE NOT EXISTS (
            SELECT 1 FROM ""AAAA_ConfigSettings"" WHERE ""KeyName"" = 'MuniName'
        );


        -- ── Const_AccountRelationship ───────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_AccountRelationship"" (
            ""AccountRelationship_ID"" SERIAL PRIMARY KEY,
            ""AccountRelationship""    VARCHAR(50) NOT NULL,
            ""Enabled""                BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""           TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""             INTEGER NOT NULL DEFAULT 0,
            ""DateModified""           TIMESTAMP,
            ""ModifierID""             INTEGER
        );

        -- ── Const_AddressType ───────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_AddressType"" (
            ""AddressType_ID"" SERIAL PRIMARY KEY,
            ""AddressType""    VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_Bank ──────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Bank"" (
            ""Bank_ID""              SERIAL PRIMARY KEY,
            ""BankDesc""             VARCHAR(200) NOT NULL,
            ""Enabled""              BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""         TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""           INTEGER NOT NULL DEFAULT 0,
            ""DateModified""         TIMESTAMP,
            ""ModifierID""           INTEGER,
            ""BankLogo""             VARCHAR(500),
            ""IsuseAccountStatment"" BOOLEAN NOT NULL DEFAULT FALSE,
            ""CSDCode""              VARCHAR(10)
        );

        -- ── Const_BankAccountType ───────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_BankAccountType"" (
            ""BankAccountTypeID""   SERIAL PRIMARY KEY,
            ""BankAccountType""     VARCHAR(200) NOT NULL,
            ""Enabled""             BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""        TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""          INTEGER NOT NULL DEFAULT 0,
            ""DateModified""        TIMESTAMP,
            ""ModifierID""          INTEGER,
            ""BankAccountTypeCode"" VARCHAR(50)
        );

        -- ── Const_BankBranchCode ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_BankBranchCode"" (
            ""BankBranchCode_ID"" SERIAL PRIMARY KEY,
            ""BankID""            INTEGER NOT NULL,
            ""BankBranchCode""    VARCHAR(50) NOT NULL,
            ""DefaultCode""       BOOLEAN NOT NULL DEFAULT FALSE,
            ""Enabled""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""      TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""        INTEGER NOT NULL DEFAULT 0,
            ""DateModified""      TIMESTAMP,
            ""ModifierID""        INTEGER,
            ""BranchCodeDesc""    VARCHAR(200),
            CONSTRAINT ""FK_Const_BankBranchCode_Const_Bank"" FOREIGN KEY (""BankID"") REFERENCES ""Const_Bank"" (""Bank_ID"")
        );

        -- ── Const_Country ────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Country"" (
            ""Country_ID""          SERIAL PRIMARY KEY,
            ""CountryDesc""         VARCHAR(200) NOT NULL,
            ""Enabled""             BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""        TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""          INTEGER NOT NULL DEFAULT 0,
            ""DateModified""        TIMESTAMP,
            ""ModifierID""          INTEGER,
            ""CountryCode""         VARCHAR(50),
            ""PassportCountryCode"" VARCHAR(10)
        );

        -- ── Const_CycleType_sys ──────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_CycleType_sys"" (
            ""CycleType_ID""   SERIAL PRIMARY KEY,
            ""CycleTypeDesc""  VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_Cycle ──────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Cycle"" (
            ""Cycle_ID""          SERIAL PRIMARY KEY,
            ""CycleDesc""         VARCHAR(200) NOT NULL,
            ""Enabled""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""      TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""        INTEGER NOT NULL DEFAULT 0,
            ""DateModified""      TIMESTAMP,
            ""ModifierID""        INTEGER,
            ""CycleTypeID""       INTEGER,
            ""SkipInNewTaxYear""  BOOLEAN NOT NULL DEFAULT FALSE,
            CONSTRAINT ""FK_Const_Cycle_Const_CycleType_sys"" FOREIGN KEY (""CycleTypeID"") REFERENCES ""Const_CycleType_sys"" (""CycleType_ID"")
        );

        -- ── Const_EntitlementType_sys ────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_EntitlementType_sys"" (
            ""EntitlementType_ID"" SERIAL PRIMARY KEY,
            ""EntitlementType""    VARCHAR(50),
            ""Enabled""            BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""       TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""         INTEGER NOT NULL DEFAULT 0,
            ""DateModified""       TIMESTAMP,
            ""ModifierID""         INTEGER
        );

        -- ── Const_EmployeeType_sys ───────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_EmployeeType_sys"" (
            ""EmployeeType_ID""                SERIAL PRIMARY KEY,
            ""EmployeeTypeDescription""        VARCHAR(255),
            ""Enabled""                        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""                   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""                   TIMESTAMP,
            ""ModifierID""                     INTEGER,
            ""SalaryProjectID""                INTEGER,
            ""SalarySuspenseScoaItemID""       INTEGER,
            ""SalarySuspenseScoaItemCreditID"" INTEGER,
            ""FinYear""                        VARCHAR(10)
        );

        -- ── Const_Department ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Department"" (
            ""Department_ID""    SERIAL PRIMARY KEY,
            ""DepartmentDesc""   VARCHAR(200) NOT NULL,
            ""Enabled""          BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""     TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""       INTEGER NOT NULL DEFAULT 0,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER,
            ""DepartmentCode""   VARCHAR(50),
            ""StartDate""        TIMESTAMP,
            ""EndDate""          TIMESTAMP,
            ""VatApportionment"" INTEGER,
            ""ManagerPositionID"" INTEGER,
            ""ManagerStartDate"" TIMESTAMP,
            ""ManagerEndDate""   TIMESTAMP,
            ""FinYear""          VARCHAR(9)
        );

        -- ── Const_Division ───────────────────────────────────────────────────
        -- NOTE: FKs to Payroll_Position, Payroll_ConditionOfService, Plan_Project,
        --       Plan_ProjectFund deferred until those tables are created.
        CREATE TABLE IF NOT EXISTS ""Const_Division"" (
            ""Division_ID""          SERIAL PRIMARY KEY,
            ""DivisionDesc""         VARCHAR(200) NOT NULL,
            ""DivisionCode""         VARCHAR(50),
            ""DepartmentID""         INTEGER NOT NULL REFERENCES ""Const_Department""(""Department_ID""),
            ""DivisionParentID""     INTEGER REFERENCES ""Const_Division""(""Division_ID""),
            ""Enabled""              BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""         TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""           INTEGER NOT NULL DEFAULT 0,
            ""DateModified""         TIMESTAMP,
            ""ModifierID""           INTEGER,
            ""SCOAFunctionID""       INTEGER,
            ""HRPayrollSCOAFundID""  INTEGER,
            ""StartDate""            TIMESTAMP,
            ""EndDate""              TIMESTAMP,
            ""RegionID""             INTEGER,
            ""ProjectID""            INTEGER,
            ""ManagerPositionID""    INTEGER,
            ""ManagerStartDate""     TIMESTAMP,
            ""ManagerEndDate""       TIMESTAMP,
            ""ConditionOfServiceID"" INTEGER,
            ""DirectorateLevel""     BOOLEAN,
            ""FinYear""              VARCHAR(9)
        );

        -- ── Payroll_Position ─────────────────────────────────────────────────
        -- NOTE: FKs to Const_SCOA_Regional_Structure, Payroll_ConditionOfService,
        --       Payroll_DefinitionGroup, Payroll_Employee, Payroll_EmployeeSubtypes,
        --       Plan_Project deferred until those tables are created.
        CREATE TABLE IF NOT EXISTS ""Payroll_Position"" (
            ""Position_ID""              SERIAL PRIMARY KEY,
            ""PositionDesc""             VARCHAR(200) NOT NULL,
            ""StartDate""               TIMESTAMP,
            ""EndDate""                 TIMESTAMP,
            ""HOD""                     INTEGER NOT NULL DEFAULT 0,
            ""Funds""                   BOOLEAN NOT NULL DEFAULT FALSE,
            ""Capacity""               NUMERIC(5,2),
            ""DepartmentID""            INTEGER NOT NULL REFERENCES ""Const_Department""(""Department_ID""),
            ""DivisionID""              INTEGER REFERENCES ""Const_Division""(""Division_ID""),
            ""JobProfileID""            INTEGER REFERENCES ""Payroll_JobProfile""(""JobProfile_ID""),
            ""Enabled""                 BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""            TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""              INTEGER NOT NULL DEFAULT 0,
            ""DateModified""            TIMESTAMP,
            ""ModifierID""              INTEGER,
            ""Status""                  INTEGER,
            ""ParentID""                INTEGER,
            ""RegionID""                INTEGER,
            ""FunctionID""              INTEGER,
            ""PayrollDefinitionGroupID"" INTEGER,
            ""VacancyNo""               VARCHAR(50),
            ""EmployeeID""              INTEGER,
            ""ProjectID""               INTEGER,
            ""EmployeeTypeID""          INTEGER REFERENCES ""Const_EmployeeType_sys""(""EmployeeType_ID""),
            ""EmployeeSubtypeID""       INTEGER,
            ""ConditionOfServiceID""    INTEGER,
            ""ScoaCostingID""           INTEGER,
            ""ScoaFundID""              INTEGER,
            ""IsPerformanceAssessement"" BOOLEAN DEFAULT FALSE,
            ""AdvertNo""                VARCHAR(50),
            ""IsNonEmployee""           BOOLEAN DEFAULT FALSE,
            ""ScoaExpenseID""           INTEGER,
            ""LockFields""              BOOLEAN,
            ""LockedDate""              TIMESTAMP,
            ""UniqueId""                VARCHAR(20),
            ""PositionCode""            VARCHAR(20),
            ""HierarchyNo""             VARCHAR(20)
        );

        -- ── Payroll_TradeClassificationGroup ─────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_TradeClassificationGroup"" (
            ""Id""           SERIAL PRIMARY KEY,
            ""Code""         VARCHAR(2)   NOT NULL,
            ""Description""  VARCHAR(250) NOT NULL,
            ""Enabled""      BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CaptureId""    INTEGER NOT NULL DEFAULT 0,
            ""DateModified"" TIMESTAMP,
            ""ModifierId""   INTEGER,
            CONSTRAINT ""UK_Payroll_TradeClassificationGroup_Code_Enabled"" UNIQUE (""Code"",""Enabled"")
        );

        -- ── Payroll_TradeClassificationActivity ──────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_TradeClassificationActivity"" (
            ""Id""                         SERIAL PRIMARY KEY,
            ""TradeClassificationGroupId"" INTEGER NOT NULL REFERENCES ""Payroll_TradeClassificationGroup""(""Id""),
            ""Code""                       VARCHAR(4)   NOT NULL,
            ""Description""               VARCHAR(250) NOT NULL,
            ""Enabled""                   BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""              TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CaptureId""                 INTEGER NOT NULL DEFAULT 0,
            ""DateModified""              TIMESTAMP,
            ""ModifierId""                INTEGER,
            CONSTRAINT ""UK_Payroll_TradeClassificationActivity_Code_Enabled"" UNIQUE (""Code"",""Enabled"")
        );

        -- ── Payroll_PayslipTempletes ──────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_PayslipTempletes"" (
            ""PayslipTempletes_ID""      SERIAL PRIMARY KEY,
            ""Name""                     VARCHAR(250),
            ""StartDate""               TIMESTAMP NOT NULL,
            ""EndDate""                 TIMESTAMP NOT NULL,
            ""Enabled""                 BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""            TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""              INTEGER NOT NULL DEFAULT 0,
            ""DateModified""            TIMESTAMP,
            ""ModifierID""              INTEGER,
            ""TrialFileName""           VARCHAR(250),
            ""FinalFileName""           VARCHAR(250),
            ""ShowCompanyContributions"" BOOLEAN NOT NULL DEFAULT FALSE
        );

        -- ── CONST_SIC_Division ───────────────────────────────────────────────
        -- NOTE: DivisionID and GroupID are plain integer PKs (no IDENTITY/SERIAL).
        CREATE TABLE IF NOT EXISTS ""CONST_SIC_Division"" (
            ""DivisionID""   INTEGER PRIMARY KEY,
            ""Description""  VARCHAR(255),
            ""Enabled""      BOOLEAN,
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID""   INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER
        );

        -- ── CONST_SICCodeSubClass ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""CONST_SICCodeSubClass"" (
            ""SubClassID""   INTEGER PRIMARY KEY,
            ""Description""  VARCHAR(500),
            ""Enabled""      BOOLEAN,
            ""ClassId""      INTEGER REFERENCES ""CONST_SICCodeClass""(""ClassID""),
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID""   INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER
        );

        -- ── Payroll_Municipality ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_Municipality"" (
            ""Municipality_ID""                       SERIAL PRIMARY KEY,
            ""MunicipalityNo""                        VARCHAR(100) NOT NULL,
            ""MunicipalityName""                      VARCHAR(100) NOT NULL,
            ""RegistrationNo""                        VARCHAR(100),
            ""TaxRegistrationNo""                     VARCHAR(100),
            ""TradeClassificationID""                 INTEGER,
            ""SDLReferenceNo""                        VARCHAR(100),
            ""UIFRegistrationNo""                     VARCHAR(100),
            ""UIFReferenceNo""                        VARCHAR(100),
            ""PrintOnPayslip""                        BOOLEAN,
            ""MunicipalityImagePath""                 VARCHAR(100),
            ""LeaveBased""                            INTEGER NOT NULL,
            ""GradingID""                             INTEGER REFERENCES ""Const_MunicipalityGrading""(""GradingID""),
            ""PhyAddress1""                           VARCHAR(100),
            ""PhyAddress2""                           VARCHAR(100),
            ""PhyPostalCode""                         VARCHAR(50),
            ""City""                                  VARCHAR(50),
            ""SameAsPhysical""                        BOOLEAN,
            ""PosAddress1""                           VARCHAR(100),
            ""PosAddress2""                           VARCHAR(100),
            ""PosPostalCode""                         VARCHAR(50),
            ""SARSPersonName""                        VARCHAR(100),
            ""SARSEmailAddress""                      VARCHAR(100),
            ""SARSContactNo""                         VARCHAR(100),
            ""SameAsSARS""                            BOOLEAN,
            ""UIFPersonName""                         VARCHAR(100),
            ""UIFEmailAddress""                       VARCHAR(100),
            ""UIFContactNo""                          VARCHAR(100),
            ""Monday""                                BOOLEAN NOT NULL,
            ""Tuesday""                               BOOLEAN NOT NULL,
            ""Wednesday""                             BOOLEAN NOT NULL,
            ""Thursday""                              BOOLEAN NOT NULL,
            ""Friday""                                BOOLEAN NOT NULL,
            ""Saturday""                              BOOLEAN NOT NULL,
            ""Sunday""                                BOOLEAN NOT NULL,
            ""Enabled""                               BOOLEAN NOT NULL,
            ""DateCaptured""                          TIMESTAMP NOT NULL,
            ""CapturerID""                            INTEGER NOT NULL,
            ""DateModified""                          TIMESTAMP,
            ""ModifierID""                            INTEGER,
            ""ExcludeForUIF""                         BOOLEAN DEFAULT FALSE,
            ""ExcludeForSDL""                         BOOLEAN DEFAULT FALSE,
            ""CountryID""                             INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""AppraisalPeriod""                       INTEGER,
            ""AppraisalNotificationDays""             INTEGER,
            ""UnionFee""                              NUMERIC(18,2),
            ""SARSFaxNo""                             VARCHAR(100),
            ""UIFFaxNo""                              VARCHAR(100),
            ""SendRouteFileReminderDays""             INTEGER,
            ""SendRouteFileReminderFlag""             BOOLEAN,
            ""WebServiceRequestedFlag""               BOOLEAN,
            ""WebServiceRequestedDate""               TIMESTAMP,
            ""WebServiceRetrivedFlag""                BOOLEAN,
            ""WebServiceRetrivedDate""                TIMESTAMP,
            ""BillingRunReminderDays""                INTEGER,
            ""BillingRunReminderFlag""                BOOLEAN,
            ""PayrollRunReminderDays""                INTEGER,
            ""PayrollRunReminderFlag""                BOOLEAN,
            ""EmailAddress""                          VARCHAR(50),
            ""FirstName""                             VARCHAR(50),
            ""LastName""                              VARCHAR(50),
            ""GUID""                                  VARCHAR(50),
            ""ContactName""                           VARCHAR(50),
            ""ContactPhone""                          VARCHAR(50),
            ""ContactEmail""                          VARCHAR(50),
            ""ContactFax""                            VARCHAR(50),
            ""VatPercentage""                         NUMERIC(18,2),
            ""WorkingDaysOverTimeRate""               NUMERIC(18,2),
            ""HolidayDaysOverTimeRate""               NUMERIC(18,2),
            ""EasyPayCode""                           VARCHAR(50),
            ""PostOfficeCode""                        VARCHAR(50),
            ""TemplateType""                          INTEGER REFERENCES ""Payroll_PayslipTempletes""(""PayslipTempletes_ID""),
            ""BillingTemplateType""                   INTEGER REFERENCES ""Const_BillingTemplate_sys""(""BillingTemplate_ID""),
            ""ProRatingPrinciple""                    BOOLEAN,
            ""PhyProvinceID""                         INTEGER REFERENCES ""Const_Province""(""Province_ID""),
            ""PhyCityID""                             INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""VendorPrefix""                          VARCHAR(50),
            ""MunicipalityAddress1""                  TEXT,
            ""MunicipalityAddress2""                  TEXT,
            ""MunicipalityAddress3""                  TEXT,
            ""ManagerSignature""                      TEXT,
            ""VATRegistrationNumber""                 VARCHAR(100),
            ""BonusMonth""                            INTEGER REFERENCES ""Const_Month_sys""(""Month_ID""),
            ""WebSite""                               VARCHAR(50),
            ""PayeRegistrationNo""                    VARCHAR(50),
            ""EscalationDuration""                    NUMERIC(18,2),
            ""MetermanWebSite""                       VARCHAR(200),
            ""IsSalaryIndicatorDefault""              BOOLEAN,
            ""IsPensionIndicatorDefault""             BOOLEAN,
            ""IsMedicalIndicatorDefault""             BOOLEAN,
            ""IsThirdPartyIndicatorDefault""          BOOLEAN,
            ""IsSARSIndicatorDefault""                BOOLEAN,
            ""IsAdvanceIndicatorDefault""             BOOLEAN,
            ""BillingBankID""                         INTEGER,
            ""BillingBankBranchCodeID""               INTEGER,
            ""BillingAccountType""                    INTEGER,
            ""BillingAccountNo""                      VARCHAR(100),
            ""AdvanceSuspenseScoaItemID""             INTEGER,
            ""MedicalSuspenseScoaItemID""             INTEGER,
            ""PensionSuspenseScoaItemID""             INTEGER,
            ""SalarySuspenseScoaItemID""              INTEGER,
            ""SARSSuspenseScoaItemID""                INTEGER,
            ""ThirdpartySuspenseScoaItemID""          INTEGER,
            ""TransferScoaItemID""                    INTEGER,
            ""DemarcationCode""                       VARCHAR(50),
            ""MunicipalityType""                      VARCHAR(50),
            ""PhySuburb""                             INTEGER,
            ""PosSuburb""                             INTEGER,
            ""PosProvinceID""                         INTEGER REFERENCES ""Const_Province""(""Province_ID""),
            ""PosCityID""                             INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""PosStreetID""                           INTEGER REFERENCES ""Const_Street""(""Street_ID""),
            ""PosBoxBagNo""                           VARCHAR(200),
            ""PosFlatUnitSuiteNo""                    VARCHAR(200),
            ""PhyStreetID""                           INTEGER REFERENCES ""Const_Street""(""Street_ID""),
            ""BonusPaymentDateID""                    INTEGER DEFAULT 1 REFERENCES ""Const_Payroll_BonusPaymentDate_sys""(""BonusPaymentDate_ID""),
            ""CommissionScoaItemID""                  INTEGER,
            ""AllowChequeSalaries""                   BOOLEAN,
            ""AllowCashSalaries""                     BOOLEAN,
            ""HideExcludeUIFSDL""                     BOOLEAN NOT NULL DEFAULT FALSE,
            ""PhyUnitNumber""                         INTEGER,
            ""IsTravelIndicatorDefault""              BOOLEAN,
            ""IsLeaveIndicatorDefault""               BOOLEAN,
            ""IsUIFIndicatorDefault""                 BOOLEAN,
            ""IsSkillsIndicatorDefault""              BOOLEAN,
            ""IsGroupLifeIndicatorDefault""           BOOLEAN,
            ""IsUnionsIndicatorDefault""              BOOLEAN,
            ""TravelSuspenseScoaItemID""              INTEGER,
            ""LeaveSuspenseScoaItemID""               INTEGER,
            ""UIFSuspenseScoaItemID""                 INTEGER,
            ""SkillsSuspenseScoaItemID""              INTEGER,
            ""GroupLifeSuspenseScoaItemID""           INTEGER,
            ""UnionsSuspenseScoaItemID""              INTEGER,
            ""EmployeeNetPayBondScoaItemID""          INTEGER,
            ""GarnisheePaymentsScoaItemID""           INTEGER,
            ""AllowPrimaryCostSplitting""             BOOLEAN NOT NULL DEFAULT FALSE,
            ""PhyComplex""                            VARCHAR(155),
            ""PhyStreetNumber""                       INTEGER,
            ""SEZCodeId""                             INTEGER REFERENCES ""Const_SEZCode""(""SezCodeId""),
            ""SICCodeId""                             INTEGER REFERENCES ""CONST_SICCodeSubClass""(""SubClassID""),
            ""CashBookID""                            INTEGER,
            ""EmployeeDeductionFICSScoaItemID""       INTEGER,
            ""CommissionProjectID""                   INTEGER,
            ""NettSalaryProjectID""                   INTEGER,
            ""SalaryProjectID""                       INTEGER,
            ""TravelProjectID""                       INTEGER,
            ""LeaveProjectID""                        INTEGER,
            ""TaxProjectID""                          INTEGER,
            ""UIFProjectID""                          INTEGER,
            ""SkillsProjectID""                       INTEGER,
            ""PensionProjectID""                      INTEGER,
            ""MedicalProjectID""                      INTEGER,
            ""GroupLifeProjectID""                    INTEGER,
            ""UnionProjectID""                        INTEGER,
            ""EmployeeProjectID""                     INTEGER,
            ""EmployeeNetPayBondProjectID""           INTEGER,
            ""GarnisheePaymentsControlProjectID""     INTEGER,
            ""SalarySuspenseScoaItemCreditID""        INTEGER,
            ""TravelSuspenseScoaItemCreditID""        INTEGER,
            ""LeaveSuspenseScoaItemCreditID""         INTEGER,
            ""SARSSuspenseScoaItemCreditID""          INTEGER,
            ""UIFSuspenseScoaItemCreditID""           INTEGER,
            ""SkillsSuspenseScoaItemCreditID""        INTEGER,
            ""PensionSuspenseScoaItemCreditID""       INTEGER,
            ""MedicalSuspenseScoaItemCreditID""       INTEGER,
            ""GroupLifeSuspenseScoaItemCreditID""     INTEGER,
            ""UnionsSuspenseScoaItemCreditID""        INTEGER,
            ""EmployeeDeductionFICSScoaItemCreditID"" INTEGER,
            ""EmployeeNetPayBondScoaCreditID""        INTEGER,
            ""GarnisheePaymentsScoaCreditID""         INTEGER,
            ""CommDepartmentId""                      INTEGER,
            ""CommDivisionId""                        INTEGER,
            ""CommFunctionId""                        INTEGER,
            ""CommRegionId""                          INTEGER,
            ""FinYear""                               VARCHAR(9),
            ""SARSPersonSurname""                     VARCHAR(100),
            ""SARSPersonCellNo""                      VARCHAR(25),
            ""SARSPersonPositionId""                  INTEGER REFERENCES ""Payroll_Position""(""Position_ID""),
            ""UIFPersonSurname""                      VARCHAR(100),
            ""UIFPersonCellNo""                       VARCHAR(25),
            ""UIFPersonPositionId""                   INTEGER REFERENCES ""Payroll_Position""(""Position_ID""),
            ""TradeClassificationActivityId""         INTEGER REFERENCES ""Payroll_TradeClassificationActivity""(""Id""),
            ""EnableLeave""                           BOOLEAN DEFAULT FALSE,
            ""UtilipayDistributionCode""              VARCHAR(10),
            ""GroupTransactionsOnPayslip""            BOOLEAN,
            ""CommFundId""                            INTEGER
        );

        -- ── Payroll_ReasonType_sys ────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ReasonType_sys"" (
            ""ReasonType_ID""         SERIAL PRIMARY KEY,
            ""ReasonTypeDescription"" VARCHAR(255) NOT NULL,
            ""Enabled""               BOOLEAN NOT NULL,
            ""DateCaptured""          TIMESTAMP NOT NULL,
            ""CapturerID""            INTEGER NOT NULL,
            ""DateModified""          TIMESTAMP,
            ""ModifierID""            INTEGER
        );

        -- ── Payroll_ShiftRotation ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ShiftRotation"" (
            ""ShiftRotation_ID""     SERIAL PRIMARY KEY,
            ""RotationName""         VARCHAR(50) NOT NULL,
            ""ShortDesc""            CHAR(5) NOT NULL,
            ""ConditionOfServiceID"" INTEGER NOT NULL REFERENCES ""Payroll_ConditionOfService""(""ConditionOfService_ID""),
            ""EmployeeSubtypeID""    INTEGER NOT NULL REFERENCES ""Payroll_EmployeeSubtypes""(""EmployeeSubtype_ID""),
            ""StartDate""            TIMESTAMP NOT NULL,
            ""EndDate""              TIMESTAMP NOT NULL,
            ""NoOfWeeks""            INTEGER NOT NULL,
            ""DateCaptured""         TIMESTAMP NOT NULL,
            ""CapturerID""           INTEGER NOT NULL,
            ""DateModified""         TIMESTAMP,
            ""ModifierID""           INTEGER
        );

        -- ── Payroll_Employee ──────────────────────────────────────────────────
        -- Note: SQL Server computed columns (WorkDuration, Years, Months, Days) omitted; handle at app layer.
        CREATE TABLE IF NOT EXISTS ""Payroll_Employee"" (
            ""Employee_ID""                        SERIAL PRIMARY KEY,
            ""EmpCode""                            VARCHAR(50),
            ""IdNo""                               VARCHAR(50) NOT NULL,
            ""TitleID""                            INTEGER REFERENCES ""Const_Title""(""Title_ID""),
            ""Initials""                           VARCHAR(50),
            ""FirstName""                          VARCHAR(50) NOT NULL,
            ""SecondName""                         VARCHAR(50),
            ""Surname""                            VARCHAR(50) NOT NULL,
            ""KnownAsName""                        VARCHAR(50),
            ""DateOfBirth""                        TIMESTAMP NOT NULL,
            ""GenderID""                           INTEGER NOT NULL REFERENCES ""Const_Gender""(""Gender_ID""),
            ""LanguageID""                         INTEGER REFERENCES ""Const_Language""(""Language_ID""),
            ""MarriedID""                          INTEGER REFERENCES ""Const_MarriedStatus""(""MarriedStatus_ID""),
            ""Dependants""                         INTEGER,
            ""PassportNumber""                     VARCHAR(50),
            ""PassportCountryID""                  INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""EmailAddress""                       VARCHAR(100),
            ""HomeNumber""                         VARCHAR(100),
            ""WorkNumber""                         VARCHAR(100),
            ""CellNumber""                         VARCHAR(100),
            ""FaxNumber""                          VARCHAR(100),
            ""JoiningDate""                        TIMESTAMP,
            ""EndDate""                            TIMESTAMP,
            ""WorkOutside""                        BOOLEAN,
            ""IncomeTaxNumber""                    VARCHAR(100),
            ""ExcludeUIF""                         BOOLEAN,
            ""ExcludeSDL""                         BOOLEAN,
            ""PhysicalAddress1""                   VARCHAR(100),
            ""PhysicalAddress2""                   VARCHAR(100),
            ""PhysicalPostalCode""                 VARCHAR(100),
            ""PhysicalCountryID""                  INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""PhysicalProvinceID""                 INTEGER REFERENCES ""Const_Province""(""Province_ID""),
            ""PhysicalTownID""                     INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""PostalSameAsPhysical""               BOOLEAN,
            ""PostalAddress1""                     VARCHAR(100),
            ""PostalAddress2""                     VARCHAR(100),
            ""PostalPostalCode""                   VARCHAR(50),
            ""PostalCountryID""                    INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""PostalProvinceID""                   INTEGER REFERENCES ""Const_Province""(""Province_ID""),
            ""PostalTownID""                       INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""WorkSameAsPhysical""                 BOOLEAN,
            ""WorkSameAsCompany""                  BOOLEAN,
            ""WorkAddress1""                       VARCHAR(100),
            ""WorkAddress2""                       VARCHAR(100),
            ""WorkPostalCode""                     VARCHAR(50),
            ""WorkCountryID""                      INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""WorkProvinceID""                     INTEGER REFERENCES ""Const_Province""(""Province_ID""),
            ""WorkTownID""                         INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""PaymentTypeID""                      INTEGER REFERENCES ""Const_PaymentType""(""PaymentType_ID""),
            ""AccountTypeID""                      INTEGER REFERENCES ""Const_BankAccountType""(""BankAccountTypeID""),
            ""AccountHolderName""                  VARCHAR(100),
            ""AccountHolderRelationshipID""        INTEGER REFERENCES ""Const_AccountRelationship""(""AccountRelationship_ID""),
            ""AccountNumber""                      VARCHAR(50),
            ""BankID""                             INTEGER REFERENCES ""Const_Bank""(""Bank_ID""),
            ""BranchID""                           INTEGER REFERENCES ""Const_BankBranchCode""(""BankBranchCode_ID""),
            ""WHPD_Other""                         NUMERIC(18,2),
            ""WDPW_Other""                         NUMERIC(18,2),
            ""RPD_Other""                          NUMERIC(18,2),
            ""RPH_Other""                          NUMERIC(18,2),
            ""RPW_Other""                          NUMERIC(18,2),
            ""WHPM_Monthly""                       NUMERIC(18,2),
            ""WDPM_Monthly""                       NUMERIC(18,2),
            ""WHPD_Monthly""                       NUMERIC(18,2),
            ""RPD_Monthly""                        NUMERIC(18,2),
            ""RPH_Monthly""                        NUMERIC(18,2),
            ""AnnualSalary""                       NUMERIC(18,2),
            ""FixedSalary""                        NUMERIC(18,2),
            ""Enabled""                            BOOLEAN,
            ""CapturerID""                         INTEGER NOT NULL,
            ""DateCaptured""                       TIMESTAMP NOT NULL,
            ""ModifierID""                         INTEGER,
            ""DateModified""                       TIMESTAMP,
            ""IsDummy""                            BOOLEAN NOT NULL,
            ""LeaveBased""                         INTEGER REFERENCES ""Const_LeaveBased_sys""(""LeaveBased_ID""),
            ""Monday""                             BOOLEAN,
            ""Tuesday""                            BOOLEAN,
            ""Wednesday""                          BOOLEAN,
            ""Thursday""                           BOOLEAN,
            ""Friday""                             BOOLEAN,
            ""Saturday""                           BOOLEAN,
            ""Sunday""                             BOOLEAN,
            ""ShiftID""                            INTEGER,
            ""AllowOverTime""                      BOOLEAN,
            ""MunicipalityID""                     INTEGER REFERENCES ""Payroll_Municipality""(""Municipality_ID""),
            ""CycleID""                            INTEGER REFERENCES ""Const_Cycle""(""Cycle_ID""),
            ""PayrollDefinitionGroupID""           INTEGER REFERENCES ""Payroll_DefinitionGroup""(""PayrollDefinitionGroup_ID""),
            ""EthnicGroupID""                      INTEGER REFERENCES ""Const_EthnicGroup""(""Ethnic_ID""),
            ""IsMarried""                          INTEGER,
            ""IsYough""                            BOOLEAN,
            ""ImagePath""                          VARCHAR(500),
            ""MarriedIdNo""                        VARCHAR(50),
            ""MarriedDateOfBirth""                 TIMESTAMP,
            ""MarriedGenderID""                    INTEGER REFERENCES ""Const_Gender""(""Gender_ID""),
            ""MarriedTitleID""                     INTEGER REFERENCES ""Const_Title""(""Title_ID""),
            ""MarriedInitials""                    VARCHAR(50),
            ""MarriedFirstName""                   VARCHAR(50),
            ""MarriedSecondName""                  VARCHAR(50),
            ""MarriedSurname""                     VARCHAR(50),
            ""MarriedKnownAsName""                 VARCHAR(50),
            ""MarriedPassportCountryID""           INTEGER REFERENCES ""Const_Country""(""Country_ID""),
            ""MarriedPassportNumber""              VARCHAR(50),
            ""KinContactRelationshipID""           INTEGER REFERENCES ""Const_KinRelationShip""(""KinRelation_ID""),
            ""KinContactName""                     VARCHAR(50),
            ""KinContactNo""                       VARCHAR(50),
            ""JobProfileID""                       INTEGER REFERENCES ""Payroll_JobProfile""(""JobProfile_ID""),
            ""TerminationReasonID""                INTEGER REFERENCES ""Payroll_ReasonEmployeeChange""(""Reason_ID""),
            ""LeaveSchemeID""                      INTEGER,
            ""ConditionOfServiceID""               INTEGER REFERENCES ""Payroll_ConditionOfService""(""ConditionOfService_ID""),
            ""Isforeigner""                        BOOLEAN,
            ""HowthePersonMarried""                VARCHAR(100),
            ""MethodofCommunication""              INTEGER,
            ""MaidenName""                         VARCHAR(50),
            ""EquityDisabled""                     BOOLEAN,
            ""NotchId""                            INTEGER REFERENCES ""Payroll_Notch""(""Notch_ID""),
            ""TaxCalculationType""                 INTEGER REFERENCES ""Const_MethodOfTaxCalculation_sys""(""MethodOfTaxCalculation_ID""),
            ""BonusCalculation""                   INTEGER REFERENCES ""Const_TaxBonusCalculation_sys""(""TaxBonusCalculation_ID""),
            ""IsTemporary""                        BOOLEAN,
            ""NatureOfPersonID""                   INTEGER REFERENCES ""Const_NatureOfPerson_Sys""(""NatureOfPerson_ID""),
            ""PhysicalAddressTypeID""              INTEGER REFERENCES ""Const_AddressType""(""AddressType_ID""),
            ""PostalAddressTypeID""                INTEGER REFERENCES ""Const_PostalAddressType_sys""(""AddressType_ID""),
            ""PhysicalPOBoxNo""                    VARCHAR(50),
            ""PostalPOBoxNo""                      VARCHAR(50),
            ""PhysicalPostOffice""                 VARCHAR(50),
            ""PostalPostOffice""                   VARCHAR(50),
            ""QualificationID""                    INTEGER REFERENCES ""Const_Qualification_Sys""(""Qualification_ID""),
            ""NewLabour""                          BOOLEAN,
            ""Learners""                           BOOLEAN,
            ""IsContractor""                       BOOLEAN,
            ""BonusAmount""                        NUMERIC(18,2),
            ""KinContactFullName""                 VARCHAR(50),
            ""PhysicalSuburbID""                   INTEGER REFERENCES ""Const_Suburb""(""Suburb_ID""),
            ""PostalSuburbID""                     INTEGER REFERENCES ""Const_Suburb""(""Suburb_ID""),
            ""WorkSuburbID""                       INTEGER REFERENCES ""Const_Suburb""(""Suburb_ID""),
            ""KinTownID""                          INTEGER REFERENCES ""Const_Town""(""Town_ID""),
            ""KinSuburbID""                        INTEGER REFERENCES ""Const_Suburb""(""Suburb_ID""),
            ""KinStreetID""                        INTEGER REFERENCES ""Const_Street""(""Street_ID""),
            ""KinStreetNumber""                    VARCHAR(200),
            ""KinTelephoneHome""                   VARCHAR(50),
            ""PhysicalStreetID""                   INTEGER REFERENCES ""Const_Street""(""Street_ID""),
            ""PhysicalComplexName""                VARCHAR(200),
            ""PhysicalFlatUnitSuiteNo""            VARCHAR(200),
            ""PostalStreetID""                     INTEGER REFERENCES ""Const_Street""(""Street_ID""),
            ""PostalComplexName""                  VARCHAR(200),
            ""PostalFlatUnitSuiteNo""              VARCHAR(200),
            ""ERSID""                              INTEGER,
            ""ERSFingerPrintCount""                INTEGER,
            ""ERSStatusID""                        INTEGER REFERENCES ""Payroll_TA_Const_Status""(""Status_ID""),
            ""ExcludeUIFNonContributorReasonID""   INTEGER REFERENCES ""Const_HR_UifDefinedNonContributorReason_sys""(""UifDefinedNonContributorReason_ID""),
            ""PackageAmount""                      DOUBLE PRECISION,
            ""PackageOverriden""                   BOOLEAN,
            ""DisabilityTypeID""                   INTEGER REFERENCES ""Const_Payroll_WSP_DisabilityTypes_sys""(""DisabilityType_ID""),
            ""EmailAddressSecondary""              VARCHAR(100),
            ""FarmId""                             INTEGER REFERENCES ""Const_Farm""(""Farm_ID""),
            ""PostalAddress3""                     VARCHAR(200),
            ""PostalAddress4""                     VARCHAR(200),
            ""AddressIndicator""                   INTEGER,
            ""CareOfIntermediary""                 VARCHAR(21),
            ""AlternateIDNumber""                  VARCHAR(30),
            ""AlternateIDType""                    INTEGER REFERENCES ""Payroll_IdentityTypes""(""IdentityType_ID""),
            ""PhyWorkUnit""                        VARCHAR(8),
            ""PhyWorkComplex""                     VARCHAR(200),
            ""PhyWorkStreetNo""                    VARCHAR(8),
            ""PhyWorkStreetId""                    INTEGER,
            ""PhyWorkSuburbId""                    INTEGER,
            ""PhyWorkCountryId""                   INTEGER,
            ""PhysicalStreetNo""                   VARCHAR(8),
            ""PostalAddressNo""                    VARCHAR(8),
            ""PostalStreetName""                   VARCHAR(100),
            ""IsCareOfPostalAddress""              BOOLEAN,
            ""PostalAddressIndId""                 INTEGER,
            ""PoSpecialService""                   VARCHAR(21),
            ""PostalAddressUnitNumber""            VARCHAR(21),
            ""PositionID""                         INTEGER REFERENCES ""Payroll_Position""(""Position_ID""),
            ""EmployeeTypeID""                     INTEGER REFERENCES ""Const_EmployeeType_sys""(""EmployeeType_ID""),
            ""EmployeeSubtypeID""                  INTEGER REFERENCES ""Payroll_EmployeeSubtypes""(""EmployeeSubtype_ID""),
            ""PhysicalAddress3""                   VARCHAR(35),
            ""PhysicalAddress4""                   VARCHAR(35),
            ""ShiftRotationID""                    INTEGER REFERENCES ""Payroll_ShiftRotation""(""ShiftRotation_ID""),
            ""BonusValueMOCID""                    INTEGER,
            ""BonusPaymentDateID""                 INTEGER REFERENCES ""Const_Payroll_BonusPaymentDate_sys""(""BonusPaymentDate_ID""),
            ""BonusMonth""                         INTEGER REFERENCES ""Const_Month_sys""(""Month_ID""),
            ""PhyAddressComplex""                  VARCHAR(200),
            ""PhyAddressUnit""                     VARCHAR(8),
            ""MarritalStatusDate""                 TIMESTAMP,
            ""PayPointID""                         INTEGER REFERENCES ""Payroll_PayPoint""(""PayPoint_ID""),
            ""RotationID""                         INTEGER REFERENCES ""Payroll_ShiftRotationDetail""(""Rotation_ID""),
            ""ReasonID""                           INTEGER REFERENCES ""Payroll_ReasonEmployeeChange""(""Reason_ID""),
            ""JointAccountEmployeeId""             INTEGER,
            ""HasMuncipalAssets""                  BOOLEAN,
            ""AssetReturnDate""                    TIMESTAMP,
            ""NotchChangeReason""                  VARCHAR(200),
            ""StartDays""                          SMALLINT NOT NULL DEFAULT 0,
            ""UntilDays""                          SMALLINT NOT NULL DEFAULT 0,
            ""SalaryBasedOn""                      INTEGER,
            ""Rate""                               NUMERIC(18,2),
            ""PrevSalary""                         NUMERIC(18,2)
        );

        -- ── Payroll_TA_Const_Status ───────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_TA_Const_Status"" (
            ""Status_ID""    INTEGER PRIMARY KEY,
            ""StatusDesc""   VARCHAR(200) NOT NULL,
            ""Enabled""      BOOLEAN NOT NULL,
            ""DateCaptured"" TIMESTAMP NOT NULL,
            ""CapturerID""   INTEGER NOT NULL,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER
        );

        -- ── Payroll_ShiftRotationDetail ───────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ShiftRotationDetail"" (
            ""Rotation_ID""     SERIAL PRIMARY KEY,
            ""Description""     VARCHAR(50) NOT NULL,
            ""ShiftRotationID"" INTEGER NOT NULL REFERENCES ""Payroll_ShiftRotation""(""ShiftRotation_ID""),
            ""WeekNo""          INTEGER NOT NULL,
            ""Monday""          INTEGER NOT NULL,
            ""Tuesday""         INTEGER NOT NULL,
            ""Wednesday""       INTEGER NOT NULL,
            ""Thursday""        INTEGER NOT NULL,
            ""Friday""          INTEGER NOT NULL,
            ""Saturday""        INTEGER NOT NULL,
            ""Sunday""          INTEGER NOT NULL,
            ""DateCaptured""    TIMESTAMP NOT NULL,
            ""CapturerID""      INTEGER NOT NULL,
            ""DateModified""    TIMESTAMP,
            ""ModifierID""      INTEGER,
            ""Enabled""         BOOLEAN NOT NULL DEFAULT TRUE
        );

        -- ── Payroll_ReasonEmployeeChange ──────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ReasonEmployeeChange"" (
            ""Reason_ID""              SERIAL PRIMARY KEY,
            ""ReasonTypeID""           INTEGER NOT NULL,
            ""ReasonDescription""      VARCHAR(255) NOT NULL,
            ""TerminationTypeID""      INTEGER,
            ""Enabled""                BOOLEAN NOT NULL,
            ""DateCaptured""           TIMESTAMP NOT NULL,
            ""CapturerID""             INTEGER NOT NULL,
            ""DateModified""           TIMESTAMP,
            ""ModifierID""             INTEGER,
            ""ReasonSubtypeID""        INTEGER REFERENCES ""Payroll_ReasonSubtype_sys""(""ReasonSubtype_ID""),
            ""UIFTerminationReasonID"" INTEGER REFERENCES ""Const_HR_UifDefinedTeminationReason_sys""(""UifDefinedTerminationReason_ID"")
        );

        -- ── Payroll_ReasonSubtype_sys ─────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ReasonSubtype_sys"" (
            ""ReasonSubtype_ID"" SERIAL PRIMARY KEY,
            ""ReasonID""         INTEGER NOT NULL REFERENCES ""Payroll_ReasonType_sys""(""ReasonType_ID""),
            ""Description""      VARCHAR(256) NOT NULL,
            ""Enabled""          BOOLEAN NOT NULL,
            ""DateCaptured""     TIMESTAMP NOT NULL,
            ""CapturerID""       INTEGER NOT NULL,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER
        );

        -- ── Const_HR_UifDefinedTeminationReason_sys ───────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_HR_UifDefinedTeminationReason_sys"" (
            ""UifDefinedTerminationReason_ID"" SERIAL PRIMARY KEY,
            ""Description""                    VARCHAR(200) NOT NULL,
            ""UifCode""                        INTEGER,
            ""Enabled""                        BOOLEAN,
            ""DateCaptured""                   TIMESTAMP,
            ""CapturerID""                     INTEGER,
            ""DateModified""                   TIMESTAMP,
            ""ModifierID""                     INTEGER
        );

        -- ── Payroll_PayPoint ──────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_PayPoint"" (
            ""PayPoint_ID""      SERIAL PRIMARY KEY,
            ""PayPointCode""     INTEGER NOT NULL,
            ""PayPointDesc""     TEXT NOT NULL,
            ""PayPointAddress""  TEXT NOT NULL,
            ""PayPointLocation"" TEXT NOT NULL,
            ""StartDate""        TIMESTAMP NOT NULL,
            ""EndDate""          TIMESTAMP NOT NULL,
            ""Enabled""          BOOLEAN NOT NULL,
            ""DateCaptured""     TIMESTAMP NOT NULL,
            ""CapturerID""       INTEGER NOT NULL,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER
        );

        -- ── Payroll_Notch ─────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_Notch"" (
            ""Notch_ID""       SERIAL PRIMARY KEY,
            ""MonthlySalary""  NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""Enabled""        BOOLEAN NOT NULL,
            ""DateCaptured""   TIMESTAMP NOT NULL,
            ""CapturerID""     INTEGER NOT NULL,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER,
            ""Notch""          INTEGER,
            ""TaskGradeId""    INTEGER REFERENCES ""Payroll_TaskGrade""(""TaskGrade_ID""),
            ""MinimumSalary""  NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""MaximumSalary""  NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""OnAppointment""  BOOLEAN,
            ""OnIncreaseDate"" BOOLEAN,
            ""IncreaseDate""   TIMESTAMP,
            ""AnnualIncrease"" NUMERIC(5,2),
            ""MonthID""        INTEGER,
            ""StartDate""      TIMESTAMP NOT NULL DEFAULT '2000-01-01',
            ""EndDate""        TIMESTAMP NOT NULL DEFAULT '9999-12-31'
        );

        -- ── CONST_SICCodeClass ───────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""CONST_SICCodeClass"" (
            ""ClassID""      INTEGER PRIMARY KEY,
            ""Description""  VARCHAR(255),
            ""Enabled""      BOOLEAN,
            ""GroupId""      INTEGER REFERENCES ""CONST_SICCodeGroup""(""GroupID""),
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID""   INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER
        );

        -- ── CONST_SICCodeGroup ───────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""CONST_SICCodeGroup"" (
            ""GroupID""      INTEGER PRIMARY KEY,
            ""Description""  VARCHAR(255),
            ""Enabled""      BOOLEAN,
            ""DivisionId""   INTEGER REFERENCES ""CONST_SIC_Division""(""DivisionID""),
            ""DateCaptured"" TIMESTAMP,
            ""CapturerID""   INTEGER,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER
        );

        -- ── Const_SEZCode ─────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_SEZCode"" (
            ""SezCodeId"" SERIAL PRIMARY KEY,
            ""SEZCode""   VARCHAR(7)
        );

        -- ── Const_BillingTemplate_sys ────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_BillingTemplate_sys"" (
            ""BillingTemplate_ID"" SERIAL PRIMARY KEY,
            ""BillingTemplate""    VARCHAR(50),
            ""Enabled""            BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""       TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""         INTEGER NOT NULL DEFAULT 0,
            ""DateModified""       TIMESTAMP,
            ""ModifierID""         INTEGER,
            ""UsedBy""             VARCHAR(50),
            ""ReportFileName""     VARCHAR(100)
        );

        -- ── Const_MunicipalityGrading ────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_MunicipalityGrading"" (
            ""GradingID"" SERIAL PRIMARY KEY,
            ""Points""    VARCHAR(50)
        );

        -- ── Payroll_JobProfile ───────────────────────────────────────────────
        -- All parent FKs now enforced: Const_Department, Const_Division, Const_EmployeeType_sys.
        CREATE TABLE IF NOT EXISTS ""Payroll_JobProfile"" (
            ""JobProfile_ID""                              SERIAL PRIMARY KEY,
            ""OccupationOFOCODE""                         VARCHAR(50),
            ""Occupation""                                VARCHAR(500),
            ""JobTitle""                                  VARCHAR(500),
            ""JobFamily""                                 INTEGER REFERENCES ""Const_OccupationLevel_sys""(""OccupationLevel_ID""),
            ""JobPurpose""                                VARCHAR(500),
            ""JobResponsibility""                         VARCHAR(500),
            ""ToWomDoesThisPositionReport""               VARCHAR(500),
            ""WhoReportsToThisPosition""                  VARCHAR(500),
            ""WhoArePeersInThisUnit""                     VARCHAR(500),
            ""QualificationsRequiedForThisPosition""      VARCHAR(500),
            ""ExperienceRequiredForThisPosition""         VARCHAR(500),
            ""Knowledge""                                 VARCHAR(500),
            ""Skills""                                    VARCHAR(500),
            ""LiaiseWithInternal""                        VARCHAR(500),
            ""InternalCommunicationPurpose""              VARCHAR(500),
            ""Own""                                       VARCHAR(500),
            ""Superior""                                  VARCHAR(500),
            ""CanThisPositionDraftChangePolicies""        BOOLEAN,
            ""Description""                              VARCHAR(500),
            ""ContractualAgreements""                     BOOLEAN,
            ""Expenditure""                               BOOLEAN,
            ""PrecedingQuestions""                        VARCHAR(500),
            ""ProblemSolvingJobThinkingChallanges""       VARCHAR(500),
            ""Financial""                                 VARCHAR(500),
            ""Planning""                                  VARCHAR(500),
            ""ShortTerm""                                 VARCHAR(500),
            ""MedTerm""                                   VARCHAR(500),
            ""LongTerm""                                  VARCHAR(500),
            ""DateCaptured""                              TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                                INTEGER NOT NULL DEFAULT 0,
            ""DateModified""                              TIMESTAMP,
            ""ModifierID""                                INTEGER,
            ""Amount""                                    NUMERIC(18,2),
            ""CanEscalate""                               BOOLEAN NOT NULL DEFAULT FALSE,
            ""CanApprove""                                BOOLEAN NOT NULL DEFAULT FALSE,
            ""MajorGroupID""                              INTEGER REFERENCES ""Const_MajorGroup""(""MajorGroup_ID""),
            ""SubMajorGroupID""                           INTEGER REFERENCES ""Const_SubMajorGroup""(""SubMajorGroup_ID""),
            ""MinorGroupID""                              INTEGER REFERENCES ""Const_MinorGroup""(""MinorGroup_ID""),
            ""UnitGroupID""                               INTEGER REFERENCES ""Const_UnitGroup""(""UnitGroup_ID""),
            ""OccupationsID""                             INTEGER REFERENCES ""Const_Occupations""(""Occupations_ID""),
            ""SpecialistID""                              INTEGER REFERENCES ""Const_Specialist""(""Specialist_ID""),
            ""CoreFunction""                              BOOLEAN,
            ""LiaiseWithExternal""                        VARCHAR(500),
            ""ExternalCommunicationPurpose""              VARCHAR(500),
            ""EmploymentCategoryID""                      INTEGER REFERENCES ""Const_EmploymentCategory_Sys""(""EmploymentCategory_ID""),
            ""EmploymentCodeID""                          INTEGER REFERENCES ""Const_EmploymentCode_Sys""(""EmploymentCode_ID""),
            ""WorkAreaID""                                INTEGER REFERENCES ""Const_WorkArea_Sys""(""WorkArea_ID""),
            ""NoOfPosition""                              INTEGER,
            ""OfficeBound""                               BOOLEAN,
            ""EmployeeTypeID""                            INTEGER,
            ""Enabled""                                   BOOLEAN,
            ""PayrollDefinitionGroupID""                  INTEGER,
            ""ShiftID""                                   INTEGER,
            ""AllowOverTime""                             BOOLEAN NOT NULL DEFAULT FALSE,
            ""DepartmentID""                              INTEGER,
            ""DivisionID""                                INTEGER,
            ""RecommendedContractorRate""                 NUMERIC(18,2),
            ""PercentageForCostingAllocationToSCOAFunction"" NUMERIC(5,2),
            ""StartDate""                                 TIMESTAMP NOT NULL DEFAULT '1900-01-01',
            ""EndDate""                                   TIMESTAMP NOT NULL DEFAULT '9999-12-31',
            ""ParentID""                                  INTEGER,
            ""Status""                                    INTEGER,
            ""EmployeeSubtypeID""                         INTEGER REFERENCES ""Payroll_EmployeeSubtypes""(""EmployeeSubtype_ID""),
            ""TaskGradeId""                               INTEGER REFERENCES ""Payroll_TaskGrade""(""TaskGrade_ID""),
            ""JobDescriptionCode""                        VARCHAR(20),
            ""LimitID""                                   INTEGER,
            ""IsPerformanceAssessement""                  BOOLEAN NOT NULL DEFAULT FALSE,
            ""ISActive""                                  BOOLEAN
        );

        -- ── Payroll_TaskGrade ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_TaskGrade"" (
            ""TaskGrade_ID""        SERIAL PRIMARY KEY,
            ""TaskGradeName""       VARCHAR(50) NOT NULL,
            ""IsSalgacompliant""    BOOLEAN,
            ""ToPhaseOut""          BOOLEAN,
            ""MinSalary""           NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""MaxSalary""           NUMERIC(18,4) NOT NULL DEFAULT 0,
            ""SkillLevelId""        INTEGER REFERENCES ""Payroll_TaskSkillLevel""(""TaskSkillLevel_ID""),
            ""DateCaptured""        TIMESTAMP,
            ""CapturerID""          INTEGER,
            ""DateModified""        TIMESTAMP,
            ""ModifierID""          INTEGER,
            ""StartDate""           TIMESTAMP NOT NULL DEFAULT '2000-01-01',
            ""EndDate""             TIMESTAMP NOT NULL DEFAULT '9999-12-31',
            ""ExcludeFromIncrease"" BOOLEAN
        );

        -- ── Payroll_TaskSkillLevel ────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_TaskSkillLevel"" (
            ""TaskSkillLevel_ID"" SERIAL PRIMARY KEY,
            ""Description""       VARCHAR(100),
            ""IsEnabled""         BOOLEAN,
            ""DateCaptured""      TIMESTAMP,
            ""CapturerID""        INTEGER,
            ""DateModified""      TIMESTAMP,
            ""ModifierID""        INTEGER
        );

        -- ── Const_WorkArea_Sys ───────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_WorkArea_Sys"" (
            ""WorkArea_ID""       SERIAL PRIMARY KEY,
            ""EmploymentCodeId""  INTEGER NOT NULL REFERENCES ""Const_EmploymentCode_Sys""(""EmploymentCode_ID""),
            ""WorkArea""          VARCHAR(50) NOT NULL,
            ""Enabled""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""      TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""        INTEGER NOT NULL DEFAULT 0,
            ""DateModified""      TIMESTAMP,
            ""ModifierID""        INTEGER
        );

        -- ── Const_Specialist ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Specialist"" (
            ""Specialist_ID""   SERIAL PRIMARY KEY,
            ""OccupationsID""   INTEGER NOT NULL REFERENCES ""Const_Occupations""(""Occupations_ID""),
            ""SpecialistDesc""  VARCHAR(1000) NOT NULL,
            ""Enable""          BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""    TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""      INTEGER NOT NULL DEFAULT 0,
            ""DateModified""    TIMESTAMP,
            ""ModifierID""      INTEGER,
            ""SpecialistCodes"" TEXT
        );

        -- ── Const_Occupations ────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Occupations"" (
            ""Occupations_ID""   SERIAL PRIMARY KEY,
            ""UnitGroupID""      INTEGER NOT NULL REFERENCES ""Const_UnitGroup""(""UnitGroup_ID""),
            ""OccupationsCode""  VARCHAR(20) NOT NULL,
            ""OccupationsDesc""  VARCHAR(1000) NOT NULL,
            ""Enable""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""     TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""       INTEGER NOT NULL DEFAULT 0,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER
        );

        -- ── Const_UnitGroup ──────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_UnitGroup"" (
            ""UnitGroup_ID""   SERIAL PRIMARY KEY,
            ""MinorGroupID""   INTEGER NOT NULL REFERENCES ""Const_MinorGroup""(""MinorGroup_ID""),
            ""UnitGroupCode""  VARCHAR(20) NOT NULL,
            ""UnitGroupDesc""  VARCHAR(1000) NOT NULL,
            ""Enable""         BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_OccupationLevel_sys ────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_OccupationLevel_sys"" (
            ""OccupationLevel_ID"" SERIAL PRIMARY KEY,
            ""OccupationLevel""    VARCHAR(200),
            ""Enabled""            BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""       TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""         INTEGER NOT NULL DEFAULT 0,
            ""DateModified""       TIMESTAMP,
            ""ModifierID""         INTEGER
        );

        -- ── Const_MinorGroup ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_MinorGroup"" (
            ""MinorGroup_ID""    SERIAL PRIMARY KEY,
            ""SubMajorGroupID""  INTEGER NOT NULL,
            ""MinorGroupCode""   VARCHAR(20) NOT NULL,
            ""MinorGroupDesc""   VARCHAR(1000) NOT NULL,
            ""Enable""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""     TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""       INTEGER NOT NULL DEFAULT 0,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER
        );

        -- ── Const_SubMajorGroup ──────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_SubMajorGroup"" (
            ""SubMajorGroup_ID""   SERIAL PRIMARY KEY,
            ""MajorGroupID""       INTEGER NOT NULL REFERENCES ""Const_MajorGroup""(""MajorGroup_ID""),
            ""SubMajorGroupCode""  VARCHAR(20) NOT NULL,
            ""SubMajorGroupDesc""  VARCHAR(1000) NOT NULL,
            ""Enable""             BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""       TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""         INTEGER NOT NULL DEFAULT 0,
            ""DateModified""       TIMESTAMP,
            ""ModifierID""         INTEGER
        );

        -- ── Const_MajorGroup ─────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_MajorGroup"" (
            ""MajorGroup_ID""   SERIAL PRIMARY KEY,
            ""MajorGroupCode""  VARCHAR(20) NOT NULL,
            ""MajorGroupDesc""  VARCHAR(1000) NOT NULL,
            ""Enable""          BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""    TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""      INTEGER NOT NULL DEFAULT 0,
            ""DateModified""    TIMESTAMP,
            ""ModifierID""      INTEGER
        );

        -- ── Const_EmploymentCode_Sys ─────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_EmploymentCode_Sys"" (
            ""EmploymentCode_ID"" SERIAL PRIMARY KEY,
            ""EmploymentCode""    VARCHAR(100) NOT NULL,
            ""Enabled""           BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""      TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""        INTEGER NOT NULL DEFAULT 0,
            ""DateModified""      TIMESTAMP,
            ""ModifierID""        INTEGER
        );

        -- ── Const_EmploymentCategory_Sys ─────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_EmploymentCategory_Sys"" (
            ""EmploymentCategory_ID"" SERIAL PRIMARY KEY,
            ""CategoryCode""          VARCHAR(50) NOT NULL,
            ""Category""              VARCHAR(100) NOT NULL,
            ""Enabled""               BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""          TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""            INTEGER NOT NULL DEFAULT 0,
            ""DateModified""          TIMESTAMP,
            ""ModifierID""            INTEGER
        );

        -- ── Payroll_IdentityTypes ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_IdentityTypes"" (
            ""IdentityType_ID"" SERIAL PRIMARY KEY,
            ""IdentityType""    VARCHAR(64) NOT NULL,
            ""Enabled""         BOOLEAN NOT NULL DEFAULT FALSE,
            ""CapturerID""      INTEGER NOT NULL DEFAULT 0,
            ""DateCaptured""    TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""      INTEGER,
            ""DateModified""    TIMESTAMP
        );

        -- ── Payroll_EmployeeSubtypes ──────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_EmployeeSubtypes"" (
            ""EmployeeSubtype_ID""   SERIAL PRIMARY KEY,
            ""EmployeeTypeID""       INTEGER NOT NULL,
            ""EmployeeSubtypeDesc""  VARCHAR(255) NOT NULL,
            ""CapturerID""           INTEGER NOT NULL DEFAULT 0,
            ""DateCaptured""         TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""           INTEGER,
            ""DateModified""         TIMESTAMP,
            ""ApplyBonus""           BOOLEAN NOT NULL DEFAULT FALSE,
            ""ExcludeUIF""           BOOLEAN NOT NULL DEFAULT FALSE,
            ""UIFReasonID""          INTEGER,
            ""ExcludeSDL""           BOOLEAN NOT NULL DEFAULT FALSE,
            ""StartDate""            TIMESTAMP NOT NULL DEFAULT '2000-01-01',
            ""EndDate""              TIMESTAMP NOT NULL DEFAULT '9999-12-31',
            ""Enabled""              BOOLEAN NOT NULL DEFAULT TRUE,
            CONSTRAINT ""FK_Payroll_EmployeeSubtypes_Const_EmployeeType_sys""
                FOREIGN KEY (""EmployeeTypeID"") REFERENCES ""Const_EmployeeType_sys"" (""EmployeeType_ID""),
            CONSTRAINT ""FK_Payroll_EmployeeSubtypes_Const_HR_UifDefinedNonContributorReason_sys""
                FOREIGN KEY (""UIFReasonID"") REFERENCES ""Const_HR_UifDefinedNonContributorReason_sys"" (""UifDefinedNonContributorReason_ID"")
        );

        -- ── Payroll_DefinitionGroup ───────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_DefinitionGroup"" (
            ""PayrollDefinitionGroup_ID""   SERIAL PRIMARY KEY,
            ""PayrollDefinitionGroupName""  TEXT NOT NULL,
            ""Enabled""                     BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""                TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                  INTEGER NOT NULL DEFAULT 0,
            ""DateModified""                TIMESTAMP,
            ""ModifierID""                  INTEGER
        );

        -- ── Payroll_ConditionOfService ────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_ConditionOfService"" (
            ""ConditionOfService_ID"" SERIAL PRIMARY KEY,
            ""ConditionShortDesc""    VARCHAR(10) NOT NULL,
            ""ConditionDesc""         VARCHAR(50) NOT NULL,
            ""StartDate""             TIMESTAMP NOT NULL,
            ""EndDate""               TIMESTAMP NOT NULL,
            ""Enabled""               BOOLEAN NOT NULL DEFAULT FALSE,
            ""CapturerID""            INTEGER NOT NULL DEFAULT 0,
            ""DateCaptured""          TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""            INTEGER,
            ""DateModified""          TIMESTAMP
        );

        -- ── Const_Farm ───────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Farm"" (
            ""Farm_ID""               SERIAL PRIMARY KEY,
            ""RegistrationDivision""  VARCHAR(50),
            ""FarmName""              VARCHAR(250),
            ""Enabled""               BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""          TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""            INTEGER NOT NULL DEFAULT 0,
            ""DateModified""          TIMESTAMP,
            ""ModifierID""            INTEGER,
            ""AllotmentCodeID""       INTEGER,
            CONSTRAINT ""FK_Const_Farm_Const_AllotmentCode"" FOREIGN KEY (""AllotmentCodeID"")
                REFERENCES ""Const_AllotmentCode"" (""AllotmentCode_ID"")
        );

        -- ── Const_AllotmentCode ──────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_AllotmentCode"" (
            ""AllotmentCode_ID""      SERIAL PRIMARY KEY,
            ""AllotmentCode""         VARCHAR(50),
            ""AllotmentDescription""  VARCHAR(200),
            ""Enabled""               BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""          TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""            INTEGER NOT NULL DEFAULT 0,
            ""DateModified""          TIMESTAMP,
            ""ModifierID""            INTEGER
        );

        -- ── Const_Title ──────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Title"" (
            ""Title_ID""            SERIAL PRIMARY KEY,
            ""Title""               VARCHAR(50) NOT NULL,
            ""Enabled""             BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""        TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""          INTEGER NOT NULL DEFAULT 0,
            ""DateModified""        TIMESTAMP,
            ""ModifierID""          INTEGER,
            ""TitleAbbreviation""   VARCHAR(50),
            ""UifDefinedTitleID""   INTEGER,
            CONSTRAINT ""FK_Const_Title_Const_HR_UifDefinedTitle_sys"" FOREIGN KEY (""UifDefinedTitleID"")
                REFERENCES ""Const_HR_UifDefinedTitle_sys"" (""UifDefinedTitle_ID"")
        );

        -- ── Const_HR_UifDefinedTitle_sys ─────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_HR_UifDefinedTitle_sys"" (
            ""UifDefinedTitle_ID"" SERIAL PRIMARY KEY,
            ""Title""              VARCHAR(200) NOT NULL,
            ""UifCode""            INTEGER,
            ""Enabled""            BOOLEAN,
            ""DateCaptured""       TIMESTAMP,
            ""CapturerID""         INTEGER,
            ""DateModified""       TIMESTAMP,
            ""ModifierID""         INTEGER
        );

        -- ── Const_TaxBonusCalculation_sys ────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_TaxBonusCalculation_sys"" (
            ""TaxBonusCalculation_ID"" SERIAL PRIMARY KEY,
            ""TaxBonusCalculation""    VARCHAR(50),
            ""Enabled""                BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""           TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""             INTEGER NOT NULL DEFAULT 0,
            ""DateModified""           TIMESTAMP,
            ""ModifierID""             INTEGER
        );

        -- ── Const_Street ─────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Street"" (
            ""Street_ID""      SERIAL PRIMARY KEY,
            ""StreetName""     VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER,
            ""SuburbID""       INTEGER,
            ""StreetSuffixID"" INTEGER,
            ""SubSuburbID""    INTEGER,
            CONSTRAINT ""FK_Const_Street_Const_Suburb"" FOREIGN KEY (""SuburbID"")
                REFERENCES ""Const_Suburb"" (""Suburb_ID""),
            CONSTRAINT ""FK_Const_Street_Const_SubSuburb"" FOREIGN KEY (""SubSuburbID"")
                REFERENCES ""Const_SubSuburb"" (""SubSuburb_ID"")
        );

        -- ── Const_Suburb ─────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Suburb"" (
            ""Suburb_ID""    SERIAL PRIMARY KEY,
            ""SuburbName""   VARCHAR(200) NOT NULL,
            ""Enabled""      BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured"" TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""   INTEGER NOT NULL DEFAULT 0,
            ""DateModified"" TIMESTAMP,
            ""ModifierID""   INTEGER,
            ""TownID""       INTEGER,
            ""SuburbCode""   VARCHAR(4),
            ""PostalCode""   VARCHAR(50),
            CONSTRAINT ""FK_Const_Suburb_Const_Town"" FOREIGN KEY (""TownID"")
                REFERENCES ""Const_Town"" (""Town_ID"")
        );

        -- ── Const_Town ───────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Town"" (
            ""Town_ID""                   SERIAL PRIMARY KEY,
            ""Town""                      VARCHAR(200) NOT NULL,
            ""Enabled""                   BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""              TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                INTEGER NOT NULL DEFAULT 0,
            ""DateModified""              TIMESTAMP,
            ""ModifierID""               INTEGER,
            ""FallswithinMunicipality""  BOOLEAN,
            ""TownCode""                 VARCHAR(6),
            ""ProvinceID""               INTEGER NOT NULL DEFAULT 1,
            ""Code""                     VARCHAR(50),
            CONSTRAINT ""FK_Const_Town_Const_Province"" FOREIGN KEY (""ProvinceID"")
                REFERENCES ""Const_Province"" (""Province_ID"")
        );

        -- ── Const_SubSuburb ──────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_SubSuburb"" (
            ""SubSuburb_ID""   SERIAL PRIMARY KEY,
            ""SuburbID""       INTEGER NOT NULL,
            ""SubSuburbName""  VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_KinRelationShip ────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_KinRelationShip"" (
            ""KinRelation_ID""  SERIAL PRIMARY KEY,
            ""KinRelationShip"" VARCHAR(50) NOT NULL,
            ""Enabled""         BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""    TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""      INTEGER NOT NULL DEFAULT 0,
            ""DateModified""    TIMESTAMP,
            ""ModifierID""      INTEGER,
            ""FamilyMember""    BOOLEAN
        );

        -- ── Const_Qualification_Sys ──────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Qualification_Sys"" (
            ""Qualification_ID""               SERIAL PRIMARY KEY,
            ""Qualification""                  VARCHAR(50) NOT NULL,
            ""DateCaptured""                   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""                   TIMESTAMP,
            ""ModifierID""                     INTEGER,
            ""IsEducation""                    BOOLEAN NOT NULL DEFAULT FALSE,
            ""IsProfessionalAccreditation""    BOOLEAN NOT NULL DEFAULT FALSE,
            ""QualificationTypeID""            INTEGER,
            ""QualificationShortCode""         VARCHAR(255),
            ""QualificationShortDescription""  VARCHAR(400),
            ""ProfessionalBodyCode""           VARCHAR(255),
            ""ProfessionalBodyName""           VARCHAR(255),
            ""FieldOfStudyID""                 INTEGER,
            CONSTRAINT ""FK_Const_Qualification_Sys_Payroll_FieldOfStudy"" FOREIGN KEY (""FieldOfStudyID"") REFERENCES ""Payroll_FieldOfStudy"" (""FieldOfStudy_ID""),
            CONSTRAINT ""FK_Const_Qualification_Sys_Payroll_QualificationTypes"" FOREIGN KEY (""QualificationTypeID"") REFERENCES ""Payroll_QualificationTypes"" (""QualificationTypeId"")
        );

        -- ── Payroll_QualificationTypes ───────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_QualificationTypes"" (
            ""QualificationTypeId""   SERIAL PRIMARY KEY,
            ""QualificationTypeName"" VARCHAR(50) NOT NULL,
            ""Enabled""               BOOLEAN NOT NULL DEFAULT TRUE
        );

        -- ── Payroll_FieldOfStudy ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Payroll_FieldOfStudy"" (
            ""FieldOfStudy_ID"" SERIAL PRIMARY KEY,
            ""Name""            VARCHAR(150) NOT NULL,
            ""Enabled""         BOOLEAN NOT NULL DEFAULT TRUE
        );

        -- ── Const_Province ───────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Province"" (
            ""Province_ID""   SERIAL PRIMARY KEY,
            ""ProvinceDesc""  VARCHAR(200) NOT NULL,
            ""CountryID""     INTEGER NOT NULL,
            ""Enabled""       BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""  TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""    INTEGER NOT NULL DEFAULT 0,
            ""DateModified""  TIMESTAMP,
            ""ModifierID""    INTEGER,
            ""ProvinceCode""  VARCHAR(50),
            CONSTRAINT ""FK_Const_Province_Const_Country"" FOREIGN KEY (""CountryID"") REFERENCES ""Const_Country"" (""Country_ID"")
        );

        -- ── Const_PostalAddressType_sys ──────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_PostalAddressType_sys"" (
            ""AddressType_ID"" SERIAL PRIMARY KEY,
            ""AddressType""    VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT FALSE,
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""ModifierID""     INTEGER,
            ""DateModified""   TIMESTAMP
        );

        -- ── Const_Payroll_WSP_DisabilityTypes_sys ────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Payroll_WSP_DisabilityTypes_sys"" (
            ""DisabilityType_ID""      SERIAL PRIMARY KEY,
            ""DisabilityDescription""  VARCHAR(200) NOT NULL,
            ""Enabled""                INTEGER NOT NULL DEFAULT 1,
            ""DateCaptured""           TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""             INTEGER NOT NULL DEFAULT 0,
            ""DateModified""           TIMESTAMP,
            ""ModifierID""             INTEGER
        );

        -- ── Const_Payroll_BonusPaymentDate_sys ───────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Payroll_BonusPaymentDate_sys"" (
            ""BonusPaymentDate_ID"" SERIAL PRIMARY KEY,
            ""Description""         VARCHAR(200)
        );

        -- ── Const_PaymentType ────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_PaymentType"" (
            ""PaymentType_ID""   SERIAL PRIMARY KEY,
            ""PaymentTypeDesc""  VARCHAR(200) NOT NULL,
            ""Enabled""          BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""     TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""       INTEGER NOT NULL DEFAULT 0,
            ""DateModified""     TIMESTAMP,
            ""ModifierID""       INTEGER
        );

        -- ── Const_NatureOfPerson_Sys ─────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_NatureOfPerson_Sys"" (
            ""NatureOfPerson_ID""   SERIAL PRIMARY KEY,
            ""TaxYear""             VARCHAR(9) NOT NULL DEFAULT '2019/2020',
            ""NatureOfPersonCode""  VARCHAR(10) NOT NULL,
            ""NatureOfPersonDesc""  VARCHAR(100) NOT NULL,
            ""Enabled""             BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""        TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""          INTEGER NOT NULL DEFAULT 0,
            ""DateModified""        TIMESTAMP,
            ""ModifierID""          INTEGER,
            ""NatureOfPersonType""  INTEGER NOT NULL DEFAULT 1,
            ""StartDate""           DATE NOT NULL DEFAULT CURRENT_DATE,
            ""EndDate""             DATE NOT NULL DEFAULT CURRENT_DATE
        );

        -- ── Const_Month_sys ──────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Month_sys"" (
            ""Month_ID""      SERIAL PRIMARY KEY,
            ""Month""         VARCHAR(50),
            ""Enabled""       BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""  TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""    INTEGER NOT NULL DEFAULT 0,
            ""DateModified""  TIMESTAMP,
            ""ModifierID""    INTEGER
        );

        -- ── Const_MethodOfTaxCalculation_sys ─────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_MethodOfTaxCalculation_sys"" (
            ""MethodOfTaxCalculation_ID"" SERIAL PRIMARY KEY,
            ""MethodOfTaxCalculation""    VARCHAR(50),
            ""Enabled""                   BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""              TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""                INTEGER NOT NULL DEFAULT 0,
            ""DateModified""              TIMESTAMP,
            ""ModifierID""                INTEGER
        );

        -- ── Const_MarriedStatus ──────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_MarriedStatus"" (
            ""MarriedStatus_ID""        SERIAL PRIMARY KEY,
            ""MarriedStatus""           VARCHAR(200) NOT NULL,
            ""Enabled""                 BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""            TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""              INTEGER NOT NULL DEFAULT 0,
            ""DateModified""            TIMESTAMP,
            ""ModifierID""              INTEGER,
            ""RequiredDocumentTypeIds"" VARCHAR(500),
            ""Code""                    VARCHAR(40)
        );

        -- ── Const_LeaveBased_sys ─────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_LeaveBased_sys"" (
            ""LeaveBased_ID""  SERIAL PRIMARY KEY,
            ""LeaveBased""     VARCHAR(50),
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_Language ───────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Language"" (
            ""Language_ID""    SERIAL PRIMARY KEY,
            ""Language""       VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_HR_UifDefinedNonContributorReason_sys ─────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_HR_UifDefinedNonContributorReason_sys"" (
            ""UifDefinedNonContributorReason_ID"" SERIAL PRIMARY KEY,
            ""Description""                       VARCHAR(200) NOT NULL,
            ""UifCode""                            INTEGER,
            ""Enabled""                            BOOLEAN,
            ""DateCaptured""                       TIMESTAMP,
            ""CapturerID""                         INTEGER,
            ""DateModified""                       TIMESTAMP,
            ""ModifierID""                         INTEGER
        );

        -- ── Const_Gender ─────────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_Gender"" (
            ""Gender_ID""      SERIAL PRIMARY KEY,
            ""GenderDesc""     VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Const_EthnicGroup ────────────────────────────────────────────────
        CREATE TABLE IF NOT EXISTS ""Const_EthnicGroup"" (
            ""Ethnic_ID""      SERIAL PRIMARY KEY,
            ""EthnicDesc""     VARCHAR(200) NOT NULL,
            ""Enabled""        BOOLEAN NOT NULL DEFAULT TRUE,
            ""DateCaptured""   TIMESTAMP NOT NULL DEFAULT NOW(),
            ""CapturerID""     INTEGER NOT NULL DEFAULT 0,
            ""DateModified""   TIMESTAMP,
            ""ModifierID""     INTEGER
        );

        -- ── Plan_BudgetSign_fxn ──────────────────────────────────────────────
        -- Returns 1 or -1 to indicate the sign for a budget amount.
        -- Logic: municipality-specific rules first; falls back to year-based rules.
        -- MonthID mapping mirrors SA financial year (Jul-Jun).
        CREATE OR REPLACE FUNCTION ""Plan_BudgetSign_fxn""(
            ""scoaItemCode""     VARCHAR(50),
            ""capitalOperational"" INT,
            ""creditDebit""      VARCHAR(1),
            ""scoaItemShortDesc"" VARCHAR(200),
            ""finYear""          VARCHAR(9)
        )
        RETURNS INT
        LANGUAGE plpgsql
        AS $func$
        DECLARE
            v_sign      INT := 1;
            v_finYearEnd INT;
            v_muniName  VARCHAR(1000);
        BEGIN
            -- Extract the ending calendar year from finYear (e.g. '2025/2026' → 2026)
            v_finYearEnd := CAST(RIGHT(""finYear"", 4) AS INT);

            SELECT ""KeyValue"" INTO v_muniName
            FROM ""AAAA_ConfigSettings""
            WHERE ""KeyName"" = 'MuniName'
            LIMIT 1;

            -- ── George municipality branch ─────────────────────────────────
            IF v_muniName ILIKE '%George%' THEN
                IF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" = 'Deposits' THEN
                    v_sign := CASE WHEN ""creditDebit"" = 'C' THEN -1 ELSE 1 END;
                ELSIF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" = 'Withdrawals' THEN
                    v_sign := CASE WHEN ""creditDebit"" = 'D' THEN 1 ELSE -1 END;
                ELSIF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" NOT IN ('Deposits', 'Withdrawals') THEN
                    v_sign := CASE WHEN ""creditDebit"" = 'C' THEN -1 ELSE 1 END;
                ELSE
                    v_sign := CASE
                        WHEN ((""scoaItemCode"" LIKE 'IL%' OR ""scoaItemCode"" LIKE 'IR%')
                              AND ""capitalOperational"" IN (0,1,2))
                             OR ""creditDebit"" = 'C'
                        THEN -1 ELSE 1
                    END;
                END IF;

            -- ── All other municipalities ───────────────────────────────────
            ELSE
                IF v_finYearEnd > 2026 THEN
                    -- Detailed IL/IR logic (same as George) for years beyond 2026
                    IF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" = 'Deposits' THEN
                        v_sign := CASE WHEN ""creditDebit"" = 'C' THEN -1 ELSE 1 END;
                    ELSIF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" = 'Withdrawals' THEN
                        v_sign := CASE WHEN ""creditDebit"" = 'D' THEN 1 ELSE -1 END;
                    ELSIF ""scoaItemCode"" LIKE 'IL%' AND ""scoaItemShortDesc"" NOT IN ('Deposits', 'Withdrawals') THEN
                        v_sign := CASE WHEN ""creditDebit"" = 'C' THEN -1 ELSE 1 END;
                    ELSE
                        v_sign := CASE
                            WHEN ((""scoaItemCode"" LIKE 'IL%' OR ""scoaItemCode"" LIKE 'IR%')
                                  AND ""capitalOperational"" IN (0,1,2))
                                 OR ""creditDebit"" = 'C'
                            THEN -1 ELSE 1
                        END;
                    END IF;
                ELSE
                    -- Simplified rule for 2026 and earlier
                    v_sign := CASE
                        WHEN ((""scoaItemCode"" LIKE 'IL%' OR ""scoaItemCode"" LIKE 'IR%')
                              AND ""capitalOperational"" IN (0,1,2))
                             OR ""creditDebit"" = 'C'
                        THEN -1 ELSE 1
                    END;
                END IF;
            END IF;

            RETURN v_sign;
        END;
        $func$;
    ");

    var seedSqlPath = Path.Combine(AppContext.BaseDirectory, "Data", "SeedSystemConstants.sql");
    if (!File.Exists(seedSqlPath))
        seedSqlPath = Path.Combine(Directory.GetCurrentDirectory(), "Data", "SeedSystemConstants.sql");
    if (File.Exists(seedSqlPath))
    {
        var conn = (Npgsql.NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open)
            await conn.OpenAsync();

        using var streamReader = new StreamReader(seedSqlPath);
        string? line;
        string? currentTable = null;
        var batch = new System.Text.StringBuilder();
        int batchCount = 0;
        const int BatchSize = 500;

        async Task FlushBatchAsync()
        {
            if (batch.Length == 0) return;
            using var cmd = conn.CreateCommand();
            cmd.CommandText = batch.ToString();
            cmd.CommandTimeout = 300;
            await cmd.ExecuteNonQueryAsync();
            batch.Clear();
            batchCount = 0;
        }

        async Task<bool> TableHasDataAsync(string tableName)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT EXISTS(SELECT 1 FROM \"{tableName}\" LIMIT 1)";
            var result = await cmd.ExecuteScalarAsync();
            return result is true;
        }

        bool skipCurrentTable = false;

        while ((line = await streamReader.ReadLineAsync()) != null)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("-- "))
            {
                await FlushBatchAsync();
                currentTable = trimmed.Substring(3).Trim();
                skipCurrentTable = currentTable != null && await TableHasDataAsync(currentTable);
                continue;
            }
            if (!trimmed.StartsWith("INSERT") || skipCurrentTable) continue;

            batch.AppendLine(trimmed);
            batchCount++;
            if (batchCount >= BatchSize)
                await FlushBatchAsync();
        }
        await FlushBatchAsync();
    }

    // ── Helper: load any additional SQL seed file with the same batch logic ──
    async Task LoadSeedFileAsync(string fileName)
    {
        var filePath = Path.Combine(AppContext.BaseDirectory, "Data", fileName);
        if (!File.Exists(filePath))
            filePath = Path.Combine(Directory.GetCurrentDirectory(), "Data", fileName);
        if (!File.Exists(filePath)) return;

        var conn2 = (Npgsql.NpgsqlConnection)db.Database.GetDbConnection();
        if (conn2.State != System.Data.ConnectionState.Open)
            await conn2.OpenAsync();

        var batch2 = new System.Text.StringBuilder();
        int batchCount2 = 0;
        const int BatchSize2 = 500;

        async Task Flush2()
        {
            if (batch2.Length == 0) return;
            using var c = conn2.CreateCommand();
            c.CommandText = batch2.ToString();
            c.CommandTimeout = 300;
            await c.ExecuteNonQueryAsync();
            batch2.Clear();
            batchCount2 = 0;
        }

        async Task<bool> HasData2(string table)
        {
            using var c = conn2.CreateCommand();
            c.CommandText = $"SELECT EXISTS(SELECT 1 FROM \"{table}\" LIMIT 1)";
            var r = await c.ExecuteScalarAsync();
            return r is true;
        }

        bool skip2 = false;
        using var sr2 = new StreamReader(filePath);
        string? line2;
        while ((line2 = await sr2.ReadLineAsync()) != null)
        {
            var t = line2.Trim();
            if (t.StartsWith("-- "))
            {
                await Flush2();
                var tbl = t.Substring(3).Trim();
                skip2 = !string.IsNullOrEmpty(tbl) && await HasData2(tbl);
                continue;
            }
            if (!t.StartsWith("INSERT") || skip2) continue;
            batch2.AppendLine(t);
            if (++batchCount2 >= BatchSize2) await Flush2();
        }
        await Flush2();
    }

    await LoadSeedFileAsync("SeedConstDepartment.sql");
    await LoadSeedFileAsync("SeedConstDivision.sql");
    await LoadSeedFileAsync("SeedConstProjectItem.sql");

    await SeedData.SeedAsync(db);
    Console.WriteLine("[budget] Startup DB init/seed complete.");
  }
  catch (Exception ex)
  {
    Console.WriteLine($"[budget] Startup DB init/seed failed (non-fatal, API continues): {ex.Message}");
  }
});

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();

var spaPath = Path.Combine(Directory.GetCurrentDirectory(), "..", "platinum-budget-ui", "dist", "browser");
if (Directory.Exists(spaPath))
{
    app.UseDefaultFiles(new DefaultFilesOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(spaPath)
    });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(spaPath),
        OnPrepareResponse = ctx =>
        {
            var path = ctx.File.Name;
            if (path == "index.html")
            {
                ctx.Context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
                ctx.Context.Response.Headers["Pragma"] = "no-cache";
                ctx.Context.Response.Headers["Expires"] = "0";
            }
        }
    });
}

// DB connection test endpoint — verifies the Postgres (Budget) connection.
app.MapGet("/api/health/db", async (BudgetDbContext db) =>
{
    try
    {
        var ok = await db.Database.CanConnectAsync();
        return Results.Ok(new { status = ok ? "ok" : "unreachable", db = "Budget", connected = ok });
    }
    catch (Exception ex)
    {
        return Results.Json(new { status = "error", db = "Budget", connected = false, message = ex.Message }, statusCode: 503);
    }
});

app.MapControllers();

if (Directory.Exists(spaPath))
{
    app.MapFallbackToFile("index.html", new StaticFileOptions
    {
        FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(spaPath),
        OnPrepareResponse = ctx =>
        {
            ctx.Context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            ctx.Context.Response.Headers["Pragma"] = "no-cache";
            ctx.Context.Response.Headers["Expires"] = "0";
        }
    });
}

// Azure App Service (Linux) runs this via the built-in .NET stack (Oryx), which ALWAYS
// forwards inbound HTTP to port 8080 and IGNORES WEBSITES_PORT (that setting only applies to
// custom-container apps). The app log confirmed the mismatch: Oryx used "-bindPort 8080" while
// the app bound :3001 → the health probe hit 8080, found nothing, and the site 503/504'd.
// Bind the platform PORT (Azure sets it to 8080); if PORT is somehow unset on App Service
// (detected via WEBSITE_SITE_NAME) still use 8080; fall back to :3001 for local dev, where the
// shell proxy (proxy.conf.json) expects the backend on :3001. WEBSITES_PORT is intentionally
// NOT used here.
var onAppService = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBSITE_SITE_NAME"));
var listenPort = Environment.GetEnvironmentVariable("PORT")
                 ?? (onAppService ? "8080" : "3001");
app.Run($"http://0.0.0.0:{listenPort}");
