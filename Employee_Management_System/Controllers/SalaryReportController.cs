using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ClosedXML.Excel;
using System.Data;
using System.Data.Common;
using System.IO;

namespace Employee_Management_System.Controllers
{
    public class SalaryReportController : Controller
    {
        private readonly ApplicationDbContext _context;

        public SalaryReportController(ApplicationDbContext context)
        {
            _context = context;
        }

        // READ-ONLY PAGE
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            int currentYear = DateTime.Now.Year;
            int currentMonth = DateTime.Now.Month;

            var branches = await LoadBranches(
                currentYear, currentMonth,
                currentYear, currentMonth,
                0);

            return View(new SalaryReportViewModel
            {
                SelectedEmployeeType = 0,
                FromYear = currentYear,
                FromMonth = currentMonth,
                ToYear = currentYear,
                ToMonth = currentMonth,
                Branches = branches,
                AllowanceOptions = await LoadComponentOptions(true),
                DeductionOptions = await LoadComponentOptions(false),

                // All Branches Total
                AllBranchesTotalEmployees = branches.Sum(x => x.EmployeeCount),
                AllBranchesTotalBasic = Math.Round(branches.Sum(x => x.TotalBasic), 2),
                AllBranchesTotalAllowance = Math.Round(branches.Sum(x => x.TotalAllowance), 2),
                AllBranchesTotalDeduction = Math.Round(branches.Sum(x => x.TotalDeduction), 2),
                AllBranchesTotalNetSalary = Math.Round(branches.Sum(x => x.TotalNetSalary), 2)
            });
        }

        // IMPORTANT:
        // Branch master comes from dbo.brncmast.
        // EmployeeCount is ONLY from dbo.paytrn for the selected From/To period.
        // Branch attribution comes ONLY from dbo.paytrn.brnc.
        private async Task<List<SalaryReportBranchViewModel>> LoadBranches(int fromYear, int fromMonth, int toYear, int toMonth, int employeeType = 0)
        {
            var result = new List<SalaryReportBranchViewModel>();
            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;

            try
            {
                if (close) await connection.OpenAsync();

                using var command = connection.CreateCommand();
                command.CommandText = @"
SELECT TRY_CONVERT(INT,b.code) BranchCode,
       ISNULL(b.name,'') BranchName,
       COUNT(DISTINCT CASE
           WHEN t.code IS NOT NULL THEN TRY_CONVERT(INT,t.code)
       END) EmployeeCount,
       ISNULL(SUM(CASE WHEN t.code IS NOT NULL THEN ISNULL(TRY_CONVERT(FLOAT,t.basic),0) ELSE 0 END),0) TotalBasic,
       ISNULL(SUM(CASE WHEN t.code IS NOT NULL THEN ISNULL(TRY_CONVERT(FLOAT,t.tot_allw),0) ELSE 0 END),0) TotalAllowance,
       ISNULL(SUM(CASE WHEN t.code IS NOT NULL THEN ISNULL(TRY_CONVERT(FLOAT,t.tot_dedu),0) ELSE 0 END),0) TotalDeduction,
       ISNULL(SUM(CASE WHEN t.code IS NOT NULL THEN
           ISNULL(TRY_CONVERT(FLOAT,t.basic),0) +
           ISNULL(TRY_CONVERT(FLOAT,t.tot_allw),0) -
           ISNULL(TRY_CONVERT(FLOAT,t.tot_dedu),0) ELSE 0 END),0) TotalNetSalary
FROM dbo.brncmast b
LEFT JOIN dbo.paytrn t
  ON TRY_CONVERT(INT,t.brnc)=TRY_CONVERT(INT,b.code)
 AND ((TRY_CONVERT(INT,t.[year]) * 12 + TRY_CONVERT(INT,t.[month]))
      BETWEEN (@FromYear * 12 + @FromMonth) AND (@ToYear * 12 + @ToMonth))
 AND (
       @EmployeeType = 0
       OR (@EmployeeType = 1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
       OR (@EmployeeType = 6 AND TRY_CONVERT(INT,t.[type]) = 6)
       OR (@EmployeeType = 7 AND TRY_CONVERT(INT,t.[type]) = 7)
     )
GROUP BY b.code,b.name
ORDER BY TRY_CONVERT(INT,b.code);";

                AddParameter(command, "@FromYear", fromYear);
                AddParameter(command, "@FromMonth", fromMonth);
                AddParameter(command, "@ToYear", toYear);
                AddParameter(command, "@ToMonth", toMonth);
                AddParameter(command, "@EmployeeType", employeeType);

                using var reader = await command.ExecuteReaderAsync();

                while (await reader.ReadAsync())
                {
                    if (reader["BranchCode"] == DBNull.Value) continue;

                    result.Add(new SalaryReportBranchViewModel
                    {
                        BranchCode = Convert.ToInt32(reader["BranchCode"]),
                        BranchName = Convert.ToString(reader["BranchName"])?.Trim() ?? "",
                        EmployeeCount = Convert.ToInt32(reader["EmployeeCount"]),
                        TotalBasic = Number(reader["TotalBasic"]),
                        TotalAllowance = Number(reader["TotalAllowance"]),
                        TotalDeduction = Number(reader["TotalDeduction"]),
                        TotalNetSalary = Number(reader["TotalNetSalary"])
                    });
                }
            }
            finally
            {
                if (close && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }

            return result;
        }

        // READ ONLY: Refresh branch totals for selected From/To period.
        [HttpGet]
        public async Task<IActionResult> GetBranchSummaries(
            int fromYear, int fromMonth, int toYear, int toMonth, int employeeType = 0)
        {
            if (!IsLoggedIn())
                return Json(new { success = false, sessionExpired = true, message = "Login session expired." });

            if (fromYear < 1900 || toYear < 1900 || fromMonth < 1 || fromMonth > 12 ||
                toMonth < 1 || toMonth > 12)
                return Json(new { success = false, message = "Please select a valid From/To period." });

            var from = new DateTime(fromYear, fromMonth, 1);
            var to = new DateTime(toYear, toMonth, 1);
            if (from > to)
                return Json(new { success = false, message = "From Month cannot be after To Month." });

            try
            {
                var branches = await LoadBranches(fromYear, fromMonth, toYear, toMonth, employeeType);

                var allBranchesTotal = new
                {
                    totalEmployees = branches.Sum(x => x.EmployeeCount),
                    totalBasic = Math.Round(branches.Sum(x => x.TotalBasic), 2),
                    totalAllowance = Math.Round(branches.Sum(x => x.TotalAllowance), 2),
                    totalDeduction = Math.Round(branches.Sum(x => x.TotalDeduction), 2),
                    totalNetSalary = Math.Round(branches.Sum(x => x.TotalNetSalary), 2)
                };

                return Json(new
                {
                    success = true,
                    data = branches,
                    allBranchesTotal
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Unable to load branch summary. " + ex.Message });
            }
        }

        // READ ONLY:
        // Same calculation/fetch logic as Pay Calculation.
        // No INSERT / UPDATE / DELETE / SAVE.
        [HttpGet]
        public async Task<IActionResult> GetSalaryReport(int year, int month, int branchCode, int employeeType = 0)
        {
            if (!IsLoggedIn())
                return Json(new { success = false, sessionExpired = true, message = "Login session expired." });

            if (year < 1900 || month < 1 || month > 12 || branchCode <= 0)
                return Json(new { success = false, message = "Please select valid Year, Month and Branch." });

            DateTime monthStart = new DateTime(year, month, 1);
            DateTime monthEnd = monthStart.AddMonths(1).AddDays(-1);

            var employees = new List<SalaryReportEmployeeRowViewModel>();
            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;

            try
            {
                if (close) await connection.OpenAsync();

                // Same as Pay Calculation: headings come from master tables.
                var allowanceNames = await LoadAllAllowanceNames(connection);

                // All deductions are shown, including Professional Tax.
                var deductionNames = await LoadAllDeductionNames(connection);

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT DISTINCT p.code EmployeeCode,
       ISNULL(p.name,'') EmployeeName,
       TRY_CONVERT(INT,p.grad_Code) GradeCode,
       ISNULL(g.name,'') GradeName
FROM dbo.paytrn t
INNER JOIN dbo.PayMast p
  ON TRY_CONVERT(INT,p.code)=TRY_CONVERT(INT,t.code)
LEFT JOIN dbo.gradmast g
  ON TRY_CONVERT(INT,g.code)=TRY_CONVERT(INT,p.grad_Code)
WHERE TRY_CONVERT(INT,t.brnc)=@BranchCode
  AND TRY_CONVERT(INT,t.[year])=@Year
  AND TRY_CONVERT(INT,t.[month])=@Month
  AND (
      @EmployeeType = 0
      OR (@EmployeeType = 1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
      OR (@EmployeeType = 6 AND TRY_CONVERT(INT,t.[type]) = 6)
      OR (@EmployeeType = 7 AND TRY_CONVERT(INT,t.[type]) = 7)
  )
ORDER BY p.code;";

                    AddParameter(command, "@BranchCode", branchCode);
                    AddParameter(command, "@Year", year);
                    AddParameter(command, "@Month", month);
                    AddParameter(command, "@EmployeeType", employeeType);

                    using var reader = await command.ExecuteReaderAsync();

                    while (await reader.ReadAsync())
                    {
                        var employee = new SalaryReportEmployeeRowViewModel
                        {
                            EmployeeCode = Convert.ToInt32(reader["EmployeeCode"]),
                            EmployeeName = Convert.ToString(reader["EmployeeName"])?.Trim() ?? "",
                            GradeCode = NullableInt(reader["GradeCode"]),
                            GradeName = Convert.ToString(reader["GradeName"])?.Trim() ?? ""
                        };

                        foreach (var name in allowanceNames)
                            employee.Allowances[name] = 0;

                        foreach (var name in deductionNames)
                            employee.Deductions[name] = 0;

                        employees.Add(employee);
                    }
                }

                foreach (var employee in employees)
                {
                    var payTypeRows = await LoadPayTypeSummaries(
                        connection, employee.EmployeeCode, year, month,
                        allowanceNames, deductionNames);

                    ApplyPayTypeSummariesToEmployee(employee, payTypeRows);
                }

                return Json(new
                {
                    success = true,
                    count = employees.Count,
                    allowanceNames,
                    deductionNames,
                    data = employees
                });
            }
            catch (Exception ex)
            {
                return Json(new
                {
                    success = false,
                    message = "Unable to load Salary Report. " + ex.Message
                });
            }
            finally
            {
                if (close && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }

        // READ ONLY: Multi-month report.
        // IMPORTANT: Allowance/Deduction history is fetched ONLY from dbo.paytrnft
        // for the exact Employee + Year + Month. Missing component = 0.00.
        [HttpGet]
        public async Task<IActionResult> GetSalaryReportRange(
            int fromYear, int fromMonth, int toYear, int toMonth, int branchCode, int employeeType = 0)
        {
            if (!IsLoggedIn())
                return Json(new { success = false, sessionExpired = true, message = "Login session expired." });

            if (fromYear < 1900 || toYear < 1900 || fromMonth < 1 || fromMonth > 12 ||
                toMonth < 1 || toMonth > 12 || branchCode <= 0)
                return Json(new { success = false, message = "Please select a valid From/To period and Branch." });

            var from = new DateTime(fromYear, fromMonth, 1);
            var to = new DateTime(toYear, toMonth, 1);

            if (from > to)
                return Json(new { success = false, message = "From Month cannot be after To Month." });

            int monthCount = ((to.Year - from.Year) * 12) + to.Month - from.Month + 1;
            if (monthCount > 60)
                return Json(new { success = false, message = "Please select a range of 60 months or less." });

            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;

            try
            {
                if (close) await connection.OpenAsync();

                // Headings are common for all employees/months.
                var allowanceNames = await LoadAllAllowanceNames(connection);
                var deductionNames = await LoadAllDeductionNames(connection);
                var employees = new List<SalaryReportEmployeeRowViewModel>();

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT DISTINCT p.code EmployeeCode,
       ISNULL(p.name,'') EmployeeName,
       TRY_CONVERT(INT,p.grad_Code) GradeCode,
       ISNULL(g.name,'') GradeName
FROM dbo.paytrn t
INNER JOIN dbo.PayMast p
  ON TRY_CONVERT(INT,p.code)=TRY_CONVERT(INT,t.code)
LEFT JOIN dbo.gradmast g
  ON TRY_CONVERT(INT,g.code)=TRY_CONVERT(INT,p.grad_Code)
WHERE TRY_CONVERT(INT,t.brnc)=@BranchCode
  AND ((TRY_CONVERT(INT,t.[year]) * 12 + TRY_CONVERT(INT,t.[month]))
       BETWEEN (@FromYear * 12 + @FromMonth) AND (@ToYear * 12 + @ToMonth))
  AND (
      @EmployeeType = 0
      OR (@EmployeeType = 1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
      OR (@EmployeeType = 6 AND TRY_CONVERT(INT,t.[type]) = 6)
      OR (@EmployeeType = 7 AND TRY_CONVERT(INT,t.[type]) = 7)
  )
ORDER BY p.code;";

                    AddParameter(command, "@BranchCode", branchCode);
                    AddParameter(command, "@FromYear", fromYear);
                    AddParameter(command, "@FromMonth", fromMonth);
                    AddParameter(command, "@ToYear", toYear);
                    AddParameter(command, "@ToMonth", toMonth);
                    AddParameter(command, "@EmployeeType", employeeType);

                    using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var employee = new SalaryReportEmployeeRowViewModel
                        {
                            EmployeeCode = Convert.ToInt32(reader["EmployeeCode"]),
                            EmployeeName = Convert.ToString(reader["EmployeeName"])?.Trim() ?? "",
                            GradeCode = NullableInt(reader["GradeCode"]),
                            GradeName = Convert.ToString(reader["GradeName"])?.Trim() ?? ""
                        };

                        foreach (var name in allowanceNames)
                            employee.Allowances[name] = 0;

                        foreach (var name in deductionNames)
                            employee.Deductions[name] = 0;

                        employees.Add(employee);
                    }
                }

                foreach (var employee in employees)
                {
                    for (var cursor = from; cursor <= to; cursor = cursor.AddMonths(1))
                    {
                        // Every selected month starts with ZERO.
                        // No previous/current month value is carried forward.
                        var history = new SalaryReportMonthHistoryViewModel
                        {
                            Year = cursor.Year,
                            Month = cursor.Month,
                            MonthName = cursor.ToString("MMMM")
                        };

                        foreach (var name in allowanceNames)
                            history.Allowances[name] = 0;

                        foreach (var name in deductionNames)
                            history.Deductions[name] = 0;

                        if (!await HasSavedPayrollForBranch(connection, employee.EmployeeCode, cursor.Year, cursor.Month, branchCode, employeeType))
                        {
                            employee.History.Add(history);
                            continue;
                        }

                        // Read each saved Pay Type separately for this exact month.
                        var monthPayTypes = await LoadPayTypeSummaries(
                            connection, employee.EmployeeCode, cursor.Year, cursor.Month,
                            allowanceNames, deductionNames);

                        AccumulatePayTypeSummaries(employee, monthPayTypes);
                        ApplyPayTypeSummariesToHistory(history, monthPayTypes);

                        employee.WithoutPayLeaveDays += history.WithoutPayLeaveDays;
                        employee.History.Add(history);

                        // Main row = total summary of ONLY the selected period.
                        employee.BasicSalary += history.BasicSalary;
                        employee.OriginalBasicSalary += history.OriginalBasicSalary;
                        employee.TotalAllowance += history.TotalAllowance;
                        employee.GrossSalary += history.GrossSalary;
                        employee.TotalDeduction += history.TotalDeduction;
                        employee.NetSalary += history.NetSalary;

                        foreach (var name in allowanceNames)
                            employee.Allowances[name] += DictionaryAmount(history.Allowances, name);

                        foreach (var name in deductionNames)
                            employee.Deductions[name] += DictionaryAmount(history.Deductions, name);
                    }

                    employee.BasicSalary = Math.Round(employee.BasicSalary, 2);
                    employee.TotalAllowance = Math.Round(employee.TotalAllowance, 2);
                    employee.GrossSalary = Math.Round(employee.GrossSalary, 2);
                    employee.TotalDeduction = Math.Round(employee.TotalDeduction, 2);
                    employee.NetSalary = Math.Round(employee.NetSalary, 2);

                    foreach (var name in allowanceNames)
                        employee.Allowances[name] = Math.Round(employee.Allowances[name], 2);

                    foreach (var name in deductionNames)
                        employee.Deductions[name] = Math.Round(employee.Deductions[name], 2);

                    RoundPayTypeSummaries(employee.PayTypes);
                    employee.WithoutPayLeaveAmount = Math.Round(
                        employee.PayTypes.Sum(x => x.WithoutPayLeaveAmount), 2);
                }

                return Json(new
                {
                    success = true,
                    count = employees.Count,
                    allowanceNames,
                    deductionNames,
                    data = employees
                });
            }
            catch (Exception ex)
            {
                return Json(new
                {
                    success = false,
                    message = "Unable to load Salary Report. " + ex.Message
                });
            }
            finally
            {
                if (close && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }


        // ============================================================
        // READ ONLY: Printable branch salary report
        // Uses SAVED payroll data from dbo.paytrn / dbo.paytrnft.
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> Print(
            int fromYear, int fromMonth,
            int toYear, int toMonth,
            int branchCode,
            int employeeType = 0,
            List<string>? hiddenAllowanceNames = null,
            List<string>? hiddenDeductionNames = null,
            string reportView = "single")
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            if (fromYear < 1900 || toYear < 1900 ||
                fromMonth < 1 || fromMonth > 12 ||
                toMonth < 1 || toMonth > 12 ||
                branchCode < 0)
            {
                return BadRequest("Please select a valid From/To period and Branch.");
            }

            var from = new DateTime(fromYear, fromMonth, 1);
            var to = new DateTime(toYear, toMonth, 1);

            if (from > to)
                return BadRequest("From Month cannot be after To Month.");

            int monthCount = ((to.Year - from.Year) * 12) + to.Month - from.Month + 1;
            if (monthCount > 60)
                return BadRequest("Please select a range of 60 months or less.");

            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;

            try
            {
                if (close) await connection.OpenAsync();

                string branchName = "";
                using (var branchCommand = connection.CreateCommand())
                {
                    branchCommand.CommandText = @"
SELECT TOP 1 ISNULL(name,'')
FROM dbo.brncmast
WHERE TRY_CONVERT(INT,code)=@BranchCode;";
                    AddParameter(branchCommand, "@BranchCode", branchCode);

                    var branchValue = await branchCommand.ExecuteScalarAsync();
                    branchName = branchValue == null || branchValue == DBNull.Value
                        ? ""
                        : Convert.ToString(branchValue)?.Trim() ?? "";
                }

                // branchCode = 0 means ALL branches (used by the bottom Print / Excel buttons).
                if (branchCode == 0) branchName = "ALL BRANCHES";

                var allowanceNames = await LoadAllAllowanceNames(connection);
                var deductionNames = await LoadAllDeductionNames(connection);
                var employees = new List<SalaryReportEmployeeRowViewModel>();

                // Only employees having SAVED payroll in dbo.paytrn
                // for the selected period are included in the print report.
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT DISTINCT
       p.code EmployeeCode,
       ISNULL(p.name,'') EmployeeName,
       TRY_CONVERT(INT,p.grad_Code) GradeCode,
       ISNULL(g.name,'') GradeName
FROM dbo.paytrn t
INNER JOIN dbo.PayMast p
  ON TRY_CONVERT(INT,p.code)=TRY_CONVERT(INT,t.code)
LEFT JOIN dbo.gradmast g
  ON TRY_CONVERT(INT,g.code)=TRY_CONVERT(INT,p.grad_Code)
WHERE (@BranchCode = 0 OR TRY_CONVERT(INT,t.brnc)=@BranchCode)
  AND ((TRY_CONVERT(INT,t.[year]) * 12 + TRY_CONVERT(INT,t.[month]))
       BETWEEN (@FromYear * 12 + @FromMonth) AND (@ToYear * 12 + @ToMonth))
  AND (
      @EmployeeType = 0
      OR (@EmployeeType = 1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
      OR (@EmployeeType = 6 AND TRY_CONVERT(INT,t.[type]) = 6)
      OR (@EmployeeType = 7 AND TRY_CONVERT(INT,t.[type]) = 7)
  )
ORDER BY p.code;";

                    AddParameter(command, "@FromYear", fromYear);
                    AddParameter(command, "@FromMonth", fromMonth);
                    AddParameter(command, "@ToYear", toYear);
                    AddParameter(command, "@ToMonth", toMonth);
                    AddParameter(command, "@BranchCode", branchCode);
                    AddParameter(command, "@EmployeeType", employeeType);

                    using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var employee = new SalaryReportEmployeeRowViewModel
                        {
                            EmployeeCode = Convert.ToInt32(reader["EmployeeCode"]),
                            EmployeeName = Convert.ToString(reader["EmployeeName"])?.Trim() ?? "",
                            GradeCode = NullableInt(reader["GradeCode"]),
                            GradeName = Convert.ToString(reader["GradeName"])?.Trim() ?? ""
                        };

                        foreach (var name in allowanceNames)
                            employee.Allowances[name] = 0;

                        foreach (var name in deductionNames)
                            employee.Deductions[name] = 0;

                        employees.Add(employee);
                    }
                }

                foreach (var employee in employees)
                {
                    for (var cursor = from; cursor <= to; cursor = cursor.AddMonths(1))
                    {
                        var history = new SalaryReportMonthHistoryViewModel
                        {
                            Year = cursor.Year,
                            Month = cursor.Month,
                            MonthName = cursor.ToString("MMMM")
                        };

                        foreach (var name in allowanceNames)
                            history.Allowances[name] = 0;

                        foreach (var name in deductionNames)
                            history.Deductions[name] = 0;

                        if (!await HasSavedPayrollForBranch(connection, employee.EmployeeCode, cursor.Year, cursor.Month, branchCode, employeeType))
                        {
                            employee.History.Add(history);
                            continue;
                        }

                        // Read each saved Pay Type separately for this exact month.
                        var monthPayTypes = await LoadPayTypeSummaries(
                            connection, employee.EmployeeCode, cursor.Year, cursor.Month,
                            allowanceNames, deductionNames);

                        AccumulatePayTypeSummaries(employee, monthPayTypes);
                        ApplyPayTypeSummariesToHistory(history, monthPayTypes);

                        employee.WithoutPayLeaveDays += history.WithoutPayLeaveDays;
                        employee.History.Add(history);

                        employee.BasicSalary += history.BasicSalary;
                        employee.OriginalBasicSalary += history.OriginalBasicSalary;
                        employee.TotalAllowance += history.TotalAllowance;
                        employee.GrossSalary += history.GrossSalary;
                        employee.TotalDeduction += history.TotalDeduction;
                        employee.NetSalary += history.NetSalary;

                        foreach (var name in allowanceNames)
                            employee.Allowances[name] += DictionaryAmount(history.Allowances, name);

                        foreach (var name in deductionNames)
                            employee.Deductions[name] += DictionaryAmount(history.Deductions, name);
                    }

                    employee.BasicSalary = Math.Round(employee.BasicSalary, 2);
                    employee.TotalAllowance = Math.Round(employee.TotalAllowance, 2);
                    employee.GrossSalary = Math.Round(employee.GrossSalary, 2);
                    employee.TotalDeduction = Math.Round(employee.TotalDeduction, 2);
                    employee.NetSalary = Math.Round(employee.NetSalary, 2);

                    foreach (var name in allowanceNames)
                        employee.Allowances[name] = Math.Round(employee.Allowances[name], 2);

                    foreach (var name in deductionNames)
                        employee.Deductions[name] = Math.Round(employee.Deductions[name], 2);

                    RoundPayTypeSummaries(employee.PayTypes);
                    employee.WithoutPayLeaveAmount = Math.Round(
                        employee.PayTypes.Sum(x => x.WithoutPayLeaveAmount), 2);
                }

                ViewBag.BranchCode = branchCode;
                ViewBag.BranchName = branchName;
                ViewBag.FromYear = fromYear;
                ViewBag.FromMonth = fromMonth;
                ViewBag.ToYear = toYear;
                ViewBag.ToMonth = toMonth;
                ViewBag.FromMonthName = from.ToString("MMMM");
                ViewBag.ToMonthName = to.ToString("MMMM");
                // Hide only the columns that were hidden in the currently printed branch.
                var hiddenAllowanceSet = new HashSet<string>(
                    hiddenAllowanceNames ?? new List<string>(),
                    StringComparer.OrdinalIgnoreCase);

                var hiddenDeductionSet = new HashSet<string>(
                    hiddenDeductionNames ?? new List<string>(),
                    StringComparer.OrdinalIgnoreCase);

                var printableAllowanceNames = allowanceNames
                    .Where(name => !hiddenAllowanceSet.Contains(name))
                    .ToList();

                var printableDeductionNames = deductionNames
                    .Where(name => !hiddenDeductionSet.Contains(name))
                    .ToList();

                // All-branches report: keep the sheet readable by dropping components that are 0 for everyone.
                if (branchCode == 0)
                {
                    printableAllowanceNames = printableAllowanceNames
                        .Where(n => employees.Any(e => DictionaryAmount(e.Allowances, n) != 0)).ToList();
                    printableDeductionNames = printableDeductionNames
                        .Where(n => employees.Any(e => DictionaryAmount(e.Deductions, n) != 0)).ToList();
                }

                ViewBag.AllowanceNames = printableAllowanceNames;
                ViewBag.DeductionNames = printableDeductionNames;
                ViewBag.PrintDate = DateTime.Now;

                // "single" = one row per employee, "double" = Earnings row + Deduction row.
                ViewBag.ReportView =
                    string.Equals(reportView, "double", StringComparison.OrdinalIgnoreCase)
                        ? "double"
                        : "single";

                return View("Print", employees);
            }
            finally
            {
                if (close && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }


        // ============================================================
        // READ ONLY: Export Salary Report to Excel
        // Uses the same saved payroll data and filters as Print.
        // No INSERT / UPDATE / DELETE.
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> ExportExcel(
            int fromYear,
            int fromMonth,
            int toYear,
            int toMonth,
            int branchCode,
            int employeeType = 0,
            List<string>? hiddenAllowanceNames = null,
            List<string>? hiddenDeductionNames = null)
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            // Reuse Print() to get exactly the same report data.
            var result = await Print(
                fromYear,
                fromMonth,
                toYear,
                toMonth,
                branchCode,
                employeeType,
                hiddenAllowanceNames,
                hiddenDeductionNames);

            if (result is not ViewResult viewResult)
                return result;

            var employees =
                viewResult.Model as List<SalaryReportEmployeeRowViewModel>
                ?? new List<SalaryReportEmployeeRowViewModel>();

            var allowanceNames =
                viewResult.ViewData["AllowanceNames"] as List<string>
                ?? new List<string>();

            var deductionNames =
                viewResult.ViewData["DeductionNames"] as List<string>
                ?? new List<string>();

            string branchName =
                Convert.ToString(viewResult.ViewData["BranchName"]) ?? "";

            string fromMonthName =
                Convert.ToString(viewResult.ViewData["FromMonthName"]) ?? "";

            string toMonthName =
                Convert.ToString(viewResult.ViewData["ToMonthName"]) ?? "";

            using var workbook = new XLWorkbook();

            var worksheet = workbook.Worksheets.Add("Salary Report");

            int totalColumns = 10 + allowanceNames.Count + deductionNames.Count;
            int currentRow = 1;

            // REPORT TITLE
            worksheet.Cell(currentRow, 1).Value = "SALARY REPORT";
            worksheet.Range(currentRow, 1, currentRow, totalColumns).Merge();

            var titleRange =
                worksheet.Range(currentRow, 1, currentRow, totalColumns);

            titleRange.Style.Font.Bold = true;
            titleRange.Style.Font.FontSize = 16;
            titleRange.Style.Alignment.Horizontal =
                XLAlignmentHorizontalValues.Center;

            currentRow += 2;

            worksheet.Cell(currentRow, 1).Value = "Branch";
            worksheet.Cell(currentRow, 2).Value =
                branchCode == 0 ? "ALL BRANCHES" : $"{branchCode} - {branchName}";
            currentRow++;

            worksheet.Cell(currentRow, 1).Value = "Period";
            worksheet.Cell(currentRow, 2).Value =
                $"{fromMonthName} {fromYear} To {toMonthName} {toYear}";
            currentRow++;

            worksheet.Cell(currentRow, 1).Value = "Employee Type";
            worksheet.Cell(currentRow, 2).Value = employeeType switch
            {
                0 => "All",
                1 => "Type 1 to 5",
                6 => "Type 6",
                7 => "Type 7",
                _ => employeeType.ToString()
            };

            currentRow += 2;

            // COLUMN HEADINGS
            int headerRow = currentRow;
            int column = 1;

            worksheet.Cell(headerRow, column++).Value = "Sr. No.";
            worksheet.Cell(headerRow, column++).Value = "Emp Code";
            worksheet.Cell(headerRow, column++).Value = "Employee Name";
            worksheet.Cell(headerRow, column++).Value = "Grade Code";
            worksheet.Cell(headerRow, column++).Value = "Grade Name";
            worksheet.Cell(headerRow, column++).Value = "Basic";

            foreach (var name in allowanceNames)
                worksheet.Cell(headerRow, column++).Value = name;

            worksheet.Cell(headerRow, column++).Value = "Total Allowance";
            worksheet.Cell(headerRow, column++).Value = "Gross Salary";

            foreach (var name in deductionNames)
                worksheet.Cell(headerRow, column++).Value = name;

            worksheet.Cell(headerRow, column++).Value = "Total Deduction";
            worksheet.Cell(headerRow, column++).Value = "Net Salary";

            var headerRange =
                worksheet.Range(headerRow, 1, headerRow, totalColumns);

            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;
            headerRange.Style.Alignment.Horizontal =
                XLAlignmentHorizontalValues.Center;
            headerRange.Style.Alignment.Vertical =
                XLAlignmentVerticalValues.Center;
            headerRange.Style.Alignment.WrapText = true;
            headerRange.Style.Border.BottomBorder =
                XLBorderStyleValues.Thin;

            currentRow++;

            // EMPLOYEE DATA
            int serialNumber = 1;
            int firstDataRow = currentRow;

            foreach (var employee in employees)
            {
                column = 1;

                worksheet.Cell(currentRow, column++).Value = serialNumber++;
                worksheet.Cell(currentRow, column++).Value = employee.EmployeeCode;
                worksheet.Cell(currentRow, column++).Value = employee.EmployeeName;

                if (employee.GradeCode.HasValue)
                    worksheet.Cell(currentRow, column).Value =
                        employee.GradeCode.Value;

                column++;

                worksheet.Cell(currentRow, column++).Value = employee.GradeName;
                worksheet.Cell(currentRow, column++).Value = employee.BasicSalary;

                foreach (var name in allowanceNames)
                {
                    worksheet.Cell(currentRow, column++).Value =
                        DictionaryAmount(employee.Allowances, name);
                }

                worksheet.Cell(currentRow, column++).Value =
                    employee.TotalAllowance;

                worksheet.Cell(currentRow, column++).Value =
                    employee.GrossSalary;

                foreach (var name in deductionNames)
                {
                    worksheet.Cell(currentRow, column++).Value =
                        DictionaryAmount(employee.Deductions, name);
                }

                worksheet.Cell(currentRow, column++).Value =
                    employee.TotalDeduction;

                worksheet.Cell(currentRow, column++).Value =
                    employee.NetSalary;

                currentRow++;
            }

            // BRANCH TOTAL
            int totalRow = currentRow;
            column = 1;

            worksheet.Cell(totalRow, column++).Value = "";
            worksheet.Cell(totalRow, column++).Value = "";
            worksheet.Cell(totalRow, column++).Value = branchCode == 0 ? "GRAND TOTAL" : "BRANCH TOTAL";
            worksheet.Cell(totalRow, column++).Value = "";
            worksheet.Cell(totalRow, column++).Value = "";

            for (int sumColumn = 6; sumColumn <= totalColumns; sumColumn++)
            {
                if (employees.Count > 0)
                {
                    string firstCell =
                        worksheet.Cell(firstDataRow, sumColumn).Address.ToString();

                    string lastCell =
                        worksheet.Cell(totalRow - 1, sumColumn).Address.ToString();

                    worksheet.Cell(totalRow, sumColumn).FormulaA1 =
                        $"SUM({firstCell}:{lastCell})";
                }
                else
                {
                    worksheet.Cell(totalRow, sumColumn).Value = 0;
                }
            }

            var totalRange =
                worksheet.Range(totalRow, 1, totalRow, totalColumns);

            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = XLColor.LightGray;
            totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;

            // AMOUNT FORMATTING
            worksheet.Range(
                headerRow + 1, 6,
                totalRow, totalColumns)
                .Style.NumberFormat.Format = "#,##0.00";

            // PROFESSIONAL FORMATTING
            worksheet.Columns().AdjustToContents();

            worksheet.Column(3).Width = 25;
            worksheet.SheetView.FreezeRows(headerRow);

            worksheet.RangeUsed().Style.Alignment.Vertical =
                XLAlignmentVerticalValues.Center;

            // DOWNLOAD EXCEL
            using var stream = new MemoryStream();

            workbook.SaveAs(stream);
            stream.Position = 0;

            string fileName =
                $"SalaryReport_{(branchCode == 0 ? "ALL" : branchCode.ToString())}_{fromYear}{fromMonth:00}_{toYear}{toMonth:00}.xlsx";

            return File(
                stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }


        // ============================================================
        // Approved WITHOUT PAY LEAVE for one exact Employee + Month.
        // Source: dbo.leavtrn
        // Leave type: sact_code = 10 (WITHOUT PAY LEAVE)
        // Approved: Status = 'A'
        //
        // The calculation counts only the overlap between the sanctioned
        // leave date range and the requested month. Num_of_days is used as
        // a safety cap when it is available.
        // ============================================================
        // Restrict each history month to the selected SAVED payroll branch.
        private async Task<bool> HasSavedPayrollForBranch(
            DbConnection connection, int employeeCode, int year, int month,
            int branchCode, int employeeType)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"SELECT TOP (1) 1 FROM dbo.paytrn t
WHERE TRY_CONVERT(INT,t.code)=@EmployeeCode
  AND TRY_CONVERT(INT,t.[year])=@Year
  AND TRY_CONVERT(INT,t.[month])=@Month
  AND (@BranchCode=0 OR TRY_CONVERT(INT,t.brnc)=@BranchCode)
  AND (@EmployeeType=0
       OR (@EmployeeType=1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
       OR (@EmployeeType=6 AND TRY_CONVERT(INT,t.[type])=6)
       OR (@EmployeeType=7 AND TRY_CONVERT(INT,t.[type])=7));";
            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);
            AddParameter(command, "@BranchCode", branchCode);
            AddParameter(command, "@EmployeeType", employeeType);
            return await command.ExecuteScalarAsync() != null;
        }

        private async Task<double> LoadWithoutPayLeaveDays(
            DbConnection connection,
            int employeeCode,
            int year,
            int month)
        {
            DateTime monthStart = new DateTime(year, month, 1);
            DateTime monthEnd = monthStart.AddMonths(1).AddDays(-1);

            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT
    ISNULL(SUM(
        CASE
            WHEN x.OverlapDays <= 0 THEN 0
            WHEN x.NumDays IS NOT NULL AND x.NumDays > 0 AND x.OverlapDays > x.NumDays
                THEN x.NumDays
            ELSE x.OverlapDays
        END
    ), 0) AS WplDays
FROM
(
    SELECT
        ISNULL(TRY_CONVERT(FLOAT, Num_of_days), 0) AS NumDays,
        DATEDIFF(
            DAY,
            CASE
                WHEN TRY_CONVERT(DATE, sact_from_date) < @MonthStart
                    THEN @MonthStart
                ELSE TRY_CONVERT(DATE, sact_from_date)
            END,
            CASE
                WHEN TRY_CONVERT(DATE, sact_to_date) > @MonthEnd
                    THEN @MonthEnd
                ELSE TRY_CONVERT(DATE, sact_to_date)
            END
        ) + 1 AS OverlapDays
    FROM dbo.leavtrn
    WHERE TRY_CONVERT(INT, empl) = @EmployeeCode
      AND TRY_CONVERT(INT, sact_code) = 10
      AND UPPER(LTRIM(RTRIM(ISNULL(Status, '')))) = 'A'
      AND TRY_CONVERT(DATE, sact_from_date) <= @MonthEnd
      AND TRY_CONVERT(DATE, sact_to_date) >= @MonthStart
) x;";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@MonthStart", monthStart.Date);
            AddParameter(command, "@MonthEnd", monthEnd.Date);

            var value = await command.ExecuteScalarAsync();
            double days = value == null || value == DBNull.Value
                ? 0
                : Convert.ToDouble(value);

            // Never allow WPL to exceed the number of calendar days
            // in the selected month.
            return Math.Round(
                Math.Min(Math.Max(days, 0), DateTime.DaysInMonth(year, month)),
                2);
        }

        private static double DictionaryAmount(
            Dictionary<string, double> values,
            string key)
        {
            return values.TryGetValue(key, out var value) ? value : 0;
        }

        // Original monthly Basic used as the WPL calculation base.
        // Prefer paytrn.orgn_basic because paytrn.basic can already contain a WPL-reduced value.
        // PayMast.basic is used as fallback for old payroll rows where orgn_basic is empty.
        // Exact Original Basic saved in dbo.paytrn.orgn_basic.
        // Used only for Salary Report display below WPL.
        private async Task<double> LoadPayTrnOriginalBasic(
            DbConnection connection, int employeeCode, int year, int month)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT ISNULL(SUM(ISNULL(TRY_CONVERT(FLOAT,orgn_basic),0)),0)
FROM dbo.paytrn
WHERE TRY_CONVERT(INT,code)=@EmployeeCode
  AND TRY_CONVERT(INT,[year])=@Year
  AND TRY_CONVERT(INT,[month])=@Month;";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);

            var value = await command.ExecuteScalarAsync();
            return value == null || value == DBNull.Value ? 0 : Convert.ToDouble(value);
        }

        private async Task<double> LoadOriginalBasicForMonth(
            DbConnection connection, int employeeCode, int year, int month)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT TOP 1
       COALESCE(
           NULLIF(TRY_CONVERT(FLOAT,t.orgn_basic),0),
           NULLIF(TRY_CONVERT(FLOAT,p.basic),0),
           TRY_CONVERT(FLOAT,t.basic),
           0
       )
FROM dbo.paytrn t
LEFT JOIN dbo.PayMast p
  ON TRY_CONVERT(INT,p.code)=TRY_CONVERT(INT,t.code)
WHERE TRY_CONVERT(INT,t.code)=@EmployeeCode
  AND TRY_CONVERT(INT,t.[year])=@Year
  AND TRY_CONVERT(INT,t.[month])=@Month;";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);

            var value = await command.ExecuteScalarAsync();
            return value == null || value == DBNull.Value ? 0 : Convert.ToDouble(value);
        }

        // Update only an already-saved payroll row. Salary Report remains visually unchanged
        // and does not insert a new payroll record.
        private async Task UpdateSavedPayTrnSummary(
            DbConnection connection,
            int employeeCode, int year, int month,
            double basic, double totalAllowance, double totalDeduction,
            Dictionary<string, double> allowances,
            int daysInMonth, double withoutPayLeaveDays)
        {
            double da = DictionaryAmountIgnoreCase(allowances, "DA", "DEARNESS ALLOWANCE");
            double hra = DictionaryAmountIgnoreCase(allowances, "HRA", "HOUSE RENT ALLOWANCE");
            double payableDays = Math.Max(0, daysInMonth - withoutPayLeaveDays);

            using var command = connection.CreateCommand();
            command.CommandText = @"
UPDATE dbo.paytrn
SET basic = @Basic,
    da = @DA,
    hra = @HRA,
    tot_allw = @TotalAllowance,
    tot_dedu = @TotalDeduction,
    days = @Days
WHERE TRY_CONVERT(INT,code)=@EmployeeCode
  AND TRY_CONVERT(INT,[year])=@Year
  AND TRY_CONVERT(INT,[month])=@Month;";

            AddParameter(command, "@Basic", Math.Round(basic, 2));
            AddParameter(command, "@DA", Math.Round(da, 2));
            AddParameter(command, "@HRA", Math.Round(hra, 2));
            AddParameter(command, "@TotalAllowance", Math.Round(totalAllowance, 2));
            AddParameter(command, "@TotalDeduction", Math.Round(totalDeduction, 2));
            AddParameter(command, "@Days", Math.Round(payableDays, 2));
            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);

            await command.ExecuteNonQueryAsync();
        }

        // Update existing monthly detail rows only; no new component rows are inserted here.
        private async Task UpdateSavedPayTrnFtValues(
            DbConnection connection, int employeeCode, int year, int month,
            Dictionary<string, double> allowances, Dictionary<string, double> deductions)
        {
            foreach (var item in allowances)
            {
                using var command = connection.CreateCommand();
                command.CommandText = @"
UPDATE ft
SET ft.amt = @Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.allwmast am
  ON TRY_CONVERT(INT,am.code)=TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl)=@EmployeeCode
  AND TRY_CONVERT(INT,ft.[year])=@Year
  AND TRY_CONVERT(INT,ft.[month])=@Month
  AND TRY_CONVERT(INT,ft.flag)=1
  AND UPPER(LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(am.short_name)),''),am.name)))) = UPPER(@ComponentName);";
                AddParameter(command, "@Amount", Math.Round(item.Value, 2));
                AddParameter(command, "@EmployeeCode", employeeCode);
                AddParameter(command, "@Year", year);
                AddParameter(command, "@Month", month);
                AddParameter(command, "@ComponentName", item.Key.Trim());
                await command.ExecuteNonQueryAsync();
            }

            foreach (var item in deductions)
            {
                using var command = connection.CreateCommand();
                command.CommandText = @"
UPDATE ft
SET ft.amt = @Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.dedumast dm
  ON TRY_CONVERT(INT,dm.code)=TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl)=@EmployeeCode
  AND TRY_CONVERT(INT,ft.[year])=@Year
  AND TRY_CONVERT(INT,ft.[month])=@Month
  AND TRY_CONVERT(INT,ft.flag)=2
  AND UPPER(LTRIM(RTRIM(ISNULL(dm.name,'')))) = UPPER(@ComponentName);";
                AddParameter(command, "@Amount", Math.Round(item.Value, 2));
                AddParameter(command, "@EmployeeCode", employeeCode);
                AddParameter(command, "@Year", year);
                AddParameter(command, "@Month", month);
                AddParameter(command, "@ComponentName", item.Key.Trim());
                await command.ExecuteNonQueryAsync();
            }
        }

        private static double DictionaryAmountIgnoreCase(
            Dictionary<string, double> values, params string[] names)
        {
            foreach (var name in names)
            {
                var item = values.FirstOrDefault(x =>
                    x.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(item.Key))
                    return item.Value;
            }
            return 0;
        }

        // Saved Basic for exact month/year.
        // If dbo.paytrn has no row for that month, 0.00 is returned.
        private async Task<double> LoadSavedBasic(
            DbConnection connection,
            int employeeCode,
            int year,
            int month)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT ISNULL(SUM(ISNULL(TRY_CONVERT(FLOAT,basic),0)),0)
FROM dbo.paytrn
WHERE TRY_CONVERT(INT,code)=@EmployeeCode
  AND TRY_CONVERT(INT,[year])=@Year
  AND TRY_CONVERT(INT,[month])=@Month;";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);

            var value = await command.ExecuteScalarAsync();
            return value == null || value == DBNull.Value ? 0 : Convert.ToDouble(value);
        }

        // Exact saved allowances from dbo.paytrnft, flag = 1.
        private async Task LoadSavedPayTrnFtAllowances(
            DbConnection connection,
            SalaryReportMonthHistoryViewModel history,
            int employeeCode,
            int year,
            int month,
            int payType)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT
    LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(am.short_name)),''),am.name))) ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt
INNER JOIN dbo.allwmast am
    ON TRY_CONVERT(INT,am.code)=TRY_CONVERT(INT,pt.allw_dedu_code)
WHERE TRY_CONVERT(INT,pt.empl)=@EmployeeCode
  AND TRY_CONVERT(INT,pt.[year])=@Year
  AND TRY_CONVERT(INT,pt.[month])=@Month
  AND ISNULL(NULLIF(TRY_CONVERT(INT,pt.Pay_type),0),1)=@PayType
  AND TRY_CONVERT(INT,pt.flag)=1
GROUP BY LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(am.short_name)),''),am.name)));";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);
            AddParameter(command, "@PayType", payType);

            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["ComponentName"])?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                history.Allowances[name] = Number(reader["Amount"]);
            }
        }

        // Exact saved deductions from dbo.paytrnft, flag = 2.
        private async Task LoadSavedPayTrnFtDeductions(
            DbConnection connection,
            SalaryReportMonthHistoryViewModel history,
            int employeeCode,
            int year,
            int month,
            int payType)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT
    LTRIM(RTRIM(ISNULL(dm.name,''))) ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt
INNER JOIN dbo.dedumast dm
    ON TRY_CONVERT(INT,dm.code)=TRY_CONVERT(INT,pt.allw_dedu_code)
WHERE TRY_CONVERT(INT,pt.empl)=@EmployeeCode
  AND TRY_CONVERT(INT,pt.[year])=@Year
  AND TRY_CONVERT(INT,pt.[month])=@Month
  AND ISNULL(NULLIF(TRY_CONVERT(INT,pt.Pay_type),0),1)=@PayType
  AND TRY_CONVERT(INT,pt.flag)=2
GROUP BY LTRIM(RTRIM(ISNULL(dm.name,'')));";

            AddParameter(command, "@EmployeeCode", employeeCode);
            AddParameter(command, "@Year", year);
            AddParameter(command, "@Month", month);
            AddParameter(command, "@PayType", payType);

            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["ComponentName"])?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                history.Deductions[name] = Number(reader["Amount"]);
            }
        }

        // ============================================================
        // PAY TYPE WISE SAVED PAYROLL SUMMARY
        // 1 = Monthly Salary, 2 = Bonus, 3 = Additional Pay, 4 = Arrears
        // Data is read only from dbo.paytrn and dbo.paytrnft.
        // ============================================================
        private static string GetPayTypeName(int payType) => payType switch
        {
            1 => "Monthly Salary",
            2 => "Bonus",
            3 => "Additional Pay",
            4 => "Arrears",
            _ => "Other"
        };

        private async Task<List<SalaryReportPayTypeViewModel>> LoadPayTypeSummaries(
            DbConnection connection,
            int employeeCode,
            int year,
            int month,
            List<string> allowanceNames,
            List<string> deductionNames)
        {
            var result = new List<SalaryReportPayTypeViewModel>();

            for (int payType = 1; payType <= 4; payType++)
            {
                var history = new SalaryReportMonthHistoryViewModel
                {
                    Year = year,
                    Month = month,
                    MonthName = new DateTime(year, month, 1).ToString("MMMM")
                };

                bool hasData = false;

                foreach (var name in allowanceNames)
                    history.Allowances[name] = 0;

                foreach (var name in deductionNames)
                    history.Deductions[name] = 0;

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT
    ISNULL(SUM(ISNULL(TRY_CONVERT(FLOAT,t.basic),0)),0) BasicSalary,
    ISNULL(SUM(ISNULL(TRY_CONVERT(FLOAT,t.orgn_basic),0)),0) OriginalBasicSalary,
    COUNT(*) RowCnt
FROM dbo.paytrn t
WHERE TRY_CONVERT(INT,t.code)=@EmployeeCode
  AND TRY_CONVERT(INT,t.[year])=@Year
  AND TRY_CONVERT(INT,t.[month])=@Month
  AND ISNULL(NULLIF(TRY_CONVERT(INT,t.Pay_type),0),1)=@PayType;";
                    AddParameter(command, "@EmployeeCode", employeeCode);
                    AddParameter(command, "@Year", year);
                    AddParameter(command, "@Month", month);
                    AddParameter(command, "@PayType", payType);

                    using var reader = await command.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        history.BasicSalary = Number(reader["BasicSalary"]);
                        history.OriginalBasicSalary = Number(reader["OriginalBasicSalary"]);
                        hasData = Convert.ToInt32(reader["RowCnt"]) > 0;
                    }
                }

                // WPL is relevant to Monthly Salary only.
                if (payType == 1)
                    history.WithoutPayLeaveDays = await LoadWithoutPayLeaveDays(
                        connection, employeeCode, year, month);

                await LoadSavedPayTrnFtAllowances(
                    connection, history, employeeCode, year, month, payType);

                await LoadSavedPayTrnFtDeductions(
                    connection, history, employeeCode, year, month, payType);

                history.TotalAllowance = Math.Round(history.Allowances.Values.Sum(), 2);
                history.GrossSalary = Math.Round(history.BasicSalary + history.TotalAllowance, 2);
                history.TotalDeduction = Math.Round(history.Deductions.Values.Sum(), 2);
                history.NetSalary = Math.Round(history.GrossSalary - history.TotalDeduction, 2);

                var payTypeRow = new SalaryReportPayTypeViewModel
                {
                    PayType = payType,
                    PayTypeName = GetPayTypeName(payType),
                    HasData = hasData,
                    BasicSalary = Math.Round(history.BasicSalary, 2),
                    OriginalBasicSalary = Math.Round(history.OriginalBasicSalary, 2),
                    WithoutPayLeaveDays = history.WithoutPayLeaveDays,
                    WithoutPayLeaveAmount = Math.Round(
                        Math.Max(0, history.OriginalBasicSalary - history.BasicSalary), 2),
                    TotalAllowance = history.TotalAllowance,
                    GrossSalary = history.GrossSalary,
                    TotalDeduction = history.TotalDeduction,
                    NetSalary = history.NetSalary,
                    Allowances = new Dictionary<string, double>(history.Allowances),
                    Deductions = new Dictionary<string, double>(history.Deductions)
                };

                result.Add(payTypeRow);
            }

            return result;
        }

        private static void ApplyPayTypeSummariesToEmployee(
            SalaryReportEmployeeRowViewModel employee,
            List<SalaryReportPayTypeViewModel> payTypes)
        {
            employee.PayTypes = payTypes;

            employee.BasicSalary = Math.Round(payTypes.Sum(x => x.BasicSalary), 2);
            employee.OriginalBasicSalary = Math.Round(payTypes.Sum(x => x.OriginalBasicSalary), 2);
            employee.WithoutPayLeaveDays = Math.Round(payTypes.Sum(x => x.WithoutPayLeaveDays), 2);
            employee.WithoutPayLeaveAmount = Math.Round(payTypes.Sum(x => x.WithoutPayLeaveAmount), 2);
            employee.TotalAllowance = Math.Round(payTypes.Sum(x => x.TotalAllowance), 2);
            employee.GrossSalary = Math.Round(payTypes.Sum(x => x.GrossSalary), 2);
            employee.TotalDeduction = Math.Round(payTypes.Sum(x => x.TotalDeduction), 2);
            employee.NetSalary = Math.Round(payTypes.Sum(x => x.NetSalary), 2);

            foreach (var item in employee.Allowances.Keys.ToList())
                employee.Allowances[item] = Math.Round(
                    payTypes.Sum(x => DictionaryAmount(x.Allowances, item)), 2);

            foreach (var item in employee.Deductions.Keys.ToList())
                employee.Deductions[item] = Math.Round(
                    payTypes.Sum(x => DictionaryAmount(x.Deductions, item)), 2);
        }

        private static void AccumulatePayTypeSummaries(
            SalaryReportEmployeeRowViewModel employee,
            List<SalaryReportPayTypeViewModel> monthPayTypes)
        {
            employee.PayTypes ??= new List<SalaryReportPayTypeViewModel>();

            for (int type = 1; type <= 4; type++)
            {
                if (!employee.PayTypes.Any(x => x.PayType == type))
                {
                    employee.PayTypes.Add(new SalaryReportPayTypeViewModel
                    {
                        PayType = type,
                        PayTypeName = GetPayTypeName(type)
                    });
                }
            }

            foreach (var monthItem in monthPayTypes)
            {
                var total = employee.PayTypes.First(x => x.PayType == monthItem.PayType);
                total.HasData = total.HasData || monthItem.HasData;
                total.BasicSalary += monthItem.BasicSalary;
                total.OriginalBasicSalary += monthItem.OriginalBasicSalary;
                total.WithoutPayLeaveDays += monthItem.WithoutPayLeaveDays;
                total.WithoutPayLeaveAmount += monthItem.WithoutPayLeaveAmount;
                total.TotalAllowance += monthItem.TotalAllowance;
                total.GrossSalary += monthItem.GrossSalary;
                total.TotalDeduction += monthItem.TotalDeduction;
                total.NetSalary += monthItem.NetSalary;

                foreach (var component in monthItem.Allowances)
                {
                    if (total.Allowances.ContainsKey(component.Key))
                        total.Allowances[component.Key] += component.Value;
                    else
                        total.Allowances[component.Key] = component.Value;
                }

                foreach (var component in monthItem.Deductions)
                {
                    if (total.Deductions.ContainsKey(component.Key))
                        total.Deductions[component.Key] += component.Value;
                    else
                        total.Deductions[component.Key] = component.Value;
                }
            }
        }

        private static void RoundPayTypeSummaries(
            List<SalaryReportPayTypeViewModel>? payTypes)
        {
            if (payTypes == null)
                return;

            foreach (var item in payTypes)
            {
                item.BasicSalary = Math.Round(item.BasicSalary, 2);
                item.OriginalBasicSalary = Math.Round(item.OriginalBasicSalary, 2);
                item.WithoutPayLeaveDays = Math.Round(item.WithoutPayLeaveDays, 2);
                item.WithoutPayLeaveAmount = Math.Round(item.WithoutPayLeaveAmount, 2);
                item.TotalAllowance = Math.Round(item.TotalAllowance, 2);
                item.GrossSalary = Math.Round(item.GrossSalary, 2);
                item.TotalDeduction = Math.Round(item.TotalDeduction, 2);
                item.NetSalary = Math.Round(item.NetSalary, 2);

                foreach (var key in item.Allowances.Keys.ToList())
                    item.Allowances[key] = Math.Round(item.Allowances[key], 2);

                foreach (var key in item.Deductions.Keys.ToList())
                    item.Deductions[key] = Math.Round(item.Deductions[key], 2);
            }
        }

        private static void ApplyPayTypeSummariesToHistory(
            SalaryReportMonthHistoryViewModel history,
            List<SalaryReportPayTypeViewModel> payTypes)
        {
            history.BasicSalary = Math.Round(payTypes.Sum(x => x.BasicSalary), 2);
            history.OriginalBasicSalary = Math.Round(payTypes.Sum(x => x.OriginalBasicSalary), 2);
            history.WithoutPayLeaveDays = Math.Round(payTypes.Sum(x => x.WithoutPayLeaveDays), 2);
            history.TotalAllowance = Math.Round(payTypes.Sum(x => x.TotalAllowance), 2);
            history.GrossSalary = Math.Round(payTypes.Sum(x => x.GrossSalary), 2);
            history.TotalDeduction = Math.Round(payTypes.Sum(x => x.TotalDeduction), 2);
            history.NetSalary = Math.Round(payTypes.Sum(x => x.NetSalary), 2);

            foreach (var item in payTypes)
            {
                foreach (var component in item.Allowances)
                {
                    if (history.Allowances.ContainsKey(component.Key))
                        history.Allowances[component.Key] += component.Value;
                    else
                        history.Allowances[component.Key] = component.Value;
                }

                foreach (var component in item.Deductions)
                {
                    if (history.Deductions.ContainsKey(component.Key))
                        history.Deductions[component.Key] += component.Value;
                    else
                        history.Deductions[component.Key] = component.Value;
                }
            }
        }

        private async Task<List<string>> LoadAllAllowanceNames(DbConnection connection)
        {
            var result = new List<string>();

            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(short_name)),''),name))) AllowanceName
FROM dbo.allwmast
WHERE ISNULL(LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(short_name)),''),name))),'') <> ''
ORDER BY TRY_CONVERT(INT,code);";

            using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["AllowanceName"])?.Trim() ?? "";

                if (!string.IsNullOrWhiteSpace(name) &&
                    !result.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        private async Task<List<string>> LoadAllDeductionNames(DbConnection connection)
        {
            var result = new List<string>();

            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT LTRIM(RTRIM(ISNULL(name,''))) DeductionName
FROM dbo.dedumast
WHERE ISNULL(LTRIM(RTRIM(name)),'') <> ''
ORDER BY TRY_CONVERT(INT,code);";

            using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["DeductionName"])?.Trim() ?? "";

                if (!string.IsNullOrWhiteSpace(name) &&
                    !result.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        private async Task LoadEmployeeAllowances(
            DbConnection connection,
            SalaryReportEmployeeRowViewModel employee,
            DateTime monthStart,
            DateTime monthEnd)
        {
            using var command = connection.CreateCommand();

            command.CommandText = @"
SELECT LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(am.short_name)),''),am.name))) ComponentName,
       ISNULL(TRY_CONVERT(FLOAT,pf.amt),0) Amount,
       ISNULL(TRY_CONVERT(FLOAT,pf.[percent]),0) [Percent]
FROM dbo.payfoot pf
INNER JOIN dbo.allwmast am
  ON TRY_CONVERT(INT,am.code)=TRY_CONVERT(INT,pf.allw_dedu)
WHERE TRY_CONVERT(INT,pf.empl_code)=@EmployeeCode
  AND TRY_CONVERT(INT,pf.flag)=1
  AND (pf.[date] IS NULL OR pf.[date] <= @MonthEnd)
  AND (pf.cancel_date IS NULL OR pf.cancel_date >= @MonthStart)
ORDER BY TRY_CONVERT(INT,pf.allw_dedu);";

            AddParameter(command, "@EmployeeCode", employee.EmployeeCode);
            AddParameter(command, "@MonthStart", monthStart);
            AddParameter(command, "@MonthEnd", monthEnd);

            using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["ComponentName"])?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                double fixedAmount = Number(reader["Amount"]);
                double percent = Number(reader["Percent"]);
                double amount = Calculate(employee.BasicSalary, fixedAmount, percent);

                if (employee.Allowances.ContainsKey(name))
                    employee.Allowances[name] += amount;
                else
                    employee.Allowances[name] = amount;
            }
        }

        private async Task LoadEmployeeDeductions(
            DbConnection connection,
            SalaryReportEmployeeRowViewModel employee,
            DateTime monthStart,
            DateTime monthEnd)
        {
            using var command = connection.CreateCommand();

            command.CommandText = @"
SELECT LTRIM(RTRIM(ISNULL(dm.name,''))) ComponentName,
       ISNULL(TRY_CONVERT(FLOAT,pf.amt),0) Amount,
       ISNULL(TRY_CONVERT(FLOAT,pf.[percent]),0) [Percent]
FROM dbo.payfoot pf
INNER JOIN dbo.dedumast dm
  ON TRY_CONVERT(INT,dm.code)=TRY_CONVERT(INT,pf.allw_dedu)
WHERE TRY_CONVERT(INT,pf.empl_code)=@EmployeeCode
  AND TRY_CONVERT(INT,pf.flag)=2
  AND (pf.[date] IS NULL OR pf.[date] <= @MonthEnd)
  AND (pf.cancel_date IS NULL OR pf.cancel_date >= @MonthStart)
ORDER BY TRY_CONVERT(INT,pf.allw_dedu);";

            AddParameter(command, "@EmployeeCode", employee.EmployeeCode);
            AddParameter(command, "@MonthStart", monthStart);
            AddParameter(command, "@MonthEnd", monthEnd);

            using var reader = await command.ExecuteReaderAsync();

            while (await reader.ReadAsync())
            {
                string name = Convert.ToString(reader["ComponentName"])?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                double fixedAmount = Number(reader["Amount"]);
                double percent = Number(reader["Percent"]);
                double amount = Calculate(employee.BasicSalary, fixedAmount, percent);

                if (employee.Deductions.ContainsKey(name))
                    employee.Deductions[name] += amount;
                else
                    employee.Deductions[name] = amount;
            }
        }

        // READ ONLY: Professional Tax threshold from dbo.daptsys.from1.
        // This method only SELECTs data; it does not update the database.
        private async Task<double> LoadProfessionalTax(DbConnection connection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT TOP 1
       ISNULL(TRY_CONVERT(FLOAT, [from1]), 0)
FROM dbo.daptsys;";

            var result = await command.ExecuteScalarAsync();

            return result == null || result == DBNull.Value
                ? 0
                : Convert.ToDouble(result);
        }

        // Same Professional Tax calculation as Pay Calculation.
        private static async Task SetProfessionalTax(DbConnection connection, SalaryReportEmployeeRowViewModel employee, int month)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = @"SELECT TOP 1 ISNULL(CONVERT(NVARCHAR(20),sex),'') FROM dbo.paymast WHERE TRY_CONVERT(INT,code)=@Code";
            AddParameter(cmd, "@Code", employee.EmployeeCode);
            string gender = (Convert.ToString(await cmd.ExecuteScalarAsync()) ?? "").Trim();
            bool female = gender.Equals("F", StringComparison.OrdinalIgnoreCase) || gender.Equals("Female", StringComparison.OrdinalIgnoreCase);
            bool male = gender.Equals("M", StringComparison.OrdinalIgnoreCase) || gender.Equals("Male", StringComparison.OrdinalIgnoreCase);
            if (!female && !male)
                throw new InvalidOperationException($"Gender is missing/unknown for Employee {employee.EmployeeCode}; cannot calculate PT safely.");
            double gross = employee.GrossSalary;
            double tax = female ? (gross <= 25000 ? 0 : (month == 2 ? 300 : 200))
                : (gross <= 7500 ? 0 : gross <= 10000 ? 175 : (month == 2 ? 300 : 200));
            string? key = employee.Deductions.Keys.FirstOrDefault(x => x.Equals("Professional Tax", StringComparison.OrdinalIgnoreCase));
            employee.Deductions[key ?? "Professional Tax"] = tax;
        }

        // Same agreed calculation rule as Pay Calculation.
        private static double Calculate(double basic, double fixedAmount, double percent)
        {
            double amount = fixedAmount > 0
                ? fixedAmount
                : percent > 0
                    ? basic * percent / 100.0
                    : 0;

            return Math.Round(amount, 2);
        }


        // ============================================================
        // READ ONLY: Selected Allowance / Deduction printable reports
        // ============================================================
        // ============================================================
        // READ ONLY: Combined selected Allowance + Deduction print report
        // ============================================================
        [HttpGet]
        public async Task<IActionResult> CombinedPrint(
            int fromYear, int fromMonth, int toYear, int toMonth,
            List<int> selectedAllowanceCodes,
            List<int> selectedDeductionCodes,
            int employeeType = 0)
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            if (fromYear < 1900 || toYear < 1900 ||
                fromMonth < 1 || fromMonth > 12 ||
                toMonth < 1 || toMonth > 12)
                return BadRequest("Please select a valid From/To period.");

            var from = new DateTime(fromYear, fromMonth, 1);
            var to = new DateTime(toYear, toMonth, 1);

            if (from > to)
                return BadRequest("From Month cannot be after To Month.");

            selectedAllowanceCodes ??= new List<int>();
            selectedDeductionCodes ??= new List<int>();

            if (selectedAllowanceCodes.Count == 0 && selectedDeductionCodes.Count == 0)
                return BadRequest("Please select at least one Allowance or Deduction.");

            bool showBasic = selectedAllowanceCodes.Contains(SalaryReportComponentViewModel.BasicCode);

            var allowanceOptions = await LoadComponentOptions(true);
            var deductionOptions = await LoadComponentOptions(false);

            var selectedAllowances = allowanceOptions
                .Where(x => x.Code != SalaryReportComponentViewModel.BasicCode &&
                            selectedAllowanceCodes.Contains(x.Code))
                .ToList();

            var selectedDeductions = deductionOptions
                .Where(x => selectedDeductionCodes.Contains(x.Code))
                .ToList();

            if (!showBasic && selectedAllowances.Count == 0 && selectedDeductions.Count == 0)
                return BadRequest("No valid components selected.");

            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;

            try
            {
                if (close) await connection.OpenAsync();

                var employees = new List<SalaryReportEmployeeRowViewModel>();

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT DISTINCT
       p.code EmployeeCode,
       ISNULL(p.name,'') EmployeeName
FROM dbo.PayMast p
INNER JOIN dbo.paytrn t
   ON TRY_CONVERT(INT,t.code)=TRY_CONVERT(INT,p.code)
  AND ((TRY_CONVERT(INT,t.[year])*12+TRY_CONVERT(INT,t.[month]))
       BETWEEN (@FromYear*12+@FromMonth) AND (@ToYear*12+@ToMonth))
  AND (
            @EmployeeType = 0
            OR (@EmployeeType = 1 AND TRY_CONVERT(INT,t.[type]) IN (1,2,3,4,5))
            OR (@EmployeeType = 6 AND TRY_CONVERT(INT,t.[type]) = 6)
            OR (@EmployeeType = 7 AND TRY_CONVERT(INT,t.[type]) = 7)
        )
ORDER BY p.code;";

                    AddParameter(command, "@FromYear", fromYear);
                    AddParameter(command, "@FromMonth", fromMonth);
                    AddParameter(command, "@ToYear", toYear);
                    AddParameter(command, "@ToMonth", toMonth);
                    AddParameter(command, "@EmployeeType", employeeType);

                    using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var employee = new SalaryReportEmployeeRowViewModel
                        {
                            EmployeeCode = Convert.ToInt32(reader["EmployeeCode"]),
                            EmployeeName = Convert.ToString(reader["EmployeeName"])?.Trim() ?? ""
                        };

                        foreach (var item in selectedAllowances)
                            employee.Allowances[item.Name] = 0;

                        foreach (var item in selectedDeductions)
                            employee.Deductions[item.Name] = 0;

                        employees.Add(employee);
                    }
                }

                foreach (var employee in employees)
                {
                    for (var cursor = from; cursor <= to; cursor = cursor.AddMonths(1))
                    {
                        if (showBasic)
                        {
                            employee.BasicSalary += await LoadSavedBasic(
                                connection, employee.EmployeeCode, cursor.Year, cursor.Month);
                        }

                        if (selectedAllowances.Count > 0)
                        {
                            using var allowanceCommand = connection.CreateCommand();
                            allowanceCommand.CommandText = @"
SELECT TRY_CONVERT(INT,pt.allw_dedu_code) Code,
       SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt
WHERE TRY_CONVERT(INT,pt.empl)=@Emp
  AND TRY_CONVERT(INT,pt.[year])=@Year
  AND TRY_CONVERT(INT,pt.[month])=@Month
  AND TRY_CONVERT(INT,pt.flag)=1
GROUP BY TRY_CONVERT(INT,pt.allw_dedu_code);";
                            AddParameter(allowanceCommand, "@Emp", employee.EmployeeCode);
                            AddParameter(allowanceCommand, "@Year", cursor.Year);
                            AddParameter(allowanceCommand, "@Month", cursor.Month);

                            using var reader = await allowanceCommand.ExecuteReaderAsync();
                            while (await reader.ReadAsync())
                            {
                                int code = Convert.ToInt32(reader["Code"]);
                                var option = selectedAllowances.FirstOrDefault(x => x.Code == code);
                                if (option != null)
                                    employee.Allowances[option.Name] += Number(reader["Amount"]);
                            }
                        }

                        if (selectedDeductions.Count > 0)
                        {
                            using var deductionCommand = connection.CreateCommand();
                            deductionCommand.CommandText = @"
SELECT TRY_CONVERT(INT,pt.allw_dedu_code) Code,
       SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt
WHERE TRY_CONVERT(INT,pt.empl)=@Emp
  AND TRY_CONVERT(INT,pt.[year])=@Year
  AND TRY_CONVERT(INT,pt.[month])=@Month
  AND TRY_CONVERT(INT,pt.flag)=2
GROUP BY TRY_CONVERT(INT,pt.allw_dedu_code);";
                            AddParameter(deductionCommand, "@Emp", employee.EmployeeCode);
                            AddParameter(deductionCommand, "@Year", cursor.Year);
                            AddParameter(deductionCommand, "@Month", cursor.Month);

                            using var reader = await deductionCommand.ExecuteReaderAsync();
                            while (await reader.ReadAsync())
                            {
                                int code = Convert.ToInt32(reader["Code"]);
                                var option = selectedDeductions.FirstOrDefault(x => x.Code == code);
                                if (option != null)
                                    employee.Deductions[option.Name] += Number(reader["Amount"]);
                            }
                        }
                    }

                    employee.BasicSalary = Math.Round(employee.BasicSalary, 2);
                    foreach (var key in employee.Allowances.Keys.ToList())
                        employee.Allowances[key] = Math.Round(employee.Allowances[key], 2);
                    foreach (var key in employee.Deductions.Keys.ToList())
                        employee.Deductions[key] = Math.Round(employee.Deductions[key], 2);
                }

                ViewBag.FromMonthName = from.ToString("MMMM");
                ViewBag.FromYear = fromYear;
                ViewBag.ToMonthName = to.ToString("MMMM");
                ViewBag.ToYear = toYear;
                ViewBag.ShowBasic = showBasic;
                ViewBag.AllowanceNames = selectedAllowances.Select(x => x.Name).ToList();
                ViewBag.DeductionNames = selectedDeductions.Select(x => x.Name).ToList();
                ViewBag.PrintDate = DateTime.Now;

                return View("CombinedPrint", employees);
            }
            finally
            {
                if (close && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }

        [HttpGet]
        public async Task<IActionResult> AllowancePrint(int fromYear, int fromMonth, int toYear, int toMonth, List<int> selectedCodes)
        {
            return await SelectedComponentPrint(fromYear, fromMonth, toYear, toMonth, selectedCodes, true);
        }

        [HttpGet]
        public async Task<IActionResult> DeductionPrint(int fromYear, int fromMonth, int toYear, int toMonth, List<int> selectedCodes)
        {
            return await SelectedComponentPrint(fromYear, fromMonth, toYear, toMonth, selectedCodes, false);
        }

        private async Task<IActionResult> SelectedComponentPrint(int fromYear, int fromMonth, int toYear, int toMonth, List<int> selectedCodes, bool allowance)
        {
            if (!IsLoggedIn()) return RedirectToAction("Login", "Account");
            if (fromYear < 1900 || toYear < 1900 || fromMonth < 1 || fromMonth > 12 || toMonth < 1 || toMonth > 12)
                return BadRequest("Please select a valid From/To period.");
            var from = new DateTime(fromYear, fromMonth, 1);
            var to = new DateTime(toYear, toMonth, 1);
            if (from > to) return BadRequest("From Month cannot be after To Month.");
            if (selectedCodes == null || selectedCodes.Count == 0)
                return BadRequest(allowance ? "Please select at least one Allowance." : "Please select at least one Deduction.");

            // Basic is a virtual Allowance option. It does not come from dbo.allwmast.
            bool showBasic = allowance && selectedCodes.Contains(SalaryReportComponentViewModel.BasicCode);

            var allOptions = await LoadComponentOptions(allowance);
            var selected = allOptions
                .Where(x => x.Code != SalaryReportComponentViewModel.BasicCode &&
                            selectedCodes.Contains(x.Code))
                .ToList();

            // For Allowance report, Basic by itself is also a valid selection.
            if (!showBasic && selected.Count == 0)
                return BadRequest("No valid components selected.");

            var connection = _context.Database.GetDbConnection();
            bool close = connection.State != ConnectionState.Open;
            try
            {
                if (close) await connection.OpenAsync();
                var employees = new List<SalaryReportEmployeeRowViewModel>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = @"
SELECT DISTINCT p.code EmployeeCode, ISNULL(p.name,'') EmployeeName,
       TRY_CONVERT(INT,p.grad_Code) GradeCode, ISNULL(g.name,'') GradeName
FROM dbo.PayMast p
LEFT JOIN dbo.gradmast g ON TRY_CONVERT(INT,g.code)=TRY_CONVERT(INT,p.grad_Code)
INNER JOIN dbo.paytrn t ON TRY_CONVERT(INT,t.code)=TRY_CONVERT(INT,p.code)
 AND ((TRY_CONVERT(INT,t.[year])*12+TRY_CONVERT(INT,t.[month]))
 BETWEEN (@FromYear*12+@FromMonth) AND (@ToYear*12+@ToMonth))
ORDER BY p.code;";
                    AddParameter(command, "@FromYear", fromYear); AddParameter(command, "@FromMonth", fromMonth);
                    AddParameter(command, "@ToYear", toYear); AddParameter(command, "@ToMonth", toMonth);
                    using var reader = await command.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var e = new SalaryReportEmployeeRowViewModel
                        {
                            EmployeeCode = Convert.ToInt32(reader["EmployeeCode"]),
                            EmployeeName = Convert.ToString(reader["EmployeeName"])?.Trim() ?? "",
                            GradeCode = NullableInt(reader["GradeCode"]),
                            GradeName = Convert.ToString(reader["GradeName"])?.Trim() ?? ""
                        };
                        foreach (var x in selected) { if (allowance) e.Allowances[x.Name] = 0; else e.Deductions[x.Name] = 0; }
                        employees.Add(e);
                    }
                }

                foreach (var e in employees)
                {
                    for (var cursor = from; cursor <= to; cursor = cursor.AddMonths(1))
                    {
                        // Fetch Basic only when admin selected Basic in Selected Allowances.
                        if (showBasic)
                        {
                            e.BasicSalary += await LoadSavedBasic(
                                connection, e.EmployeeCode, cursor.Year, cursor.Month);
                        }

                        using var cmd = connection.CreateCommand();
                        cmd.CommandText = allowance ? @"
SELECT TRY_CONVERT(INT,pt.allw_dedu_code) Code, SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt WHERE TRY_CONVERT(INT,pt.empl)=@Emp AND TRY_CONVERT(INT,pt.[year])=@Year
AND TRY_CONVERT(INT,pt.[month])=@Month AND TRY_CONVERT(INT,pt.flag)=1 GROUP BY TRY_CONVERT(INT,pt.allw_dedu_code);" : @"
SELECT TRY_CONVERT(INT,pt.allw_dedu_code) Code, SUM(ISNULL(TRY_CONVERT(FLOAT,pt.amt),0)) Amount
FROM dbo.paytrnft pt WHERE TRY_CONVERT(INT,pt.empl)=@Emp AND TRY_CONVERT(INT,pt.[year])=@Year
AND TRY_CONVERT(INT,pt.[month])=@Month AND TRY_CONVERT(INT,pt.flag)=2 GROUP BY TRY_CONVERT(INT,pt.allw_dedu_code);";
                        AddParameter(cmd, "@Emp", e.EmployeeCode); AddParameter(cmd, "@Year", cursor.Year); AddParameter(cmd, "@Month", cursor.Month);
                        using var r = await cmd.ExecuteReaderAsync();
                        while (await r.ReadAsync())
                        {
                            int code = Convert.ToInt32(r["Code"]); var opt = selected.FirstOrDefault(x => x.Code == code); if (opt == null) continue;
                            if (allowance) e.Allowances[opt.Name] += Number(r["Amount"]); else e.Deductions[opt.Name] += Number(r["Amount"]);
                        }
                    }
                    e.BasicSalary = Math.Round(e.BasicSalary, 2);
                    e.TotalAllowance = Math.Round(e.Allowances.Values.Sum(), 2);
                    e.TotalDeduction = Math.Round(e.Deductions.Values.Sum(), 2);
                }

                ViewBag.FromMonthName = from.ToString("MMMM"); ViewBag.FromYear = fromYear;
                ViewBag.ToMonthName = to.ToString("MMMM"); ViewBag.ToYear = toYear;
                ViewBag.ComponentNames = selected.Select(x => x.Name).ToList();
                ViewBag.ShowBasic = showBasic;
                ViewBag.PrintDate = DateTime.Now;
                return View(allowance ? "AllowancePrint" : "DeductionPrint", employees);
            }
            finally { if (close && connection.State == ConnectionState.Open) await connection.CloseAsync(); }
        }

        private async Task<List<SalaryReportComponentViewModel>> LoadComponentOptions(bool allowance)
        {
            var result = new List<SalaryReportComponentViewModel>();

            // Basic must appear FIRST in Selected Allowances.
            // It is a virtual option; its amount is read from dbo.paytrn only when selected.
            if (allowance)
            {
                result.Add(new SalaryReportComponentViewModel
                {
                    Code = SalaryReportComponentViewModel.BasicCode,
                    Name = "Basic"
                });
            }

            var connection = _context.Database.GetDbConnection(); bool close = connection.State != ConnectionState.Open;
            try
            {
                if (close) await connection.OpenAsync(); using var command = connection.CreateCommand();
                command.CommandText = allowance ? @"
SELECT TRY_CONVERT(INT,code) Code, LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(short_name)),''),name))) Name
FROM dbo.allwmast WHERE TRY_CONVERT(INT,code) IS NOT NULL ORDER BY TRY_CONVERT(INT,code);" : @"
SELECT TRY_CONVERT(INT,code) Code, LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(short_name)),''),name))) Name
FROM dbo.dedumast WHERE TRY_CONVERT(INT,code) IS NOT NULL ORDER BY TRY_CONVERT(INT,code);";
                using var reader = await command.ExecuteReaderAsync(); while (await reader.ReadAsync())
                { var name = Convert.ToString(reader["Name"])?.Trim() ?? ""; if (!string.IsNullOrWhiteSpace(name)) result.Add(new SalaryReportComponentViewModel { Code = Convert.ToInt32(reader["Code"]), Name = name }); }
            }
            finally { if (close && connection.State == ConnectionState.Open) await connection.CloseAsync(); }
            return result;
        }

        // SAVE FINAL PAY LIST
        // AJAX request from SalaryReport/Index.cshtml sends: year, month.
        // Sets POST_FLAG = 'Y' for all payroll records in the selected month.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveFinalPayList(int year, int month)
        {
            if (!IsLoggedIn())
            {
                return Unauthorized(new
                {
                    success = false,
                    sessionExpired = true,
                    message = "Login session expired. Please login again."
                });
            }

            if (year < 1900 || year > 9999 || month < 1 || month > 12)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Please select a valid year and month."
                });
            }

            var connection = _context.Database.GetDbConnection();
            bool openedHere = connection.State != ConnectionState.Open;

            try
            {
                if (openedHere)
                    await connection.OpenAsync();

                using var command = connection.CreateCommand();
                command.CommandText = @"
UPDATE dbo.paytrn
SET POST_FLAG = 'Y'
WHERE TRY_CONVERT(INT, [year]) = @Year
  AND TRY_CONVERT(INT, [month]) = @Month;";

                AddParameter(command, "@Year", year);
                AddParameter(command, "@Month", month);

                int updatedRows = await command.ExecuteNonQueryAsync();

                if (updatedRows == 0)
                {
                    return Json(new
                    {
                        success = false,
                        message = "या महिन्यासाठी dbo.paytrn मध्ये कोणतेही payroll records सापडले नाहीत."
                    });
                }


                return Json(new
                {
                    success = true,
                    message = $"Final Pay List saved successfully for {new DateTime(year, month, 1):MMMM yyyy}. {updatedRows} payroll record(s) updated."
                });
            }
            catch (Exception)
            {
                Response.StatusCode = StatusCodes.Status500InternalServerError;
                return Json(new
                {
                    success = false,
                    message = "Final Pay List save करता आली नाही. Database connection आणि POST_FLAG column तपासा."
                });
            }
            finally
            {
                if (openedHere && connection.State == ConnectionState.Open)
                    await connection.CloseAsync();
            }
        }

        private bool IsLoggedIn() =>
            !string.IsNullOrWhiteSpace(
                HttpContext.Session.GetString("LoginId"));

        private static void AddParameter(
            DbCommand command,
            string name,
            object? value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        private static int? NullableInt(object value) =>
            value == DBNull.Value
                ? null
                : Convert.ToInt32(value);

        private static double Number(object value) =>
            value == DBNull.Value
                ? 0
                : Convert.ToDouble(value);
    }
}