using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using Renci.SshNet;
using SahayataNidhi.Models.Entities;
using Microsoft.AspNetCore.SignalR;
using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using System.Data;
using System.Text.RegularExpressions;
using System.Text;

namespace SahayataNidhi.Controllers.Officer
{
    public partial class OfficerController : Controller
    {

        private static string EscapeCsv(string? input)
        {
            if (string.IsNullOrEmpty(input))
                return "";
            if (input.Contains(",") || input.Contains("\"") || input.Contains("\n"))
                return $"\"{input.Replace("\"", "\"\"")}\"";
            return input;
        }

    }
}