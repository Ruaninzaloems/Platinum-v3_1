using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Platinum.Leave.Infrastructure.Persistence.Lookups;

/// <summary>Read-only row of the existing dbo.Const_LeaveClassification_sys table (subset of columns).</summary>
internal sealed class LeaveClassificationRow
{
    public int Id { get; set; }

    public string Description { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    /// <summary>Calendar colour as stored, e.g. "#3CB371" (display only; maintained in EMS).</summary>
    public string? Color { get; set; }

    /// <summary>Calendar abbreviation, e.g. "A" (display only; maintained in EMS).</summary>
    public string? Abbreviation { get; set; }
}

/// <summary>Read-only row of the existing dbo.Const_Gender table (subset of columns).</summary>
internal sealed class GenderRow
{
    public int Id { get; set; }

    public string Description { get; set; } = string.Empty;

    public bool Enabled { get; set; }
}

/// <summary>Read-only row of the existing dbo.Payroll_ConditionOfService table (subset of columns).</summary>
internal sealed class ConditionOfServiceRow
{
    public int Id { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public DateTime StartDate { get; set; }

    public DateTime EndDate { get; set; }

    public bool Enabled { get; set; }
}

internal sealed class ConditionOfServiceRowConfiguration : IEntityTypeConfiguration<ConditionOfServiceRow>
{
    public void Configure(EntityTypeBuilder<ConditionOfServiceRow> builder)
    {
        builder.ToTable("Payroll_ConditionOfService", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("ConditionOfService_ID").ValueGeneratedOnAdd();
        builder.Property(row => row.Code).HasColumnName("ConditionShortDesc").HasMaxLength(20).IsRequired();
        builder.Property(row => row.Description).HasColumnName("ConditionDesc").HasMaxLength(100).IsRequired();
        builder.Property(row => row.StartDate).HasColumnType("datetime");
        builder.Property(row => row.EndDate).HasColumnType("datetime");
    }
}

/// <summary>Read-only row of the existing dbo.Payroll_SalaryHead table (subset of columns).</summary>
internal sealed class SalaryHeadRow
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Irp5CodeId { get; set; }

    public bool? Enabled { get; set; }
}

/// <summary>Read-only row of the existing dbo.Payroll_IRP5Code table (subset): TransactionTypeID 1 is an earning.</summary>
internal sealed class Irp5CodeRow
{
    public int Id { get; set; }

    public int? TransactionTypeId { get; set; }

    public bool Enabled { get; set; }
}

internal sealed class SalaryHeadRowConfiguration : IEntityTypeConfiguration<SalaryHeadRow>
{
    public void Configure(EntityTypeBuilder<SalaryHeadRow> builder)
    {
        builder.ToTable("Payroll_SalaryHead", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("SalaryHead_ID").ValueGeneratedNever();
        builder.Property(row => row.Name).HasColumnName("SalaryHeadName").HasMaxLength(50).IsRequired();
        builder.Property(row => row.Irp5CodeId).HasColumnName("IRP5CodeId");
    }
}

internal sealed class Irp5CodeRowConfiguration : IEntityTypeConfiguration<Irp5CodeRow>
{
    public void Configure(EntityTypeBuilder<Irp5CodeRow> builder)
    {
        builder.ToTable("Payroll_IRP5Code", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("IRP5Code_ID").ValueGeneratedNever();
        builder.Property(row => row.TransactionTypeId).HasColumnName("TransactionTypeID");
    }
}

internal sealed class LeaveClassificationRowConfiguration : IEntityTypeConfiguration<LeaveClassificationRow>
{
    public void Configure(EntityTypeBuilder<LeaveClassificationRow> builder)
    {
        builder.ToTable("Const_LeaveClassification_sys", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("LeaveClassification_ID").ValueGeneratedOnAdd();
        builder.Property(row => row.Description).HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(row => row.Color).HasMaxLength(40);
        builder.Property(row => row.Abbreviation).HasMaxLength(40);
    }
}

internal sealed class GenderRowConfiguration : IEntityTypeConfiguration<GenderRow>
{
    public void Configure(EntityTypeBuilder<GenderRow> builder)
    {
        builder.ToTable("Const_Gender", "dbo");
        builder.HasKey(row => row.Id);
        builder.Property(row => row.Id).HasColumnName("Gender_ID").ValueGeneratedOnAdd();
        builder.Property(row => row.Description).HasColumnName("GenderDesc").HasMaxLength(200).IsUnicode(false).IsRequired();
    }
}
