import React, { useEffect, useMemo, useState, useCallback } from "react";
import {
  Alert,
  Autocomplete,
  Box,
  Button,
  Chip,
  CircularProgress,
  Container,
  Dialog,
  DialogActions,
  DialogContent,
  DialogTitle,
  Divider,
  FormControlLabel,
  IconButton,
  InputAdornment,
  MenuItem,
  Paper,
  Skeleton,
  Snackbar,
  Stack,
  Switch,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  TextField,
  ToggleButton,
  ToggleButtonGroup,
  Tooltip,
  Typography,
} from "@mui/material";
import {
  Add as AddIcon,
  AddCircleOutline as AddRowIcon,
  EventBusy as EventBusyIcon,
  Delete as DeleteIcon,
  Edit as EditIcon,
  RemoveCircleOutline as RemoveRowIcon,
  Refresh as RefreshIcon,
  Search as SearchIcon,
  Visibility as VisibilityIcon,
} from "@mui/icons-material";
import axiosInstance from "../../axiosConfig";
import GovPageHeader from "../../components/gov/GovPageHeader";

const API_BASE = window.__CONFIG__?.API_URL || "";
const ADMIN_API = `${API_BASE}/api`;

/* ------------------------------------------------------------------ */
/* Helpers                                                             */
/* ------------------------------------------------------------------ */

// The backend (CronServices / UserController) parses intervals as "<int> <unit>"
// with unit in day(s) / month(s) / year(s). Keep exactly that format.
const UNITS = ["days", "months", "years"];

const parseDuration = (raw) => {
  const m = /^\s*(\d+)\s+(day|days|month|months|year|years)\s*$/i.exec(
    raw || "",
  );
  if (!m) return null;
  const unit = m[2].toLowerCase();
  return { n: Number(m[1]), unit: unit.endsWith("s") ? unit : `${unit}s` };
};

const formatDuration = (n, unit) => {
  const count = Number(n);
  if (!count || count < 1) return "";
  return `${count} ${count === 1 ? unit.replace(/s$/, "") : unit}`;
};

// Condition is stored as a JSON object string, e.g. {"KindOfDisability":"Temporary"}.
const parseConditionRows = (raw) => {
  if (!raw) return [];
  try {
    const obj = typeof raw === "string" ? JSON.parse(raw) : raw;
    if (!obj || typeof obj !== "object") return [];
    return Object.entries(obj).map(([field, value]) => ({
      field,
      value: value == null ? "" : String(value),
    }));
  } catch {
    return [];
  }
};

const serializeConditionRows = (rows) => {
  const obj = {};
  rows.forEach((r) => {
    const f = (r.field || "").trim();
    if (f) obj[f] = (r.value ?? "").toString().trim();
  });
  return Object.keys(obj).length ? JSON.stringify(obj) : "";
};

const MESSAGE_PLACEHOLDERS = [
  "{ApplicantName}",
  "{CertificateName}",
  "{ReferenceNumber}",
  "{ExpiryDate}",
];

const DEFAULT_FORM = {
  id: 0,
  serviceId: 0,
  typeCode: "",
  expirationName: "",
  description: "",
  conditions: [],
  basedOnField: true,
  valueField: "",
  validityN: 1,
  validityUnit: "years",
  validityRaw: null, // set when an existing value can't be parsed
  reminderN: "",
  reminderUnit: "days",
  reminderRaw: null,
  stopPaymentOnExpiry: false,
  graceN: "",
  graceUnit: "days",
  graceRaw: null,
  messageTemplate: "",
  isActive: true,
};

const fromDurationString = (raw, defaults) => {
  if (!raw) return { n: defaults.n, unit: defaults.unit, rawKeep: null };
  const p = parseDuration(raw);
  return p
    ? { n: p.n, unit: p.unit, rawKeep: null }
    : { n: "", unit: defaults.unit, rawKeep: raw };
};

const rowToForm = (c, selectedServiceId) => {
  const validity = fromDurationString(c.validityPeriod, {
    n: 1,
    unit: "years",
  });
  const reminder = fromDurationString(c.reminderBefore, {
    n: "",
    unit: "days",
  });
  const grace = fromDurationString(c.stopPaymentGracePeriod, {
    n: "",
    unit: "days",
  });
  return {
    id: c.id,
    serviceId: c.serviceId ?? selectedServiceId,
    typeCode: c.typeCode || "",
    expirationName: c.criterionName || c.expirationName || "",
    description: c.description || "",
    conditions: parseConditionRows(c.conditionField),
    basedOnField: c.basedOnField ?? true,
    valueField: c.valueField || "",
    validityN: validity.n,
    validityUnit: validity.unit,
    validityRaw: validity.rawKeep,
    reminderN: reminder.n,
    reminderUnit: reminder.unit,
    reminderRaw: reminder.rawKeep,
    stopPaymentOnExpiry: c.stopPaymentOnExpiry ?? false,
    graceN: grace.n,
    graceUnit: grace.unit,
    graceRaw: grace.rawKeep,
    messageTemplate: c.messageTemplate || "",
    isActive: c.isActive ?? true,
  };
};

// A duration value from the form: keep an unparseable legacy string untouched
// until the admin types a new number.
const durationValue = (n, unit, raw) =>
  raw && (n === "" || n == null) ? raw : formatDuration(n, unit);

/* ------------------------------------------------------------------ */
/* Small presentational pieces                                         */
/* ------------------------------------------------------------------ */

function DurationField({ label, n, unit, raw, onChange, helperText, disabled }) {
  return (
    <Box>
      <Stack direction="row" spacing={1}>
        <TextField
          label={label}
          type="number"
          size="small"
          disabled={disabled}
          value={n}
          placeholder={raw || ""}
          onChange={(e) => onChange({ n: e.target.value, unit, raw: null })}
          inputProps={{ min: 1 }}
          sx={{ flex: 1 }}
          InputLabelProps={{ shrink: true }}
        />
        <TextField
          select
          size="small"
          disabled={disabled}
          value={unit}
          onChange={(e) => onChange({ n, unit: e.target.value, raw })}
          sx={{ width: 120 }}
          inputProps={{ "aria-label": `${label} unit` }}
        >
          {UNITS.map((u) => (
            <MenuItem key={u} value={u}>
              {u}
            </MenuItem>
          ))}
        </TextField>
      </Stack>
      {(helperText || raw) && (
        <Typography variant="caption" color="text.secondary">
          {raw ? `Existing value "${raw}" — enter a number to replace it.` : helperText}
        </Typography>
      )}
    </Box>
  );
}

function SectionTitle({ step, title, subtitle }) {
  return (
    <Box sx={{ mb: 1.5 }}>
      <Stack direction="row" spacing={1.25} alignItems="center">
        <Box
          sx={{
            width: 24,
            height: 24,
            borderRadius: "50%",
            bgcolor: "primary.main",
            color: "#fff",
            fontSize: 13,
            fontWeight: 700,
            display: "flex",
            alignItems: "center",
            justifyContent: "center",
          }}
        >
          {step}
        </Box>
        <Typography variant="subtitle1" fontWeight={700}>
          {title}
        </Typography>
      </Stack>
      {subtitle && (
        <Typography variant="body2" color="text.secondary" sx={{ ml: 4.5 }}>
          {subtitle}
        </Typography>
      )}
    </Box>
  );
}

const describeRule = (f, serviceName) => {
  const conds = f.conditions.filter((c) => (c.field || "").trim());
  const who = conds.length
    ? `applicants${serviceName ? ` of ${serviceName}` : ""} where ${conds
        .map((c) => (c.value ? `${c.field} is "${c.value}"` : `${c.field} is filled`))
        .join(" and ")}`
    : `all applicants${serviceName ? ` of ${serviceName}` : ""}`;

  const when = f.basedOnField
    ? f.valueField
      ? `the date in "${f.valueField}"`
      : "the date in (choose a date field)"
    : `${durationValue(f.validityN, f.validityUnit, f.validityRaw) || "(set a period)"} after sanction`;

  const reminder = durationValue(f.reminderN, f.reminderUnit, f.reminderRaw);
  const grace = durationValue(f.graceN, f.graceUnit, f.graceRaw);

  const parts = [`For ${who}, eligibility expires on ${when}.`];
  parts.push(
    reminder
      ? `A reminder is sent ${reminder} before expiry.`
      : "No reminder is sent.",
  );
  if (f.stopPaymentOnExpiry)
    parts.push(
      grace
        ? `Payment stops ${grace} after expiry.`
        : "Payment stops on expiry.",
    );
  return parts.join(" ");
};

/* ------------------------------------------------------------------ */
/* Main component                                                      */
/* ------------------------------------------------------------------ */

export default function ManageEligibilityCriteria() {
  const [services, setServices] = useState([]);
  const [criteria, setCriteria] = useState([]);
  const [formFields, setFormFields] = useState([]);
  const [selectedServiceId, setSelectedServiceId] = useState(0);
  const [loadingServices, setLoadingServices] = useState(false);
  const [loadingCriteria, setLoadingCriteria] = useState(false);
  const [loadingFields, setLoadingFields] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [search, setSearch] = useState("");
  const [snack, setSnack] = useState({ open: false, severity: "success", text: "" });

  const [formOpen, setFormOpen] = useState(false);
  const [isEditing, setIsEditing] = useState(false);
  const [formData, setFormData] = useState({ ...DEFAULT_FORM });
  const [touched, setTouched] = useState(false);

  const [deleteTarget, setDeleteTarget] = useState(null);

  const [previewOpen, setPreviewOpen] = useState(false);
  const [previewTitle, setPreviewTitle] = useState("");
  const [previewData, setPreviewData] = useState([]);
  const [loadingPreview, setLoadingPreview] = useState(false);

  const notify = useCallback(
    (text, severity = "success") => setSnack({ open: true, severity, text }),
    [],
  );

  const selectedService = useMemo(
    () => services.find((s) => (s.serviceId ?? s.id) === selectedServiceId),
    [services, selectedServiceId],
  );
  const selectedServiceName =
    selectedService?.serviceName || selectedService?.nameShort || "";

  /* ---------------------------- data loading ---------------------------- */

  const loadServices = async () => {
    setLoadingServices(true);
    try {
      const json = (await axiosInstance.get("/Base/GetServices")).data;
      if (json && json.status) setServices(json.services || json.data || []);
      else notify(json?.message || "Failed to load services", "error");
    } catch (e) {
      console.error(e);
      notify("Error loading services", "error");
    } finally {
      setLoadingServices(false);
    }
  };

  const loadCriteria = async (serviceId) => {
    if (!serviceId) {
      setCriteria([]);
      return;
    }
    setLoadingCriteria(true);
    setError("");
    try {
      const json = (
        await axiosInstance.get(
          `${ADMIN_API}/geteligibilitycriteria?serviceId=${serviceId}`,
        )
      ).data;
      if (json && json.status) setCriteria(json.data || []);
      else setError(json?.message || "Failed to load criteria");
    } catch (e) {
      console.error(e);
      setError("Error loading criteria");
    } finally {
      setLoadingCriteria(false);
    }
  };

  const loadFormFields = async (serviceId) => {
    if (!serviceId) {
      setFormFields([]);
      return;
    }
    setLoadingFields(true);
    try {
      const json = (
        await axiosInstance.get(
          `${ADMIN_API}/getserviceformfields?serviceId=${serviceId}`,
        )
      ).data;
      setFormFields(json && json.status ? json.fields || [] : []);
    } catch (e) {
      console.error(e);
      setFormFields([]);
    } finally {
      setLoadingFields(false);
    }
  };

  useEffect(() => {
    loadServices();
  }, []);

  useEffect(() => {
    if (selectedServiceId) {
      loadCriteria(selectedServiceId);
      loadFormFields(selectedServiceId);
    } else {
      setCriteria([]);
      setFormFields([]);
    }
  }, [selectedServiceId]);

  /* ----------------------------- derived data ---------------------------- */

  // Unique by name: the same field name can appear under several sections/paths.
  const fieldOptions = useMemo(() => {
    const seen = new Set();
    return formFields
      .filter((f) => f.name && !seen.has(f.name) && seen.add(f.name))
      .sort((a, b) =>
        (a.section || "Other").localeCompare(b.section || "Other"),
      );
  }, [formFields]);

  const dateFieldOptions = useMemo(() => {
    const dates = fieldOptions.filter((f) =>
      /date/i.test(f.type || "") || /date|valid|expir|upto/i.test(f.name || ""),
    );
    return dates.length ? dates : fieldOptions;
  }, [fieldOptions]);

  const filteredCriteria = useMemo(() => {
    const s = search.trim().toLowerCase();
    if (!s) return criteria;
    return criteria.filter(
      (c) =>
        (c.criterionName || c.expirationName || "").toLowerCase().includes(s) ||
        (c.typeCode || "").toLowerCase().includes(s) ||
        (c.conditionField || "").toLowerCase().includes(s),
    );
  }, [criteria, search]);

  /* ------------------------------- form ops ------------------------------ */

  const patch = (p) => setFormData((prev) => ({ ...prev, ...p }));

  const openCreate = () => {
    setFormData({ ...DEFAULT_FORM, serviceId: selectedServiceId, conditions: [] });
    setIsEditing(false);
    setTouched(false);
    setFormOpen(true);
  };

  const openEdit = (c) => {
    setFormData(rowToForm(c, selectedServiceId));
    setIsEditing(true);
    setTouched(false);
    setFormOpen(true);
  };

  const setCondition = (idx, p) =>
    setFormData((prev) => ({
      ...prev,
      conditions: prev.conditions.map((c, i) => (i === idx ? { ...c, ...p } : c)),
    }));

  const addCondition = () =>
    setFormData((prev) => ({
      ...prev,
      conditions: [...prev.conditions, { field: "", value: "" }],
    }));

  const removeCondition = (idx) =>
    setFormData((prev) => ({
      ...prev,
      conditions: prev.conditions.filter((_, i) => i !== idx),
    }));

  const insertPlaceholder = (ph) =>
    patch({
      messageTemplate:
        formData.messageTemplate +
        (formData.messageTemplate && !/\s$/.test(formData.messageTemplate) ? " " : "") +
        ph,
    });

  // Validation
  const errors = useMemo(() => {
    const e = {};
    if (!formData.expirationName.trim()) e.expirationName = "Name is required";
    if (!formData.typeCode.trim()) e.typeCode = "Type code is required";
    else if (/\s/.test(formData.typeCode.trim()))
      e.typeCode = "No spaces — use letters, digits and underscores";
    if (formData.basedOnField) {
      if (!formData.valueField.trim()) e.valueField = "Choose the date field";
    } else if (
      !durationValue(formData.validityN, formData.validityUnit, formData.validityRaw)
    ) {
      e.validity = "Enter the validity period";
    }
    if (
      formData.stopPaymentOnExpiry &&
      formData.graceN !== "" &&
      Number(formData.graceN) < 0
    )
      e.grace = "Must be positive";
    // Placeholders used in the template must be known
    const used = formData.messageTemplate.match(/\{[^{}\s]+\}/g) || [];
    const unknown = used.filter((p) => !MESSAGE_PLACEHOLDERS.includes(p));
    if (unknown.length) e.messageTemplate = `Unknown placeholder: ${[...new Set(unknown)].join(", ")}`;
    return e;
  }, [formData]);

  const hasErrors = Object.keys(errors).length > 0;

  const handleSubmit = async (ev) => {
    ev.preventDefault();
    setTouched(true);
    if (hasErrors) return;
    setSaving(true);
    try {
      const payload = {
        id: formData.id,
        serviceId: formData.serviceId,
        typeCode: formData.typeCode.trim(),
        expirationName: formData.expirationName.trim(),
        description: formData.description,
        conditionField: serializeConditionRows(formData.conditions),
        basedOnField: formData.basedOnField,
        valueField: formData.basedOnField ? formData.valueField.trim() : "",
        validityPeriod: formData.basedOnField
          ? ""
          : durationValue(formData.validityN, formData.validityUnit, formData.validityRaw),
        reminderBefore: durationValue(
          formData.reminderN,
          formData.reminderUnit,
          formData.reminderRaw,
        ),
        stopPaymentOnExpiry: formData.stopPaymentOnExpiry,
        stopPaymentGracePeriod: formData.stopPaymentOnExpiry
          ? durationValue(formData.graceN, formData.graceUnit, formData.graceRaw)
          : "",
        messageTemplate: formData.messageTemplate,
        isActive: formData.isActive,
      };

      const url = isEditing
        ? `${ADMIN_API}/updateeligibilitycriteria/${formData.id}`
        : `${ADMIN_API}/createeligibilitycriteria`;
      const json = (
        await axiosInstance.request({
          url,
          method: isEditing ? "PUT" : "POST",
          data: payload,
        })
      ).data;
      if (json.status) {
        notify(json.message || "Saved successfully");
        setFormOpen(false);
        await loadCriteria(selectedServiceId);
      } else {
        notify(json.message || "Save failed", "error");
      }
    } catch (err) {
      console.error(err);
      // Show the server's message (e.g. duplicate type code) when there is one.
      notify(err?.response?.data?.message || "Error saving criterion", "error");
    } finally {
      setSaving(false);
    }
  };

  const confirmDelete = async () => {
    const c = deleteTarget;
    if (!c) return;
    try {
      const json = (
        await axiosInstance.delete(`${ADMIN_API}/deleteeligibilitycriteria/${c.id}`)
      ).data;
      if (json.status) {
        notify("Criterion deactivated");
        await loadCriteria(selectedServiceId);
      } else notify(json.message || "Delete failed", "error");
    } catch (err) {
      console.error(err);
      notify(err?.response?.data?.message || "Error deleting criterion", "error");
    } finally {
      setDeleteTarget(null);
    }
  };

  const handlePreview = async (c) => {
    setPreviewTitle(c.criterionName || c.expirationName || c.typeCode);
    setPreviewOpen(true);
    setLoadingPreview(true);
    setPreviewData([]);
    try {
      const json = (
        await axiosInstance.get(
          `${ADMIN_API}/previeweligibilitycriteria?serviceId=${c.serviceId ?? selectedServiceId}&criteriaId=${c.id}`,
        )
      ).data;
      if (json.status) setPreviewData(json.data || []);
      else notify(json.message || "Preview failed", "error");
    } catch (err) {
      console.error(err);
      notify("Error loading preview", "error");
    } finally {
      setLoadingPreview(false);
    }
  };

  const formatDate = (d) => {
    if (!d) return "N/A";
    const dt = new Date(d);
    return Number.isNaN(dt.getTime()) ? String(d) : dt.toLocaleDateString();
  };

  /* -------------------------------- render ------------------------------- */

  const renderCondition = (raw) => {
    const rows = parseConditionRows(raw);
    if (!rows.length)
      return <Chip size="small" variant="outlined" label="All applicants" />;
    return (
      <Stack direction="row" spacing={0.5} useFlexGap flexWrap="wrap">
        {rows.map((r) => (
          <Chip
            key={r.field}
            size="small"
            color="primary"
            variant="outlined"
            label={r.value ? `${r.field} = ${r.value}` : `${r.field} filled`}
          />
        ))}
      </Stack>
    );
  };

  const renderBasis = (c) =>
    c.basedOnField ? (
      <Typography variant="body2">
        Date in <b>{c.valueField || "—"}</b>
      </Typography>
    ) : (
      <Typography variant="body2">
        <b>{c.validityPeriod || "—"}</b> after sanction
      </Typography>
    );

  const tableHeadSx = {
    "& th": {
      bgcolor: "#F1F5F9",
      fontWeight: 700,
      color: "text.secondary",
      fontSize: "0.78rem",
      textTransform: "uppercase",
      letterSpacing: 0.4,
    },
  };

  return (
    <Box sx={{ bgcolor: "#F8FAFC", minHeight: "100vh", py: 4 }}>
      <Container maxWidth="lg">
        <GovPageHeader
          title="Eligibility Criteria"
          hindiTitle="पात्रता मानदंड"
          subtitle="Define when an applicant's eligibility expires, who is reminded, and whether payment stops"
          icon={<EventBusyIcon sx={{ fontSize: 32, color: "primary.main" }} />}
          actions={
            <Button
              variant="outlined"
              startIcon={<RefreshIcon />}
              onClick={loadServices}
              disabled={loadingServices}
            >
              Refresh services
            </Button>
          }
        />

        {error && (
          <Alert severity="error" sx={{ mb: 2 }} onClose={() => setError("")}>
            {error}
          </Alert>
        )}

        {/* Toolbar */}
        <Paper variant="outlined" sx={{ p: 2, mb: 2, borderRadius: 2 }}>
          <Stack
            direction={{ xs: "column", md: "row" }}
            spacing={2}
            alignItems={{ md: "center" }}
          >
            <TextField
              select
              size="small"
              label="Service"
              value={selectedServiceId}
              onChange={(e) => setSelectedServiceId(Number(e.target.value))}
              disabled={loadingServices}
              sx={{ minWidth: 280, flex: { md: 1 } }}
            >
              <MenuItem value={0}>
                <em>Select a service</em>
              </MenuItem>
              {services.map((s) => (
                <MenuItem key={s.serviceId ?? s.id} value={s.serviceId ?? s.id}>
                  {s.serviceName || s.nameShort}
                </MenuItem>
              ))}
            </TextField>
            <TextField
              size="small"
              placeholder="Search by name, code or condition"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              disabled={!selectedServiceId}
              sx={{ flex: { md: 1 } }}
              InputProps={{
                startAdornment: (
                  <InputAdornment position="start">
                    <SearchIcon fontSize="small" />
                  </InputAdornment>
                ),
              }}
              inputProps={{ "aria-label": "Search criteria" }}
            />
            <Button
              variant="contained"
              startIcon={<AddIcon />}
              onClick={openCreate}
              disabled={!selectedServiceId}
              sx={{ whiteSpace: "nowrap" }}
            >
              New criterion
            </Button>
          </Stack>
        </Paper>

        {/* Criteria table */}
        <TableContainer component={Paper} variant="outlined" sx={{ borderRadius: 2 }}>
          <Table size="medium">
            <TableHead>
              <TableRow sx={tableHeadSx}>
                <TableCell>Criterion</TableCell>
                <TableCell>Applies to</TableCell>
                <TableCell>Expires</TableCell>
                <TableCell>Reminder &amp; payment</TableCell>
                <TableCell align="right">Actions</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {loadingCriteria ? (
                [0, 1, 2].map((i) => (
                  <TableRow key={i}>
                    {[0, 1, 2, 3, 4].map((j) => (
                      <TableCell key={j}>
                        <Skeleton />
                      </TableCell>
                    ))}
                  </TableRow>
                ))
              ) : filteredCriteria.length === 0 ? (
                <TableRow>
                  <TableCell colSpan={5} align="center" sx={{ py: 6 }}>
                    <Typography color="text.secondary">
                      {!selectedServiceId
                        ? "Select a service to see its eligibility criteria."
                        : search
                          ? "No criteria match your search."
                          : "No criteria defined for this service yet."}
                    </Typography>
                    {selectedServiceId && !search && (
                      <Button sx={{ mt: 1.5 }} startIcon={<AddIcon />} onClick={openCreate}>
                        Create the first one
                      </Button>
                    )}
                  </TableCell>
                </TableRow>
              ) : (
                filteredCriteria.map((c) => (
                  <TableRow key={c.id} hover>
                    <TableCell sx={{ maxWidth: 280 }}>
                      <Stack direction="row" spacing={1} alignItems="center" useFlexGap flexWrap="wrap">
                        <Typography fontWeight={600}>
                          {c.criterionName || c.expirationName}
                        </Typography>
                        {!c.isActive && <Chip size="small" label="Inactive" />}
                      </Stack>
                      <Typography
                        variant="caption"
                        sx={{ fontFamily: "monospace", color: "text.secondary" }}
                      >
                        {c.typeCode}
                      </Typography>
                      {c.description && (
                        <Typography variant="body2" color="text.secondary">
                          {c.description}
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell>{renderCondition(c.conditionField)}</TableCell>
                    <TableCell>{renderBasis(c)}</TableCell>
                    <TableCell>
                      <Typography variant="body2">
                        {c.reminderBefore
                          ? `Reminder ${c.reminderBefore} before`
                          : "No reminder"}
                      </Typography>
                      {c.stopPaymentOnExpiry ? (
                        <Chip
                          size="small"
                          color="error"
                          variant="outlined"
                          sx={{ mt: 0.5 }}
                          label={
                            c.stopPaymentGracePeriod
                              ? `Stops payment after ${c.stopPaymentGracePeriod}`
                              : "Stops payment on expiry"
                          }
                        />
                      ) : (
                        <Typography variant="caption" color="text.secondary" display="block">
                          Payment continues
                        </Typography>
                      )}
                    </TableCell>
                    <TableCell align="right" sx={{ whiteSpace: "nowrap" }}>
                      <Tooltip title="Preview matching applications">
                        <IconButton
                          aria-label={`Preview ${c.criterionName || c.typeCode}`}
                          onClick={() => handlePreview(c)}
                        >
                          <VisibilityIcon fontSize="small" />
                        </IconButton>
                      </Tooltip>
                      <Tooltip title="Edit">
                        <IconButton
                          aria-label={`Edit ${c.criterionName || c.typeCode}`}
                          onClick={() => openEdit(c)}
                        >
                          <EditIcon fontSize="small" />
                        </IconButton>
                      </Tooltip>
                      <Tooltip title="Deactivate">
                        <IconButton
                          color="error"
                          aria-label={`Deactivate ${c.criterionName || c.typeCode}`}
                          onClick={() => setDeleteTarget(c)}
                        >
                          <DeleteIcon fontSize="small" />
                        </IconButton>
                      </Tooltip>
                    </TableCell>
                  </TableRow>
                ))
              )}
            </TableBody>
          </Table>
        </TableContainer>
      </Container>

      {/* ------------------------- create / edit dialog ------------------------ */}
      <Dialog
        open={formOpen}
        onClose={saving ? undefined : () => setFormOpen(false)}
        maxWidth="md"
        fullWidth
        scroll="paper"
      >
        <form onSubmit={handleSubmit} noValidate>
          <DialogTitle sx={{ fontWeight: 700 }}>
            {isEditing ? "Edit eligibility criterion" : "New eligibility criterion"}
            {selectedServiceName && (
              <Typography variant="body2" color="text.secondary">
                {selectedServiceName}
              </Typography>
            )}
          </DialogTitle>
          <DialogContent dividers>
            <Alert severity="info" icon={false} sx={{ mb: 3 }}>
              <Typography variant="caption" fontWeight={700} display="block">
                WHAT THIS RULE DOES
              </Typography>
              {describeRule(formData, selectedServiceName)}
            </Alert>

            {/* 1. Basics */}
            <SectionTitle step={1} title="Basics" />
            <Stack spacing={2} sx={{ mb: 3 }}>
              <Stack direction={{ xs: "column", sm: "row" }} spacing={2}>
                <TextField
                  required
                  fullWidth
                  size="small"
                  label="Name"
                  placeholder="e.g. PCP UDID card expiry"
                  value={formData.expirationName}
                  onChange={(e) => patch({ expirationName: e.target.value })}
                  error={touched && !!errors.expirationName}
                  helperText={touched && errors.expirationName}
                />
                <TextField
                  required
                  fullWidth
                  size="small"
                  label="Type code"
                  placeholder="e.g. PCP_UDID_EXPIRY"
                  value={formData.typeCode}
                  onChange={(e) => patch({ typeCode: e.target.value })}
                  error={touched && !!errors.typeCode}
                  helperText={
                    (touched && errors.typeCode) || "Unique identifier for this rule"
                  }
                />
              </Stack>
              <TextField
                fullWidth
                size="small"
                label="Description"
                value={formData.description}
                onChange={(e) => patch({ description: e.target.value })}
              />
            </Stack>

            <Divider sx={{ mb: 2.5 }} />

            {/* 2. Who */}
            <SectionTitle
              step={2}
              title="Who it applies to"
              subtitle="Every condition must match. Leave empty to apply to all applicants of the service."
            />
            <Stack spacing={1.5} sx={{ mb: 3 }}>
              {formData.conditions.map((cond, idx) => (
                <Stack key={idx} direction="row" spacing={1.5} alignItems="flex-start">
                  <Autocomplete
                    freeSolo
                    fullWidth
                    size="small"
                    loading={loadingFields}
                    options={fieldOptions}
                    groupBy={(o) => o.section || "Other"}
                    getOptionLabel={(o) => (typeof o === "string" ? o : o.name)}
                    inputValue={cond.field}
                    onInputChange={(_, v) => setCondition(idx, { field: v })}
                    renderInput={(params) => (
                      <TextField {...params} label="Form field" placeholder="Pick or type a field name" />
                    )}
                  />
                  <TextField
                    fullWidth
                    size="small"
                    label="Equals"
                    placeholder="e.g. Temporary"
                    value={cond.value}
                    onChange={(e) => setCondition(idx, { value: e.target.value })}
                  />
                  <Tooltip title="Remove condition">
                    <IconButton
                      aria-label="Remove condition"
                      onClick={() => removeCondition(idx)}
                      sx={{ mt: 0.25 }}
                    >
                      <RemoveRowIcon />
                    </IconButton>
                  </Tooltip>
                </Stack>
              ))}
              <Box>
                <Button size="small" startIcon={<AddRowIcon />} onClick={addCondition}>
                  Add condition
                </Button>
              </Box>
            </Stack>

            <Divider sx={{ mb: 2.5 }} />

            {/* 3. When */}
            <SectionTitle step={3} title="When it expires" />
            <Stack spacing={2} sx={{ mb: 3 }}>
              <ToggleButtonGroup
                exclusive
                size="small"
                color="primary"
                value={formData.basedOnField ? "field" : "period"}
                onChange={(_, v) => v && patch({ basedOnField: v === "field" })}
                aria-label="Expiry basis"
              >
                <ToggleButton value="field">From a date in the application</ToggleButton>
                <ToggleButton value="period">A period after sanction</ToggleButton>
              </ToggleButtonGroup>

              {formData.basedOnField ? (
                <Autocomplete
                  freeSolo
                  size="small"
                  loading={loadingFields}
                  options={dateFieldOptions}
                  groupBy={(o) => o.section || "Other"}
                  getOptionLabel={(o) => (typeof o === "string" ? o : o.name)}
                  inputValue={formData.valueField}
                  onInputChange={(_, v) => patch({ valueField: v })}
                  renderInput={(params) => (
                    <TextField
                      {...params}
                      required
                      label="Date field holding the expiry date"
                      placeholder="e.g. IfTemporaryDisabilityUdidCardValidUpto"
                      error={touched && !!errors.valueField}
                      helperText={
                        (touched && errors.valueField) ||
                        "Showing date-like fields first; you can also type a field name"
                      }
                    />
                  )}
                />
              ) : (
                <Box sx={{ maxWidth: 320 }}>
                  <DurationField
                    label="Valid for"
                    n={formData.validityN}
                    unit={formData.validityUnit}
                    raw={formData.validityRaw}
                    onChange={({ n, unit, raw }) =>
                      patch({ validityN: n, validityUnit: unit, validityRaw: raw })
                    }
                    helperText="e.g. 1 year = renew every year after sanction"
                  />
                  {touched && errors.validity && (
                    <Typography variant="caption" color="error">
                      {errors.validity}
                    </Typography>
                  )}
                </Box>
              )}
            </Stack>

            <Divider sx={{ mb: 2.5 }} />

            {/* 4. What happens */}
            <SectionTitle step={4} title="What happens" />
            <Stack spacing={2} sx={{ mb: 1 }}>
              <Stack direction={{ xs: "column", sm: "row" }} spacing={2} alignItems="flex-start">
                <Box sx={{ flex: 1, width: "100%" }}>
                  <DurationField
                    label="Send reminder before"
                    n={formData.reminderN}
                    unit={formData.reminderUnit}
                    raw={formData.reminderRaw}
                    onChange={({ n, unit, raw }) =>
                      patch({ reminderN: n, reminderUnit: unit, reminderRaw: raw })
                    }
                    helperText="Leave empty for no reminder"
                  />
                </Box>
                <Box sx={{ flex: 1, width: "100%" }}>
                  <DurationField
                    label="Stop payment after expiry by"
                    n={formData.graceN}
                    unit={formData.graceUnit}
                    raw={formData.graceRaw}
                    disabled={!formData.stopPaymentOnExpiry}
                    onChange={({ n, unit, raw }) =>
                      patch({ graceN: n, graceUnit: unit, graceRaw: raw })
                    }
                    helperText={
                      formData.stopPaymentOnExpiry
                        ? "Grace period; empty = stop immediately"
                        : "Turn on “Stop payment on expiry” first"
                    }
                  />
                </Box>
              </Stack>

              <FormControlLabel
                control={
                  <Switch
                    checked={formData.stopPaymentOnExpiry}
                    onChange={(e) => patch({ stopPaymentOnExpiry: e.target.checked })}
                  />
                }
                label="Stop payment on expiry"
              />

              <Box>
                <TextField
                  fullWidth
                  multiline
                  minRows={3}
                  size="small"
                  label="Message template (used in expiry emails)"
                  value={formData.messageTemplate}
                  onChange={(e) => patch({ messageTemplate: e.target.value })}
                  placeholder="Dear {ApplicantName}, your {CertificateName} under ref {ReferenceNumber} expires on {ExpiryDate}."
                  error={!!errors.messageTemplate}
                  helperText={errors.messageTemplate}
                />
                <Stack direction="row" spacing={0.75} useFlexGap flexWrap="wrap" sx={{ mt: 1 }} alignItems="center">
                  <Typography variant="caption" color="text.secondary">
                    Insert:
                  </Typography>
                  {MESSAGE_PLACEHOLDERS.map((ph) => (
                    <Chip
                      key={ph}
                      size="small"
                      label={ph}
                      onClick={() => insertPlaceholder(ph)}
                      variant="outlined"
                    />
                  ))}
                </Stack>
              </Box>

              <FormControlLabel
                control={
                  <Switch
                    checked={formData.isActive}
                    onChange={(e) => patch({ isActive: e.target.checked })}
                  />
                }
                label="Active"
              />
            </Stack>
          </DialogContent>
          <DialogActions sx={{ px: 3, py: 2 }}>
            <Button onClick={() => setFormOpen(false)} disabled={saving}>
              Cancel
            </Button>
            <Button
              type="submit"
              variant="contained"
              disabled={saving}
              startIcon={saving ? <CircularProgress size={16} color="inherit" /> : null}
            >
              {isEditing ? "Save changes" : "Create criterion"}
            </Button>
          </DialogActions>
        </form>
      </Dialog>

      {/* --------------------------- deactivate confirm ------------------------- */}
      <Dialog open={!!deleteTarget} onClose={() => setDeleteTarget(null)} maxWidth="xs" fullWidth>
        <DialogTitle sx={{ fontWeight: 700 }}>Deactivate criterion?</DialogTitle>
        <DialogContent>
          <Typography>
            “{deleteTarget?.criterionName || deleteTarget?.expirationName}” will stop
            applying to applications. It is deactivated, not erased.
          </Typography>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2 }}>
          <Button onClick={() => setDeleteTarget(null)}>Cancel</Button>
          <Button color="error" variant="contained" onClick={confirmDelete}>
            Deactivate
          </Button>
        </DialogActions>
      </Dialog>

      {/* -------------------------------- preview ------------------------------- */}
      <Dialog open={previewOpen} onClose={() => setPreviewOpen(false)} maxWidth="lg" fullWidth>
        <DialogTitle sx={{ fontWeight: 700 }}>
          Matching applications
          <Typography variant="body2" color="text.secondary">
            {previewTitle}
          </Typography>
        </DialogTitle>
        <DialogContent dividers>
          {loadingPreview ? (
            <Box sx={{ textAlign: "center", py: 4 }}>
              <CircularProgress />
            </Box>
          ) : previewData.length === 0 ? (
            <Alert severity="info">No matching applications found for this criterion.</Alert>
          ) : (
            <TableContainer>
              <Table size="small">
                <TableHead>
                  <TableRow sx={tableHeadSx}>
                    <TableCell>#</TableCell>
                    <TableCell>Reference no.</TableCell>
                    <TableCell>Source value</TableCell>
                    <TableCell>Expiry date</TableCell>
                    <TableCell>Days left</TableCell>
                  </TableRow>
                </TableHead>
                <TableBody>
                  {previewData.map((p, i) => (
                    <TableRow key={p.referenceNumber || i} hover>
                      <TableCell>{i + 1}</TableCell>
                      <TableCell>{p.referenceNumber}</TableCell>
                      <TableCell sx={{ fontFamily: "monospace" }}>
                        {p.matchingFieldValue}
                      </TableCell>
                      <TableCell>{formatDate(p.expirationDate)}</TableCell>
                      <TableCell>
                        {p.daysUntilExpiry !== null && p.daysUntilExpiry !== undefined ? (
                          <Chip
                            size="small"
                            color={
                              p.daysUntilExpiry < 0
                                ? "error"
                                : p.daysUntilExpiry < 30
                                  ? "warning"
                                  : "success"
                            }
                            label={
                              p.daysUntilExpiry < 0
                                ? `Expired ${Math.abs(p.daysUntilExpiry)} d ago`
                                : `${p.daysUntilExpiry} days`
                            }
                          />
                        ) : (
                          "N/A"
                        )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </TableContainer>
          )}
        </DialogContent>
        <DialogActions sx={{ px: 3, py: 2 }}>
          <Button onClick={() => setPreviewOpen(false)}>Close</Button>
        </DialogActions>
      </Dialog>

      <Snackbar
        open={snack.open}
        autoHideDuration={4500}
        onClose={() => setSnack((s) => ({ ...s, open: false }))}
        anchorOrigin={{ vertical: "bottom", horizontal: "center" }}
      >
        <Alert
          severity={snack.severity}
          variant="filled"
          onClose={() => setSnack((s) => ({ ...s, open: false }))}
        >
          {snack.text}
        </Alert>
      </Snackbar>
    </Box>
  );
}
