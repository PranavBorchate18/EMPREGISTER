using System.Collections.Concurrent;
using Employee_Management_System.Data;
using Microsoft.EntityFrameworkCore;

namespace Employee_Management_System.Services
{
    public sealed record OrganisationStatus(bool IsInactive, string Name);

    /// <summary>
    /// Reads OrganisationMaster.Active (0 = Active, 1 = Inactive).
    /// Results are cached for a few seconds so that every request does not
    /// hit the database. Admin changes call Invalidate() so they apply at once.
    /// </summary>
    public sealed class OrganisationStatusService
    {
        private static readonly ConcurrentDictionary<string, (OrganisationStatus Status, DateTime Expires)>
            Cache = new(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<OrganisationStatusService> _logger;

        public OrganisationStatusService(
            IServiceScopeFactory scopeFactory,
            ILogger<OrganisationStatusService> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        public static void Invalidate(string? code)
        {
            if (!string.IsNullOrWhiteSpace(code))
                Cache.TryRemove(code, out _);
        }

        public async Task<OrganisationStatus> GetAsync(
            string code,
            CancellationToken ct = default)
        {
            if (Cache.TryGetValue(code, out var entry) &&
                entry.Expires > DateTime.UtcNow)
            {
                return entry.Status;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();

                var context = scope.ServiceProvider
                    .GetRequiredService<OrganisationDbContext>();

                var row = await context.OrganisationMasters
                    .AsNoTracking()
                    .Where(x => x.Code == code)
                    .Select(x => new { x.IsInactive, x.OrganisationName })
                    .FirstOrDefaultAsync(ct);

                var status = row == null
                    ? new OrganisationStatus(false, "")
                    : new OrganisationStatus(row.IsInactive, row.OrganisationName ?? "");

                Cache[code] = (status, DateTime.UtcNow + Ttl);

                return status;
            }
            catch (Exception ex)
            {
                // If the status cannot be read, do not lock every user out.
                _logger.LogWarning(ex,
                    "Unable to read Active flag for organisation {Code}.", code);

                return new OrganisationStatus(false, "");
            }
        }
    }
}