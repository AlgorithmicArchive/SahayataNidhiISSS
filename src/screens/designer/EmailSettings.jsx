import GovPageHeader from "../../components/gov/GovPageHeader";
import {
  Box,
  TextField,
  Typography,
  Button,
  Paper,
  Tabs,
  Tab,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  FormControlLabel,
  FormHelperText,
  Switch,
  Alert,
  IconButton,
  Accordion,
  AccordionSummary,
  AccordionDetails,
  Chip,
  Divider,
  Stack,
  Tooltip,
} from "@mui/material";
import AddIcon from "@mui/icons-material/Add";
import DeleteIcon from "@mui/icons-material/Delete";
import ExpandMoreIcon from "@mui/icons-material/ExpandMore";
import EmailOutlinedIcon from "@mui/icons-material/EmailOutlined";
import SmsOutlinedIcon from "@mui/icons-material/SmsOutlined";
import { Row, Col } from "react-bootstrap";
import React, { useState, useEffect, useMemo } from "react";
import { useForm, Controller } from "react-hook-form";
import { toast, ToastContainer } from "react-toastify";
import axiosInstance from "../../axiosConfig";
import ReactQuill from "react-quill";
import "react-quill/dist/quill.snow.css";

const uid = () =>
  typeof crypto !== "undefined" && crypto.randomUUID
    ? crypto.randomUUID()
    : `id-${Date.now()}-${Math.random().toString(16).slice(2)}`;

const ACTIONS = [
  "Submission",
  "Resubmission",
  "Sanction",
  "Reject",
  "Forward",
  "ReturnToCitizen",
  "ReturnToPlayer",
  "OfficerAction",
];

export default function EmailManager() {
  const [tabValue, setTabValue] = useState(0);
  const handleTabChange = (event, newValue) => setTabValue(newValue);

  // =========================================================================
  // 1. Per-service Notification Rules
  //    Each action has independent email[] and sms[] lists; every entry has its
  //    own "Send To" recipients and (when targeting the citizen) its own
  //    recipientFields mapping so the dispatcher knows which form fields hold
  //    the citizen's email/mobile. Single source: services.notificationconfig.
  // =========================================================================
  const NotificationRules = () => {
    const [services, setServices] = useState([]);
    const [steps, setSteps] = useState([]);
    const [formFields, setFormFields] = useState([]);
    const [config, setConfig] = useState({});
    const [selectedServiceId, setSelectedServiceId] = useState("");
    const [selectedAction, setSelectedAction] = useState("");
    const [emailEntries, setEmailEntries] = useState([]);
    const [smsEntries, setSmsEntries] = useState([]);
    const [saving, setSaving] = useState(false);

    useEffect(() => {
      axiosInstance
        .get("/Base/GetServices")
        .then((r) => {
          if (r.data.status && r.data.services) setServices(r.data.services);
        })
        .catch(console.error);
    }, []);

    useEffect(() => {
      if (!selectedServiceId) {
        setSteps([]);
        setConfig({});
        setEmailEntries([]);
        setSmsEntries([]);
        setFormFields([]);
        return;
      }
      axiosInstance
        .get("/Designer/GetServiceWorkflowSteps", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setSteps(r.data.steps || []))
        .catch(console.error);
      axiosInstance
        .get("/Designer/GetFormElementsForEmail", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setFormFields(r.data.names || []))
        .catch(console.error);
      axiosInstance
        .get("/Designer/GetNotificationConfig", {
          params: { serviceId: selectedServiceId },
        })
        .then((r) => setConfig(r.data.config || {}))
        .catch(console.error);
    }, [selectedServiceId]);

    const recipientOptions = useMemo(
      () => [
        { value: "Citizen", label: "Citizen (Applicant)" },
        { value: "ActingOfficer", label: "Acting Officer" },
        ...steps.map((s) => ({
          value: `WorkflowStep:${s.step}`,
          label: `${s.designation}${s.accessLevel ? ` (${s.accessLevel})` : ""}`,
        })),
      ],
      [steps],
    );

    const labelFor = (key) =>
      recipientOptions.find((o) => o.value === key)?.label || key;

    const toKeys = (recips) =>
      (recips || []).map((r) =>
        r.type === "WorkflowStep" ? `WorkflowStep:${r.step}` : r.type,
      );

    const fromKeys = (keys) =>
      (keys || [])
        .map((k) =>
          k.startsWith("WorkflowStep:")
            ? { type: "WorkflowStep", step: Number(k.split(":")[1]) }
            : { type: k },
        )
        .filter((r) =>
          r.type === "WorkflowStep" ? !Number.isNaN(r.step) : true,
        );

    // Load the selected action's rule into the two entry lists (new shape first,
    // then a legacy fallback for rows not yet migrated).
    useEffect(() => {
      if (!selectedAction) {
        setEmailEntries([]);
        setSmsEntries([]);
        return;
      }
      const rule = config[selectedAction] || {};
      const channel = (rule.channel || "Both").toLowerCase();

      if (Array.isArray(rule.email)) {
        setEmailEntries(
          rule.email.map((e) => ({
            id: uid(),
            enabled: e.enabled !== false,
            name: e.name || "",
            recipients: toKeys(e.recipients),
            recipientFields: e.recipientFields || {},
            subject: e.subject || "",
            template: e.template || "",
          })),
        );
      } else {
        const subj = rule.email?.subject ?? rule.emailSubject ?? "";
        const tpl = rule.email?.template ?? rule.emailTemplate ?? "";
        setEmailEntries(
          tpl && (channel === "email" || channel === "both")
            ? [
                {
                  id: uid(),
                  enabled: true,
                  name: "",
                  recipients: toKeys(rule.recipients),
                  recipientFields: rule.recipientFields || {},
                  subject: subj,
                  template: tpl,
                },
              ]
            : [],
        );
      }

      if (Array.isArray(rule.sms)) {
        setSmsEntries(
          rule.sms.map((e) => ({
            id: uid(),
            enabled: e.enabled !== false,
            name: e.name || "",
            recipients: toKeys(e.recipients ?? rule.recipients),
            recipientFields: e.recipientFields || {},
            template: e.template || "",
            templateId: e.templateId || "",
          })),
        );
      } else {
        const tpl = rule.smsTemplate || "";
        setSmsEntries(
          tpl && (channel === "sms" || channel === "both")
            ? [
                {
                  id: uid(),
                  enabled: true,
                  name: "",
                  recipients: toKeys(rule.recipients),
                  recipientFields: rule.recipientFields || {},
                  template: tpl,
                  templateId: rule.smsTemplateId || "",
                },
              ]
            : [],
        );
      }
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [selectedAction, config]);

    const variables = useMemo(
      () => [
        ...new Set([
          ...formFields,
          "ApplicantName",
          "ServiceName",
          "ReferenceNumber",
          "OfficerRole",
          "OfficerArea",
          "ActionTaken",
          "Date",
        ]),
      ],
      [formFields],
    );

    // Fields on the application form that plausibly hold the citizen's
    // email / mobile. Used to populate the "Citizen contact fields" pickers.
    const emailFieldOptions = useMemo(
      () => formFields.filter((f) => /email/i.test(f)),
      [formFields],
    );
    const mobileFieldOptions = useMemo(
      () => formFields.filter((f) => /mobile|phone/i.test(f)),
      [formFields],
    );

    const updateEntry = (setter) => (id, field, value) =>
      setter((prev) =>
        prev.map((e) => (e.id === id ? { ...e, [field]: value } : e)),
      );
    const updateEmail = updateEntry(setEmailEntries);
    const updateSms = updateEntry(setSmsEntries);

    const toggleRecipient = (setter) => (id, key) =>
      setter((prev) =>
        prev.map((e) =>
          e.id === id
            ? {
                ...e,
                recipients: e.recipients.includes(key)
                  ? e.recipients.filter((k) => k !== key)
                  : [...e.recipients, key],
              }
            : e,
        ),
      );

    const addEmail = () =>
      setEmailEntries((prev) => [
        ...prev,
        {
          id: uid(),
          enabled: true,
          name: "",
          recipients: ["Citizen"],
          recipientFields: {},
          subject: "",
          template: "",
        },
      ]);
    const addSms = () =>
      setSmsEntries((prev) => [
        ...prev,
        {
          id: uid(),
          enabled: true,
          name: "",
          recipients: ["Citizen"],
          recipientFields: {},
          template: "",
          templateId: "",
        },
      ]);

    const buildConfig = () => ({
      email: emailEntries.map((e) => ({
        enabled: e.enabled,
        name: e.name,
        recipients: fromKeys(e.recipients),
        recipientFields: e.recipientFields || {},
        subject: e.subject,
        template: e.template,
      })),
      sms: smsEntries.map((e) => ({
        enabled: e.enabled,
        name: e.name,
        recipients: fromKeys(e.recipients),
        recipientFields: e.recipientFields || {},
        template: e.template,
        templateId: e.templateId,
      })),
    });

    const handleSave = async () => {
      if (!selectedServiceId || !selectedAction) {
        toast.error("Please select a service and an action.");
        return;
      }
      setSaving(true);
      try {
        const formData = new FormData();
        formData.append("serviceId", selectedServiceId);
        formData.append("action", selectedAction);
        formData.append("rule", JSON.stringify(buildConfig()));
        const response = await axiosInstance.post(
          "/Designer/SaveNotificationConfig",
          formData,
        );
        if (response.data.status) {
          toast.success("Notification rule saved.");
          const res = await axiosInstance.get(
            "/Designer/GetNotificationConfig",
            { params: { serviceId: selectedServiceId } },
          );
          setConfig(res.data.config || {});
        } else toast.error(response.data.message || "Failed to save.");
      } catch (error) {
        const msg =
          error?.response?.data?.message ||
          error?.response?.data?.title ||
          "An error occurred while saving.";
        toast.error(msg);
      } finally {
        setSaving(false);
      }
    };

    const RecipientChips = ({ entry, setter }) => (
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 1 }}>
        {recipientOptions.map((opt) => {
          const active = entry.recipients.includes(opt.value);
          return (
            <Chip
              key={opt.value}
              label={opt.label}
              size="small"
              color={active ? "primary" : "default"}
              variant={active ? "filled" : "outlined"}
              onClick={() => toggleRecipient(setter)(entry.id, opt.value)}
              sx={{ cursor: "pointer" }}
            />
          );
        })}
      </Box>
    );

    // Lets the rule author pick which form field carries the citizen's
    // email / mobile. Only rendered when "Citizen" is a recipient.
    const RecipientFieldPicker = ({ entry, setter }) => {
      const hasCitizen = entry.recipients.includes("Citizen");
      if (!hasCitizen) return null;

      const setField = (key, value) =>
        setter((prev) =>
          prev.map((e) =>
            e.id === entry.id
              ? {
                  ...e,
                  recipientFields: {
                    ...(e.recipientFields || {}),
                    [key]: value,
                  },
                }
              : e,
          ),
        );

      return (
        <Box
          sx={{
            border: "1px dashed #c7c7c7",
            borderRadius: 1,
            p: 1.5,
            bgcolor: "grey.50",
          }}
        >
          <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
            Citizen contact fields in the application form
          </Typography>
          <Row>
            <Col md={6}>
              <FormControl fullWidth size="small">
                <InputLabel>Email field</InputLabel>
                <Select
                  value={entry.recipientFields?.citizenEmail || ""}
                  label="Email field"
                  onChange={(e) => setField("citizenEmail", e.target.value)}
                >
                  <MenuItem value="">
                    <em>Auto-detect</em>
                  </MenuItem>
                  {(emailFieldOptions.length
                    ? emailFieldOptions
                    : formFields
                  ).map((f) => (
                    <MenuItem key={f} value={f}>
                      {f}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Col>
            <Col md={6}>
              <FormControl fullWidth size="small">
                <InputLabel>Mobile field</InputLabel>
                <Select
                  value={entry.recipientFields?.citizenMobile || ""}
                  label="Mobile field"
                  onChange={(e) => setField("citizenMobile", e.target.value)}
                >
                  <MenuItem value="">
                    <em>Auto-detect</em>
                  </MenuItem>
                  {(mobileFieldOptions.length
                    ? mobileFieldOptions
                    : formFields
                  ).map((f) => (
                    <MenuItem key={f} value={f}>
                      {f}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Col>
          </Row>
          <FormHelperText>
            Leave empty to fall back to the common field names (Email,
            CitizenEmail, MobileNumber, Mobile, Phone…).
          </FormHelperText>
        </Box>
      );
    };

    const VariablePicker = ({ onPick }) => (
      <FormControl size="small" sx={{ minWidth: 220 }}>
        <InputLabel>Insert variable</InputLabel>
        <Select
          value=""
          label="Insert variable"
          onChange={(e) => e.target.value && onPick(e.target.value)}
        >
          <MenuItem value="" disabled>
            Select variable
          </MenuItem>
          {variables.map((f) => (
            <MenuItem key={f} value={f}>
              {f}
            </MenuItem>
          ))}
        </Select>
      </FormControl>
    );

    const SummaryChips = ({ entry }) => (
      <Box sx={{ display: "flex", flexWrap: "wrap", gap: 0.5, ml: 1 }}>
        {entry.recipients.length === 0 ? (
          <Chip
            label="No recipients"
            size="small"
            color="warning"
            variant="outlined"
          />
        ) : (
          entry.recipients.map((k) => (
            <Chip key={k} label={labelFor(k)} size="small" variant="outlined" />
          ))
        )}
      </Box>
    );

    const renderEmailAccordion = (entry) => (
      <Accordion
        key={entry.id}
        defaultExpanded={!entry.template}
        disableGutters
        elevation={0}
        sx={{
          border: "1px solid #e0e0e0",
          borderRadius: "8px !important",
          mb: 1.5,
          "&:before": { display: "none" },
          opacity: entry.enabled ? 1 : 0.6,
        }}
      >
        <AccordionSummary expandIcon={<ExpandMoreIcon />}>
          <Box
            sx={{
              display: "flex",
              alignItems: "center",
              width: "100%",
              gap: 1,
            }}
          >
            <Tooltip title={entry.enabled ? "Enabled" : "Disabled"}>
              <Switch
                size="small"
                checked={entry.enabled}
                onClick={(e) => e.stopPropagation()}
                onChange={(e) =>
                  updateEmail(entry.id, "enabled", e.target.checked)
                }
              />
            </Tooltip>
            <EmailOutlinedIcon fontSize="small" color="primary" />
            <Typography sx={{ fontWeight: 600, minWidth: 120 }}>
              {entry.name || entry.subject || "Email template"}
            </Typography>
            <SummaryChips entry={entry} />
          </Box>
        </AccordionSummary>
        <AccordionDetails>
          <Stack spacing={2}>
            <TextField
              size="small"
              label="Label (optional)"
              value={entry.name}
              onChange={(e) => updateEmail(entry.id, "name", e.target.value)}
              sx={{ maxWidth: 360 }}
            />
            <Box>
              <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
                Send To
              </Typography>
              <RecipientChips entry={entry} setter={setEmailEntries} />
            </Box>
            <RecipientFieldPicker entry={entry} setter={setEmailEntries} />
            <TextField
              size="small"
              label="Email Subject"
              fullWidth
              value={entry.subject}
              onChange={(e) => updateEmail(entry.id, "subject", e.target.value)}
            />
            <Box>
              <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
                Email Body (HTML)
              </Typography>
              <ReactQuill
                value={entry.template}
                onChange={(val) => updateEmail(entry.id, "template", val)}
                style={{
                  height: "180px",
                  marginBottom: "40px",
                  backgroundColor: "#fff",
                }}
              />
            </Box>
            <Box
              sx={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
              }}
            >
              <VariablePicker
                onPick={(v) =>
                  updateEmail(
                    entry.id,
                    "template",
                    (entry.template || "") + `{${v}}`,
                  )
                }
              />
              <Button
                color="error"
                size="small"
                startIcon={<DeleteIcon />}
                onClick={() =>
                  setEmailEntries((prev) =>
                    prev.filter((e) => e.id !== entry.id),
                  )
                }
              >
                Remove
              </Button>
            </Box>
          </Stack>
        </AccordionDetails>
      </Accordion>
    );

    const renderSmsAccordion = (entry) => (
      <Accordion
        key={entry.id}
        defaultExpanded={!entry.template}
        disableGutters
        elevation={0}
        sx={{
          border: "1px solid #e0e0e0",
          borderRadius: "8px !important",
          mb: 1.5,
          "&:before": { display: "none" },
          opacity: entry.enabled ? 1 : 0.6,
        }}
      >
        <AccordionSummary expandIcon={<ExpandMoreIcon />}>
          <Box
            sx={{
              display: "flex",
              alignItems: "center",
              width: "100%",
              gap: 1,
            }}
          >
            <Tooltip title={entry.enabled ? "Enabled" : "Disabled"}>
              <Switch
                size="small"
                checked={entry.enabled}
                onClick={(e) => e.stopPropagation()}
                onChange={(e) =>
                  updateSms(entry.id, "enabled", e.target.checked)
                }
              />
            </Tooltip>
            <SmsOutlinedIcon fontSize="small" color="success" />
            <Typography sx={{ fontWeight: 600, minWidth: 120 }}>
              {entry.name || "SMS template"}
            </Typography>
            <SummaryChips entry={entry} />
          </Box>
        </AccordionSummary>
        <AccordionDetails>
          <Stack spacing={2}>
            <TextField
              size="small"
              label="Label (optional)"
              value={entry.name}
              onChange={(e) => updateSms(entry.id, "name", e.target.value)}
              sx={{ maxWidth: 360 }}
            />
            <Box>
              <Typography variant="subtitle2" sx={{ mb: 1, fontWeight: 600 }}>
                Send To
              </Typography>
              <RecipientChips entry={entry} setter={setSmsEntries} />
            </Box>
            <RecipientFieldPicker entry={entry} setter={setSmsEntries} />
            <TextField
              multiline
              minRows={3}
              size="small"
              label="SMS Content (plain text)"
              fullWidth
              value={entry.template}
              onChange={(e) => updateSms(entry.id, "template", e.target.value)}
            />
            <TextField
              size="small"
              label="DLT Template ID"
              value={entry.templateId}
              onChange={(e) =>
                updateSms(entry.id, "templateId", e.target.value)
              }
              sx={{ maxWidth: 360 }}
              helperText="19-digit DLT ID registered for this pattern."
            />
            <Box
              sx={{
                display: "flex",
                justifyContent: "space-between",
                alignItems: "center",
              }}
            >
              <VariablePicker
                onPick={(v) =>
                  updateSms(
                    entry.id,
                    "template",
                    (entry.template || "") + `{${v}}`,
                  )
                }
              />
              <Button
                color="error"
                size="small"
                startIcon={<DeleteIcon />}
                onClick={() =>
                  setSmsEntries((prev) => prev.filter((e) => e.id !== entry.id))
                }
              >
                Remove
              </Button>
            </Box>
          </Stack>
        </AccordionDetails>
      </Accordion>
    );

    const SectionHeader = ({ icon, title, count, onAdd, addLabel }) => (
      <Box
        sx={{
          display: "flex",
          alignItems: "center",
          justifyContent: "space-between",
          mb: 1.5,
        }}
      >
        <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
          {icon}
          <Typography variant="h6" sx={{ fontWeight: 700 }}>
            {title}
          </Typography>
          <Chip label={count} size="small" color="primary" variant="outlined" />
        </Box>
        <Button
          variant="outlined"
          size="small"
          startIcon={<AddIcon />}
          onClick={onAdd}
        >
          {addLabel}
        </Button>
      </Box>
    );

    return (
      <Box sx={{ maxWidth: 1000, mx: "auto", p: 2 }}>
        {/* Sticky service / action selector */}
        <Paper
          elevation={0}
          sx={{
            position: "sticky",
            top: 8,
            zIndex: 5,
            p: 2,
            mb: 3,
            border: "1px solid #e0e0e0",
            borderRadius: 2,
            bgcolor: "background.paper",
          }}
        >
          <Row>
            <Col md={6}>
              <FormControl fullWidth size="small">
                <InputLabel>Select Service</InputLabel>
                <Select
                  value={selectedServiceId}
                  label="Select Service"
                  onChange={(e) => {
                    setSelectedServiceId(e.target.value);
                    setSelectedAction("");
                  }}
                >
                  <MenuItem value="" disabled>
                    Select a Service
                  </MenuItem>
                  {services.map((s) => (
                    <MenuItem key={s.serviceId} value={s.serviceId}>
                      {s.serviceName}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Col>
            <Col md={6}>
              <FormControl fullWidth size="small">
                <InputLabel>Select Action</InputLabel>
                <Select
                  value={selectedAction}
                  label="Select Action"
                  disabled={!selectedServiceId}
                  onChange={(e) => setSelectedAction(e.target.value)}
                >
                  <MenuItem value="" disabled>
                    Select an Action
                  </MenuItem>
                  {ACTIONS.map((a) => (
                    <MenuItem key={a} value={a}>
                      {a}
                    </MenuItem>
                  ))}
                </Select>
              </FormControl>
            </Col>
          </Row>
        </Paper>

        {!selectedAction ? (
          <Alert severity="info">
            Select a service and an action to configure its Email and SMS
            notifications. Each template can target a different audience.
          </Alert>
        ) : (
          <>
            <Paper
              elevation={0}
              sx={{
                p: 2.5,
                mb: 3,
                border: "1px solid #e0e0e0",
                borderRadius: 2,
              }}
            >
              <SectionHeader
                icon={<EmailOutlinedIcon color="primary" />}
                title="Email Notifications"
                count={emailEntries.length}
                onAdd={addEmail}
                addLabel="Add Email"
              />
              <FormHelperText sx={{ mb: 1.5 }}>
                Add one or more email templates. Each can be sent to a different
                recipient for the same action.
              </FormHelperText>
              {emailEntries.length === 0 ? (
                <Typography
                  variant="body2"
                  sx={{ color: "text.secondary", fontStyle: "italic" }}
                >
                  No email templates for this action.
                </Typography>
              ) : (
                emailEntries.map(renderEmailAccordion)
              )}
            </Paper>

            <Paper
              elevation={0}
              sx={{
                p: 2.5,
                mb: 3,
                border: "1px solid #e0e0e0",
                borderRadius: 2,
              }}
            >
              <SectionHeader
                icon={<SmsOutlinedIcon color="success" />}
                title="SMS Notifications"
                count={smsEntries.length}
                onAdd={addSms}
                addLabel="Add SMS"
              />
              <FormHelperText sx={{ mb: 1.5 }}>
                Add one or more SMS templates with their DLT IDs. Each can
                target a different recipient.
              </FormHelperText>
              {smsEntries.length === 0 ? (
                <Typography
                  variant="body2"
                  sx={{ color: "text.secondary", fontStyle: "italic" }}
                >
                  No SMS templates for this action.
                </Typography>
              ) : (
                smsEntries.map(renderSmsAccordion)
              )}
            </Paper>

            <Box
              sx={{
                position: "sticky",
                bottom: 8,
                display: "flex",
                justifyContent: "flex-end",
                gap: 2,
                p: 1.5,
                bgcolor: "background.paper",
                border: "1px solid #e0e0e0",
                borderRadius: 2,
              }}
            >
              <Button
                variant="contained"
                color="success"
                size="large"
                onClick={handleSave}
                disabled={saving}
              >
                {saving ? "Saving…" : "Save Notification Rule"}
              </Button>
            </Box>
          </>
        )}
      </Box>
    );
  };

  // =========================================================================
  // 2. SMS Settings (provider credentials only; templates are per-service)
  // =========================================================================
  const SmsSettings = () => {
    const { control, handleSubmit, reset } = useForm({
      defaultValues: {
        providername: "",
        providertype: "",
        apiurl: "",
        httpmethod: "POST",
        username: "",
        password: "",
        apikey: "",
        keylocation: "body",
        keyname: "",
        senderid: "",
        successindicator: "",
        enabled: false,
      },
      mode: "onChange",
    });

    useEffect(() => {
      axiosInstance
        .get("/Designer/GetSmsSettings")
        .then((r) => {
          if (r.data.status && r.data.settings) {
            reset({
              providername: r.data.settings.providername || "",
              providertype: r.data.settings.providertype || "",
              apiurl: r.data.settings.apiurl || "",
              httpmethod: r.data.settings.httpmethod || "POST",
              username: r.data.settings.username || "",
              password: "",
              apikey: "",
              keylocation: r.data.settings.keylocation || "body",
              keyname: r.data.settings.keyname || "",
              senderid: r.data.settings.senderid || "",
              successindicator: r.data.settings.successindicator || "",
              enabled: !!r.data.settings.enabled,
            });
          }
        })
        .catch(console.error);
    }, [reset]);

    const onSubmit = async (data) => {
      try {
        const formData = new FormData();
        formData.append("providername", data.providername);
        formData.append("providertype", data.providertype);
        formData.append("apiurl", data.apiurl);
        formData.append("httpmethod", data.httpmethod);
        if (data.username) formData.append("username", data.username);
        if (data.password) formData.append("password", data.password);
        if (data.apikey) formData.append("apikey", data.apikey);
        formData.append("keylocation", data.keylocation);
        formData.append("keyname", data.keyname);
        formData.append("senderid", data.senderid);
        formData.append("successindicator", data.successindicator);
        formData.append("enabled", String(data.enabled));

        const response = await axiosInstance.post(
          "/Designer/SaveSmsSettings",
          formData,
        );
        if (response.data.status)
          toast.success("SMS settings saved successfully!");
        else toast.error(response.data.message || "Failed to save settings.");
      } catch (error) {
        const msg =
          error?.response?.data?.message ||
          "An error occurred while saving SMS settings.";
        toast.error(msg);
      }
    };

    return (
      <Box sx={{ maxWidth: 900, mx: "auto", p: 2 }}>
        <Alert severity="info" sx={{ mb: 3 }}>
          Configure your SMS Gateway credentials below. Message templates and
          DLT IDs are configured per service in the "Notification Rules" tab.
        </Alert>
        <Box
          component="form"
          onSubmit={handleSubmit(onSubmit)}
          sx={{ display: "flex", flexDirection: "column", gap: 3 }}
        >
          <Row>
            <Col md={6}>
              <Controller
                name="providername"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Provider Name"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <FormControl fullWidth>
                <InputLabel>Provider Type</InputLabel>
                <Controller
                  name="providertype"
                  control={control}
                  render={({ field }) => (
                    <Select {...field} label="Provider Type">
                      <MenuItem value="">
                        <em>None</em>
                      </MenuItem>
                      <MenuItem value="Generic">Generic REST API</MenuItem>
                      <MenuItem value="MobileSeva">Mobile Seva (DLT)</MenuItem>
                    </Select>
                  )}
                />
              </FormControl>
            </Col>
          </Row>
          <Controller
            name="apiurl"
            control={control}
            render={({ field }) => (
              <TextField
                {...field}
                label="API URL / Endpoint"
                variant="outlined"
                fullWidth
              />
            )}
          />
          <Row>
            <Col md={6}>
              <Controller
                name="username"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Username"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <Controller
                name="password"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Password (Leave blank to keep existing)"
                    type="password"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
          </Row>
          <Row>
            <Col md={6}>
              <Controller
                name="apikey"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Secure Key / API Key (Leave blank to keep existing)"
                    type="password"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6}>
              <Controller
                name="senderid"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Approved DLT Sender ID"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
          </Row>
          <Row>
            <Col md={6}>
              <Controller
                name="successindicator"
                control={control}
                render={({ field }) => (
                  <TextField
                    {...field}
                    label="Success Indicator"
                    variant="outlined"
                    fullWidth
                  />
                )}
              />
            </Col>
            <Col md={6} className="d-flex align-items-end">
              <Controller
                name="enabled"
                control={control}
                render={({ field }) => (
                  <FormControlLabel
                    control={
                      <Switch
                        checked={!!field.value}
                        onChange={(e) => field.onChange(e.target.checked)}
                        color="primary"
                      />
                    }
                    label={
                      <Typography fontWeight="bold">
                        Enable SMS Sending
                      </Typography>
                    }
                  />
                )}
              />
            </Col>
          </Row>

          <Button
            type="submit"
            variant="contained"
            color="primary"
            size="large"
            sx={{ mt: 2, py: 1.5, fontWeight: "bold" }}
          >
            Save SMS Settings
          </Button>
        </Box>
      </Box>
    );
  };

  // =========================================================================
  // 3. Email Settings (SMTP credentials)
  // =========================================================================
  const EmailSettings = () => {
    const {
      control,
      handleSubmit,
      formState: { errors },
    } = useForm({
      defaultValues: {
        SenderName: "Social Welfare Department",
        SenderEmail: "",
        SmtpServer: "smtp.gmail.com",
        SmtpPort: 587,
        Password: "",
      },
      mode: "onChange",
    });
    const onSubmit = (data) => {
      try {
        sessionStorage.setItem("emailSettings", JSON.stringify(data));
        toast.success("Settings saved successfully!");
      } catch (error) {
        toast.error("An error occurred while saving settings.");
      }
    };
    return (
      <Box sx={{ p: 4, maxWidth: 500, mx: "auto" }}>
        <Typography
          variant="h4"
          align="center"
          sx={{ fontWeight: "bold", color: "primary.main", mb: 3 }}
        >
          Email Settings
        </Typography>
        <Box
          component="form"
          onSubmit={handleSubmit(onSubmit)}
          sx={{ display: "flex", flexDirection: "column", gap: 2 }}
        >
          <Controller
            name="SenderName"
            control={control}
            rules={{ required: "Sender Name is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Sender Name"
                variant="outlined"
                fullWidth
                error={!!errors.SenderName}
                helperText={errors.SenderName?.message}
              />
            )}
          />
          <Controller
            name="SenderEmail"
            control={control}
            rules={{
              required: "Sender Email is required",
              pattern: {
                value: /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$/,
                message: "Invalid email address",
              },
            }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Sender Email"
                type="email"
                variant="outlined"
                fullWidth
                error={!!errors.SenderEmail}
                helperText={errors.SenderEmail?.message}
              />
            )}
          />
          <Controller
            name="SmtpServer"
            control={control}
            rules={{ required: "SMTP Server is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="SMTP Server"
                variant="outlined"
                fullWidth
                error={!!errors.SmtpServer}
                helperText={errors.SmtpServer?.message}
              />
            )}
          />
          <Controller
            name="SmtpPort"
            control={control}
            rules={{
              required: "SMTP Port is required",
              min: { value: 1, message: "Port must be greater than 0" },
              max: { value: 65535, message: "Port must be less than 65536" },
            }}
            render={({ field }) => (
              <TextField
                {...field}
                label="SMTP Port"
                type="number"
                variant="outlined"
                fullWidth
                error={!!errors.SmtpPort}
                helperText={errors.SmtpPort?.message}
              />
            )}
          />
          <Controller
            name="Password"
            control={control}
            rules={{ required: "Password is required" }}
            render={({ field }) => (
              <TextField
                {...field}
                label="Password"
                type="password"
                variant="outlined"
                fullWidth
                error={!!errors.Password}
                helperText={errors.Password?.message}
              />
            )}
          />
          <Button
            type="submit"
            variant="contained"
            color="primary"
            size="large"
            sx={{ mt: 2, py: 1.5, fontWeight: "medium" }}
          >
            Save Settings
          </Button>
        </Box>
      </Box>
    );
  };

  // =========================================================================
  // Main Render
  // =========================================================================
  return (
    <Box sx={{ width: "100%", minHeight: "100vh", bgcolor: "grey.100", p: 2 }}>
      <GovPageHeader
        title="Notification Settings"
        hindiTitle="सूचना सेटिंग्स"
        crumbs={[
          { label: "Designer", path: "/designer/dashboard" },
          { label: "Notification Settings", path: "" },
        ]}
      />
      <Tabs value={tabValue} onChange={handleTabChange} centered sx={{ mb: 2 }}>
        <Tab label="Notification Rules" />
        <Tab label="SMS Settings" />
        <Tab label="Email Settings" />
      </Tabs>
      {tabValue === 0 && <NotificationRules />}
      {tabValue === 1 && <SmsSettings />}
      {tabValue === 2 && <EmailSettings />}
      <ToastContainer position="top-right" autoClose={3000} />
    </Box>
  );
}
