using Microsoft.EntityFrameworkCore;

namespace SahayataNidhi.Models.Test;

/// <summary>
/// DbContext for the test sandbox tables only (citizen_applications_test, actionhistory_test).
/// Deliberately independent of SwdjkContext and not registered in DI, so no existing code or
/// startup wiring is touched; the test controllers create it from the same connection string.
/// </summary>
public class TestDbContext(IConfiguration configuration) : DbContext
{
    public DbSet<CitizenApplicationsTest> CitizenApplicationsTest { get; set; } = null!;
    public DbSet<ActionhistoryTest> ActionhistoryTest { get; set; } = null!;
    public DbSet<UserdocumentsTest> UserdocumentsTest { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.UseNpgsql(configuration.GetConnectionString("DefaultConnection"));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CitizenApplicationsTest>(entity =>
        {
            entity.HasKey(e => e.Referencenumber).HasName("citizen_applications_test_pkey");
            entity.ToTable("citizen_applications_test");

            entity.Property(e => e.Referencenumber).HasMaxLength(50).HasColumnName("referencenumber");
            entity.Property(e => e.Referencenumberalphanumeric).HasMaxLength(50).HasColumnName("referencenumberalphanumeric");
            entity.Property(e => e.CitizenId).HasColumnName("citizen_id");
            entity.Property(e => e.Serviceid).HasColumnName("serviceid");
            entity.Property(e => e.Districtuidforbank).HasMaxLength(6).HasColumnName("districtuidforbank");
            entity.Property(e => e.Formdetails).HasColumnType("jsonb").HasColumnName("formdetails");
            entity.Property(e => e.Workflow).HasColumnType("jsonb").HasColumnName("workflow");
            entity.Property(e => e.Additionaldetails).HasColumnType("jsonb").HasColumnName("additionaldetails");
            entity.Property(e => e.Currentplayer).HasColumnName("currentplayer");
            entity.Property(e => e.Status).HasColumnName("status");
            entity.Property(e => e.Datatype).HasMaxLength(20).HasColumnName("datatype");
            entity.Property(e => e.CreatedAt).HasMaxLength(50).HasColumnName("created_at");
            entity.Property(e => e.ApplId).HasColumnName("appl_id");
            entity.Property(e => e.FormdetailsFlat).HasColumnType("jsonb").HasColumnName("formdetails_flat");
            entity.Property(e => e.LatestWfStatus).HasMaxLength(50).HasColumnName("latest_wf_status");
            entity.Property(e => e.LatestWfDesignation).HasMaxLength(100).HasColumnName("latest_wf_designation");
            entity.Property(e => e.LatestWfCompletedAt).HasMaxLength(50).HasColumnName("latest_wf_completed_at");
            entity.Property(e => e.Division).HasColumnName("division");
            entity.Property(e => e.WorkflowMap).HasColumnType("jsonb").HasColumnName("workflow_map");
        });

        modelBuilder.Entity<ActionhistoryTest>(entity =>
        {
            entity.HasKey(e => e.HistoryId).HasName("actionhistory_test_pkey");
            entity.ToTable("actionhistory_test");

            entity.Property(e => e.HistoryId).HasColumnName("history_id").ValueGeneratedOnAdd();
            entity.Property(e => e.Referencenumber).HasMaxLength(50).HasColumnName("referencenumber");
            entity.Property(e => e.Actiontaker).HasMaxLength(100).HasColumnName("actiontaker");
            entity.Property(e => e.Actiontaken).HasMaxLength(100).HasColumnName("actiontaken");
            entity.Property(e => e.Locationlevel).HasMaxLength(50).HasColumnName("locationlevel");
            entity.Property(e => e.Locationvalue).HasColumnName("locationvalue");
            entity.Property(e => e.Remarks).HasColumnName("remarks");
            entity.Property(e => e.Actiontakendate).HasMaxLength(50).HasColumnName("actiontakendate");
        });

        modelBuilder.Entity<UserdocumentsTest>(entity =>
        {
            entity.HasKey(e => e.Fileid).HasName("userdocuments_test_pkey");
            entity.ToTable("userdocuments_test");

            entity.Property(e => e.Fileid).HasColumnName("fileid").ValueGeneratedOnAdd();
            entity.Property(e => e.Filename).HasMaxLength(255).HasColumnName("filename");
            entity.Property(e => e.Filetype).HasMaxLength(100).HasColumnName("filetype");
            entity.Property(e => e.Filesize).HasColumnName("filesize");
            entity.Property(e => e.Filedata).HasColumnName("filedata");
            entity.Property(e => e.Documenttype).HasMaxLength(50).HasColumnName("documenttype");
            // Same type as userdocuments.updatedat; without this Npgsql maps DateTime to timestamptz
            // and rejects DateTime.Now (Kind=Local).
            entity.Property(e => e.Updatedat).HasColumnType("timestamp without time zone").HasColumnName("updatedat");
        });
    }
}
