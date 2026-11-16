
using System;
using System.Collections.Generic;

namespace Employee_Management_System.Models
{
    public class ConsolidatedSalarySlipViewModel
    {
        // EMPLOYEE AND PERIOD
        public int EmployeeCode { get; set; }

        public string EmployeeName { get; set; } = "";
        public string Designation { get; set; } = "";
        public string BranchName { get; set; } = "";

        public DateTime? JoiningDate { get; set; }
        public DateTime? RetirementDate { get; set; }
        public DateTime? BirthDate { get; set; }

        public string PFNumber { get; set; } = "";
        public string UANNumber { get; set; } = "";
        public string PANNumber { get; set; } = "";
        public string AadhaarNumber { get; set; } = "";

        public DateTime FromDate { get; set; }
        public DateTime ToDate { get; set; }

        // CONSOLIDATED SALARY
        public double OriginalBasicSalary { get; set; }
        public double BasicSalary { get; set; }
        public double DA { get; set; }
        public double HRA { get; set; }

        public double TotalAllowance { get; set; }
        public double GrossSalary { get; set; }

        public double TotalDeduction { get; set; }
        public double NetSalary { get; set; }

        // PAYABLE DAYS
        public double TotalMonthDays { get; set; }
        public double PayableDays { get; set; }
        public double WithoutPayLeaveDays { get; set; }

        // COMPONENT DETAILS
        public List<SalarySlipComponentViewModel> Earnings { get; set; } = new();

        public List<SalarySlipComponentViewModel> Deductions { get; set; } = new();

        // PDF DISPLAY
        public string PeriodName { get; set; } = "";
        public string NetSalaryInWords { get; set; } = "";
        public string Message { get; set; } = "";
    }
}
