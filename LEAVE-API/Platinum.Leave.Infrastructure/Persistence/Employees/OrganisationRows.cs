using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

// Read-only views of the EMS organisation tables. An employee's Department and Division are those of their CURRENT
// position (Payroll_Employee.PositionID → Payroll_Position), as V3 defines them and as agreed for the leave calendar.

/// <summary>dbo.Payroll_Position (subset).</summary>
internal sealed class PositionRow
{
    public int Id { get; set; }

    public int DepartmentId { get; set; }

    public int? DivisionId { get; set; }

    /// <summary>PositionDesc (varchar(200)).</summary>
    public string Description { get; set; } = string.Empty;

    public string? Code { get; set; }

    /// <summary>EmployeeID: the permanent incumbent (null or 0 = vacant). Authoritative over Payroll_Employee.PositionID.</summary>
    public int? EmployeeId { get; set; }

    /// <summary>Payroll_PositionStatus_sys: 1 Vacant, 2 Occupied, 3 Obsolete.</summary>
    public int? Status { get; set; }

    public bool Enabled { get; set; }
}

/// <summary>dbo.Const_Department (subset).</summary>
internal sealed class DepartmentRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Code { get; set; }

    public bool Enabled { get; set; }
}

/// <summary>dbo.Const_Division (subset).</summary>
internal sealed class DivisionRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Code { get; set; }

    public int DepartmentId { get; set; }

    public bool Enabled { get; set; }
}

internal sealed class PositionRowConfiguration : IEntityTypeConfiguration<PositionRow>
{
    public void Configure(EntityTypeBuilder<PositionRow> builder)
    {
        builder.ToTable("Payroll_Position", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Position_ID").ValueGeneratedNever();
        builder.Property(row => row.DepartmentId).HasColumnName("DepartmentID");
        builder.Property(row => row.DivisionId).HasColumnName("DivisionID");
        builder.Property(row => row.Description).HasColumnName("PositionDesc").HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(row => row.Code).HasColumnName("PositionCode").HasMaxLength(20);
        builder.Property(row => row.EmployeeId).HasColumnName("EmployeeID");
    }
}

internal sealed class DepartmentRowConfiguration : IEntityTypeConfiguration<DepartmentRow>
{
    public void Configure(EntityTypeBuilder<DepartmentRow> builder)
    {
        builder.ToTable("Const_Department", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Department_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("DepartmentDesc").HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(row => row.Code).HasColumnName("DepartmentCode").HasMaxLength(50).IsUnicode(false);
    }
}

internal sealed class DivisionRowConfiguration : IEntityTypeConfiguration<DivisionRow>
{
    public void Configure(EntityTypeBuilder<DivisionRow> builder)
    {
        builder.ToTable("Const_Division", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Division_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("DivisionDesc").HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(row => row.Code).HasColumnName("DivisionCode").HasMaxLength(50).IsUnicode(false);
        builder.Property(row => row.DepartmentId).HasColumnName("DepartmentID");
    }
}
