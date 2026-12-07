using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

// Read-only views of existing EMS tables (subset of columns). V2 never writes to them.

/// <summary>dbo.Payroll_Employee: the source of truth for current employee attributes.</summary>
internal sealed class EmployeeRow
{
    public int Id { get; set; }

    public string? EmpCode { get; set; }

    public string FirstName { get; set; } = string.Empty;

    public string? SecondName { get; set; }

    public string Surname { get; set; } = string.Empty;

    public DateTime? JoiningDate { get; set; }

    public DateTime? EndDate { get; set; }

    public int GenderId { get; set; }

    public int? EmployeeTypeId { get; set; }

    public int? EmployeeSubtypeId { get; set; }

    public int? ConditionOfServiceId { get; set; }

    // Payroll_Employee.ShiftID is not mapped: it has no FK and in practice mostly holds rotation IDs, not
    // Const_Shift IDs. The daily shifts come from the rotation week (Payroll_ShiftRotationDetail), as in the EMS
    // calendar build.

    public int? ShiftRotationId { get; set; }

    /// <summary>Payroll_ShiftRotationDetail.Rotation_ID: the employee's week within the rotation.</summary>
    public int? RotationId { get; set; }

    /// <summary>Payroll_Position.Position_ID: the current position (gives Department and Division).</summary>
    public int? PositionId { get; set; }

    /// <summary>Const_Cycle.Cycle_ID: the employee's payroll cycle.</summary>
    public int? CycleId { get; set; }

    /// <summary>1 Rate Per Hour, 2 Rate Per Day, 3 Captured Value; null for salaried employees (accrual design B9).</summary>
    public int? SalaryBasedOn { get; set; }

    /// <summary>MethodofCommunication: flags SMS 1, Print 2, Email 4 (see CommunicationMethods); null = none.</summary>
    public int? MethodOfCommunication { get; set; }

    public string? EmailAddress { get; set; }

    public string? CellNumber { get; set; }
}

/// <summary>dbo.Const_EmployeeType_sys.</summary>
internal sealed class EmployeeTypeRow
{
    public int Id { get; set; }

    public string? Description { get; set; }
}

/// <summary>dbo.Payroll_EmployeeSubtypes.</summary>
internal sealed class EmployeeSubtypeRow
{
    public int Id { get; set; }

    public string Description { get; set; } = string.Empty;
}

/// <summary>dbo.Const_Shift.</summary>
internal sealed class ShiftRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Hours worked excluding breaks; 0 for "Day Off".</summary>
    public decimal? TotalHoursWorked { get; set; }

    /// <summary>ShortDesc, e.g. "NWH".</summary>
    public string? ShortName { get; set; }

    public TimeOnly? StartTime { get; set; }

    public TimeOnly? EndTime { get; set; }
}

/// <summary>dbo.Payroll_ShiftRotation.</summary>
internal sealed class ShiftRotationRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

/// <summary>dbo.Payroll_ShiftRotationDetail (one week of a rotation).</summary>
internal sealed class ShiftRotationWeekRow
{
    public int Id { get; set; }

    public int ShiftRotationId { get; set; }

    public int WeekNo { get; set; }

    public bool Enabled { get; set; }

    public string Description { get; set; } = string.Empty;

    // Const_Shift.Shift_ID worked on each weekday.
    public int Monday { get; set; }

    public int Tuesday { get; set; }

    public int Wednesday { get; set; }

    public int Thursday { get; set; }

    public int Friday { get; set; }

    public int Saturday { get; set; }

    public int Sunday { get; set; }

    public int[] Week => [Monday, Tuesday, Wednesday, Thursday, Friday, Saturday, Sunday];
}

/// <summary>dbo.AAAA_ConfigSettings (key/value settings).</summary>
internal sealed class ConfigSettingRow
{
    public int Id { get; set; }

    public string? KeyName { get; set; }

    public string? KeyValue { get; set; }
}

internal sealed class EmployeeRowConfiguration : IEntityTypeConfiguration<EmployeeRow>
{
    public void Configure(EntityTypeBuilder<EmployeeRow> builder)
    {
        builder.ToTable("Payroll_Employee", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Employee_ID").ValueGeneratedNever();
        builder.Property(row => row.EmpCode).HasMaxLength(100);
        builder.Property(row => row.FirstName).HasMaxLength(100).IsRequired();
        builder.Property(row => row.SecondName).HasMaxLength(100);
        builder.Property(row => row.Surname).HasMaxLength(100).IsRequired();
        builder.Property(row => row.JoiningDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
        builder.Property(row => row.GenderId).HasColumnName("GenderID");
        builder.Property(row => row.EmployeeTypeId).HasColumnName("EmployeeTypeID");
        builder.Property(row => row.EmployeeSubtypeId).HasColumnName("EmployeeSubtypeID");
        builder.Property(row => row.ConditionOfServiceId).HasColumnName("ConditionOfServiceID");
        builder.Property(row => row.ShiftRotationId).HasColumnName("ShiftRotationID");
        builder.Property(row => row.RotationId).HasColumnName("RotationID");
        builder.Property(row => row.PositionId).HasColumnName("PositionID");
        builder.Property(row => row.CycleId).HasColumnName("CycleID");
        builder.Property(row => row.MethodOfCommunication).HasColumnName("MethodofCommunication");
        builder.Property(row => row.EmailAddress).HasMaxLength(100);
        builder.Property(row => row.CellNumber).HasMaxLength(100);
    }
}

internal sealed class EmployeeTypeRowConfiguration : IEntityTypeConfiguration<EmployeeTypeRow>
{
    public void Configure(EntityTypeBuilder<EmployeeTypeRow> builder)
    {
        builder.ToTable("Const_EmployeeType_sys", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("EmployeeType_ID").ValueGeneratedNever();
        builder.Property(row => row.Description).HasColumnName("EmployeeTypeDescription").HasMaxLength(255);
    }
}

internal sealed class EmployeeSubtypeRowConfiguration : IEntityTypeConfiguration<EmployeeSubtypeRow>
{
    public void Configure(EntityTypeBuilder<EmployeeSubtypeRow> builder)
    {
        builder.ToTable("Payroll_EmployeeSubtypes", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("EmployeeSubtype_ID").ValueGeneratedNever();
        builder.Property(row => row.Description).HasColumnName("EmployeeSubtypeDesc").HasMaxLength(255).IsRequired();
    }
}

internal sealed class ShiftRowConfiguration : IEntityTypeConfiguration<ShiftRow>
{
    public void Configure(EntityTypeBuilder<ShiftRow> builder)
    {
        builder.ToTable("Const_Shift", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Shift_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("ShifName").HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(row => row.TotalHoursWorked).HasPrecision(19, 2);
        builder.Property(row => row.ShortName).HasColumnName("ShortDesc").HasMaxLength(100);
        builder.Property(row => row.StartTime).HasColumnName("ShiftStartTime");
        builder.Property(row => row.EndTime).HasColumnName("ShiftEndTime");
    }
}

internal sealed class ShiftRotationRowConfiguration : IEntityTypeConfiguration<ShiftRotationRow>
{
    public void Configure(EntityTypeBuilder<ShiftRotationRow> builder)
    {
        builder.ToTable("Payroll_ShiftRotation", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("ShiftRotation_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("RotationName").HasMaxLength(100).IsRequired();
    }
}

internal sealed class ShiftRotationWeekRowConfiguration : IEntityTypeConfiguration<ShiftRotationWeekRow>
{
    public void Configure(EntityTypeBuilder<ShiftRotationWeekRow> builder)
    {
        builder.ToTable("Payroll_ShiftRotationDetail", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Rotation_ID").ValueGeneratedNever();
        builder.Property(row => row.ShiftRotationId).HasColumnName("ShiftRotationID");
        builder.Property(row => row.Description).HasMaxLength(100).IsRequired();
        builder.Ignore(row => row.Week);
    }
}

internal sealed class ConfigSettingRowConfiguration : IEntityTypeConfiguration<ConfigSettingRow>
{
    public void Configure(EntityTypeBuilder<ConfigSettingRow> builder)
    {
        builder.ToTable("AAAA_ConfigSettings", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("ConfigSett_ID").ValueGeneratedNever();
        builder.Property(row => row.KeyName).HasMaxLength(100).IsUnicode(false);
        builder.Property(row => row.KeyValue).HasMaxLength(500).IsUnicode(false);
    }
}
