using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Platinum.Leave.Infrastructure.Persistence.Users;

namespace Platinum.Leave.Infrastructure.Persistence.Configurations;

/// <summary>Maps the existing dbo.User_UserDetail table (subset of columns, read-only use).</summary>
internal sealed class UserDetailConfiguration : IEntityTypeConfiguration<UserDetail>
{
    public void Configure(EntityTypeBuilder<UserDetail> builder)
    {
        builder.ToTable("User_UserDetail", "dbo");
        builder.HasKey(user => user.UserId);
        builder.Property(user => user.UserId).HasColumnName("User_ID").ValueGeneratedOnAdd();
        builder.Property(user => user.UserName).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(user => user.Password).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(user => user.FirstName).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(user => user.LastName).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(user => user.EmployeeId).HasColumnName("EmpID");
        builder.Property(user => user.Email).HasColumnName("eMail").HasMaxLength(100).IsUnicode(false);
    }
}
