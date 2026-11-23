namespace Employee_Management_System.Models
{
    /// <summary>
    /// Used by the Admin "Add Organisation" and "Edit Organisation" pages.
    /// </summary>
    public class OrganisationFormViewModel
    {
        // Read-only information (Edit page)
        public string? Code { get; set; }
        public string? DatabaseName { get; set; }

        // Editable fields
        public string? Name { get; set; }
        public string? AppLoginPrefix { get; set; }
        public string? Address { get; set; }
        public string? ContactPerson { get; set; }
        public string? ContactNo { get; set; }
        public string? EmailId { get; set; }

        // Bank logo
        public string? ExistingLogo { get; set; }
        public bool RemoveLogo { get; set; }

        // Organisation status chosen by the admin.
        // true  = Active   -> stored in OrganisationMaster.Active as 0
        // false = Inactive -> stored in OrganisationMaster.Active as 1
        public bool IsActive { get; set; } = true;

        public bool IsEdit { get; set; }

        /// <summary>
        /// Converts the stored image value (raw Base64 or data URI)
        /// into a value that can be used in an img src attribute.
        /// </summary>
        public static string? ToImageSrc(string? image)
        {
            if (string.IsNullOrWhiteSpace(image))
                return null;

            string value = string.Concat(
                image.Where(c => !char.IsWhiteSpace(c)));

            return value.StartsWith(
                "data:image/", StringComparison.OrdinalIgnoreCase)
                ? value
                : "data:image/jpeg;base64," + value;
        }
    }
}