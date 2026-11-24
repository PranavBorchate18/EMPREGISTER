
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Employee_Management_System.Models
{
    // Main Pay Calculation View Model
    public class PayCalculationViewModel
    {
        public int SelectedYear { get; set; }

        public int SelectedMonth { get; set; }

        // Pay Type:
        // 1 = Monthly Salary
        // 2 = Bonus
        // 3 = Additional Pay
        // 4 = Arrears
        public int SelectedType { get; set; } = 1;

        // dbo.daptsys.Show_Salary_Category: 0 = all pay types, 1 = Monthly Salary only.
        public int ShowSalaryCategory { get; set; } = 0;

        public static readonly Dictionary<int, string> PayTypes = new()
        {
            { 1, "Monthly Salary" },
            { 2, "Bonus" },
            { 3, "Additional Pay" },
            { 4, "Arrears" }
        };

        public double ProfessionalTax { get; set; }

        public List<PayCalculationBranchViewModel> Branches { get; set; }
            = new List<PayCalculationBranchViewModel>();
    }

    // Branch View Model
    public class PayCalculationBranchViewModel
    {
        public int BranchCode { get; set; }

        public string BranchName { get; set; } = "";

        public int EmployeeCount { get; set; }

        public double TotalBasic { get; set; }

        public double TotalAllowance { get; set; }

        public double TotalDeduction { get; set; }

        public double TotalNetSalary { get; set; }
    }

    // Employee Salary Row View Model
    public class EmployeeSalaryRowViewModel
    {
        public int EmployeeCode { get; set; }

        public string EmployeeName { get; set; } = "";

        public string Gender { get; set; } = "";

        public int? GradeCode { get; set; }

        public string GradeName { get; set; } = "";

        public int EmployeeType { get; set; }

        public bool IsPermanent => EmployeeType >= 1 && EmployeeType <= 5;

        public double OriginalBasicSalary { get; set; }

        public double WithoutPayLeaveDays { get; set; }

        public double WithoutPayLeaveAmount { get; set; }

        public double BasicSalary { get; set; }

        public Dictionary<string, double> Allowances { get; set; } = new();

        public double Fda1 { get; set; }

        public double Fda2 { get; set; }

        public double Vda { get; set; }

        // Allowance Type (dbo.allwmast.Allow_Type):
        // 2 = HRA, 3 = DA.
        // Allowance name -> type, only for HRA / DA typed allowances.
        [JsonIgnore]
        public Dictionary<string, int> AllowanceTypes { get; set; }
            = new(StringComparer.OrdinalIgnoreCase);

        // DA coming from allowances marked as type DA
        // which are not already counted as FDA1 / FDA2 / VDA.
        public double OtherDa { get; set; }

        // Total DA = FDA1 + FDA2 + VDA + other DA-type allowances.
        public double Da => Fda1 + Fda2 + Vda + OtherDa;

        public double SubTotal { get; set; }

        public double Hra { get; set; }

        public double CashAllowance { get; set; }

        public double SroAllowance { get; set; }

        public double SpecialPay { get; set; }

        public double TotalAllowance { get; set; }

        public double GrossSalary { get; set; }

        public double TotalSalary => GrossSalary;

        public Dictionary<string, double> Deductions { get; set; } = new();

        public double ProvidentFund { get; set; }

        public double TotalDeduction { get; set; }

        public double NetSalary { get; set; }
    }
}
