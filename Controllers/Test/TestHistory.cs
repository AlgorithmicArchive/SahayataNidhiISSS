using System.Globalization;
using SahayataNidhi.Models.Test;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>Writes movement-history rows to actionhistory_test (same fields the real InsertHistory uses).</summary>
    internal static class TestHistory
    {
        public static void Add(TestDbContext tdb, string referenceNumber, string actionTaker, string actionTaken,
            string? locationLevel, int? locationValue, string? remarks)
        {
            tdb.ActionhistoryTest.Add(new ActionhistoryTest
            {
                Referencenumber = referenceNumber,
                Actiontaker = actionTaker,
                Actiontaken = actionTaken,
                Locationlevel = locationLevel,
                Locationvalue = locationValue,
                Remarks = remarks ?? "",
                Actiontakendate = DateTime.Now.ToString("dd MMM yyyy hh:mm:ss tt", CultureInfo.InvariantCulture)
            });
        }
    }
}
