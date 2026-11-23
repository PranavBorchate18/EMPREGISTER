using Employee_Management_System.Models;
using Microsoft.EntityFrameworkCore;

namespace Employee_Management_System.Data
{
    public class OrganisationDbContext : DbContext
    {
        public OrganisationDbContext(
            DbContextOptions<OrganisationDbContext> options)
            : base(options)
        {
        }

        // Organisation Master
        public DbSet<OrganisationMaster> OrganisationMasters
            => Set<OrganisationMaster>();

        protected override void OnModelCreating(
            ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<OrganisationMaster>(entity =>
            {
                // =====================================
                // TABLE
                // =====================================

                entity.ToTable("OrganisationMaster", "dbo");

                // =====================================
                // PRIMARY KEY
                // =====================================

                entity.HasKey(x => x.Code);

                // =====================================
                // ORGANISATION CODE
                // =====================================

                entity.Property(x => x.Code)
                    .HasColumnName("Code")
                    .HasMaxLength(50)
                    .IsRequired()
                    .ValueGeneratedNever();

                // =====================================
                // ORGANISATION NAME
                // SQL COLUMN: Name
                // =====================================

                entity.Property(x => x.OrganisationName)
                    .HasColumnName("Name")
                    .HasMaxLength(200)
                    .IsRequired(false);

                // =====================================
                // DATABASE NAME
                // =====================================

                entity.Property(x => x.DatabaseName)
                    .HasColumnName("DatabaseName")
                    .HasMaxLength(128)
                    .IsRequired(false);

                // =====================================
                // APP LOGIN PREFIX
                // =====================================

                entity.Property(x => x.AppLoginPrefix)
                    .HasColumnName("APP LOGIN PREFIX")
                    .HasMaxLength(50)
                    .IsRequired(false);

                // =====================================
                // ORGANISATION IMAGE / BANK LOGO
                // =====================================

                entity.Property(x => x.Image)
                    .HasColumnName("image")
                    .HasColumnType("nvarchar(max)")
                    .IsRequired(false);

                // =====================================
                // ADDRESS
                // =====================================

                entity.Property(x => x.Address)
                    .HasColumnName("Address")
                    .HasMaxLength(500)
                    .IsRequired(false);

                // =====================================
                // CONTACT PERSON
                // =====================================

                entity.Property(x => x.ContactPerson)
                    .HasColumnName("Contact Person")
                    .HasMaxLength(200)
                    .IsRequired(false);

                // =====================================
                // CONTACT NUMBER
                // =====================================

                entity.Property(x => x.ContactNo)
                    .HasColumnName("Contact No")
                    .HasMaxLength(20)
                    .IsRequired(false);

                // =====================================
                // EMAIL ID
                // =====================================

                entity.Property(x => x.EmailId)
                    .HasColumnName("Email ID")
                    .HasMaxLength(150)
                    .IsRequired(false);

                // =====================================
                // ACTIVE FLAG
                // 0 = Active, 1 = Inactive
                // =====================================

                // The SQL column is INT: 0 = Active, 1 = Inactive.
                // true (inactive) is stored as 1, false (active) as 0.
                entity.Property(x => x.IsInactive)
                    .HasColumnName("Active")
                    .HasColumnType("int")
                    .HasConversion<int>()
                    .IsRequired();

                // =====================================
                // INDEXES
                // =====================================

                entity.HasIndex(x => x.OrganisationName)
                    .HasDatabaseName("IX_OrganisationMaster_Name");

                // DatabaseName unique index intentionally
                // omitted here to avoid migration failure
                // if legacy rows contain duplicate or NULL values.
            });
        }
    }
}