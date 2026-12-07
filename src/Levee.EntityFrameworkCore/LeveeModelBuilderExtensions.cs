using Microsoft.EntityFrameworkCore;

namespace Levee.EntityFrameworkCore;

public static class LeveeModelBuilderExtensions
{
    /// <summary>Maps the audit table. Its DDL is <see cref="LeveeSchema.Sql"/>, not the model's, so migrations leave it alone.</summary>
    public static ModelBuilder AddLeveeAudit(this ModelBuilder modelBuilder, string schema = "public")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<LeveeAuditRecord>(e =>
        {
            e.ToTable(LeveeSchema.AuditTable, schema, t => t.ExcludeFromMigrations());
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).HasColumnName("id");
            e.Property(a => a.At).HasColumnName("at");
            e.Property(a => a.Scope).HasColumnName("scope");
            e.Property(a => a.Subject).HasColumnName("subject");
            e.Property(a => a.Operation).HasColumnName("operation");
            e.Property(a => a.Input).HasColumnName("input").HasColumnType("jsonb");
            e.Property(a => a.Result).HasColumnName("result").HasColumnType("jsonb");
            e.Property(a => a.SubjectKind).HasColumnName("subject_kind");
            e.Property(a => a.Entry).HasColumnName("entry");
            e.Property(a => a.Credential).HasColumnName("credential");
            e.Property(a => a.Client).HasColumnName("client");
            e.Property(a => a.TraceId).HasColumnName("trace_id");
            e.Property(a => a.AppVersion).HasColumnName("app_version");
            e.Property(a => a.Events).HasColumnName("events").HasColumnType("jsonb");
        });
        return modelBuilder;
    }
}
