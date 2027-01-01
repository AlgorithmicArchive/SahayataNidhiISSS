namespace SahayataNidhi.Models.Test;

/// <summary>
/// Row of the test sandbox table <c>citizen_applications_test</c> (see Migration_TestApplications.sql).
/// Same shape as CitizenApplications, minus the corrigendum navigation.
/// </summary>
public partial class CitizenApplicationsTest
{
    public string Referencenumber { get; set; } = null!;
    public string? Referencenumberalphanumeric { get; set; }
    public int CitizenId { get; set; }
    public int Serviceid { get; set; }
    public string? Districtuidforbank { get; set; }
    public string? Formdetails { get; set; }
    public string? Workflow { get; set; }
    public string? Additionaldetails { get; set; }
    public int? Currentplayer { get; set; }
    public string? Status { get; set; }
    public string? Datatype { get; set; }
    public string? CreatedAt { get; set; }
    public long? ApplId { get; set; }
    public string? FormdetailsFlat { get; set; }
    public string? LatestWfStatus { get; set; }
    public string? LatestWfDesignation { get; set; }
    public string? LatestWfCompletedAt { get; set; }
    public int? Division { get; set; }
    public string? WorkflowMap { get; set; }
}
