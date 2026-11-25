namespace SahayataNidhi.Models
{
    public class CscDashboardDto
    {
        public string District { get; set; } = "N/A";
        public string ReferenceId { get; set; } = string.Empty;
        public string ServiceName { get; set; } = "N/A";
        public DateTime? TxnDate { get; set; }
        public string CscId { get; set; } = string.Empty;
        public string ProductId { get; set; } = string.Empty;
        public string MerchantTxn { get; set; } = string.Empty;
        public DateTime? MerchantTxnDateTime { get; set; }
        public string CscTxn { get; set; } = string.Empty;
        public DateTime? CscTxnDateTime { get; set; }
        public string Status { get; set; } = string.Empty;
        public decimal? Amount { get; set; }
        public decimal? ApplicationFee { get; set; }
        public decimal? CscCharges { get; set; }
        public string Remarks { get; set; } = string.Empty;
    }
}