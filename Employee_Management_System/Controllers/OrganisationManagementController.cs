
using Employee_Management_System.Data;
using Employee_Management_System.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Employee_Management_System.Controllers
{
    /// <summary>
    /// Create and manage organisations.
    /// Only authorised master organisation users can access this controller.
    /// </summary>
    public class OrganisationManagementController : Controller
    {
        private readonly OrganisationDbContext _organisations;
        private readonly OrganisationProvisioningService _provisioning;
        private readonly ILogger<OrganisationManagementController> _logger;

        public OrganisationManagementController(
            OrganisationDbContext organisations,
            OrganisationProvisioningService provisioning,
            ILogger<OrganisationManagementController> logger)
        {
            _organisations = organisations;
            _provisioning = provisioning;
            _logger = logger;
        }

        // Check Admin Authorisation
        private bool IsAuthorised()
        {
            string? organisationCode =
                HttpContext.Session.GetString("OrganisationCode");

            string authority =
                (HttpContext.Session.GetString("Authority") ?? "").Trim();

            if (string.IsNullOrWhiteSpace(organisationCode) ||
                !string.Equals(
                    organisationCode,
                    _provisioning.Options.MasterOrganisationCode,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return _provisioning.Options.AllowedAuthorities.Any(a =>
                string.Equals(
                    a?.Trim(),
                    authority,
                    StringComparison.OrdinalIgnoreCase));
        }

        // GET: OrganisationManagement
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            if (!IsAuthorised())
            {
                return View("AccessDenied");
            }

            await LoadListAsync();

            return View();
        }

        // POST: OrganisationManagement/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(
            string? code,
            string? organisationName)
        {
            if (!IsAuthorised())
            {
                _logger.LogWarning(
                    "Unauthorised organisation creation attempt by login {LoginId}.",
                    HttpContext.Session.GetString("LoginId"));

                return View("AccessDenied");
            }

            // Create Organisation Database
            var result = await _provisioning.CreateOrganisationAsync(
                code,
                organisationName,
                ct: HttpContext.RequestAborted);

            // Return result to View
            ViewBag.Result = result;

            ViewBag.EnteredCode =
                OrganisationDatabaseHelper.NormalizeCode(code);

            ViewBag.EnteredName = organisationName;

            await LoadListAsync();

            return View("Index");
        }

        // Load Organisation List
        private async Task LoadListAsync()
        {
            ViewBag.Organisations =
                await _organisations.OrganisationMasters
                    .AsNoTracking()
                    .OrderBy(x => x.Code)
                    .ToListAsync(HttpContext.RequestAborted);
        }
    }
}
