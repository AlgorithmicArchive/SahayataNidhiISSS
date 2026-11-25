using System;
using System.Collections.Generic;

namespace SahayataNidhi.Models.Entities;

public partial class DistrictTehsilMismatches
{
    public string? Referencenumber { get; set; }

    public string? CorrectDistrict { get; set; }

    public string? WrongDistrict { get; set; }

    public string? CorrectTehsil { get; set; }
}
