import React, { useEffect, useState } from "react";
import {
  Box,
  Container,
  Grid,
  Button,
  Typography,
  Paper,
  CircularProgress,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  Alert,
  Tooltip,
  IconButton,
  Chip,
  TextField,
  Switch,
  FormControlLabel,
} from "@mui/material";
import { Webhook, Search, Replay } from "@mui/icons-material";
import ContentCopyIcon from "@mui/icons-material/ContentCopy";
import axiosInstance from "../../axiosConfig";
import { ToastContainer, toast } from "react-toastify";
import "react-toastify/dist/ReactToastify.css";
import ServerSideTable from "../../components/ServerSideTable";

/* ------------------------------------------------------------------ */
/* Helpers                                                             */
/* ------------------------------------------------------------------ */

const formatJson = (data) => {
  if (data === null || data === undefined || data === "") return "—";

  if (typeof data === "object") {
    try {
      return JSON.stringify(data, null, 2);
    } catch {
      return String(data);
    }
  }

  const str = String(data).trim();
  if (!str) return "—";

  const looksJson =
    (str.startsWith("{") && str.endsWith("}")) ||
    (str.startsWith("[") && str.endsWith("]"));

  if (looksJson) {
    try {
      let parsed = JSON.parse(str);
      if (typeof parsed === "string") {
        const t = parsed.trim();
        if (
          (t.startsWith("{") && t.endsWith("}")) ||
          (t.startsWith("[") && t.endsWith("]"))
        ) {
          try {
            parsed = JSON.parse(t);
          } catch {
            /* keep single parse */
          }
        }
      }
      return JSON.stringify(parsed, null, 2);
    } catch {
      return str;
    }
  }
  return str;
};

const pick = (obj, ...keys) => {
  if (!obj) return undefined;
  for (const key of keys) {
    const pascal = key.charAt(0).toUpperCase() + key.slice(1);
    const lower = key.toLowerCase();
    const snake = key.replace(/([A-Z])/g, "_$1").toLowerCase();
    const val = obj[key] ?? obj[pascal] ?? obj[lower] ?? obj[snake];
    if (val !== undefined && val !== null) return val;
  }
  return undefined;
};

const asText = (val) => {
  if (val === null || val === undefined) return "";
  if (typeof val === "string") return val;
  try {
    return JSON.stringify(val, null, 2);
  } catch {
    return String(val);
  }
};

const hasContent = (val) => asText(val).trim() !== "";

/* ------------------------------------------------------------------ */
/* Reusable code block with copy button                                */
/* ------------------------------------------------------------------ */
const CodeBlock = ({ content, label, maxHeight = 350 }) => {
  const formatted = formatJson(content);
  const isEmpty = formatted === "—";

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(formatted);
      toast.success(`${label} copied`);
    } catch {
      toast.error("Copy failed");
    }
  };

  return (
    <Box>
      <Box
        sx={{
          display: "flex",
          alignItems: "center",
          justifyContent: "space-between",
          mb: 0.75,
        }}
      >
        <Typography
          variant="caption"
          fontWeight={700}
          color="#64748B"
          sx={{ textTransform: "uppercase", letterSpacing: 1 }}
        >
          {label}
        </Typography>
        {!isEmpty && (
          <Tooltip title="Copy">
            <IconButton size="small" onClick={handleCopy}>
              <ContentCopyIcon sx={{ fontSize: 16 }} />
            </IconButton>
          </Tooltip>
        )}
      </Box>
      <Box
        component="pre"
        sx={{
          bgcolor: isEmpty ? "#F8FAFC" : "#0F172A",
          color: isEmpty ? "#94A3B8" : "#E2E8F0",
          p: 2,
          borderRadius: 1.5,
          fontSize: "0.75rem",
          fontFamily: "'Fira Code','JetBrains Mono','Consolas',monospace",
          lineHeight: 1.6,
          overflow: "auto",
          maxHeight,
          m: 0,
          whiteSpace: "pre-wrap",
          wordBreak: "break-word",
          border: isEmpty ? "1px dashed #CBD5E1" : "none",
          fontStyle: isEmpty ? "italic" : "normal",
        }}
      >
        {formatted}
      </Box>
    </Box>
  );
};

/* ------------------------------------------------------------------ */
/* Main component                                                      */
/* ------------------------------------------------------------------ */
export default function WebServiceLogs() {
  /* ---- Filter state ---- */
  const [services, setServices] = useState([]);
  const [selectedServiceId, setSelectedServiceId] = useState("");
  const [webServices, setWebServices] = useState([]);

  const [selectedWebServiceId, setSelectedWebServiceId] = useState("");
  const [activeWebServiceId, setActiveWebServiceId] = useState("");

  const [refreshTrigger, setRefreshTrigger] = useState(0);

  /* ---- Detail modal ---- */
  const [openDetailModal, setOpenDetailModal] = useState(false);
  const [selectedLog, setSelectedLog] = useState(null);
  const [isDetailLoading, setIsDetailLoading] = useState(false);

  /* ---- Bulk resend ---- */
  const [isBulkResending, setIsBulkResending] = useState(false);
  const [bulkDialogOpen, setBulkDialogOpen] = useState(false);
  const [bulkMaxCount, setBulkMaxCount] = useState(100);
  const [bulkDeduplicate, setBulkDeduplicate] = useState(true);

  /* ---- NEW: permission + system lock ---- */
  // canResend         — officer has canResendWebServiceLogs for this webservice
  // resendInProgress  — someone (this officer or another) is currently resending
  const [canResend, setCanResend] = useState(false);
  const [resendInProgress, setResendInProgress] = useState(false);

  /* ================================================================ */
  /* Data loads                                                       */
  /* ================================================================ */

  // 1. Fetch services on mount
  useEffect(() => {
    const fetchServices = async () => {
      try {
        const response = await axiosInstance.get(
          "/Base/GetServicesForWebServices",
        );
        if (response.data.status && response.data.services) {
          setServices(response.data.services);
        }
      } catch (err) {
        console.error(err);
        toast.error("Error fetching services");
      }
    };
    fetchServices();
  }, []);

  // 2. Fetch web services when service changes
  useEffect(() => {
    if (!selectedServiceId) {
      setWebServices([]);
      setSelectedWebServiceId("");
      setActiveWebServiceId("");
      return;
    }

    const fetchWebServices = async () => {
      try {
        const response = await axiosInstance.get(
          `/Base/GetWebServices?serviceId=${selectedServiceId}`,
        );
        if (response.data.status) {
          const list = response.data.configs || [];
          setWebServices(list);
          setSelectedWebServiceId("");
          setActiveWebServiceId("");
        }
      } catch (err) {
        console.error(err);
        toast.error("Error fetching web services");
      }
    };
    fetchWebServices();
  }, [selectedServiceId]);

  /* ================================================================ */
  /* Permission + lock polling                                        */
  /* ================================================================ */

  // Effect A — fetch status once per refresh / webservice change
  useEffect(() => {
    if (!activeWebServiceId) {
      setCanResend(false);
      setResendInProgress(false);
      return;
    }

    let cancelled = false;

    (async () => {
      try {
        const res = await axiosInstance.get("/Base/GetWebServiceResendStatus", {
          params: { webserviceId: activeWebServiceId },
        });
        if (cancelled || !res.data?.status) return;
        setCanResend(!!res.data.canResend);
        setResendInProgress(!!res.data.inProgress);
      } catch (err) {
        // Don't spam errors on transient failures — the periodic poll will retry
        console.error("Failed to load resend status", err);
      }
    })();

    return () => {
      cancelled = true;
    };
  }, [activeWebServiceId, refreshTrigger]);

  // Effect B — poll while a resend is running; refresh the table when it clears
  useEffect(() => {
    if (!activeWebServiceId || !resendInProgress) return;

    const interval = setInterval(async () => {
      try {
        const res = await axiosInstance.get("/Base/GetWebServiceResendStatus", {
          params: { webserviceId: activeWebServiceId },
        });
        if (!res.data?.status) return;

        setCanResend(!!res.data.canResend);
        setResendInProgress(!!res.data.inProgress);

        if (!res.data.inProgress) {
          // Lock just cleared — refresh so Resend buttons reappear
          setRefreshTrigger((prev) => prev + 1);
        }
      } catch {
        /* swallow — keep polling */
      }
    }, 3000);

    return () => clearInterval(interval);
  }, [activeWebServiceId, resendInProgress]);

  /* ================================================================ */
  /* Actions                                                          */
  /* ================================================================ */

  const handleGetLogsClick = () => {
    if (!selectedWebServiceId) {
      toast.error("Please select a Web Service first.");
      return;
    }
    setActiveWebServiceId(selectedWebServiceId);
    setRefreshTrigger((prev) => prev + 1);
  };

  const handleBulkResend = async () => {
    if (!activeWebServiceId) return;
    setIsBulkResending(true);
    try {
      const formData = new FormData();
      formData.append("webserviceId", String(activeWebServiceId));
      formData.append("maxCount", String(bulkMaxCount));
      formData.append("deduplicateByExecution", String(bulkDeduplicate));

      const response = await axiosInstance.post(
        "/Base/ResendAllFailedWebServiceRequests",
        formData,
      );

      const { summary, message } = response.data || {};

      if (summary) {
        if (summary.total === 0) {
          toast.info(message || "No failed requests to resend.");
        } else {
          toast.success(
            `Resent ${summary.total}: ${summary.succeeded} succeeded, ${summary.failed} failed.`,
          );
          if (summary.failed > 0) {
            toast.warning(
              `${summary.failed} request(s) still failed. Check the table below.`,
            );
          }
        }
        setRefreshTrigger((prev) => prev + 1);
      } else {
        toast.error(message || "Bulk resend failed.");
      }
    } catch (err) {
      const statusCode = err.response?.status;
      const msg = err.response?.data?.message;

      if (statusCode === 409) {
        // Someone else is already resending — reflect that in the UI
        toast.warning(msg || "A resend is already in progress.");
        setResendInProgress(true);
      } else if (statusCode === 403) {
        toast.error(msg || "You do not have permission to resend.");
        setCanResend(false);
      } else {
        console.error(err);
        toast.error(msg || "Error during bulk resend.");
      }
    } finally {
      setIsBulkResending(false);
      setBulkDialogOpen(false);
    }
  };

  const actionFunctions = {
    viewLogDetails: async (row) => {
      const logId = row.original.id;
      setIsDetailLoading(true);
      setSelectedLog(null);
      setOpenDetailModal(true);
      try {
        const response = await axiosInstance.get("/Base/GetWebServiceLogById", {
          params: { id: logId },
        });
        if (response.data.status) {
          const raw = response.data.data || {};

          setSelectedLog({
            requestUrl: pick(raw, "requestUrl", "url", "endpoint"),
            requestMethod: pick(raw, "requestMethod", "method", "httpMethod"),
            requestBody: pick(
              raw,
              "requestBody",
              "requestPayload",
              "payload",
              "inputBody",
            ),
            responseStatusCode: pick(
              raw,
              "responseStatusCode",
              "statusCode",
              "httpStatusCode",
            ),
            responseBody: pick(
              raw,
              "responseBody",
              "responsePayload",
              "responseData",
              "outputBody",
            ),
            errorMessage: pick(
              raw,
              "errorMessage",
              "error",
              "errMsg",
              "errmsg",
              "exception",
              "failureReason",
              "failureMessage",
            ),
            durationMs: pick(raw, "durationMs", "duration", "elapsedMs"),
            isSuccess: pick(
              raw,
              "isSuccess",
              "success",
              "successful",
              "isSuccessful",
            ),
          });
        } else {
          toast.error("Failed to fetch log details");
          setOpenDetailModal(false);
        }
      } catch (error) {
        console.error(error);
        toast.error("Error fetching log details");
        setOpenDetailModal(false);
      } finally {
        setIsDetailLoading(false);
      }
    },

    resendRequest: async (row) => {
      const logId = row.original.id;
      if (
        !window.confirm(
          "Are you sure you want to manually resend this exact request payload?",
        )
      )
        return;

      try {
        const formData = new FormData();
        formData.append("logId", logId);
        const response = await axiosInstance.post(
          "/Base/ResendWebServiceRequest",
          formData,
        );

        if (response.data.status) {
          toast.success(
            response.data.message || "Request resent successfully!",
          );
        } else {
          toast.error(response.data.message || "Request failed to send.");
        }

        setRefreshTrigger((prev) => prev + 1);
      } catch (error) {
        const statusCode = error.response?.status;
        const msg = error.response?.data?.message;

        if (statusCode === 409) {
          toast.warning(msg || "A resend is already in progress.");
          setResendInProgress(true);
        } else if (statusCode === 403) {
          toast.error(msg || "You do not have permission to resend.");
          setCanResend(false);
        } else {
          console.error(error);
          toast.error(msg || "Error resending request.");
        }
      }
    },
  };

  /* ================================================================ */
  /* Detail modal body                                                */
  /* ================================================================ */

  const renderErrorBlock = () => {
    if (!selectedLog || !hasContent(selectedLog.errorMessage)) return null;
    const text = asText(selectedLog.errorMessage);
    return (
      <Alert
        severity="error"
        sx={{ borderRadius: 2, border: "1px solid #FECACA" }}
        action={
          <IconButton
            size="small"
            onClick={() => {
              navigator.clipboard
                .writeText(text)
                .then(() => toast.success("Error copied"))
                .catch(() => toast.error("Copy failed"));
            }}
          >
            <ContentCopyIcon sx={{ fontSize: 16 }} />
          </IconButton>
        }
      >
        <Typography fontWeight={700} sx={{ mb: 0.5 }}>
          Exception / Error
        </Typography>
        <Box
          component="pre"
          sx={{
            m: 0,
            fontSize: "0.75rem",
            whiteSpace: "pre-wrap",
            wordBreak: "break-word",
            fontFamily: "'Fira Code','Consolas',monospace",
          }}
        >
          {text}
        </Box>
      </Alert>
    );
  };

  const renderResponseSection = () => {
    const hasBody = selectedLog && hasContent(selectedLog.responseBody);
    const hasErr = selectedLog && hasContent(selectedLog.errorMessage);

    if (hasBody) {
      return (
        <CodeBlock content={selectedLog.responseBody} label="Response Body" />
      );
    }

    if (hasErr) {
      return (
        <Box>
          <Typography
            variant="caption"
            fontWeight={700}
            color="#64748B"
            sx={{
              textTransform: "uppercase",
              letterSpacing: 1,
              display: "block",
              mb: 0.75,
            }}
          >
            Response Body
          </Typography>
          <Box
            component="pre"
            sx={{
              bgcolor: "#FEF2F2",
              color: "#991B1B",
              p: 2,
              borderRadius: 1.5,
              fontSize: "0.75rem",
              fontFamily: "'Fira Code','JetBrains Mono','Consolas',monospace",
              lineHeight: 1.6,
              overflow: "auto",
              maxHeight: 350,
              m: 0,
              whiteSpace: "pre-wrap",
              wordBreak: "break-word",
              border: "1px solid #FECACA",
            }}
          >
            {"No response was received from the target service.\n\nReason:\n"}
            {asText(selectedLog.errorMessage)}
          </Box>
        </Box>
      );
    }

    return <CodeBlock content={null} label="Response Body" />;
  };

  /* ================================================================ */
  /* Render                                                           */
  /* ================================================================ */

  return (
    <Box sx={{ bgcolor: "#F8FAFC", minHeight: "100vh", py: 4 }}>
      <Container maxWidth="xl">
        {/* Header */}
        <Box sx={{ mb: 4 }}>
          <Box sx={{ display: "flex", alignItems: "center", gap: 2, mb: 1 }}>
            <Box
              sx={{
                width: 56,
                height: 56,
                borderRadius: 2,
                bgcolor: "#EFF6FF",
                display: "flex",
                alignItems: "center",
                justifyContent: "center",
              }}
            >
              <Webhook sx={{ fontSize: 32, color: "#2562E9" }} />
            </Box>
            <Box sx={{ flex: 1 }}>
              <Typography
                variant="h4"
                sx={{
                  fontWeight: 800,
                  color: "#0F172A",
                  letterSpacing: "-0.5px",
                }}
              >
                Web Service Execution Logs
              </Typography>
              <Typography variant="body1" sx={{ color: "#64748B" }}>
                Monitor outgoing web service requests, responses, and retry
                attempts.
              </Typography>
            </Box>
          </Box>
        </Box>

        {/* Filters card */}
        <Paper
          elevation={0}
          sx={{
            p: 3,
            borderRadius: 3,
            border: "1px solid #E2E8F0",
            mb: 3,
            bgcolor: "white",
          }}
        >
          <Grid container spacing={3} alignItems="center">
            <Grid item xs={12} sm={5}>
              <FormControl fullWidth>
                <InputLabel>Select Service</InputLabel>
                <Select
                  value={selectedServiceId}
                  label="Select Service"
                  onChange={(e) => setSelectedServiceId(e.target.value)}
                >
                  <MenuItem value="">
                    <em>Select a service</em>
                  </MenuItem>
                  {services.map((service) => (
                    <MenuItem key={service.serviceId} value={service.serviceId}>
                      {service.serviceName}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Grid>
            <Grid item xs={12} sm={5}>
              <FormControl fullWidth disabled={!selectedServiceId}>
                <InputLabel>Select Web Service</InputLabel>
                <Select
                  value={selectedWebServiceId}
                  label="Select Web Service"
                  onChange={(e) => setSelectedWebServiceId(e.target.value)}
                >
                  <MenuItem value="">
                    <em>Select a web service</em>
                  </MenuItem>
                  {webServices.map((ws) => (
                    <MenuItem key={ws.id} value={ws.id.toString()}>
                      {ws.webServiceName || `Webhook ${ws.id}`}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Grid>
            <Grid item xs={12} sm={2}>
              <Button
                variant="contained"
                fullWidth
                onClick={handleGetLogsClick}
                disabled={!selectedWebServiceId}
                startIcon={<Search />}
                sx={{
                  bgcolor: "#2562E9",
                  "&:hover": { bgcolor: "#1D4ED8" },
                  textTransform: "none",
                  fontWeight: 600,
                  py: 1.5,
                  height: "56px",
                }}
              >
                Get Logs
              </Button>
            </Grid>
          </Grid>
        </Paper>

        {/* Bulk action bar — only for officers with resend permission */}
        {activeWebServiceId && canResend && (
          <Box
            sx={{
              display: "flex",
              justifyContent: "flex-end",
              mb: 2,
              gap: 1,
            }}
          >
            <Tooltip
              title={
                resendInProgress
                  ? "A resend is currently running. Please wait for it to finish."
                  : ""
              }
            >
              <span>
                <Button
                  variant="outlined"
                  color="error"
                  startIcon={
                    isBulkResending || resendInProgress ? (
                      <CircularProgress size={16} />
                    ) : (
                      <Replay />
                    )
                  }
                  onClick={() => setBulkDialogOpen(true)}
                  disabled={isBulkResending || resendInProgress}
                  sx={{ textTransform: "none", fontWeight: 600 }}
                >
                  {isBulkResending || resendInProgress
                    ? "Resending…"
                    : "Resend All Failed"}
                </Button>
              </span>
            </Tooltip>
          </Box>
        )}

        {/* Table */}
        {activeWebServiceId && (
          <ServerSideTable
            url="/Base/GetWebServiceLogs"
            extraParams={{ webserviceId: activeWebServiceId }}
            actionFunctions={actionFunctions}
            refreshTrigger={refreshTrigger}
            Title="Execution Logs"
            searchableFields={["referenceNumber", "triggerName"]}
            showDownloadButtons={true}
          />
        )}

        {/* ===================== Detail Modal ===================== */}
        <Dialog
          open={openDetailModal}
          onClose={() => setOpenDetailModal(false)}
          maxWidth="md"
          fullWidth
          PaperProps={{ sx: { borderRadius: 3, overflow: "hidden" } }}
        >
          <DialogTitle
            sx={{
              bgcolor: "#F8FAFC",
              borderBottom: "1px solid #E2E8F0",
              py: 2,
            }}
          >
            <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
              <Webhook sx={{ color: "#2562E9" }} />
              <Typography variant="h6" fontWeight={700} color="#0F172A">
                Execution Details
              </Typography>
            </Box>
          </DialogTitle>

          <DialogContent dividers sx={{ bgcolor: "#FFFFFF", p: 0 }}>
            {isDetailLoading ? (
              <Box sx={{ display: "flex", justifyContent: "center", py: 8 }}>
                <CircularProgress sx={{ color: "#2562E9" }} />
              </Box>
            ) : selectedLog ? (
              <Box>
                <Box
                  sx={{
                    p: 3,
                    bgcolor: "#F8FAFC",
                    borderBottom: "1px solid #E2E8F0",
                  }}
                >
                  <Grid container spacing={2} alignItems="center">
                    <Grid item xs={12} sm={6}>
                      <Typography
                        variant="caption"
                        color="#64748B"
                        fontWeight={600}
                      >
                        Request URL
                      </Typography>
                      <Typography
                        variant="body2"
                        fontWeight={600}
                        sx={{ wordBreak: "break-all", color: "#0F172A" }}
                      >
                        <span style={{ color: "#2562E9" }}>
                          {selectedLog.requestMethod || "—"}
                        </span>{" "}
                        {selectedLog.requestUrl || "—"}
                      </Typography>
                    </Grid>
                    <Grid item xs={6} sm={3}>
                      <Typography
                        variant="caption"
                        color="#64748B"
                        fontWeight={600}
                      >
                        Status
                      </Typography>
                      <Box sx={{ mt: 0.5 }}>
                        {selectedLog.isSuccess ? (
                          <Chip
                            size="small"
                            color="success"
                            label={
                              selectedLog.responseStatusCode
                                ? `Success (${selectedLog.responseStatusCode})`
                                : "Success"
                            }
                          />
                        ) : (
                          <Chip
                            size="small"
                            color="error"
                            label={
                              selectedLog.responseStatusCode
                                ? `Failed (${selectedLog.responseStatusCode})`
                                : "Failed"
                            }
                          />
                        )}
                      </Box>
                    </Grid>
                    <Grid item xs={6} sm={3}>
                      <Typography
                        variant="caption"
                        color="#64748B"
                        fontWeight={600}
                      >
                        Duration
                      </Typography>
                      <Typography
                        variant="body2"
                        fontWeight={700}
                        color="#0F172A"
                      >
                        {selectedLog.durationMs ?? "—"} ms
                      </Typography>
                    </Grid>
                  </Grid>
                </Box>

                {hasContent(selectedLog.errorMessage) && (
                  <Box sx={{ px: 3, pt: 3 }}>{renderErrorBlock()}</Box>
                )}

                <Box sx={{ p: 3, pb: 1 }}>
                  <CodeBlock
                    content={selectedLog.requestBody}
                    label="Request Body"
                  />
                </Box>

                <Box sx={{ px: 3, pb: 3 }}>{renderResponseSection()}</Box>
              </Box>
            ) : null}
          </DialogContent>

          <DialogActions
            sx={{
              p: 2,
              borderTop: "1px solid #E2E8F0",
              bgcolor: "#F8FAFC",
            }}
          >
            <Button
              onClick={() => setOpenDetailModal(false)}
              variant="contained"
              sx={{
                textTransform: "none",
                bgcolor: "#2562E9",
                "&:hover": { bgcolor: "#1D4ED8" },
                fontWeight: 600,
                px: 3,
              }}
            >
              Close
            </Button>
          </DialogActions>
        </Dialog>

        {/* ===================== Bulk Resend Dialog ===================== */}
        <Dialog
          open={bulkDialogOpen}
          onClose={() =>
            !isBulkResending && !resendInProgress && setBulkDialogOpen(false)
          }
          maxWidth="sm"
          fullWidth
          PaperProps={{ sx: { borderRadius: 3 } }}
        >
          <DialogTitle sx={{ fontWeight: 700, color: "#0F172A" }}>
            Resend All Failed Requests
          </DialogTitle>

          <DialogContent dividers>
            <Alert severity="warning" sx={{ mb: 3, borderRadius: 2 }}>
              This will re-send failed requests for the currently selected web
              service. Each resend creates a <b>new log entry</b> — the original
              failed log is kept for audit.
            </Alert>

            {resendInProgress && (
              <Alert severity="info" sx={{ mb: 3, borderRadius: 2 }}>
                A resend is currently running for this web service. Please wait
                for it to finish before starting another.
              </Alert>
            )}

            <TextField
              label="Max requests to resend"
              type="number"
              fullWidth
              value={bulkMaxCount}
              onChange={(e) => {
                const n = parseInt(e.target.value, 10) || 1;
                setBulkMaxCount(Math.min(Math.max(n, 1), 500));
              }}
              disabled={isBulkResending || resendInProgress}
              helperText="Between 1 and 500. Higher counts take longer to process."
              inputProps={{ min: 1, max: 500 }}
              sx={{ mb: 3 }}
            />

            <FormControlLabel
              control={
                <Switch
                  checked={bulkDeduplicate}
                  onChange={(e) => setBulkDeduplicate(e.target.checked)}
                  disabled={isBulkResending || resendInProgress}
                />
              }
              label={
                <Box>
                  <Typography variant="body2" fontWeight={600} color="#0F172A">
                    Only retry the latest failed attempt per execution
                  </Typography>
                  <Typography variant="caption" color="#64748B">
                    Recommended — avoids sending the same payload multiple times
                    when an execution has several failed attempts.
                  </Typography>
                </Box>
              }
            />
          </DialogContent>

          <DialogActions sx={{ p: 2, borderTop: "1px solid #E2E8F0" }}>
            <Button
              onClick={() => setBulkDialogOpen(false)}
              disabled={isBulkResending || resendInProgress}
              sx={{ textTransform: "none", fontWeight: 600 }}
            >
              Cancel
            </Button>
            <Button
              onClick={handleBulkResend}
              variant="contained"
              color="error"
              disabled={isBulkResending || resendInProgress}
              startIcon={
                isBulkResending || resendInProgress ? (
                  <CircularProgress size={16} sx={{ color: "white" }} />
                ) : (
                  <Replay />
                )
              }
              sx={{ textTransform: "none", fontWeight: 600 }}
            >
              {isBulkResending || resendInProgress
                ? "Resending…"
                : "Resend Now"}
            </Button>
          </DialogActions>
        </Dialog>

        <ToastContainer position="top-right" autoClose={3000} theme="colored" />
      </Container>
    </Box>
  );
}
