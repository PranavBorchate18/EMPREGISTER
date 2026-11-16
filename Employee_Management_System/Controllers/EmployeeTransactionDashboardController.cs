
using Employee_Management_System.Data;
using Employee_Management_System.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Employee_Management_System.Controllers
{
    public class EmployeeTransactionDashboardController : Controller
    {
        private readonly ApplicationDbContext _context;

        public EmployeeTransactionDashboardController(ApplicationDbContext context)
        {
            _context = context;
        }

        // =========================================
        // EMPLOYEE TRANSACTION DASHBOARD
        // =========================================

        [HttpGet]
        public async Task<IActionResult> Index(
            int? employeeCode,
            DateTime? fromDate,
            DateTime? toDate)
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            var model = new EmployeeTransactionDashboardViewModel
            {
                EmployeeCode = employeeCode,
                FromDate = fromDate,
                ToDate = toDate
            };

            if (!employeeCode.HasValue)
                return View(model);

            if (employeeCode.Value <= 0)
            {
                model.ErrorMessage = "Please enter a valid Employee Code.";
                return View(model);
            }

            if (!fromDate.HasValue || !toDate.HasValue)
            {
                model.ErrorMessage = "Please select From Date and To Date.";
                return View(model);
            }

            if (fromDate.Value.Date > toDate.Value.Date)
            {
                model.ErrorMessage = "From Date cannot be greater than To Date.";
                return View(model);
            }

            DbConnection cn = _context.Database.GetDbConnection();
            bool close = cn.State != ConnectionState.Open;

            try
            {
                if (close)
                    await cn.OpenAsync();

                // =========================================
                // EMPLOYEE INFORMATION
                // =========================================

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    p.code,
    ISNULL(p.name,'') EmployeeName,
    p.type,
    ISNULL(g.name,'') GradeName,
    ISNULL(b.name,'') BranchName,
    p.join_date,
    p.basic
FROM dbo.paymast p
LEFT JOIN dbo.gradmast g ON g.code = p.grad_Code
LEFT JOIN dbo.brncmast b ON b.code = p.brnc_code
WHERE p.code = @EmpCode";

                    Add(cmd, "@EmpCode", employeeCode.Value);

                    using var rd = await cmd.ExecuteReaderAsync();

                    if (!await rd.ReadAsync())
                    {
                        model.ErrorMessage = "Employee not found.";
                        return View(model);
                    }

                    model.EmployeeFound = true;
                    model.EmployeeName = Text(rd["EmployeeName"]);

                    model.EmployeeType = rd["type"] == DBNull.Value
                        ? null
                        : Convert.ToInt32(rd["type"]);

                    model.GradeName = Text(rd["GradeName"]);
                    model.BranchName = Text(rd["BranchName"]);

                    model.JoiningDate = rd["join_date"] == DBNull.Value
                        ? null
                        : Convert.ToDateTime(rd["join_date"]);

                    model.BasicSalary = rd["basic"] == DBNull.Value
                        ? null
                        : Convert.ToDouble(rd["basic"]);
                }

                DateTime from = fromDate.Value.Date;
                DateTime to = toDate.Value.Date.AddDays(1);

                // =========================================
                // 1. AVAILABLE MONTHS FOR INDIVIDUAL PDF
                // =========================================
                // This query returns all available salary months.
                // These records are used only for monthly PDF buttons.

                ViewBag.MonthlySalaryPeriods = await Rows(
                    cn,
                    @"
SELECT DISTINCT
    [year] AS [Year],
    [month] AS [Month],
    DATENAME(
        MONTH,
        DATEFROMPARTS([year], [month], 1)
    ) AS [Month Name]
FROM dbo.paytrn
WHERE code = @EmpCode
  AND DATEFROMPARTS([year], [month], 1) < @ToDate
  AND EOMONTH(
        DATEFROMPARTS([year], [month], 1)
      ) >= @FromDate
ORDER BY [year], [month]",
                    employeeCode.Value,
                    from,
                    to);

                // =========================================
                // 2. CONSOLIDATED SALARY HISTORY
                // =========================================
                // Only ONE summary row for the selected date range.
                // No month-wise GROUP BY is used here.

                model.MonthlySalary = await Rows(
                    cn,
                    @"
SELECT
    @EmpCode AS [Employee Code],

    COUNT(DISTINCT
        DATEFROMPARTS([year], [month], 1)
    ) AS [Total Months],

    MIN(
        DATEFROMPARTS([year], [month], 1)
    ) AS [First Salary Month],

    MAX(
        DATEFROMPARTS([year], [month], 1)
    ) AS [Last Salary Month],

    ISNULL(SUM(ISNULL(basic, 0)), 0) AS [Basic],

    ISNULL(SUM(ISNULL(da, 0)), 0) AS [DA],

    ISNULL(SUM(ISNULL(hra, 0)), 0) AS [HRA],

    ISNULL(SUM(ISNULL(tot_allw, 0)), 0) AS [Total Allowance],

    ISNULL(SUM(ISNULL(tot_dedu, 0)), 0) AS [Total Deduction],

    ISNULL(
        SUM(
            ISNULL(basic, 0)
            + ISNULL(tot_allw, 0)
            - ISNULL(tot_dedu, 0)
        ),
        0
    ) AS [Net Salary]

FROM dbo.paytrn

WHERE code = @EmpCode
  AND DATEFROMPARTS([year], [month], 1) < @ToDate
  AND EOMONTH(
        DATEFROMPARTS([year], [month], 1)
      ) >= @FromDate

HAVING COUNT(*) > 0",
                    employeeCode.Value,
                    from,
                    to);

                // =========================================
                // 3. LEAVE BALANCE
                // Existing query retained
                // =========================================

                model.LeaveCreditDebit = await Rows(
                    cn,
                    @"
SELECT
    lt.sact_code [Leave Code],

    ISNULL(lm.name, '') [Leave Name],

    ISNULL(
        SUM(
            CASE
                WHEN lt.c_d_code = 2
                THEN ISNULL(lt.Num_of_days, 0)
                ELSE 0
            END
        ),
        0
    ) [Debit Days],

    ISNULL(
        SUM(
            CASE
                WHEN lt.c_d_code = 1
                    THEN ISNULL(lt.Num_of_days, 0)

                WHEN lt.c_d_code = 2
                    THEN -ISNULL(lt.Num_of_days, 0)

                ELSE 0
            END
        ),
        0
    ) [Balance Days]

FROM dbo.leavtrn lt

LEFT JOIN dbo.leavmast lm
    ON lm.code = lt.sact_code

WHERE lt.empl = @EmpCode
  AND lt.c_d_code IN (1, 2)
  AND COALESCE(
        lt.effect_pay_date,
        lt.sact_from_date
      ) < DATEADD(
            DAY,
            1,
            CAST(GETDATE() AS DATE)
          )

GROUP BY
    lt.sact_code,
    lm.name

ORDER BY lm.name",
                    employeeCode.Value,
                    from,
                    to);

                // =========================================
                // 4. EMPLOYEE TYPE CHANGE HISTORY
                // Existing query retained
                // =========================================

                model.EmployeeTypeHistory = await Rows(
                    cn,
                    @"
SELECT
    SrNum [Serial No],

    EmpCode [Employee Code],

    Effect_Date [Effective Date],

    CASE
        WHEN Previous_Type IN (1, 2, 3, 4, 5)
            THEN 'Permanent'
        WHEN Previous_Type = 6
            THEN 'Contract'
        WHEN Previous_Type = 7
            THEN 'Temporary'
        WHEN Previous_Type = 8
            THEN 'Retirement'
        WHEN Previous_Type = 9
            THEN 'Suspend'
        WHEN Previous_Type = 10
            THEN 'Resign'
        ELSE 'Unknown'
    END [Previous Type],

    CASE
        WHEN Change_Type IN (1, 2, 3, 4, 5)
            THEN 'Permanent'
        WHEN Change_Type = 6
            THEN 'Contract'
        WHEN Change_Type = 7
            THEN 'Temporary'
        WHEN Change_Type = 8
            THEN 'Retirement'
        WHEN Change_Type = 9
            THEN 'Suspend'
        WHEN Change_Type = 10
            THEN 'Resign'
        ELSE 'Unknown'
    END [New Type],

    [Operator],

    Supervisor

FROM dbo.EmployeeTypeChange

WHERE EmpCode = @EmpCode
  AND Effect_Date >= @FromDate
  AND Effect_Date < @ToDate

ORDER BY Effect_Date, SrNum",
                    employeeCode.Value,
                    from,
                    to);
            }
            catch (Exception ex)
            {
                model.ErrorMessage =
                    "Unable to load dashboard: " + ex.Message;
            }
            finally
            {
                if (close && cn.State == ConnectionState.Open)
                    await cn.CloseAsync();
            }

            return View(model);
        }

        // =========================================
        // CONSOLIDATED SALARY SLIP PDF
        // Existing functionality retained
        // =========================================

        [HttpGet]
        public async Task<IActionResult> ConsolidatedSalarySlipPdf(
            int employeeCode,
            DateTime fromDate,
            DateTime toDate)
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            if (employeeCode <= 0)
                return BadRequest("Invalid Employee Code.");

            if (fromDate.Date > toDate.Date)
                return BadRequest("From Date cannot be greater than To Date.");

            var model = new ConsolidatedSalarySlipViewModel
            {
                EmployeeCode = employeeCode,
                FromDate = fromDate.Date,
                ToDate = toDate.Date
            };

            DbConnection cn = _context.Database.GetDbConnection();
            bool close = cn.State != ConnectionState.Open;

            try
            {
                if (close)
                    await cn.OpenAsync();

                // 1. EMPLOYEE INFORMATION

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT TOP 1
    p.code AS EmployeeCode,
    ISNULL(p.name,'') AS EmployeeName,
    p.join_date AS JoiningDate,
    p.Retire_Date AS RetirementDate,
    p.birth_date AS BirthDate,
    ISNULL(p.pf_no,'') AS PFNumber,
    ISNULL(p.uan_no,'') AS UANNumber,
    ISNULL(p.Pan_No,'') AS PANNumber,
    ISNULL(CONVERT(NVARCHAR(50),p.Aadhar_No),'') AS AadhaarNumber,
    ISNULL(b.name,'') AS BranchName,
    ISNULL(g.name,'') AS Designation
FROM dbo.PayMast p
LEFT JOIN dbo.brncmast b
    ON TRY_CONVERT(INT,b.code) = TRY_CONVERT(INT,p.brnc_code)
LEFT JOIN dbo.gradmast g
    ON TRY_CONVERT(INT,g.code) = TRY_CONVERT(INT,p.grad_Code)
WHERE TRY_CONVERT(INT,p.code) = @EmployeeCode;";

                    Add(cmd, "@EmployeeCode", employeeCode);

                    using var rd = await cmd.ExecuteReaderAsync();

                    if (!await rd.ReadAsync())
                        return NotFound("Employee not found.");

                    model.EmployeeCode = Convert.ToInt32(rd["EmployeeCode"]);
                    model.EmployeeName = Text(rd["EmployeeName"]);
                    model.Designation = Text(rd["Designation"]);
                    model.BranchName = Text(rd["BranchName"]);
                    model.JoiningDate = NullablePdfDate(rd["JoiningDate"]);
                    model.RetirementDate = NullablePdfDate(rd["RetirementDate"]);
                    model.BirthDate = NullablePdfDate(rd["BirthDate"]);
                    model.PFNumber = Text(rd["PFNumber"]);
                    model.UANNumber = Text(rd["UANNumber"]);
                    model.PANNumber = Text(rd["PANNumber"]);
                    model.AadhaarNumber = Text(rd["AadhaarNumber"]);
                }

                // 2. FETCH MONTH-WISE PAYROLL

                var monthlyRows = new List<(
                    int Year,
                    int Month,
                    double Basic,
                    double DA,
                    double HRA,
                    double Allowance,
                    double Deduction,
                    double PayableDays)>();

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    TRY_CONVERT(INT,[year]) AS PayYear,
    TRY_CONVERT(INT,[month]) AS PayMonth,
    ISNULL(TRY_CONVERT(FLOAT,basic),0) AS BasicSalary,
    ISNULL(TRY_CONVERT(FLOAT,da),0) AS DA,
    ISNULL(TRY_CONVERT(FLOAT,hra),0) AS HRA,
    ISNULL(TRY_CONVERT(FLOAT,tot_allw),0) AS TotalAllowance,
    ISNULL(TRY_CONVERT(FLOAT,tot_dedu),0) AS TotalDeduction,
    ISNULL(TRY_CONVERT(FLOAT,days),0) AS PayableDays
FROM dbo.paytrn
WHERE TRY_CONVERT(INT,code) = @EmployeeCode
AND DATEFROMPARTS(
        TRY_CONVERT(INT,[year]),
        TRY_CONVERT(INT,[month]),
        1
    ) <= @ToDate
AND EOMONTH(
        DATEFROMPARTS(
            TRY_CONVERT(INT,[year]),
            TRY_CONVERT(INT,[month]),
            1
        )
    ) >= @FromDate
ORDER BY PayYear, PayMonth;";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@FromDate", fromDate.Date);
                    Add(cmd, "@ToDate", toDate.Date);

                    using var rd = await cmd.ExecuteReaderAsync();

                    while (await rd.ReadAsync())
                    {
                        monthlyRows.Add((
                            Convert.ToInt32(rd["PayYear"]),
                            Convert.ToInt32(rd["PayMonth"]),
                            Number(rd["BasicSalary"]),
                            Number(rd["DA"]),
                            Number(rd["HRA"]),
                            Number(rd["TotalAllowance"]),
                            Number(rd["TotalDeduction"]),
                            Number(rd["PayableDays"])));
                    }
                }

                if (monthlyRows.Count == 0)
                    return NotFound(
                        "Salary data not found for the selected date range.");

                // 3. MONTH-WISE WPL AND BASIC

                foreach (var item in monthlyRows)
                {
                    DateTime monthStart =
                        new DateTime(item.Year, item.Month, 1);

                    DateTime monthEnd =
                        monthStart.AddMonths(1).AddDays(-1);

                    int daysInMonth =
                        DateTime.DaysInMonth(item.Year, item.Month);

                    double wplDays = 0;

                    using (var cmd = cn.CreateCommand())
                    {
                        cmd.CommandText = @"
SELECT ISNULL(SUM(
    CASE
        WHEN sact_from_date IS NULL
          OR sact_to_date IS NULL
        THEN 0

        ELSE DATEDIFF(
            DAY,
            CASE
                WHEN sact_from_date < @MonthStart
                THEN @MonthStart
                ELSE sact_from_date
            END,
            CASE
                WHEN sact_to_date > @MonthEnd
                THEN @MonthEnd
                ELSE sact_to_date
            END
        ) + 1
    END
),0)
FROM dbo.leavtrn
WHERE TRY_CONVERT(INT,empl) = @EmployeeCode
AND TRY_CONVERT(INT,sact_code) = 10
AND UPPER(LTRIM(RTRIM(ISNULL(Status,'')))) = 'A'
AND sact_from_date <= @MonthEnd
AND sact_to_date >= @MonthStart;";

                        Add(cmd, "@EmployeeCode", employeeCode);
                        Add(cmd, "@MonthStart", monthStart);
                        Add(cmd, "@MonthEnd", monthEnd);

                        object? result = await cmd.ExecuteScalarAsync();
                        wplDays = Number(result ?? 0);
                    }

                    wplDays = Math.Min(wplDays, daysInMonth);

                    double adjustedBasic = item.Basic;

                    if (wplDays > 0 && item.Basic > 0)
                    {
                        double perDayBasic =
                            item.Basic / daysInMonth;

                        adjustedBasic = Math.Max(
                            0,
                            item.Basic - (perDayBasic * wplDays));
                    }

                    model.OriginalBasicSalary += item.Basic;
                    model.BasicSalary += adjustedBasic;
                    model.DA += item.DA;
                    model.HRA += item.HRA;
                    model.TotalAllowance += item.Allowance;
                    model.TotalDeduction += item.Deduction;
                    model.TotalMonthDays += daysInMonth;
                    model.WithoutPayLeaveDays += wplDays;

                    model.PayableDays += wplDays > 0
                        ? Math.Max(0, daysInMonth - wplDays)
                        : item.PayableDays;
                }

                // 4. CONSOLIDATED EARNINGS

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    TRY_CONVERT(INT,ft.allw_dedu_code) AS ComponentCode,
    LTRIM(RTRIM(ISNULL(am.name,''))) AS ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,ft.amt),0)) AS Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.allwmast am
    ON TRY_CONVERT(INT,am.code) =
       TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl) = @EmployeeCode
AND TRY_CONVERT(INT,ft.flag) = 1
AND EXISTS
(
    SELECT 1
    FROM dbo.paytrn p
    WHERE TRY_CONVERT(INT,p.code) = @EmployeeCode
    AND TRY_CONVERT(INT,p.[year]) =
        TRY_CONVERT(INT,ft.[year])
    AND TRY_CONVERT(INT,p.[month]) =
        TRY_CONVERT(INT,ft.[month])
    AND DATEFROMPARTS(
        TRY_CONVERT(INT,p.[year]),
        TRY_CONVERT(INT,p.[month]),
        1
    ) <= @ToDate
    AND EOMONTH(
        DATEFROMPARTS(
            TRY_CONVERT(INT,p.[year]),
            TRY_CONVERT(INT,p.[month]),
            1
        )
    ) >= @FromDate
)
GROUP BY ft.allw_dedu_code, am.name
ORDER BY TRY_CONVERT(INT,ft.allw_dedu_code);";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@FromDate", fromDate.Date);
                    Add(cmd, "@ToDate", toDate.Date);

                    using var rd = await cmd.ExecuteReaderAsync();

                    while (await rd.ReadAsync())
                    {
                        string name = Text(rd["ComponentName"]);
                        double amount = Number(rd["Amount"]);

                        if (name.Equals(
                            "BASIC",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            amount = model.BasicSalary;
                        }

                        model.Earnings.Add(
                            new SalarySlipComponentViewModel
                            {
                                Code = rd["ComponentCode"] == DBNull.Value
                                    ? 0
                                    : Convert.ToInt32(rd["ComponentCode"]),

                                Name = name,
                                Amount = Math.Round(amount, 2)
                            });
                    }
                }

                // 5. CONSOLIDATED DEDUCTIONS

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    TRY_CONVERT(INT,ft.allw_dedu_code) AS ComponentCode,
    LTRIM(RTRIM(ISNULL(dm.name,''))) AS ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,ft.amt),0)) AS Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.dedumast dm
    ON TRY_CONVERT(INT,dm.code) =
       TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl) = @EmployeeCode
AND TRY_CONVERT(INT,ft.flag) = 2
AND EXISTS
(
    SELECT 1
    FROM dbo.paytrn p
    WHERE TRY_CONVERT(INT,p.code) = @EmployeeCode
    AND TRY_CONVERT(INT,p.[year]) =
        TRY_CONVERT(INT,ft.[year])
    AND TRY_CONVERT(INT,p.[month]) =
        TRY_CONVERT(INT,ft.[month])
    AND DATEFROMPARTS(
        TRY_CONVERT(INT,p.[year]),
        TRY_CONVERT(INT,p.[month]),
        1
    ) <= @ToDate
    AND EOMONTH(
        DATEFROMPARTS(
            TRY_CONVERT(INT,p.[year]),
            TRY_CONVERT(INT,p.[month]),
            1
        )
    ) >= @FromDate
)
GROUP BY ft.allw_dedu_code, dm.name
ORDER BY TRY_CONVERT(INT,ft.allw_dedu_code);";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@FromDate", fromDate.Date);
                    Add(cmd, "@ToDate", toDate.Date);

                    using var rd = await cmd.ExecuteReaderAsync();

                    while (await rd.ReadAsync())
                    {
                        model.Deductions.Add(
                            new SalarySlipComponentViewModel
                            {
                                Code = rd["ComponentCode"] == DBNull.Value
                                    ? 0
                                    : Convert.ToInt32(rd["ComponentCode"]),

                                Name = Text(rd["ComponentName"]),
                                Amount = Math.Round(
                                    Number(rd["Amount"]), 2)
                            });
                    }
                }

                // 6. FINAL CALCULATIONS

                model.BasicSalary = Math.Round(model.BasicSalary, 2);
                model.TotalAllowance = Math.Round(model.TotalAllowance, 2);
                model.TotalDeduction = Math.Round(model.TotalDeduction, 2);

                model.GrossSalary = Math.Round(
                    model.BasicSalary + model.TotalAllowance, 2);

                model.NetSalary = Math.Round(
                    model.GrossSalary - model.TotalDeduction, 2);

                model.PeriodName =
                    fromDate.ToString("dd-MM-yyyy")
                    + " To "
                    + toDate.ToString("dd-MM-yyyy");

                model.NetSalaryInWords = PdfNumberToWords(
                    Convert.ToInt64(Math.Round(model.NetSalary)));

                // 7. GENERATE CONSOLIDATED PDF

                QuestPDF.Settings.License = LicenseType.Community;

                byte[] pdf = Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        page.Size(PageSizes.A4);
                        page.Margin(22);
                        page.DefaultTextStyle(
                            x => x.FontSize(8).FontFamily("Lato"));

                        page.Content().Column(column =>
                        {
                            column.Spacing(7);

                            column.Item().AlignCenter()
                                .Text("ABC Company")
                                .Bold().FontSize(17);

                            column.Item().AlignCenter()
                                .Text("CONSOLIDATED SALARY SLIP")
                                .Bold().FontSize(12);

                            column.Item().AlignCenter()
                                .Text("Period: " + model.PeriodName)
                                .FontSize(9);

                            column.Item().PaddingVertical(3).LineHorizontal(1);

                            column.Item().Text("EMPLOYEE DETAILS")
                                .Bold().FontSize(10);

                            column.Item().Row(row =>
                            {
                                row.RelativeItem().Column(left =>
                                {
                                    PdfDetail(
                                        left,
                                        "Employee Code",
                                        model.EmployeeCode.ToString());

                                    PdfDetail(
                                        left,
                                        "Employee Name",
                                        model.EmployeeName);

                                    PdfDetail(
                                        left,
                                        "Designation",
                                        model.Designation);

                                    PdfDetail(
                                        left,
                                        "Branch",
                                        model.BranchName);

                                    PdfDetail(
                                        left,
                                        "Joining Date",
                                        PdfDate(model.JoiningDate));

                                    PdfDetail(
                                        left,
                                        "Retirement Date",
                                        PdfDate(model.RetirementDate));
                                });

                                row.RelativeItem().Column(right =>
                                {
                                    PdfDetail(
                                        right,
                                        "PF Number",
                                        model.PFNumber);

                                    PdfDetail(
                                        right,
                                        "UAN Number",
                                        model.UANNumber);

                                    PdfDetail(
                                        right,
                                        "PAN Number",
                                        model.PANNumber);

                                    PdfDetail(
                                        right,
                                        "Aadhaar Number",
                                        model.AadhaarNumber);

                                    PdfDetail(
                                        right,
                                        "Birth Date",
                                        PdfDate(model.BirthDate));
                                });
                            });

                            column.Item().PaddingVertical(3).LineHorizontal(1);

                            column.Item().Row(row =>
                            {
                                row.RelativeItem().Column(left =>
                                {
                                    left.Item().Text("EARNINGS")
                                        .Bold().FontSize(10);

                                    PdfAmountRow(
                                        left,
                                        "Basic",
                                        model.BasicSalary);

                                    foreach (var item in model.Earnings.Where(
                                        x => !x.Name.Equals(
                                            "BASIC",
                                            StringComparison.OrdinalIgnoreCase)))
                                    {
                                        PdfAmountRow(
                                            left,
                                            item.Name,
                                            item.Amount);
                                    }

                                    left.Item().PaddingTop(4)
                                        .BorderTop(1).Row(r =>
                                        {
                                            r.RelativeItem()
                                                .Text("Total Earnings").Bold();

                                            r.ConstantItem(75).AlignRight()
                                                .Text(model.GrossSalary.ToString("N2"))
                                                .Bold();
                                        });
                                });

                                row.ConstantItem(15);

                                row.RelativeItem().Column(right =>
                                {
                                    right.Item().Text("DEDUCTIONS")
                                        .Bold().FontSize(10);

                                    foreach (var item in model.Deductions)
                                    {
                                        PdfAmountRow(
                                            right,
                                            item.Name,
                                            item.Amount);
                                    }

                                    right.Item().PaddingTop(4)
                                        .BorderTop(1).Row(r =>
                                        {
                                            r.RelativeItem()
                                                .Text("Total Deductions").Bold();

                                            r.ConstantItem(75).AlignRight()
                                                .Text(model.TotalDeduction.ToString("N2"))
                                                .Bold();
                                        });
                                });
                            });

                            column.Item().PaddingVertical(3).LineHorizontal(1);

                            column.Item().Text("PAYMENT SUMMARY")
                                .Bold().FontSize(10);

                            column.Item().Row(row =>
                            {
                                row.RelativeItem().Text(
                                    "Total Month Days: "
                                    + model.TotalMonthDays.ToString("N0"));

                                row.RelativeItem().Text(
                                    "WPL Days: "
                                    + model.WithoutPayLeaveDays.ToString("N2"));

                                row.RelativeItem().Text(
                                    "Payable Days: "
                                    + model.PayableDays.ToString("N2"));
                            });

                            column.Item().PaddingVertical(4)
                                .Border(1).Padding(7).Column(total =>
                                {
                                    total.Item().Row(row =>
                                    {
                                        row.RelativeItem()
                                            .Text("NET SALARY")
                                            .Bold().FontSize(12);

                                        row.ConstantItem(130).AlignRight()
                                            .Text(
                                                "₹ " + model.NetSalary.ToString("N2"))
                                            .Bold().FontSize(12);
                                    });

                                    total.Item().PaddingTop(3)
                                        .Text(
                                            "In Words: " + model.NetSalaryInWords)
                                        .Bold().FontSize(8);
                                });

                            column.Item().PaddingTop(18)
                                .AlignRight()
                                .Text("Secretary Sign").Bold();
                        });
                    });
                }).GeneratePdf();

                string fileName =
                    $"ConsolidatedSalarySlip_{employeeCode}_{fromDate:yyyyMMdd}_{toDate:yyyyMMdd}.pdf";

                return File(pdf, "application/pdf", fileName);
            }
            catch (Exception ex)
            {
                return BadRequest(
                    "Unable to generate Consolidated Salary Slip: "
                    + ex.Message);
            }
            finally
            {
                if (close && cn.State == ConnectionState.Open)
                    await cn.CloseAsync();
            }
        }

        // =========================================
        // INDIVIDUAL MONTH-WISE SALARY SLIP PDF
        // ONE MONTH = ONE PDF
        // =========================================

        [HttpGet]
        public async Task<IActionResult> MonthWiseSalarySlipPdf(
            int employeeCode,
            int year,
            int month)
        {
            if (!IsLoggedIn())
                return RedirectToAction("Login", "Account");

            if (employeeCode <= 0)
                return BadRequest("Invalid Employee Code.");

            if (year < 1900 || year > 2100 ||
                month < 1 || month > 12)
            {
                return BadRequest("Invalid Year or Month.");
            }

            DbConnection cn = _context.Database.GetDbConnection();
            bool close = cn.State != ConnectionState.Open;

            try
            {
                if (close)
                    await cn.OpenAsync();

                // 1. MONTHLY PAYROLL

                double basic;
                double da;
                double hra;
                double allowance;
                double deduction;
                double payableDays;

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    ISNULL(SUM(TRY_CONVERT(FLOAT,basic)),0) AS BasicSalary,
    ISNULL(SUM(TRY_CONVERT(FLOAT,da)),0) AS DA,
    ISNULL(SUM(TRY_CONVERT(FLOAT,hra)),0) AS HRA,
    ISNULL(SUM(TRY_CONVERT(FLOAT,tot_allw)),0) AS TotalAllowance,
    ISNULL(SUM(TRY_CONVERT(FLOAT,tot_dedu)),0) AS TotalDeduction,
    ISNULL(SUM(TRY_CONVERT(FLOAT,days)),0) AS PayableDays
FROM dbo.paytrn
WHERE TRY_CONVERT(INT,code) = @EmployeeCode
AND TRY_CONVERT(INT,[year]) = @Year
AND TRY_CONVERT(INT,[month]) = @Month;";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@Year", year);
                    Add(cmd, "@Month", month);

                    using var rd = await cmd.ExecuteReaderAsync();

                    if (!await rd.ReadAsync())
                        return NotFound("Salary record not found.");

                    basic = Number(rd["BasicSalary"]);
                    da = Number(rd["DA"]);
                    hra = Number(rd["HRA"]);
                    allowance = Number(rd["TotalAllowance"]);
                    deduction = Number(rd["TotalDeduction"]);
                    payableDays = Number(rd["PayableDays"]);
                }

                // Check that payroll data actually exists.
                using (var checkCmd = cn.CreateCommand())
                {
                    checkCmd.CommandText = @"
SELECT COUNT(*)
FROM dbo.paytrn
WHERE TRY_CONVERT(INT,code) = @EmployeeCode
AND TRY_CONVERT(INT,[year]) = @Year
AND TRY_CONVERT(INT,[month]) = @Month;";

                    Add(checkCmd, "@EmployeeCode", employeeCode);
                    Add(checkCmd, "@Year", year);
                    Add(checkCmd, "@Month", month);

                    int recordCount = Convert.ToInt32(
                        await checkCmd.ExecuteScalarAsync());

                    if (recordCount == 0)
                        return NotFound("Salary record not found.");
                }

                var slip = new SalarySlipViewModel
                {
                    EmployeeCode = employeeCode,
                    Year = year,
                    Month = month,

                    MonthName = CultureInfo.CurrentCulture
                        .DateTimeFormat.GetMonthName(month),

                    OriginalBasicSalary = basic,
                    BasicSalary = basic,
                    DA = da,
                    HRA = hra,
                    TotalAllowance = allowance,
                    TotalDeduction = deduction,
                    PayableDays = payableDays,
                    TotalMonthDays = DateTime.DaysInMonth(year, month)
                };

                // 2. EMPLOYEE INFORMATION

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT TOP 1
    p.code AS EmployeeCode,
    ISNULL(p.name,'') AS EmployeeName,
    p.join_date AS JoiningDate,
    p.Retire_Date AS RetirementDate,
    p.birth_date AS BirthDate,
    ISNULL(p.pf_no,'') AS PFNumber,
    ISNULL(p.uan_no,'') AS UANNumber,
    ISNULL(p.Pan_No,'') AS PANNumber,
    ISNULL(CONVERT(NVARCHAR(50),p.Aadhar_No),'') AS AadhaarNumber,
    ISNULL(b.name,'') AS BranchName,
    ISNULL(g.name,'') AS Designation
FROM dbo.PayMast p
LEFT JOIN dbo.brncmast b
    ON TRY_CONVERT(INT,b.code) = TRY_CONVERT(INT,p.brnc_code)
LEFT JOIN dbo.gradmast g
    ON TRY_CONVERT(INT,g.code) = TRY_CONVERT(INT,p.grad_Code)
WHERE TRY_CONVERT(INT,p.code) = @EmployeeCode;";

                    Add(cmd, "@EmployeeCode", employeeCode);

                    using var rd = await cmd.ExecuteReaderAsync();

                    if (!await rd.ReadAsync())
                        return NotFound("Employee not found.");

                    slip.EmployeeName = Text(rd["EmployeeName"]);
                    slip.Designation = Text(rd["Designation"]);
                    slip.BranchName = Text(rd["BranchName"]);
                    slip.JoiningDate = NullablePdfDate(rd["JoiningDate"]);
                    slip.RetirementDate = NullablePdfDate(rd["RetirementDate"]);
                    slip.BirthDate = NullablePdfDate(rd["BirthDate"]);
                    slip.PFNumber = Text(rd["PFNumber"]);
                    slip.UANNumber = Text(rd["UANNumber"]);
                    slip.PANNumber = Text(rd["PANNumber"]);
                    slip.AadhaarNumber = Text(rd["AadhaarNumber"]);
                }

                DateTime monthStart = new DateTime(year, month, 1);
                DateTime monthEnd = monthStart.AddMonths(1).AddDays(-1);

                // 3. WPL

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT ISNULL(SUM(
    CASE
        WHEN sact_from_date IS NULL
          OR sact_to_date IS NULL
        THEN 0

        ELSE DATEDIFF(
            DAY,
            CASE
                WHEN sact_from_date < @MonthStart
                THEN @MonthStart
                ELSE sact_from_date
            END,
            CASE
                WHEN sact_to_date > @MonthEnd
                THEN @MonthEnd
                ELSE sact_to_date
            END
        ) + 1
    END
),0)
FROM dbo.leavtrn
WHERE TRY_CONVERT(INT,empl) = @EmployeeCode
AND TRY_CONVERT(INT,sact_code) = 10
AND UPPER(LTRIM(RTRIM(ISNULL(Status,'')))) = 'A'
AND sact_from_date <= @MonthEnd
AND sact_to_date >= @MonthStart;";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@MonthStart", monthStart);
                    Add(cmd, "@MonthEnd", monthEnd);

                    object? result = await cmd.ExecuteScalarAsync();

                    slip.WithoutPayLeaveDays = Math.Min(
                        Number(result ?? 0),
                        slip.TotalMonthDays);
                }

                if (slip.WithoutPayLeaveDays > 0 &&
                    slip.OriginalBasicSalary > 0 &&
                    slip.TotalMonthDays > 0)
                {
                    double perDayBasic =
                        slip.OriginalBasicSalary / slip.TotalMonthDays;

                    slip.BasicSalary = Math.Round(
                        Math.Max(
                            0,
                            slip.OriginalBasicSalary -
                            (perDayBasic * slip.WithoutPayLeaveDays)),
                        2);

                    slip.PayableDays = Math.Max(
                        0,
                        slip.TotalMonthDays - slip.WithoutPayLeaveDays);
                }

                // 4. EARNINGS

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    TRY_CONVERT(INT,ft.allw_dedu_code) AS ComponentCode,
    LTRIM(RTRIM(ISNULL(am.name,''))) AS ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,ft.amt),0)) AS Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.allwmast am
    ON TRY_CONVERT(INT,am.code) =
       TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl) = @EmployeeCode
AND TRY_CONVERT(INT,ft.[year]) = @Year
AND TRY_CONVERT(INT,ft.[month]) = @Month
AND TRY_CONVERT(INT,ft.flag) = 1
GROUP BY ft.allw_dedu_code, am.name
ORDER BY TRY_CONVERT(INT,ft.allw_dedu_code);";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@Year", year);
                    Add(cmd, "@Month", month);

                    using var rd = await cmd.ExecuteReaderAsync();

                    while (await rd.ReadAsync())
                    {
                        string componentName =
                            Text(rd["ComponentName"]);

                        if (componentName.Equals(
                            "BASIC",
                            StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        slip.Earnings.Add(
                            new SalarySlipComponentViewModel
                            {
                                Code = rd["ComponentCode"] == DBNull.Value
                                    ? 0
                                    : Convert.ToInt32(rd["ComponentCode"]),

                                Name = componentName,

                                Amount = Math.Round(
                                    Number(rd["Amount"]), 2)
                            });
                    }
                }

                // 5. DEDUCTIONS

                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = @"
SELECT
    TRY_CONVERT(INT,ft.allw_dedu_code) AS ComponentCode,
    LTRIM(RTRIM(ISNULL(dm.name,''))) AS ComponentName,
    SUM(ISNULL(TRY_CONVERT(FLOAT,ft.amt),0)) AS Amount
FROM dbo.paytrnft ft
INNER JOIN dbo.dedumast dm
    ON TRY_CONVERT(INT,dm.code) =
       TRY_CONVERT(INT,ft.allw_dedu_code)
WHERE TRY_CONVERT(INT,ft.empl) = @EmployeeCode
AND TRY_CONVERT(INT,ft.[year]) = @Year
AND TRY_CONVERT(INT,ft.[month]) = @Month
AND TRY_CONVERT(INT,ft.flag) = 2
GROUP BY ft.allw_dedu_code, dm.name
ORDER BY TRY_CONVERT(INT,ft.allw_dedu_code);";

                    Add(cmd, "@EmployeeCode", employeeCode);
                    Add(cmd, "@Year", year);
                    Add(cmd, "@Month", month);

                    using var rd = await cmd.ExecuteReaderAsync();

                    while (await rd.ReadAsync())
                    {
                        slip.Deductions.Add(
                            new SalarySlipComponentViewModel
                            {
                                Code = rd["ComponentCode"] == DBNull.Value
                                    ? 0
                                    : Convert.ToInt32(rd["ComponentCode"]),

                                Name = Text(rd["ComponentName"]),

                                Amount = Math.Round(
                                    Number(rd["Amount"]), 2)
                            });
                    }
                }

                // 6. TOTALS

                slip.BasicSalary = Math.Round(slip.BasicSalary, 2);
                slip.TotalAllowance = Math.Round(slip.TotalAllowance, 2);
                slip.TotalDeduction = Math.Round(slip.TotalDeduction, 2);

                slip.GrossSalary = Math.Round(
                    slip.BasicSalary + slip.TotalAllowance, 2);

                slip.NetSalary = Math.Round(
                    slip.GrossSalary - slip.TotalDeduction, 2);

                slip.NetSalaryInWords = PdfNumberToWords(
                    Convert.ToInt64(Math.Round(slip.NetSalary)));

                // 7. CREATE ONE MONTH PDF

                byte[] pdfBytes =
                    GenerateMonthWiseSalarySlipPdf(slip);

                string fileName =
                    $"SalarySlip_{employeeCode}_{year}_{month:D2}.pdf";

                return File(
                    pdfBytes,
                    "application/pdf",
                    fileName);
            }
            catch (Exception ex)
            {
                return BadRequest(
                    "Unable to generate Monthly Salary Slip: "
                    + ex.Message);
            }
            finally
            {
                if (close && cn.State == ConnectionState.Open)
                    await cn.CloseAsync();
            }
        }

        // =========================================
        // GENERATE INDIVIDUAL MONTH-WISE SALARY PDF
        // =========================================

        private static byte[] GenerateMonthWiseSalarySlipPdf(
            SalarySlipViewModel model)
        {
            QuestPDF.Settings.License = LicenseType.Community;

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(28);

                    page.DefaultTextStyle(
                        x => x.FontSize(9).FontFamily("Lato"));

                    page.Content().Column(column =>
                    {
                        column.Spacing(8);

                        column.Item().AlignCenter()
                            .Text("ABC Company")
                            .Bold().FontSize(17);

                        column.Item().AlignCenter()
                            .Text(
                                $"Payslip for the month of {model.MonthName}, {model.Year}")
                            .FontSize(11);

                        column.Item().PaddingVertical(5).LineHorizontal(1);

                        column.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                PdfDetail(
                                    left,
                                    "Emp No",
                                    model.EmployeeCode.ToString());

                                PdfDetail(left, "Name", model.EmployeeName);
                                PdfDetail(left, "Designation", model.Designation);
                                PdfDetail(left, "Branch", model.BranchName);

                                PdfDetail(
                                    left,
                                    "Date Joining",
                                    PdfDate(model.JoiningDate));

                                PdfDetail(
                                    left,
                                    "Retirement",
                                    PdfDate(model.RetirementDate));

                                PdfDetail(
                                    left,
                                    "Payable Days",
                                    model.PayableDays.ToString("0.##"));
                            });

                            row.RelativeItem().Column(right =>
                            {
                                PdfDetail(right, "PF A/C No", model.PFNumber);
                                PdfDetail(right, "UAN No", model.UANNumber);
                                PdfDetail(right, "Aadhar No", model.AadhaarNumber);
                                PdfDetail(right, "PAN No", model.PANNumber);

                                PdfDetail(
                                    right,
                                    "Birth Date",
                                    PdfDate(model.BirthDate));
                            });
                        });

                        column.Item().PaddingVertical(5).LineHorizontal(1);

                        column.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().AlignCenter()
                                    .Text("Earnings")
                                    .Bold().FontSize(11);

                                PdfAmountRow(
                                    left,
                                    "Basic",
                                    model.BasicSalary);

                                foreach (var item in model.Earnings)
                                {
                                    PdfAmountRow(
                                        left,
                                        item.Name,
                                        item.Amount);
                                }
                            });

                            row.ConstantItem(25);

                            row.RelativeItem().Column(right =>
                            {
                                right.Item().AlignCenter()
                                    .Text("Deductions")
                                    .Bold().FontSize(11);

                                if (model.Deductions.Count > 0)
                                {
                                    foreach (var item in model.Deductions)
                                    {
                                        PdfAmountRow(
                                            right,
                                            item.Name,
                                            item.Amount);
                                    }
                                }
                                else
                                {
                                    PdfAmountRow(
                                        right,
                                        "No Deductions",
                                        0);
                                }
                            });
                        });

                        column.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().PaddingTop(5)
                                    .BorderTop(1).Row(r =>
                                    {
                                        r.RelativeItem()
                                            .Text("Total Earnings").Bold();

                                        r.ConstantItem(85).AlignRight()
                                            .Text(model.GrossSalary.ToString("N2"))
                                            .Bold();
                                    });
                            });

                            row.ConstantItem(25);

                            row.RelativeItem().Column(right =>
                            {
                                right.Item().PaddingTop(5)
                                    .BorderTop(1).Row(r =>
                                    {
                                        r.RelativeItem()
                                            .Text("Total Deductions").Bold();

                                        r.ConstantItem(85).AlignRight()
                                            .Text(model.TotalDeduction.ToString("N2"))
                                            .Bold();
                                    });
                            });
                        });

                        column.Item().PaddingVertical(5).LineHorizontal(1);

                        column.Item()
                            .Text(
                                $"{model.NetSalary:0.##} - {model.NetSalaryInWords}")
                            .Bold().FontSize(10);

                        column.Item().Row(row =>
                        {
                            row.RelativeItem()
                                .Text("Net Salary")
                                .Bold().FontSize(11);

                            row.ConstantItem(140).AlignRight()
                                .Text("₹ " + model.NetSalary.ToString("N2"))
                                .Bold().FontSize(11);
                        });

                        column.Item().PaddingTop(45)
                            .AlignRight()
                            .Text("Secretary Sign").Bold();
                    });
                });
            }).GeneratePdf();
        }

        // =========================================
        // PDF HELPER METHODS
        // =========================================

        private static void PdfDetail(
            ColumnDescriptor column,
            string label,
            string value)
        {
            column.Item().PaddingBottom(3).Row(row =>
            {
                row.RelativeItem(1).Text(label).SemiBold();

                row.RelativeItem(1.5f).Text(
                    ": " + (
                        string.IsNullOrWhiteSpace(value)
                            ? "-"
                            : value));
            });
        }

        private static void PdfAmountRow(
            ColumnDescriptor column,
            string name,
            double amount)
        {
            column.Item().PaddingBottom(3).Row(row =>
            {
                row.RelativeItem().Text(name);

                row.ConstantItem(75).AlignRight()
                    .Text(amount.ToString("N2"));
            });
        }

        private static string PdfDate(DateTime? date)
        {
            return date.HasValue
                ? date.Value.ToString("dd-MM-yyyy")
                : "-";
        }

        private static DateTime? NullablePdfDate(object value)
        {
            return value == DBNull.Value
                ? null
                : Convert.ToDateTime(value);
        }

        private static string PdfNumberToWords(long number)
        {
            if (number == 0)
                return "Zero Only";

            if (number < 0)
                return "Minus " + PdfNumberToWords(Math.Abs(number));

            string[] ones =
            {
                "", "One", "Two", "Three", "Four", "Five",
                "Six", "Seven", "Eight", "Nine", "Ten",
                "Eleven", "Twelve", "Thirteen", "Fourteen",
                "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen"
            };

            string[] tens =
            {
                "", "", "Twenty", "Thirty", "Forty",
                "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"
            };

            string words = "";

            if (number >= 10000000)
            {
                words += PdfNumberToWordsPart(
                    number / 10000000) + " Crore ";

                number %= 10000000;
            }

            if (number >= 100000)
            {
                words += PdfNumberToWordsPart(
                    number / 100000) + " Lakh ";

                number %= 100000;
            }

            if (number >= 1000)
            {
                words += PdfNumberToWordsPart(
                    number / 1000) + " Thousand ";

                number %= 1000;
            }

            if (number >= 100)
            {
                words += ones[number / 100] + " Hundred ";
                number %= 100;
            }

            if (number >= 20)
            {
                words += tens[number / 10] + " ";
                number %= 10;
            }

            if (number > 0)
                words += ones[number] + " ";

            return words.Trim() + " Only";
        }

        private static string PdfNumberToWordsPart(long number)
        {
            return PdfNumberToWords(number)
                .Replace(" Only", "")
                .Trim();
        }

        // =========================================
        // LOGIN CHECK
        // =========================================

        private bool IsLoggedIn()
        {
            return !string.IsNullOrWhiteSpace(
                HttpContext.Session.GetString("LoginId"));
        }

        // =========================================
        // DATABASE VALUE CONVERSION
        // =========================================

        private static string Text(object value)
        {
            return value == DBNull.Value
                ? ""
                : Convert.ToString(value)?.Trim() ?? "";
        }

        // =========================================
        // SQL PARAMETER
        // =========================================

        private static void Add(
            DbCommand cmd,
            string name,
            object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value;
            cmd.Parameters.Add(p);
        }

        // =========================================
        // NUMBER CONVERSION
        // =========================================

        private static double Number(object value)
        {
            return value == DBNull.Value
                ? 0
                : Convert.ToDouble(value);
        }

        // =========================================
        // DATE CONVERSION
        // =========================================

        private static DateTime? NullableDate(object value)
        {
            if (value == DBNull.Value)
                return null;

            return Convert.ToDateTime(value);
        }

        // =========================================
        // FETCH TRANSACTION ROWS
        // =========================================

        private static async Task<List<Dictionary<string, string>>> Rows(
            DbConnection cn,
            string sql,
            int emp,
            DateTime from,
            DateTime to)
        {
            var result =
                new List<Dictionary<string, string>>();

            using var cmd = cn.CreateCommand();

            cmd.CommandText = sql;

            Add(cmd, "@EmpCode", emp);
            Add(cmd, "@FromDate", from);
            Add(cmd, "@ToDate", to);

            using var rd = await cmd.ExecuteReaderAsync();

            while (await rd.ReadAsync())
            {
                var row =
                    new Dictionary<string, string>();

                for (int i = 0; i < rd.FieldCount; i++)
                {
                    object val = rd.GetValue(i);

                    row[rd.GetName(i)] = val == DBNull.Value
                        ? "-"
                        : val is DateTime dt
                            ? dt.ToString("dd-MM-yyyy")
                            : Convert.ToString(val) ?? "-";
                }

                result.Add(row);
            }

            return result;
        }
    }
}
