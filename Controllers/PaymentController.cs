using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.WebUtilities;
using System.Data;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;
using SahayataNidhi.Models;
using SahayataNidhi.Models.Entities;
using SahayataNidhi.Services;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace SahayataNidhi.Controllers
{
    [Authorize(Roles = "Kios Operator,CSC Viewer")]
    [ApiController]
    [Route("api/[controller]")]
    public class PaymentController(
        BridgePgService pg,
        IOptions<CscPaymentOptions> opt,
        ILogger<PaymentController> logger,
        SwdjkContext dbContext,
        PdfService pdfService) : ControllerBase
    {
        private readonly BridgePgService _pg = pg;
        private readonly CscPaymentOptions _opt = opt.Value;
        private readonly SwdjkContext _dbContext = dbContext;
        private readonly ILogger<PaymentController> _logger = logger;
        private readonly PdfService _pdfService = pdfService;

        // ========================================================================
        // Helper: Standard sanitizer for single-value fields
        // ========================================================================
        private static string Clean(string? s) =>
            string.IsNullOrWhiteSpace(s) ? "NA" : s.Replace("|", "").Replace("!", "").Trim();

        // ========================================================================
        // Helper: Safe sanitizer for param2/param4 — preserves '!' delimiter
        // ========================================================================
        private static string ParamSafe(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "NA";
            return new string(value
                .Where(c => !char.IsControl(c) && c != '|')
                .ToArray()).Trim();
        }

        // ========================================================================
        // ResolveCscIdAsync: Returns (cscId, null) for Kios Operators,
        // (null, null) for CSC Viewers
        // ========================================================================
        private async Task<(string? CscId, IActionResult? Error)> ResolveCscIdAsync()
        {
            if (User.Identity?.IsAuthenticated != true)
                return (null, Unauthorized());

            // 🌟 CSC Viewers don't have a personal CSC ID
            if (User.IsInRole("CSC Viewer"))
            {
                return (null, null);
            }

            var userIdClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(userIdClaim, out int userId))
            {
                _logger.LogWarning("CSC ID resolution failed: missing or invalid NameIdentifier claim.");
                return (null, Unauthorized(new { status = false, message = "User is not authenticated." }));
            }

            var additionalDetailsJson = await _dbContext.Users
                .Where(u => u.Userid == userId)
                .Select(u => u.Additionaldetails)
                .FirstOrDefaultAsync();

            if (string.IsNullOrWhiteSpace(additionalDetailsJson))
            {
                _logger.LogWarning("CSC ID resolution failed: AdditionalDetails empty for user {UserId}", userId);
                return (null, BadRequest(new { status = false, message = "CSC profile is not configured. Please contact support." }));
            }

            string? cscIdFromDb = null;
            try
            {
                using var doc = JsonDocument.Parse(additionalDetailsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (string.Equals(prop.Name, "csc_id", StringComparison.OrdinalIgnoreCase))
                        {
                            cscIdFromDb = prop.Value.ValueKind == JsonValueKind.String
                                ? prop.Value.GetString()
                                : prop.Value.ToString();
                            break;
                        }
                    }
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                _logger.LogError(ex, "CSC ID resolution failed: invalid AdditionalDetails JSON for user {UserId}", userId);
                return (null, BadRequest(new { status = false, message = "CSC profile is invalid. Please contact support." }));
            }

            if (string.IsNullOrWhiteSpace(cscIdFromDb))
            {
                _logger.LogWarning("CSC ID resolution failed: no csc_id in AdditionalDetails for user {UserId}", userId);
                return (null, BadRequest(new { status = false, message = "CSC ID is not linked to your account. Please contact support." }));
            }

            return (Clean(cscIdFromDb), null);
        }

        // ========================================================================
        // CanAccessApplicationAsync: ONLY Kios Operators may initiate payments
        // ========================================================================
        private Task<bool> CanAccessApplicationAsync(CitizenApplications application) =>
            Task.FromResult(User.IsInRole("Kios Operator"));

        // ========================================================================
        // CanReconcilePayment: Viewers may reconcile anything; operators only
        // their own csc_id
        // ========================================================================
        private bool CanReconcilePayment(string? userCscId, string? paymentCscId)
        {
            if (User.IsInRole("CSC Viewer"))
                return true;

            if (string.IsNullOrEmpty(userCscId) || string.IsNullOrEmpty(paymentCscId))
                return false;

            return string.Equals(userCscId, paymentCscId, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ValidReference(string reference) =>
            !string.IsNullOrWhiteSpace(reference) && reference.Length <= 100 &&
            !reference.Any(c => char.IsControl(c) || "|=<>\"'".Contains(c));

        private static int ParseWholeAmount(string value, string field)
        {
            if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ||
                n < 0 || n > int.MaxValue || n != decimal.Truncate(n))
                throw new InvalidOperationException($"Invalid whole-rupee amount: {field}.");
            return (int)n;
        }

        // ========================================================================
        // ReadApplicationDetails
        // ========================================================================
        private static (int amount, string email, string name, string parentage,
            string mobile, string address, string tehsil, string village)
            ReadApplicationDetails(CitizenApplications application)
        {
            var form = JsonConvert.DeserializeObject<JObject>(application.Formdetails ?? "{}") ?? new JObject();
            string? Field(string name)
            {
                string? v = FormJsonHelper.FindFieldRecursively(form, name)?["value"]?.ToString()?.Trim();
                return string.IsNullOrWhiteSpace(v) || v == "NA" ? null : v;
            }

            int amount = ParseWholeAmount(Field("ServiceAmount") ?? Field("TotalAmount") ?? "0", "application fee");

            return (
                amount,
                Field("Email") ?? Field("EmailId") ?? "NA",
                Field("ApplicantName") ?? Field("Name") ?? "NA",
                Field("Parentage") ?? Field("FatherName") ?? Field("GuardianName") ?? "NA",
                Field("MobileNumber") ?? Field("Mobile") ?? Field("Phone") ?? "NA",
                Field("PresentAddress") ?? Field("Address") ?? "NA",
                Field("Tehsil") ?? "NA",
                Field("Village") ?? "NA"
            );
        }

        // ========================================================================
        // SOP Step 01: Generate Merchant Transaction ID (23 characters)
        // Format: SW + 14 timestamp digits (yyyyMMddHHmmss) + 7 secure random digits
        // ========================================================================
        private static string GenerateMerchantTransactionId()
        {
            int randomNumber = RandomNumberGenerator.GetInt32(0, 10_000_000);
            return "SW" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)
                       + randomNumber.ToString("D7", CultureInfo.InvariantCulture);
        }

        private async Task<(string finalMessage, string payUrl)> CreateUniquePaymentAsync(
            CscPaymentRequest paymentRequest,
            Func<string, string> createEncryptedMessage)
        {
            const int maxAttempts = 20;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                // SOP Step 01: Generate 23-char merchant transaction ID
                string merchantTxn = GenerateMerchantTransactionId();

                paymentRequest.MerchantTxn = merchantTxn;
                paymentRequest.MerchantReceiptNo = merchantTxn;
                paymentRequest.MerchantTxnDateTime = DateTime.Now;
                paymentRequest.CrDate = DateTime.Now;

                string encryptedMessage = createEncryptedMessage(merchantTxn);

                if (string.IsNullOrWhiteSpace(encryptedMessage))
                    throw new InvalidOperationException("CSC encryption returned no message.");

                string finalMessage = $"{_opt.MerchantId}|{encryptedMessage}";
                string payUrl = _pg.CreatePayUrl();

                _dbContext.CscPaymentRequest.Add(paymentRequest);
                try
                {
                    await _dbContext.SaveChangesAsync();
                    return (finalMessage, payUrl);
                }
                catch (DbUpdateException ex) when (
                    ex.GetBaseException() is Npgsql.PostgresException pgEx &&
                    pgEx.SqlState == "23505")
                {
                    _dbContext.Entry(paymentRequest).State = EntityState.Detached;
                    bool duplicateId = await _dbContext.CscPaymentRequest.AsNoTracking().AnyAsync(r => r.MerchantTxn == merchantTxn);
                    if (!duplicateId) throw;
                    _logger.LogWarning("Merchant transaction ID collision; generating a new ID. Attempt {Attempt}", attempt);
                }
            }
            throw new InvalidOperationException("Unable to reserve a unique merchant transaction ID. No payment message was returned.");
        }

        [HttpPost("initiate")]
        public Task<IActionResult> InitiatePayment([FromBody] PaymentInitiateRequest request) =>
            InitiateCoreAsync(request.ReferenceNumber, request.Amount);

        [HttpPost("initiate-from-ref")]
        public Task<IActionResult> InitiatePaymentFromRef([FromBody] PaymentInitiateFromRefRequest request) =>
            InitiateCoreAsync(request.ReferenceNumber, null);

        private async Task<IActionResult> InitiateCoreAsync(string? reference, string? requestedAmount)
        {
            string referenceNumber = reference?.Trim() ?? "";
            if (!ValidReference(referenceNumber))
                return BadRequest(new { status = false, message = "Valid Reference Number is required." });

            try
            {
                var (cscId, error) = await ResolveCscIdAsync();
                if (error != null) return error;

                // 🌟 Defensive guard: Kios Operators must have a valid csc_id to initiate
                if (string.IsNullOrEmpty(cscId))
                    return Ok(new { status = false, message = "CSC ID not available for payment initiation." });

                var application = await _dbContext.CitizenApplications.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber);
                if (application == null) return NotFound(new { status = false, message = "Application not found." });
                if (!await CanAccessApplicationAsync(application)) return Forbid();

                var existing = await ActiveAttemptAsync(referenceNumber);
                if (existing != null) return ActiveAttemptResult(existing);
                if (application.Status != "Incomplete")
                    return Conflict(new { status = false, message = "Application is not eligible for payment." });

                string? serviceName = await _dbContext.Services.AsNoTracking()
                    .Where(s => s.Serviceid == application.Serviceid)
                    .Select(s => s.Servicename).FirstOrDefaultAsync();
                if (string.IsNullOrWhiteSpace(serviceName))
                    return BadRequest(new { status = false, message = "Application service not configured." });

                var (amountInt, emailId, name, parentage, mobile, address, tehsil, village) =
                    ReadApplicationDetails(application);

                if (!string.IsNullOrWhiteSpace(requestedAmount) &&
                    (!decimal.TryParse(requestedAmount, NumberStyles.Number, CultureInfo.InvariantCulture, out var clientAmount) ||
                     (clientAmount != 0 && clientAmount != amountInt)))
                    return BadRequest(new { status = false, message = "Application amount differs from the stored amount." });

                int productAmountInt = ParseWholeAmount(_opt.ProductAmount ?? "", "ProductAmount");
                int total = checked(amountInt + productAmountInt);
                if (total <= 0) throw new InvalidOperationException("Payment amount must be positive.");

                // Legacy uses integer format (e.g., "550"), not decimal ("550.00")
                string txnAmount = total.ToString(CultureInfo.InvariantCulture);

                // ====================================================================
                // 🌟 Build param2, param3, param4 from application data
                // ====================================================================
                string param2 = ParamSafe($"{name}!{parentage}!{mobile}!{serviceName}");
                string param3 = referenceNumber;
                string param4 = ParamSafe($"{address}!{tehsil}!{village}");

                _logger.LogInformation(
                    "CSC payload params — Ref: {Ref}, Param2: {P2}, Param3: {P3}, Param4: {P4}",
                    referenceNumber, param2, param3, param4);

                var paymentRequest = new CscPaymentRequest
                {
                    RefNo = referenceNumber,
                    CscId = cscId!,
                    MerchantId = _opt.MerchantId,
                    MerchantTxn = string.Empty,
                    MerchantTxnDateTime = default,
                    TxnMode = "D",
                    TxnType = "P",
                    MerchantReceiptNo = string.Empty,
                    CscShareAmount = 0,
                    Currency = "INR",
                    ServiceType = serviceName,
                    ProductId = _opt.ProductId,
                    TxnAmount = total,
                    Cscservicecharges = productAmountInt,
                    Applicationno = referenceNumber,
                    CrDate = default,
                    TxnStatus = "PENDING"
                };

                var (finalMessage, payUrl) = await CreateUniquePaymentAsync(paymentRequest,
                    (merchantTxn) => _pg.CreatePgData(
                        cscId: cscId!, txnAmount: txnAmount,
                        merchantReceiptNo: merchantTxn, productId: _opt.ProductId,
                        productName: _opt.ProductName, regNo: referenceNumber,
                        param2: param2,
                        param3: param3,
                        param4: param4,
                        serviceName: serviceName,
                        cscShareAmount: "0", emailId: emailId));

                _logger.LogInformation("CSC payment reserved: {Txn}", paymentRequest.MerchantTxn);
                return Ok(new
                {
                    status = true,
                    url = payUrl,
                    message = finalMessage,
                    referenceNumber,
                    merchantTxn = paymentRequest.MerchantTxn
                });
            }
            catch (DbUpdateException ex) when (
                ex.GetBaseException() is Npgsql.PostgresException pgEx &&
                pgEx.SqlState == "23505")
            {
                var existing = await ActiveAttemptAsync(referenceNumber);
                if (existing != null) return ActiveAttemptResult(existing);
                _logger.LogError(ex, "Payment reservation constraint failed.");
                return StatusCode(500, new { status = false, message = "Payment reservation failed." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Payment initiation failed.");
                return StatusCode(500, new { status = false, message = "Unable to start payment. Please contact support if the issue persists." });
            }
        }

        // ========================================================================
        // ActiveAttemptAsync: Only blocks retry if the LATEST attempt is open
        // ========================================================================
        private async Task<CscPaymentRequest?> ActiveAttemptAsync(string reference)
        {
            var latest = await _dbContext.CscPaymentRequest.AsNoTracking()
                .Where(r => r.Applicationno == reference)
                .OrderByDescending(r => r.CrDate)
                .ThenByDescending(r => r.Id)
                .FirstOrDefaultAsync();

            return latest != null && (latest.TxnStatus == "PENDING" || latest.TxnStatus == "SUCCESS")
                ? latest
                : null;
        }

        private IActionResult ActiveAttemptResult(CscPaymentRequest existing) =>
            Conflict(new
            {
                status = false,
                txnStatus = existing.TxnStatus,
                message = existing.TxnStatus == "SUCCESS" ? "Payment already completed." :
                    "A payment is already pending. Reconcile it before retrying."
            });

        private static bool IsTerminal(string status) => status is "100" or "101" or "102" or "103";

        private static bool MatchesPayment(CscPaymentRequest payment, Dictionary<string, string> d, bool callback)
        {
            string Get(string k) => d.TryGetValue(k, out var v) ? v : "";
            return Get("merchant_txn") == payment.MerchantTxn &&
                Get("merchant_id") == payment.MerchantId && Get("csc_id") == payment.CscId &&
                Get("product_id") == payment.ProductId && Get("txn_mode") == "D" &&
                decimal.TryParse(Get("txn_amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) &&
                payment.TxnAmount.HasValue && amount == payment.TxnAmount.Value &&
                (!callback || (Get("param_1") == payment.Applicationno && Get("txn_type") == "P" &&
                    Get("merchant_receipt_no") == payment.MerchantReceiptNo)) &&
                (Get("txn_status") != "100" || (!string.IsNullOrWhiteSpace(Get("csc_txn")) && Get("csc_txn") != "N" &&
                    (callback || string.Equals(Get("response_status"), "Success", StringComparison.OrdinalIgnoreCase))));
        }

        [AllowAnonymous]
        [HttpPost("response")]
        [IgnoreAntiforgeryToken]
        public async Task<IActionResult> PaymentResponse()
        {
            try
            {
                if (!Request.HasFormContentType)
                    return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, "error", "invalid_request"));

                var form = await Request.ReadFormAsync();
                if (!form.TryGetValue("bridgeResponseMessage", out var values) || values.Count != 1 || string.IsNullOrWhiteSpace(values[0]))
                    return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, "error", "missing_data"));

                var d = _pg.DecryptResponse(values[0]!);
                string Get(string k) => d.TryGetValue(k, out var v) ? v : "";

                string callbackMerchantTxn = Get("merchant_txn");
                var payment = await _dbContext.CscPaymentRequest.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.MerchantTxn == callbackMerchantTxn);

                if (payment == null || Get("merchant_id") != payment.MerchantId)
                    return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, "error", "unknown_transaction"));

                string finalStatus = payment.TxnStatus ?? "PENDING";

                if (finalStatus == "PENDING")
                {
                    try
                    {
                        string confirmed = await _pg.TransactionStatusAsync(payment.MerchantTxn, "N", HttpContext.RequestAborted);
                        var statusData = BridgePgService.ParsePipeResponse(confirmed);
                        if (MatchesPayment(payment, statusData, false) &&
                            statusData.TryGetValue("txn_status", out var confirmedCode) && IsTerminal(confirmedCode))
                        {
                            finalStatus = await ApplyVerifiedResultAsync(payment.MerchantTxn, statusData, false);
                        }
                    }
                    catch (CscApiException ex) when (ex.ResponseCode == "905" || ex.ResponseCode == "808" || ex.ResponseCode == "809")
                    {
                        var pendingPayment = await _dbContext.CscPaymentRequest.FirstAsync(r => r.Id == payment.Id);
                        pendingPayment.TxnStatus = "FAILED";
                        pendingPayment.TxnStatusMessage = $"CSC Error {ex.ResponseCode}: {ex.Message}";
                        pendingPayment.UpdatedAt = BridgePgService.NowIst();
                        await _dbContext.SaveChangesAsync();
                        finalStatus = "FAILED";
                    }
                }

                string appRef = payment.Applicationno ?? string.Empty;

                if (finalStatus == "SUCCESS")
                    return Redirect(QueryHelpers.AddQueryString(_opt.FrontendSuccessUrl, "ref", appRef));
                if (finalStatus == "FAILED")
                    return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, "ref", appRef));

                return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, new Dictionary<string, string?>
                {
                    ["ref"] = appRef,
                    ["status"] = "PENDING"
                }));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "CSC callback could not be verified or processed.");
                return Redirect(QueryHelpers.AddQueryString(_opt.FrontendFailureUrl, new Dictionary<string, string?>
                {
                    ["status"] = "UNKNOWN",
                    ["error"] = "verification_required"
                }));
            }
        }

        // ========================================================================
        // Reconcile: SOP-compliant, Viewer-aware, IDEMPOTENT
        // ========================================================================
        [HttpPost("reconcile")]
        public async Task<IActionResult> Reconcile([FromBody] ReconcileRequest request)
        {
            // 1. Validate input
            if (string.IsNullOrWhiteSpace(request.ReferenceNumber))
                return BadRequest(new { status = false, message = "Reference Number is required." });
            string referenceNumber = Clean(request.ReferenceNumber);

            try
            {
                // 2. Resolve caller identity (null csc_id for CSC Viewers is fine)
                var (userCscId, cscIdError) = await ResolveCscIdAsync();
                if (cscIdError != null) return cscIdError;

                // 3. Find payment record — TRACKED from the start (no re-fetch later)
                var payment = await _dbContext.CscPaymentRequest
                    .Where(r => r.Applicationno == referenceNumber)
                    .OrderByDescending(r => r.CrDate)
                    .ThenByDescending(r => r.Id)
                    .FirstOrDefaultAsync();

                if (payment == null)
                    return Ok(new { status = false, message = "No payment attempt found for this application." });

                // Authoritative CSC ID for audit = the one on the payment record
                string cscIdForAudit = payment.CscId ?? userCscId ?? _opt.TestCscId;

                // 4. Scope check: Kiosk Operators may only reconcile their own CSC ID
                if (User.IsInRole("Kios Operator"))
                {
                    if (string.IsNullOrEmpty(userCscId) ||
                        !string.Equals(userCscId, payment.CscId, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning(
                            "Reconcile denied: operator csc_id {User} does not own payment csc_id {Payment} for Ref {Ref}.",
                            userCscId, payment.CscId, referenceNumber);
                        return Forbid();
                    }
                }

                // 5. Idempotency: if already final, return current status
                if (payment.TxnStatus is "SUCCESS" or "FAILED")
                {
                    return Ok(new
                    {
                        status = true,
                        alreadyFinal = true,
                        txnStatus = payment.TxnStatus,
                        cscTxn = payment.CscTxn,
                        message = $"Transaction is already {payment.TxnStatus}."
                    });
                }

                // 6. Query CSC gateway and dispatch to the right handler
                string gatewayResponse;
                try
                {
                    gatewayResponse = _pg.TransactionStatus(payment.MerchantTxn, "N");
                }
                catch (CscApiException ex) when (IsUntraceableError(ex.ResponseCode))
                {
                    // SOP: 905/808/809 = failed enquiry. Keep PENDING, verify financial outcome.
                    return await HandleGatewayExceptionAsync(payment, referenceNumber, cscIdForAudit, ex.ResponseCode, ex.Message);
                }

                // 7. XML = API-level error (901-905, 907, 912); pipe = decrypted success payload
                return gatewayResponse.StartsWith("<?xml")
                    ? await HandleXmlErrorResponseAsync(payment, referenceNumber, cscIdForAudit, gatewayResponse)
                    : await HandlePipeSuccessResponseAsync(payment, referenceNumber, cscIdForAudit, gatewayResponse);
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is Npgsql.PostgresException pg && pg.SqlState == "23505")
            {
                // 🌟 Idempotent: another reconcile/callback already recorded this exact outcome.
                _logger.LogInformation("Reconcile already recorded for MerchantTxn {Txn}; treating as idempotent.", request.ReferenceNumber);
                return Ok(new
                {
                    status = true,
                    reconciled = false,
                    txnStatus = "PENDING",
                    message = "Status already recorded. No duplicate entry created."
                });
            }
            catch (DbUpdateException ex)
            {
                var inner = ex.GetBaseException();
                _logger.LogError(ex, "Reconcile DB save failed for Ref {Ref}: {Inner}", request.ReferenceNumber, inner.Message);
                return StatusCode(500, new
                {
                    status = false,
                    message = $"Reconcile DB error: {inner.GetType().Name}: {inner.Message}"
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Reconciliation failed for Ref: {RefNo}", request.ReferenceNumber);
                return StatusCode(500, new
                {
                    status = false,
                    message = $"Reconciliation failed: {ex.GetType().Name}: {ex.Message}"
                });
            }
        }

        // ============================================================================
        // Helpers
        // ============================================================================

        private static bool IsUntraceableError(string responseCode) =>
            responseCode is "905" or "808" or "809";

        /// <summary>
        /// Idempotency guard: skip insert if an audit row for this (merchant_txn, txn_status) already exists.
        /// </summary>
        private async Task<bool> ResponseAlreadyRecordedAsync(string merchantTxn, string txnStatus) =>
            await _dbContext.CscPaymentResponse.AnyAsync(
                r => r.MerchantTxn == merchantTxn && r.TxnStatus == txnStatus);

        /// <summary>
        /// Safe save: swallows 23505 (unique-key) so a duplicate audit insert is idempotent.
        /// </summary>
        private async Task SaveChangesSafelyAsync(string merchantTxn)
        {
            try
            {
                await _dbContext.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is Npgsql.PostgresException pg && pg.SqlState == "23505")
            {
                _logger.LogInformation("Idempotent skip: duplicate audit row for MerchantTxn {Txn}.", merchantTxn);
            }
        }

        /// <summary>
        /// Handles CscApiException thrown by BridgePgService for 905/808/809.
        /// Sets status to FAILED to allow retry (per business requirement).
        /// </summary>
        private async Task<IActionResult> HandleGatewayExceptionAsync(
            CscPaymentRequest payment, string referenceNumber, string cscIdForAudit,
            string responseCode, string responseMessage)
        {
            // Set status to FAILED for 905 so Retry button appears
            payment.TxnStatus = "FAILED";
            payment.ErrorCode = responseCode;
            payment.ErrorMessage = responseMessage;
            payment.TxnStatusMessage = $"CSC Error {responseCode}: {responseMessage}";
            payment.UpdatedAt = DateTime.Now;

            if (!await ResponseAlreadyRecordedAsync(payment.MerchantTxn, responseCode))
            {
                _dbContext.CscPaymentResponse.Add(BuildErrorResponse(
                    referenceNumber, payment, cscIdForAudit, responseCode, responseMessage));
            }

            await SaveChangesSafelyAsync(payment.MerchantTxn);

            return Ok(new
            {
                status = true,
                reconciled = true,
                txnStatus = "FAILED",
                paymentStatus = "FAILED",
                message = $"CSC Error {responseCode}: {responseMessage}. Payment marked as failed. You can now retry."
            });
        }

        /// <summary>
        /// Handles XML error responses (901-905, 907, 912).
        /// 905 marks as FAILED. Other errors stay PENDING.
        /// </summary>
        private async Task<IActionResult> HandleXmlErrorResponseAsync(
            CscPaymentRequest payment, string referenceNumber, string cscIdForAudit,
            string xmlResponse)
        {
            var doc = System.Xml.Linq.XDocument.Parse(xmlResponse);
            string responseCode = doc.Root?.Element("response_code")?.Value ?? "UNKNOWN";
            string responseMessage = doc.Root?.Element("response_message")?.Value ?? "No message";
            string responseDate = doc.Root?.Element("response_date")?.Value ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            payment.ErrorCode = responseCode;
            payment.UpdatedAt = DateTime.Now;

            // 905 marks as FAILED. Other errors (901, 902, etc.) stay PENDING.
            if (responseCode == "905")
            {
                payment.TxnStatus = "FAILED";
                payment.TxnStatusMessage = $"CSC Error {responseCode}: {responseMessage}";
            }
            else
            {
                payment.TxnStatusMessage = $"API Error {responseCode}: {responseMessage}";
                // TxnStatus remains "PENDING" for other API errors
            }

            if (!await ResponseAlreadyRecordedAsync(payment.MerchantTxn, responseCode))
            {
                _dbContext.CscPaymentResponse.Add(new CscPaymentResponse
                {
                    RefNo = referenceNumber,
                    CscTxn = "N",
                    MerchantTxn = payment.MerchantTxn,
                    MerchantId = _opt.MerchantId,
                    MerchantTxnDateTime = responseDate,
                    CscId = cscIdForAudit,
                    TxnStatus = responseCode,
                    TxnStatusMessage = responseMessage,
                    StatusMessage = responseMessage,
                    CrDate = DateTime.Now,
                    Applicationno = referenceNumber,
                    Flag = false
                });
            }

            await SaveChangesSafelyAsync(payment.MerchantTxn);

            string message = responseCode == "905"
                ? "CSC Error 905: Transaction not traceable. Marked as failed. You can now retry."
                : $"API Error {responseCode}. Payment status unconfirmed. Keep pending.";

            return Ok(new
            {
                status = true,
                reconciled = responseCode == "905",
                txnStatus = responseCode == "905" ? "FAILED" : "PENDING",
                paymentStatus = responseCode == "905" ? "FAILED" : "PENDING",
                message
            });
        }
        private async Task<IActionResult> HandlePipeSuccessResponseAsync(
            CscPaymentRequest payment, string referenceNumber, string cscIdForAudit,
            string pipeResponse)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in pipeResponse.Split('|'))
            {
                int i = pair.IndexOf('=');
                if (i < 0) continue;
                d[pair.Substring(0, i).Trim()] = pair.Substring(i + 1).Trim();
            }

            string Get(string k) => d.TryGetValue(k, out var v) ? v : "";

            // 🌟 Parse once, reuse everywhere — fixes the 'amt' shadowing compile error
            string txnStatus = Get("txn_status") ?? "000";
            string cscTxn = Get("csc_txn") ?? "N";
            string txnAmount = Get("txn_amount") ?? "0";
            string creationDate = Get("creation_date") ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string responseStatus = Get("response_status") ?? "Unknown";
            string merchantId = Get("merchant_id") ?? _opt.MerchantId;
            string productId = Get("product_id") ?? payment.ProductId ?? "NA";
            string productName = Get("product_name") ?? "NA";
            string txnStatusMessage = Get("txn_status_message") ?? "NA";
            string param1 = Get("param_1") ?? referenceNumber;

            decimal txnAmountDecimal = decimal.TryParse(txnAmount, out var amt) ? amt : 0;

            // Apply SOP Step 11 Final Decision Matrix
            ApplyTxnStatusDecision(payment, txnStatus, cscTxn, txnStatusMessage);

            // Generate acknowledgement on success (updates application.Status to "Initiated")
            if (txnStatus == "100")
            {
                await TryGenerateAcknowledgementAsync(payment, referenceNumber, txnAmountDecimal, cscTxn, creationDate);
            }

            // Save audit response — idempotent per SOP
            if (!await ResponseAlreadyRecordedAsync(payment.MerchantTxn, txnStatus))
            {
                _dbContext.CscPaymentResponse.Add(new CscPaymentResponse
                {
                    RefNo = referenceNumber,
                    Param1 = param1,
                    CscTxn = cscTxn,
                    MerchantTxn = payment.MerchantTxn,
                    MerchantId = merchantId,
                    MerchantTxnDateTime = creationDate,
                    CscId = cscIdForAudit,
                    ProductId = productId,
                    ProductName = productName,
                    TxnAmount = txnAmountDecimal.ToString(),
                    StatusMessage = responseStatus,
                    TxnStatusMessage = txnStatusMessage,
                    TxnStatus = txnStatus,
                    CrDate = DateTime.Now,
                    Applicationno = referenceNumber,
                    Flag = txnStatus == "100"
                });
            }

            await SaveChangesSafelyAsync(payment.MerchantTxn);

            string? paymentStatus = payment.TxnStatus;
            string appStatus = paymentStatus == "SUCCESS" ? "Initiated" : "Incomplete";
            string message = paymentStatus switch
            {
                "SUCCESS" => "Payment confirmed successful.",
                "FAILED" => "Payment confirmed failed. Safe to retry.",
                _ => "Payment status unconfirmed. Retain pending."
            };

            return Ok(new
            {
                status = true,
                reconciled = true,
                txnStatus,
                paymentStatus,
                cscTxn,
                txnAmount,
                creationDate,
                applicationStatus = appStatus,
                message
            });
        }

        /// <summary>
        /// SOP Step 11 Final Decision Matrix.
        /// </summary>
        private static void ApplyTxnStatusDecision(
            CscPaymentRequest payment, string txnStatus, string cscTxn, string txnStatusMessage)
        {
            payment.UpdatedAt = DateTime.Now;

            switch (txnStatus)
            {
                case "100": // ✅ SUCCESS — generate receipt
                    payment.TxnStatus = "SUCCESS";
                    payment.CscTxn = cscTxn;
                    payment.TxnStatusMessage = "Success";
                    break;

                case "101":
                case "102":
                case "103": // ❌ VERIFIED FAILED — allow fresh payment with new ID
                    payment.TxnStatus = "FAILED";
                    payment.CscTxn = cscTxn;
                    payment.TxnStatusMessage = $"Failed: {txnStatus}";
                    break;

                case "106":
                case "000": // ⏳ DROPPED/UNKNOWN — retain pending; verify
                    payment.TxnStatusMessage = $"Dropped/Unknown status: {txnStatus}. Retain pending.";
                    // TxnStatus remains "PENDING"
                    break;

                default: // ⚠️ Unrecognized — keep pending per SOP
                    payment.TxnStatusMessage = $"Unrecognized txn_status: {txnStatus}";
                    break;
            }
        }

        /// <summary>
        /// On success, update application status and generate acknowledgement PDF.
        /// Swallows errors so a PDF failure never rolls back the payment commit.
        /// </summary>
        private async Task TryGenerateAcknowledgementAsync(
            CscPaymentRequest payment, string referenceNumber,
            decimal paidAmount, string cscTxn, string creationDate)
        {
            var application = await _dbContext.CitizenApplications
                .FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber);

            if (application == null || application.Status != "Incomplete")
                return;

            application.Status = "Initiated";

            try
            {
                decimal finalAmount = paidAmount > 0 ? paidAmount : (payment.TxnAmount ?? 0);
                await GenerateCscAcknowledgementAsync(referenceNumber, finalAmount, cscTxn, creationDate);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate acknowledgement during reconciliation for Ref: {RefNo}", referenceNumber);
            }
        }

        /// <summary>
        /// Shared builder for error audit rows (used by both exception and XML paths).
        /// </summary>
        private CscPaymentResponse BuildErrorResponse(
            string referenceNumber, CscPaymentRequest payment, string cscIdForAudit,
            string responseCode, string responseMessage)
        {
            return new CscPaymentResponse
            {
                RefNo = referenceNumber,
                CscTxn = "N",
                MerchantTxn = payment.MerchantTxn,
                MerchantId = _opt.MerchantId,
                MerchantTxnDateTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                CscId = cscIdForAudit,
                TxnStatus = responseCode,
                TxnStatusMessage = responseMessage,
                StatusMessage = responseMessage,
                CrDate = DateTime.Now,
                Applicationno = referenceNumber,
                Flag = false
            };
        }

        private async Task<string> ApplyVerifiedResultAsync(string merchantTxn, Dictionary<string, string> d, bool callback)
        {
            string Get(string k) => d.TryGetValue(k, out var v) ? v : "";
            string txnStatus = Get("txn_status");
            bool success = txnStatus == "100";
            string referenceNumber;
            decimal paidAmount;

            string dateStr = Get(callback ? "merchant_txn_date_time" : "creation_date");
            DateTime date = DateTime.TryParse(dateStr, out var parsedDate)
                ? DateTime.SpecifyKind(parsedDate, DateTimeKind.Unspecified)
                : BridgePgService.NowIst();

            string formattedDate = date.ToString("yyyy-MM-dd HH:mm:ss");
            bool generateAck = false;

            await using (var transaction = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                var payment = await _dbContext.CscPaymentRequest.FirstAsync(r => r.MerchantTxn == merchantTxn);
                if (payment.TxnStatus != "PENDING") return payment.TxnStatus ?? "UNKNOWN";
                if (!IsTerminal(txnStatus) || !MatchesPayment(payment, d, callback)) return "PENDING";

                referenceNumber = payment.Applicationno
                    ?? throw new InvalidOperationException("Payment has no application reference.");

                paidAmount = payment.TxnAmount ?? 0;

                if (!await ResponseAlreadyRecordedAsync(merchantTxn, txnStatus))
                {
                    _dbContext.CscPaymentResponse.Add(new CscPaymentResponse
                    {
                        RefNo = referenceNumber,
                        Param1 = referenceNumber,
                        CscTxn = Get("csc_txn"),
                        MerchantTxn = merchantTxn,
                        MerchantId = payment.MerchantId,
                        MerchantTxnDateTime = formattedDate,
                        CscId = payment.CscId,
                        ProductId = payment.ProductId,
                        ProductName = Get("product_name"),
                        TxnAmount = Get("txn_amount"),
                        StatusMessage = Get(callback ? "status_message" : "response_status"),
                        TxnStatusMessage = Get("txn_status_message"),
                        TxnStatus = txnStatus,
                        CrDate = BridgePgService.NowIst(),
                        Applicationno = referenceNumber,
                        Flag = success
                    });
                }

                payment.TxnStatus = success ? "SUCCESS" : "FAILED";
                payment.CscTxn = Get("csc_txn");
                payment.TxnStatusMessage = Get("txn_status_message");
                payment.UpdatedAt = BridgePgService.NowIst();

                if (success)
                {
                    var application = await _dbContext.CitizenApplications.FirstOrDefaultAsync(a => a.Referencenumber == referenceNumber);
                    if (application == null) throw new InvalidOperationException("Paid application missing.");
                    if (application.Status == "Incomplete") { application.Status = "Initiated"; generateAck = true; }
                }

                await SaveChangesSafelyAsync(merchantTxn);
                await transaction.CommitAsync();
            }

            if (generateAck)
            {
                try
                {
                    await GenerateCscAcknowledgementAsync(referenceNumber, paidAmount, Get("csc_txn"), formattedDate);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Payment committed but acknowledgement requires regeneration: {Txn}", merchantTxn);
                }
            }
            return success ? "SUCCESS" : "FAILED";
        }

        public class ReconcileRequest
        {
            public string ReferenceNumber { get; set; } = string.Empty;
        }

        public class PaymentInitiateFromRefRequest
        {
            public string ReferenceNumber { get; set; } = string.Empty;
        }

        private dynamic GetFormattedValue(dynamic item, JObject data, CitizenApplications details)
        {
            if (item == null)
                return new { Label = "[No Label]", Value = "[Item is null]" };

            string label = item.label?.ToString() ?? "[No Label]";
            string fmt = item.transformString?.ToString() ?? "{0}";

            if (!Regex.IsMatch(fmt, @"\{\d+\}"))
                return new { Label = label, Value = fmt };

            var rawValues = (item.selectedFields as IEnumerable<object> ?? Enumerable.Empty<object>())
                .Select(sf =>
                {
                    string fieldName = sf?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(fieldName))
                        return "";

                    string value = "";
                    var property = details.GetType().GetProperties()
                        .FirstOrDefault(p =>
                            string.Equals(
                                p.Name.Replace("_", ""),
                                fieldName.Replace("_", ""),
                                StringComparison.OrdinalIgnoreCase
                            )
                        );

                    if (property != null)
                    {
                        value = property.GetValue(details)?.ToString() ?? "";
                    }
                    else
                    {
                        var fieldObj = FormJsonHelper.FindFieldRecursively(data, fieldName);
                        if (fieldObj != null)
                        {
                            value = ExtractValueWithSpecials(fieldObj, fieldName);
                        }
                    }

                    if (DateTime.TryParseExact(value,
                        new[] { "dd/MM/yyyy", "yyyy-MM-dd", "dd MMM yyyy hh:mm:ss tt" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime dt))
                    {
                        value = dt.ToString("dd MMM yyyy");
                    }

                    return string.IsNullOrWhiteSpace(value) ? "" : value;
                })
                .ToList();

            var tokens = Regex.Split(fmt, @"(\{\d+\})").Where(t => !string.IsNullOrEmpty(t)).ToList();
            var outputParts = new List<string>();
            string literalAccumulator = "";

            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (Regex.IsMatch(token, @"^\{\d+\}$"))
                {
                    var indexStr = token.Substring(1, token.Length - 2);
                    if (int.TryParse(indexStr, out int index) && index < rawValues.Count && !string.IsNullOrWhiteSpace(rawValues[index]))
                    {
                        outputParts.Add(literalAccumulator);
                        outputParts.Add(rawValues[index]);
                    }
                    literalAccumulator = "";
                }
                else
                {
                    literalAccumulator += token;
                }
            }

            var result = string.Join("", outputParts);
            result = Regex.Replace(result, @",(\s*,)*\s*$", "");
            result = Regex.Replace(result, @"\s*,\s*,", ",").Trim();

            return new { Label = label, Value = result };
        }

        private string ExtractValueWithSpecials(JObject fieldObj, string fieldName)
        {
            var tok = fieldObj["value"] ?? fieldObj["File"] ?? fieldObj["Enclosure"];
            if (tok == null) return "";

            var s = tok.ToString();

            if (fieldName.Contains("District", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int did))
                return _dbContext.District.FirstOrDefault(d => d.Districtid == did)?.Districtname ?? "Unknown District";

            if (fieldName.Contains("Tehsil", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int tid))
                return _dbContext.Tswotehsil.FirstOrDefault(t => t.Tehsilid == tid)?.Tehsilname ?? "Unknown Tehsil";

            if (fieldName.Contains("Muncipality", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int muncipalityId))
                return _dbContext.Muncipalities.FirstOrDefault(m => m.Muncipalityid == muncipalityId)?.Muncipalityname ?? "Unknown Municipality";

            if (fieldName.Contains("Ward", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int WardId))
                return _dbContext.Wards.FirstOrDefault(m => m.Wardcode == WardId)?.Wardno?.ToString() ?? "Unknown Ward";

            if (fieldName.Contains("Block", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int BlockId))
                return _dbContext.Blocks.FirstOrDefault(m => m.Blockid == BlockId)?.Blockname ?? "Unknown Block";

            if (fieldName.Contains("HalqaPanchayat", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int HalqaPanchayatId))
                return _dbContext.Halqapanchayat.FirstOrDefault(m => m.Halqapanchayatid == HalqaPanchayatId)?.Halqapanchayatname ?? "Unknown Halqa Panchayat";

            if (fieldName.Contains("Village", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int VillageId))
                return _dbContext.Villages.FirstOrDefault(m => m.Villageid == VillageId)?.Villagename ?? "Unknown Village";

            if (fieldName.Contains("BankName", StringComparison.OrdinalIgnoreCase) && int.TryParse(s, out int BankId))
                return _dbContext.Bank.FirstOrDefault(b => b.Id == BankId)?.Bankname ?? "Unknown Bank";

            return s;
        }

        private async Task GenerateCscAcknowledgementAsync(string applicationId, decimal cscAmount, string cscTxn, string cscTxnDateTime)
        {
            var details = _dbContext.CitizenApplications.FirstOrDefault(ca => ca.Referencenumber == applicationId);
            if (details == null) return;

            var service = _dbContext.Services.FirstOrDefault(s => s.Serviceid == details.Serviceid);
            if (service == null || string.IsNullOrEmpty(service.Letters)) return;

            var parsedLetters = JsonConvert.DeserializeObject<Dictionary<string, dynamic>>(service.Letters);
            if (parsedLetters == null || !parsedLetters.TryGetValue("Acknowledgement", out var ackSection)) return;

            var tableFields = (IEnumerable<dynamic>)ackSection.tableFields;
            var formData = JsonConvert.DeserializeObject<JObject>(details.Formdetails!);
            if (formData == null) return;

            var acknowledgementDetails = new OrderedDictionary();

            foreach (var fieldConfig in tableFields)
            {
                var formatted = GetFormattedValue(fieldConfig, formData, details);
                acknowledgementDetails[formatted.Label] = formatted.Value;
            }

            if (cscAmount > 0)
            {
                acknowledgementDetails["CSC CHARGES"] = $"Rs. {cscAmount:F2}";
            }

            if (!string.IsNullOrEmpty(cscTxn))
            {
                acknowledgementDetails["CSC TRANSACTION ID"] = cscTxn;
            }

            if (!string.IsNullOrEmpty(cscTxnDateTime))
            {
                acknowledgementDetails["CSC TRANSACTION DATE"] = cscTxnDateTime;
            }

            await _pdfService.CreateAcknowledgement(acknowledgementDetails, applicationId, service.Servicename!);
        }
    }

    public class PaymentInitiateRequest
    {
        public string ReferenceNumber { get; set; } = string.Empty;
        public string Amount { get; set; } = string.Empty;
        public string CscId { get; set; } = string.Empty;
        public string ServiceType { get; set; } = string.Empty;
        public string Param2 { get; set; } = string.Empty;
        public string Param4 { get; set; } = string.Empty;
        public string EmailId { get; set; } = string.Empty;
    }
}