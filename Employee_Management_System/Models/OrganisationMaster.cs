using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Employee_Management_System.Models
{
    [Table("OrganisationMaster", Schema = "dbo")]
    public class OrganisationMaster
    {
        // =====================================
        // ORGANISATION CODE - PRIMARY KEY
        // =====================================

        [Key]
        [Required]
        [DatabaseGenerated(DatabaseGeneratedOption.None)]
        [Column("Code")]
        [StringLength(50)]
        [Display(Name = "Organisation Code")]
        public string Code { get; set; } = string.Empty;

        // =====================================
        // ORGANISATION NAME
        // SQL COLUMN: Name
        // =====================================

        [Column("Name")]
        [StringLength(200)]
        [Display(Name = "Organisation Name")]
        public string? OrganisationName { get; set; }

        // =====================================
        // DATABASE NAME
        // =====================================

        [Column("DatabaseName")]
        [StringLength(128)]
        [Display(Name = "Database Name")]
        public string? DatabaseName { get; set; }

        // =====================================
        // APP LOGIN PREFIX
        // =====================================

        [Column("APP LOGIN PREFIX")]
        [StringLength(50)]
        [Display(Name = "App Login Prefix")]
        public string? AppLoginPrefix { get; set; }

        // =====================================
        // BANK LOGO
        // =====================================

        [Column("image", TypeName = "nvarchar(max)")]
        [Display(Name = "Bank Logo")]
        public string? Image { get; set; }

        // =====================================
        // ADDRESS
        // =====================================

        [Column("Address")]
        [StringLength(500)]
        [Display(Name = "Address")]
        public string? Address { get; set; }

        // =====================================
        // CONTACT PERSON
        // =====================================

        [Column("Contact Person")]
        [StringLength(200)]
        [Display(Name = "Contact Person")]
        public string? ContactPerson { get; set; }

        // =====================================
        // CONTACT NUMBER
        // =====================================

        [Column("Contact No")]
        [StringLength(20)]
        [Display(Name = "Contact Number")]
        public string? ContactNo { get; set; }

        // =====================================
        // EMAIL ID
        // =====================================

        [Column("Email ID")]
        [StringLength(150)]
        [EmailAddress]
        [Display(Name = "Email ID")]
        public string? EmailId { get; set; }

        // =====================================
        // ACTIVE FLAG
        // SQL COLUMN: Active (bit)
        // 0 = Active   (organisation can start)
        // 1 = Inactive (organisation cannot start)
        // =====================================

        [Column("Active")]
        [Display(Name = "Inactive Flag (0 = Active, 1 = Inactive)")]
        public bool IsInactive { get; set; }
    }
}