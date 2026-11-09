import React, { useState, useEffect, useContext } from "react";
import GovPageHeader from "../../components/gov/GovPageHeader";
import {
  Container,
  Typography,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  FormControlLabel,
  Checkbox,
  TextField,
  Button,
  Box,
  CircularProgress,
  Alert,
  IconButton,
  Chip,
  Divider,
  Grid,
  Paper,
  Link,
} from "@mui/material";
import DeleteIcon from "@mui/icons-material/Delete";
import AddIcon from "@mui/icons-material/Add";
import UploadFileIcon from "@mui/icons-material/UploadFile";
import PictureAsPdfIcon from "@mui/icons-material/PictureAsPdf";
import CancelIcon from "@mui/icons-material/Cancel";
import CheckCircleIcon from "@mui/icons-material/CheckCircle";
import { toast, ToastContainer } from "react-toastify";
import "react-toastify/dist/ReactToastify.css";
import axiosInstance from "../../axiosConfig";
import { UserContext } from "../../UserContext";

const LIMIT_TYPES = ["All Time", "Yearly", "Monthly", "Weekly", "Daily"];
const DEFAULT_POOL_LIMIT = 5;
const MIN_POOL_LIMIT = 1;
const MAX_POOL_LIMIT = 50;
const DEFAULT_PROCESSING_DAYS = 30;

const buildDefaultConfig = () => ({
  isLimited: false,
  limits: [],
  poolSanctionBatchLimit: DEFAULT_POOL_LIMIT,
  processingDays: DEFAULT_PROCESSING_DAYS,
});

const normalizePoolLimit = (raw) => {
  if (raw === null || raw === undefined || raw === "")
    return DEFAULT_POOL_LIMIT;
  const n = Number(raw);
  return Number.isFinite(n) ? n : DEFAULT_POOL_LIMIT;
};

const normalizeProcessingDays = (raw) => {
  if (raw === null || raw === undefined || raw === "")
    return DEFAULT_PROCESSING_DAYS;
  const n = Number(raw);
  return Number.isFinite(n) ? n : DEFAULT_PROCESSING_DAYS;
};

export default function SubmissionLimitations() {
  const { userType } = useContext(UserContext);
  const [services, setServices] = useState([]);
  const [selectedServiceId, setSelectedServiceId] = useState("");
  const [config, setConfig] = useState(buildDefaultConfig());

  const [isFetchingServices, setIsFetchingServices] = useState(false);
  const [isFetchingConfig, setIsFetchingConfig] = useState(false);
  const [fetchError, setFetchError] = useState("");
  const [isSaving, setIsSaving] = useState(false);

  // Timeline & Order States
  const [workflowSteps, setWorkflowSteps] = useState([]);
  const [orderNumber, setOrderNumber] = useState("");
  const [orderDate, setOrderDate] = useState("");
  const [orderFile, setOrderFile] = useState(null);
  const [existingDocId, setExistingDocId] = useState("");
  const [stepDays, setStepDays] = useState({});

  const canSaveConfig = userType === "Designer";

  // Fetch services
  useEffect(() => {
    const fetchServices = async () => {
      setIsFetchingServices(true);
      setFetchError("");
      try {
        const response = await axiosInstance.get("/Base/GetServices");
        if (response.data.status && Array.isArray(response.data.services)) {
          setServices(response.data.services);
        } else {
          setServices([]);
          setFetchError("No services found.");
        }
      } catch (error) {
        setFetchError("Failed to load services.");
      } finally {
        setIsFetchingServices(false);
      }
    };
    fetchServices();
  }, []);

  // Fetch config + workflow steps when service changes
  useEffect(() => {
    if (!selectedServiceId) {
      setConfig(buildDefaultConfig());
      setWorkflowSteps([]);
      setOrderNumber("");
      setOrderDate("");
      setOrderFile(null);
      setExistingDocId("");
      setStepDays({});
      return;
    }

    const fetchData = async () => {
      setIsFetchingConfig(true);
      setFetchError("");
      try {
        // 1. Fetch config
        const configRes = await axiosInstance.get(
          "/Designer/GetServiceConfig",
          { params: { serviceId: selectedServiceId } },
        );
        if (configRes.data.status && configRes.data.config) {
          const incoming = configRes.data.config;
          setConfig({
            isLimited: incoming.isLimited ?? false,
            limits: incoming.limits || [],
            poolSanctionBatchLimit: normalizePoolLimit(
              incoming.poolSanctionBatchLimit,
            ),
            processingDays: normalizeProcessingDays(incoming.processingDays),
          });

          const tConfig = incoming.timelineConfig || {};
          const cOrder = tConfig.currentOrder || {};
          setOrderNumber(cOrder.orderNumber || "");
          setOrderDate(cOrder.orderDate || "");
          setExistingDocId(cOrder.documentId || "");

          const daysMap = {};
          if (cOrder.steps)
            cOrder.steps.forEach((s) => {
              daysMap[s.designation] = s.days;
            });
          setStepDays(daysMap);
        } else {
          setConfig(buildDefaultConfig());
          setOrderNumber("");
          setOrderDate("");
          setExistingDocId("");
          setStepDays({});
        }

        // 2. Fetch workflow steps
        const stepsRes = await axiosInstance.get(
          "/Designer/GetServiceWorkflowSteps",
          { params: { serviceId: selectedServiceId } },
        );
        if (stepsRes.data.status) {
          setWorkflowSteps(stepsRes.data.steps || []);
        }
      } catch (error) {
        setFetchError("Failed to load configuration or workflow steps.");
      } finally {
        setIsFetchingConfig(false);
      }
    };
    fetchData();
  }, [selectedServiceId]);

  const handleToggleLimited = (checked) => {
    setConfig((prev) => ({
      ...prev,
      isLimited: checked,
      limits: checked ? prev.limits : [],
    }));
  };

  const handleAddLimit = () => {
    const usedTypes = config.limits.map((l) => l.limitType);
    const availableTypes = LIMIT_TYPES.filter((t) => !usedTypes.includes(t));
    if (availableTypes.length === 0)
      return toast.warning("All limit types are in use.");
    setConfig((prev) => ({
      ...prev,
      limits: [...prev.limits, { limitType: availableTypes[0], limitCount: 1 }],
    }));
  };

  const handleUpdateLimit = (index, field, value) => {
    setConfig((prev) => {
      const newLimits = [...prev.limits];
      newLimits[index] = { ...newLimits[index], [field]: value };
      return { ...prev, limits: newLimits };
    });
  };

  const handleSaveConfig = async () => {
    if (!selectedServiceId) return toast.error("Please select a service.");

    // Build steps array
    const stepsArray = workflowSteps.map((step) => ({
      designation: step.designation,
      days: parseInt(stepDays[step.designation]) || 0,
    }));

    const finalConfig = {
      ...config,
      timelineConfig: {
        currentOrder: {
          orderNumber,
          orderDate,
          documentId: existingDocId,
          steps: stepsArray,
        },
      },
    };

    setIsSaving(true);
    const formData = new FormData();
    formData.append("serviceId", selectedServiceId);
    formData.append("submissionLimitConfig", JSON.stringify(finalConfig));
    if (orderFile) formData.append("orderDocument", orderFile);

    try {
      const response = await axiosInstance.post(
        "/Designer/SaveServiceConfig",
        formData,
      );
      if (response.data.status) {
        toast.success("Configuration saved successfully!");
        setOrderFile(null); // clear file input
        // Re-fetch to get the new document ID
        const configRes = await axiosInstance.get(
          "/Designer/GetServiceConfig",
          { params: { serviceId: selectedServiceId } },
        );
        if (configRes.data.status) {
          setExistingDocId(
            configRes.data.config.timelineConfig?.currentOrder?.documentId ||
              "",
          );
        }
      } else {
        toast.error(response.data.message || "Failed to save.");
      }
    } catch (error) {
      toast.error("An error occurred while saving.");
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <Box sx={{ minHeight: "100vh", bgcolor: "grey.100", p: 3 }}>
      <Container
        maxWidth="md"
        sx={{ bgcolor: "white", borderRadius: 2, boxShadow: 3, p: 4 }}
      >
        <GovPageHeader
          title="Configure Submission Limits"
          hindiTitle="प्रस्तुति सीमाएँ कॉन्फ़िगर करें"
        />

        {isFetchingServices ? (
          <Box sx={{ display: "flex", alignItems: "center", mb: 2 }}>
            <CircularProgress size={20} sx={{ mr: 2 }} />
            <Typography>Loading services...</Typography>
          </Box>
        ) : (
          <FormControl fullWidth sx={{ mb: 3 }}>
            <InputLabel>Select Service</InputLabel>
            <Select
              value={selectedServiceId}
              label="Select Service"
              onChange={(e) => setSelectedServiceId(e.target.value)}
            >
              {services.map((s) => (
                <MenuItem key={s.serviceId} value={s.serviceId}>
                  {s.serviceName}
                </MenuItem>
              ))}
            </Select>
          </FormControl>
        )}

        {selectedServiceId &&
          (isFetchingConfig ? (
            <Box sx={{ display: "flex", alignItems: "center" }}>
              <CircularProgress size={20} sx={{ mr: 2 }} />
              <Typography>Loading configuration...</Typography>
            </Box>
          ) : fetchError ? (
            <Alert severity="error" sx={{ mb: 2 }}>
              {fetchError}
            </Alert>
          ) : (
            <>
              {!canSaveConfig && (
                <Alert severity="warning" sx={{ mb: 2 }}>
                  You do not have permission to configure.
                </Alert>
              )}

              {/* SUBMISSION LIMITS */}
              <Typography variant="h6" sx={{ fontWeight: "medium", mb: 1 }}>
                Citizen Submission Limits
              </Typography>
              <Divider sx={{ mb: 2 }} />
              <FormControlLabel
                control={
                  <Checkbox
                    checked={config.isLimited}
                    onChange={(e) => handleToggleLimited(e.target.checked)}
                    disabled={!canSaveConfig}
                  />
                }
                label="Enable Submission Limits"
                sx={{ mb: 2 }}
              />
              {config.isLimited && (
                <Box sx={{ mb: 3 }}>
                  <Box
                    sx={{
                      display: "flex",
                      justifyContent: "space-between",
                      alignItems: "center",
                      mb: 2,
                    }}
                  >
                    <Typography variant="subtitle1">Limit Rules</Typography>
                    <Button
                      size="small"
                      startIcon={<AddIcon />}
                      onClick={handleAddLimit}
                      disabled={
                        !canSaveConfig ||
                        config.limits.length >= LIMIT_TYPES.length
                      }
                    >
                      Add Rule
                    </Button>
                  </Box>
                  {config.limits.map((rule, index) => (
                    <Paper
                      key={index}
                      elevation={1}
                      sx={{
                        p: 2,
                        mb: 2,
                        borderLeft: 4,
                        borderColor: "primary.main",
                      }}
                    >
                      <Grid container spacing={2} alignItems="center">
                        <Grid item xs={12} sm={5}>
                          <FormControl fullWidth size="small">
                            <InputLabel>Limit Type</InputLabel>
                            <Select
                              value={rule.limitType}
                              label="Limit Type"
                              onChange={(e) =>
                                handleUpdateLimit(
                                  index,
                                  "limitType",
                                  e.target.value,
                                )
                              }
                              disabled={!canSaveConfig}
                            >
                              {LIMIT_TYPES.map((t) => (
                                <MenuItem key={t} value={t}>
                                  {t}
                                </MenuItem>
                              ))}
                            </Select>
                          </FormControl>
                        </Grid>
                        <Grid item xs={12} sm={5}>
                          <TextField
                            label="Limit Count"
                            type="number"
                            value={rule.limitCount}
                            onChange={(e) =>
                              handleUpdateLimit(
                                index,
                                "limitCount",
                                Math.max(1, parseInt(e.target.value) || 0),
                              )
                            }
                            fullWidth
                            size="small"
                            disabled={!canSaveConfig}
                          />
                        </Grid>
                        <Grid item xs={12} sm={2}>
                          <IconButton
                            color="error"
                            onClick={() =>
                              setConfig((p) => ({
                                ...p,
                                limits: p.limits.filter((_, i) => i !== index),
                              }))
                            }
                            disabled={!canSaveConfig}
                          >
                            <DeleteIcon />
                          </IconButton>
                        </Grid>
                      </Grid>
                    </Paper>
                  ))}
                </Box>
              )}

              {/* POOL LIMIT */}
              <Typography
                variant="h6"
                sx={{ fontWeight: "medium", mt: 4, mb: 1 }}
              >
                Pool Sanction Batch Limit
              </Typography>
              <Divider sx={{ mb: 2 }} />
              <Paper
                elevation={1}
                sx={{
                  p: 2,
                  mb: 3,
                  borderLeft: 4,
                  borderColor: "secondary.main",
                }}
              >
                <TextField
                  label="Max applications per sanction batch"
                  type="number"
                  value={config.poolSanctionBatchLimit}
                  onChange={(e) =>
                    setConfig((p) => ({
                      ...p,
                      poolSanctionBatchLimit: e.target.value,
                    }))
                  }
                  fullWidth
                  size="small"
                  sx={{ maxWidth: 300 }}
                  disabled={!canSaveConfig}
                />
              </Paper>

              {/* STATUTORY TIMELINE */}
              <Typography
                variant="h6"
                sx={{ fontWeight: "medium", mt: 4, mb: 1 }}
              >
                Statutory Timeline & Order Details
              </Typography>
              <Divider sx={{ mb: 2 }} />
              <Alert severity="info" sx={{ mb: 2 }}>
                The deadline is calculated cumulatively from the submission date
                based on the steps below.
              </Alert>
              <Paper
                elevation={1}
                sx={{ p: 2, mb: 3, borderLeft: 4, borderColor: "info.main" }}
              >
                <Grid container spacing={2}>
                  <Grid item xs={12} sm={6}>
                    <TextField
                      fullWidth
                      size="small"
                      label="Order Number"
                      value={orderNumber}
                      onChange={(e) => setOrderNumber(e.target.value)}
                      disabled={!canSaveConfig}
                    />
                  </Grid>
                  <Grid item xs={12} sm={6}>
                    <TextField
                      fullWidth
                      size="small"
                      type="date"
                      label="Order Date"
                      value={orderDate}
                      onChange={(e) => setOrderDate(e.target.value)}
                      InputLabelProps={{ shrink: true }}
                      disabled={!canSaveConfig}
                    />
                  </Grid>

                  {/* UPDATED FILE UPLOAD UI */}
                  <Grid item xs={12}>
                    <Box
                      display="flex"
                      alignItems="center"
                      gap={2}
                      sx={{ mt: 1 }}
                    >
                      <Button
                        variant="outlined"
                        component="label"
                        size="small"
                        disabled={!canSaveConfig}
                        startIcon={<UploadFileIcon />}
                      >
                        {orderFile || existingDocId
                          ? "Replace PDF"
                          : "Upload Order PDF"}
                        <input
                          type="file"
                          hidden
                          accept="application/pdf"
                          onChange={(e) => {
                            if (e.target.files && e.target.files[0]) {
                              setOrderFile(e.target.files[0]);
                            }
                          }}
                        />
                      </Button>

                      {/* Show newly selected file */}
                      {orderFile ? (
                        <Box
                          display="flex"
                          alignItems="center"
                          gap={1}
                          sx={{ color: "success.main" }}
                        >
                          <PictureAsPdfIcon />
                          <Typography variant="body2" sx={{ fontWeight: 500 }}>
                            {orderFile.name}
                          </Typography>
                          <IconButton
                            size="small"
                            color="error"
                            onClick={() => setOrderFile(null)}
                            disabled={!canSaveConfig}
                            title="Remove selected file"
                          >
                            <CancelIcon fontSize="small" />
                          </IconButton>
                        </Box>
                      ) : existingDocId ? (
                        /* Show link to existing file */
                        <Box
                          display="flex"
                          alignItems="center"
                          gap={1}
                          sx={{ color: "text.secondary" }}
                        >
                          <CheckCircleIcon color="success" fontSize="small" />
                          <Typography variant="body2">
                            Current Order Uploaded
                          </Typography>
                          <Link
                            href={`/Base/DisplayFile?fileName=${existingDocId}`}
                            target="_blank"
                            rel="noopener noreferrer"
                            sx={{ fontWeight: 600, ml: 1 }}
                            underline="hover"
                          >
                            View PDF
                          </Link>
                        </Box>
                      ) : null}
                    </Box>
                  </Grid>

                  <Grid item xs={12}>
                    <Typography variant="subtitle2" sx={{ mt: 2, mb: 1 }}>
                      Step-wise Days Configuration:
                    </Typography>
                    {workflowSteps.length === 0 ? (
                      <Typography variant="body2" color="textSecondary">
                        No workflow steps found.
                      </Typography>
                    ) : (
                      workflowSteps.map((step, idx) => (
                        <Box
                          key={idx}
                          display="flex"
                          alignItems="center"
                          gap={2}
                          mb={1}
                        >
                          <Typography variant="body2" sx={{ flex: 1 }}>
                            {step.designation} ({step.accessLevel})
                          </Typography>
                          <TextField
                            type="number"
                            size="small"
                            label="Days"
                            value={stepDays[step.designation] || ""}
                            onChange={(e) =>
                              setStepDays({
                                ...stepDays,
                                [step.designation]: e.target.value,
                              })
                            }
                            sx={{ width: 100 }}
                            disabled={!canSaveConfig}
                          />
                        </Box>
                      ))
                    )}
                  </Grid>
                </Grid>
              </Paper>

              <Button
                variant="contained"
                color="success"
                onClick={handleSaveConfig}
                disabled={isSaving || !canSaveConfig}
                sx={{ mt: 2 }}
              >
                {isSaving ? (
                  <CircularProgress size={24} color="inherit" />
                ) : (
                  "Save Configuration"
                )}
              </Button>
            </>
          ))}
        <ToastContainer position="top-right" autoClose={3000} />
      </Container>
    </Box>
  );
}
