using System;
using System.Collections.Generic;

namespace SahayataNidhi.Models.Entities;

public partial class CscPaymentRequest
{
    public long Id { get; set; }

    public string RefNo { get; set; } = null!;

    public string? CscId { get; set; }

    public string? MerchantId { get; set; }

    public string MerchantTxn { get; set; } = null!;

    public DateTime? MerchantTxnDateTime { get; set; }

    public string? AmountParameter { get; set; }

    public string? TxnMode { get; set; }

    public string? TxnType { get; set; }

    public string? MerchantReceiptNo { get; set; }

    public decimal? CscShareAmount { get; set; }

    public string? Currency { get; set; }

    public string? ServiceType { get; set; }

    public string? ProductId { get; set; }

    public decimal? TxnAmount { get; set; }

    public decimal? Cscservicecharges { get; set; }

    public string? TxnStatusMessage { get; set; }

    public string? TxnStatus { get; set; }

    public string? CrBy { get; set; }

    public DateTime? CrDate { get; set; }

    public string? StateCode { get; set; }

    public string? District { get; set; }

    public string? Applicationno { get; set; }

    public string? CscTxn { get; set; }

    public string? ConsumerCode { get; set; }

    public string? Name { get; set; }

    public string? Accounttype { get; set; }

    public string? RegType { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public string? AccountNo { get; set; }
}
