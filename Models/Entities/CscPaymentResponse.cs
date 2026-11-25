using System;
using System.Collections.Generic;

namespace SahayataNidhi.Models.Entities;

public partial class CscPaymentResponse
{
    public long Id { get; set; }

    public string? RefNo { get; set; }

    public string? Param1 { get; set; }

    public string CscTxn { get; set; } = null!;

    public string? MerchantTxn { get; set; }

    public string? MerchantId { get; set; }

    public string? MerchantTxnDateTime { get; set; }

    public string? CscId { get; set; }

    public string? ProductId { get; set; }

    public string? ProductName { get; set; }

    public string? TxnAmount { get; set; }

    public string? StatusMessage { get; set; }

    public string? TxnStatusMessage { get; set; }

    public string? TxnStatus { get; set; }

    public string? CrBy { get; set; }

    public DateTime? CrDate { get; set; }

    public string? ReversalReference { get; set; }

    public string? ReversalResponse { get; set; }

    public string? RefundStatus { get; set; }

    public string? RefundReference { get; set; }

    public string? RefundRefId { get; set; }

    public string? ServiceType { get; set; }

    public string? RegType { get; set; }

    public string? Applicationno { get; set; }

    public string? Userid { get; set; }

    public bool? Flag { get; set; }

    public string? Payid { get; set; }
}
