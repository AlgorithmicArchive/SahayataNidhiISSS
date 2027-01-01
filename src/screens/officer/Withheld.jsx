import React, { useState, useEffect, useRef, useMemo } from "react";
import GovPageHeader from "../../components/gov/GovPageHeader";
import {
  Box,
  Button,
  CircularProgress,
  TextField,
  Typography,
  FormHelperText,
  MenuItem,
  Alert,
  FormControl,
  InputLabel,
  Select,
  Paper,
  List,
  ListItem,
  ListItemText,
  Table,
  TableBody,
  TableCell,
  TableContainer,
  TableHead,
  TableRow,
  IconButton,
  Tooltip,
  Dialog,
  DialogTitle,
  DialogContent,
  DialogActions,
  Chip,
  Grid,
  Divider,
  Stack,
  Avatar,
  Autocomplete,
} from "@mui/material";
import DeleteIcon from "@mui/icons-material/Delete";
import VisibilityIcon from "@mui/icons-material/Visibility";
import SearchIcon from "@mui/icons-material/Search";
import ClearIcon from "@mui/icons-material/Clear";
import SaveIcon from "@mui/icons-material/Save";
import UploadFileIcon from "@mui/icons-material/UploadFile";
import HistoryIcon from "@mui/icons-material/History";
import DescriptionIcon from "@mui/icons-material/Description";
import GavelIcon from "@mui/icons-material/Gavel";
import LockIcon from "@mui/icons-material/Lock";
import LockOpenIcon from "@mui/icons-material/LockOpen";
import ArrowForwardIcon from "@mui/icons-material/ArrowForward";
import CheckCircleIcon from "@mui/icons-material/CheckCircle";
import AttachFileIcon from "@mui/icons-material/AttachFile";
import WarningIcon from "@mui/icons-material/Warning";
import InfoIcon from "@mui/icons-material/Info";
import FolderSharedIcon from "@mui/icons-material/FolderShared";
import { fetchServiceList } from "../../assets/fetch";
import axiosInstance from "../../axiosConfig";
import BasicModal from "../../components/BasicModal";
import { useLocation, useNavigate } from "react-router-dom";

const pickServiceId = (svc) => {
  if (!svc || typeof svc !== "object") return "";
  const keys = [
    "ServiceId",
    "serviceId",
    "Serviceid",
    "serviceid",
    "ServiceID",
    "serviceID",
    "service_id",
    "SERVICEID",
    "Id",
    "ID",
    "id",
    "Value",
    "value",
  ];
  for (const k of keys) {
    const v = svc[k];
    if (v !== undefined && v !== null && v !== "") return v;
  }
  return "";
};

const pickServiceName = (svc) => {
  if (!svc || typeof svc !== "object") return "";
  const keys = [
    "ServiceName",
    "serviceName",
    "Servicename",
    "servicename",
    "ServiceTitle",
    "serviceTitle",
    "Name",
    "name",
    "Label",
    "label",
    "Text",
    "text",
  ];
  for (const k of keys) {
    const v = svc[k];
    if (v !== undefined && v !== null && v !== "") return String(v);
  }
  return "";
};

const MAX_FILE_BYTES = 600 * 1024; // 600 KB per file

const formatFileSize = (bytes) => {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(0)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
};

export default function Withheld() {
  const location = useLocation();
  const navigate = useNavigate();
  const { applicationId } = location.state || {};
  const [services, setServices] = useState([]);
  const [selectedService, setSelectedService] = useState(null);
  const [referenceNumber, setReferenceNumber] = useState("");
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const [successMessage, setSuccessMessage] = useState("");
  const [formData, setFormData] = useState({
    withheldType: "",
    withheldReason: "",
    files: [],
    isWithheld: "yes",
  });
  const [initialFormData, setInitialFormData] = useState(null);
  const [applicationDetails, setApplicationDetails] = useState(null);
  const [recordExists, setRecordExists] = useState(false);
  const [hasActiveRecord, setHasActiveRecord] = useState(false);
  const [hasChecked, setHasChecked] = useState(false);
  const [canCreate, setCanCreate] = useState(false);
  const [isNewRecordMode, setIsNewRecordMode] = useState(false);
  const [tableData, setTableData] = useState([]);
  const [tableColumns, setTableColumns] = useState([]);
  const [allOfficerFiles, setAllOfficerFiles] = useState([]);
  const [modalOpen, setModalOpen] = useState(false);
  const [selectedPdfUrl, setSelectedPdfUrl] = useState("");
  const [confirmDialogOpen, setConfirmDialogOpen] = useState(false);
  const [confirmLoading, setConfirmLoading] = useState(false);
  const [action, setAction] = useState("");
  const [actionOptions, setActionOptions] = useState([]);
  const [application, setApplication] = useState({});
  const [existingFilesToKeep, setExistingFilesToKeep] = useState([]);
  const [canChooseWithheldType, setCanChooseWithheldType] = useState(false);
  const [isFirstOfficer, setIsFirstOfficer] = useState(false);
  const [canChooseIsWithheld, setCanChooseIsWithheld] = useState(false);
  const [hasPendingReleaseRequest, setHasPendingReleaseRequest] =
    useState(false);
  const [pendingReleaseFromPlayer, setPendingReleaseFromPlayer] = useState("");
  const [fileError, setFileError] = useState("");
  const [isWithholdingOfficer, setIsWithholdingOfficer] = useState(false);
  const [isLastPlayer, setIsLastPlayer] = useState(false);
  const [canDirectWithheld, setCanDirectWithheld] = useState(false);
  const [canWithhold, setCanWithhold] = useState(false);

  // ── duplicate-payment guard state ──────────────────────────────
  const [canRelease, setCanRelease] = useState(true);
  const [releaseBlockerRef, setReleaseBlockerRef] = useState("");
  const [releaseBlockerMessage, setReleaseBlockerMessage] = useState("");

  const [reasonError, setReasonError] = useState("");
  const ALLOWED_CHARS_REGEX = /^[a-zA-Z0-9\s.,\-/:;'"]*$/;

  const hasAutoSearchedRef = useRef(false);

  const validateReason = (value) => {
    if (!value.trim()) {
      return "Reason is required.";
    }
    if (!ALLOWED_CHARS_REGEX.test(value)) {
      return "Special characters (such as < > { } [ ] ( ) $ % # @ & * etc.) are not allowed.";
    }
    return "";
  };

  const serviceId = useMemo(() => {
    if (!selectedService) return "";
    const id = pickServiceId(selectedService);
    return id === undefined || id === null ? "" : String(id);
  }, [selectedService]);

  const isApproved =
    String(application?.status ?? "").toLowerCase() === "approved";

  // Narrow: record is currently withheld & approved — the original "release" case
  const isAlreadyWithheld = application?.isWithheld === true && isApproved;

  // Broad: a release cycle is in flight (record already released, workflow pending)
  const isReleaseCycleInProgress =
    hasActiveRecord &&
    !canChooseIsWithheld &&
    application?.isWithheld === false;

  // Used for styling / labels — covers both release-like states
  const isReleaseMode = isAlreadyWithheld || isReleaseCycleInProgress;

  // Only the narrow case uses the hardcoded "release action" dropdown.
  // For the broad case we use the real backend options.
  const isLockedReleaseAction = isAlreadyWithheld;

  const canReleaseApprove =
    isWithholdingOfficer || isLastPlayer || canDirectWithheld;
  const canReleaseForward = canWithhold && !isLastPlayer;
  const canPerformRelease = canReleaseApprove || canReleaseForward;

  const releaseAction = canReleaseApprove ? "approve" : "forward";
  const effectiveAction = isLockedReleaseAction ? releaseAction : action;

  // ── Return / Reject derived flags ──────────────────────────────
  const isReturnAction = effectiveAction === "return";
  const isRejectAction = effectiveAction === "reject";
  const isDestructiveAction = isReleaseMode || isRejectAction;

  // Only warn about re-withholding when the form will actually withhold again
  const willReWithhold =
    !isReleaseMode &&
    !isRejectAction &&
    hasActiveRecord &&
    application?.isWithheld === false &&
    formData.isWithheld === "yes";

  // ── Action options with Reject fallback ────────────────────────
  // If the backend doesn't return a Reject option yet, synthesize one
  // for active withhold records (not for locked release action).
  const displayActionOptions = useMemo(() => {
    const opts = Array.isArray(actionOptions) ? [...actionOptions] : [];
    if (
      hasActiveRecord &&
      !isLockedReleaseAction &&
      !opts.some((o) => o.value === "reject")
    ) {
      opts.push({ label: "Reject Application", value: "reject" });
    }
    return opts;
  }, [actionOptions, hasActiveRecord, isLockedReleaseAction]);

  // ── Values actually sent for reject (preserve current record) ──
  const preservedWithheldType = isRejectAction
    ? application?.withheldType || formData.withheldType
    : formData.withheldType;

  const preservedIsWithheld = isRejectAction
    ? application?.isWithheld
      ? "yes"
      : "no"
    : formData.isWithheld;

  useEffect(() => {
    let alive = true;
    (async () => {
      try {
        await fetchServiceList((list) => {
          if (!alive) return;
          const arr = Array.isArray(list) ? list : [];
          setServices(arr);
        });
      } catch (e) {
        console.error("fetchServiceList failed:", e);
        if (alive) setServices([]);
      }
    })();
    return () => {
      alive = false;
    };
  }, []);

  useEffect(() => {
    if (applicationId) setReferenceNumber(applicationId);
  }, [applicationId]);

  useEffect(() => {
    if (
      referenceNumber &&
      services.length > 0 &&
      !selectedService &&
      !hasChecked
    ) {
      setSelectedService(services[0]);
    }
  }, [services, referenceNumber, selectedService, hasChecked]);

  useEffect(() => {
    if (
      applicationId &&
      referenceNumber === applicationId &&
      serviceId &&
      services.length > 0 &&
      !hasAutoSearchedRef.current &&
      !loading &&
      !hasChecked
    ) {
      hasAutoSearchedRef.current = true;
      handleCheck();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [
    applicationId,
    referenceNumber,
    serviceId,
    services,
    loading,
    hasChecked,
  ]);

  useEffect(() => {
    if (!isReleaseMode && actionOptions.length === 1 && !action) {
      setAction(actionOptions[0].value);
    }
  }, [actionOptions, action, isReleaseMode]);

  const scrollToError = () => {
    setTimeout(() => {
      const errorElement = document.querySelector(
        '.MuiAlert-root, [data-error="true"]',
      );
      if (errorElement)
        errorElement.scrollIntoView({ behavior: "smooth", block: "center" });
    }, 100);
  };

  const handleCheck = async () => {
    if (!referenceNumber.trim()) {
      setError("Please enter a valid Reference Number.");
      return;
    }
    const effectiveServiceId =
      serviceId || String(pickServiceId(services[0]) || "");
    if (!effectiveServiceId || isNaN(parseInt(effectiveServiceId))) {
      setError("Please select a valid Service.");
      return;
    }

    setError("");
    setSuccessMessage("");
    setLoading(true);
    setHasChecked(false);
    setCanCreate(false);
    setIsNewRecordMode(false);
    setApplicationDetails(null);
    setTableData([]);
    setTableColumns([]);
    setAllOfficerFiles([]);
    setModalOpen(false);
    setSelectedPdfUrl("");
    setInitialFormData(null);
    setAction("");
    setActionOptions([]);
    setExistingFilesToKeep([]);
    setHasPendingReleaseRequest(false);
    setPendingReleaseFromPlayer("");
    setCanChooseWithheldType(false);
    setIsFirstOfficer(false);
    setCanChooseIsWithheld(false);
    setFileError("");
    setHasActiveRecord(false);
    setIsWithholdingOfficer(false);
    setIsLastPlayer(false);
    setCanDirectWithheld(false);
    setCanWithhold(false);
    setCanRelease(true);
    setReleaseBlockerRef("");
    setReleaseBlockerMessage("");

    try {
      const res = await axiosInstance.get("/Officer/GetWithheldApplication", {
        params: { referenceNumber, serviceId: parseInt(effectiveServiceId) },
      });

      if (!res.data.status) {
        setError(res.data.response || "Failed to fetch details.");
        setRecordExists(false);
        setHasActiveRecord(false);
        setCanCreate(false);
        setHasChecked(false);
        return;
      }

      const currentStateIsWithheld = res.data.application?.isWithheld === true;

      const currentIsApproved =
        String(res.data.application?.status ?? "").toLowerCase() === "approved";

      const localIsAlreadyWithheld =
        currentStateIsWithheld && currentIsApproved;

      setRecordExists(!!res.data.recordExists);
      setHasActiveRecord(!!res.data.hasActiveRecord);
      setCanCreate(res.data.canCreate);
      setHasChecked(true);
      setTableData(res.data.data || []);
      setTableColumns(res.data.columns || []);
      setAllOfficerFiles(res.data.allOfficerFiles || []);
      setActionOptions(res.data.options || []);
      setApplication(res.data.application);
      setIsNewRecordMode(res.data.isNewRecordMode || false);
      setCanChooseWithheldType(res.data.canChooseWithheldType || false);
      setIsFirstOfficer(
        res.data.isFirstOfficer ||
          res.data.application?.isFirstOfficer ||
          false,
      );
      setCanChooseIsWithheld(res.data.canChooseIsWithheld || false);
      setIsWithholdingOfficer(res.data.isWithholdingOfficer || false);
      setIsLastPlayer(res.data.isLastPlayer || false);
      setCanDirectWithheld(res.data.canDirectWithheld || false);
      setCanWithhold(res.data.canWithhold || false);
      setHasPendingReleaseRequest(res.data.hasPendingReleaseRequest || false);
      setPendingReleaseFromPlayer(res.data.pendingReleaseFromPlayer || "");

      // ── duplicate-payment guard ─────────────────────────────
      setCanRelease(res.data.canRelease !== false);
      setReleaseBlockerRef(res.data.releaseBlockerRef || "");
      setReleaseBlockerMessage(res.data.releaseBlockerMessage || "");

      let withheldFiles = res.data.application?.files || [];
      if (typeof withheldFiles === "string") {
        try {
          withheldFiles = JSON.parse(withheldFiles);
        } catch (e) {
          withheldFiles = [];
        }
      }
      if (!Array.isArray(withheldFiles)) withheldFiles = [];

      const prefilledWithheldType = res.data.application?.withheldType || "";
      const prefilledWithheldReason = res.data.isNewRecordMode
        ? ""
        : res.data.application?.withheldReason || "";

      const localCanChooseIsWithheld = res.data.canChooseIsWithheld === true;
      const targetIsWithheld = localIsAlreadyWithheld
        ? "no"
        : localCanChooseIsWithheld
          ? "yes"
          : currentStateIsWithheld
            ? "yes"
            : "no";

      setFormData({
        withheldType: prefilledWithheldType,
        withheldReason: prefilledWithheldReason,
        files: [],
        isWithheld: targetIsWithheld,
      });
      setExistingFilesToKeep(res.data.isNewRecordMode ? [] : withheldFiles);

      if (res.data.application) {
        setInitialFormData({
          withheldType: prefilledWithheldType,
          withheldReason: prefilledWithheldReason,
          files: res.data.isNewRecordMode ? [] : withheldFiles,
          isWithheld: currentStateIsWithheld ? "yes" : "no",
        });
      }

      const appDetails = res.data.applicationDetails || {};
      setApplicationDetails({
        applicantName: appDetails.applicantName || "N/A",
        parentage: appDetails.parentage || "N/A",
        ro: appDetails["r/o"] || "N/A",
        files: withheldFiles,
        withheldType: res.data.application?.withheldType || "N/A",
        withheldReason: res.data.application?.withheldReason || "N/A",
        isWithheld: res.data.application?.isWithheld ? "Yes" : "No",
      });

      if (
        !localIsAlreadyWithheld &&
        Array.isArray(res.data.options) &&
        res.data.options.length === 1
      ) {
        setAction(res.data.options[0].value);
      }

      if (
        res.data.recordExists &&
        res.data.hasActiveRecord &&
        !res.data.canCreate &&
        !res.data.isNewRecordMode
      ) {
        setError(
          res.data.hasPendingReleaseRequest
            ? `There's a pending release request from ${res.data.pendingReleaseFromPlayer}. You are not the current player to handle it.`
            : "You are not authorized to update this withheld application.",
        );
      }
    } catch (err) {
      setError("Failed to fetch details. Please try again.");
      setCanCreate(false);
      setHasChecked(false);
      setHasActiveRecord(false);
    } finally {
      setLoading(false);
    }
  };

  const handleFileChange = (e) => {
    const allFiles = Array.from(e.target.files || []);
    // Reset input immediately so re-selecting the same file works
    e.target.value = "";

    const pdfFiles = allFiles.filter((file) => file.type === "application/pdf");

    const oversized = pdfFiles.filter((file) => file.size > MAX_FILE_BYTES);
    const accepted = pdfFiles.filter((file) => file.size <= MAX_FILE_BYTES);

    if (oversized.length > 0) {
      const names = oversized
        .map((f) => `${f.name} (${formatFileSize(f.size)})`)
        .join(", ");
      setFileError(
        `The following file(s) exceed the 600 KB limit and were not added: ${names}`,
      );
    } else {
      setFileError("");
    }

    if (accepted.length > 0) {
      setFormData((prev) => ({
        ...prev,
        files: [...prev.files, ...accepted],
      }));
    }
  };

  const handleRemoveFile = (fileToRemove) => {
    if (typeof fileToRemove === "string") {
      setExistingFilesToKeep((prev) =>
        prev.filter((file) => file !== fileToRemove),
      );
    } else {
      setFormData((prev) => ({
        ...prev,
        files: prev.files.filter((file) => file.name !== fileToRemove.name),
      }));
    }
  };

  const handleFileClick = (fileName) => {
    setSelectedPdfUrl(`${fileName}`);
    setModalOpen(true);
  };
  const handleModalClose = () => {
    setModalOpen(false);
    setSelectedPdfUrl("");
  };

  const handleSave = async () => {
    setError("");
    setFileError("");

    // ── Block release if duplicate payment conflict exists ────
    if (isLockedReleaseAction && !canRelease) {
      setError(
        releaseBlockerMessage ||
          `Cannot release — another sanctioned application (${releaseBlockerRef || "unknown"}) on the same bank account is not withheld.`,
      );
      scrollToError();
      return;
    }

    if (isLockedReleaseAction && !canPerformRelease) {
      setError(
        "You don't have authority to release this application. Please return it to the previous officer.",
      );
      scrollToError();
      return;
    }
    if (!formData.withheldType) {
      setError("Please select a Withheld Type.");
      scrollToError();
      return;
    }
    if (!formData.withheldReason.trim()) {
      setError(
        isRejectAction
          ? "Please provide a Reject Reason."
          : "Please provide a Withheld Reason.",
      );
      scrollToError();
      return;
    }

    // ── NEW: reject invalid characters before opening the confirm dialog ──
    const reasonValidationError = validateReason(formData.withheldReason);
    setReasonError(reasonValidationError);
    if (reasonValidationError) {
      scrollToError();
      return;
    }
    if (formData.isWithheld !== "yes" && formData.isWithheld !== "no") {
      setError("Please select Withheld Status.");
      scrollToError();
      return;
    }
    if (!effectiveAction) {
      setError("Please select an action.");
      scrollToError();
      return;
    }

    const totalFiles = existingFilesToKeep.length + formData.files.length;
    if (totalFiles === 0) {
      setFileError("At least one supporting document is required.");
      scrollToError();
      return;
    }

    // ── File size check: 600 KB max per file ─────────────────
    const oversized = formData.files.find((f) => f.size > MAX_FILE_BYTES);
    if (oversized) {
      setFileError(
        `File "${oversized.name}" is ${formatFileSize(oversized.size)}. ` +
          `Maximum allowed per file is 600 KB. Please select a smaller file.`,
      );
      scrollToError();
      return;
    }

    if (
      hasActiveRecord &&
      !isReleaseMode &&
      !isRejectAction &&
      !canChooseWithheldType &&
      formData.withheldType !== application?.withheldType
    ) {
      setError("Only the first officer can modify Withheld Type.");
      scrollToError();
      return;
    }
    if (
      hasActiveRecord &&
      !isRejectAction &&
      initialFormData?.withheldType === "Permanent" &&
      formData.withheldType !== "Permanent"
    ) {
      setError("Withheld Type of a Permanent record cannot be changed.");
      scrollToError();
      return;
    }

    if (hasActiveRecord && initialFormData) {
      const hasFieldChanges =
        formData.withheldType !== initialFormData.withheldType ||
        formData.withheldReason.trim() !== initialFormData.withheldReason ||
        formData.isWithheld !== initialFormData.isWithheld;

      const allCurrentFiles = [
        ...existingFilesToKeep,
        ...formData.files.map((f) => f.name),
      ].sort();
      const allInitialFiles = [
        ...(initialFormData.files || []).map((f) =>
          typeof f === "string" ? f : f.name,
        ),
      ].sort();
      const hasFileChanges = allCurrentFiles.join() !== allInitialFiles.join();

      const isWorkflowProgress = !!effectiveAction && actionOptions.length > 0;

      if (!hasFieldChanges && !hasFileChanges && !isWorkflowProgress) {
        setError(
          "No changes detected. Please modify the application details or files to update.",
        );
        scrollToError();
        return;
      }
    }
    setConfirmDialogOpen(true);
  };

  const confirmSave = async () => {
    // Capture the submitted action before any state resets
    const reasonValidationError = validateReason(formData.withheldReason);
    setReasonError(reasonValidationError);
    if (reasonValidationError) {
      setConfirmDialogOpen(false);
      scrollToError();
      return; // ← actually stops the submit
    }
    const submittedAction = effectiveAction;
    const submittedIsReject = submittedAction === "reject";
    const submittedIsReturn = submittedAction === "return";

    if (isLockedReleaseAction && !canRelease) {
      setConfirmDialogOpen(false);
      setError(
        releaseBlockerMessage || "Cannot release — duplicate payment risk.",
      );
      scrollToError();
      return;
    }

    // ── Defense-in-depth: re-check file size before upload ────
    const oversized = formData.files.find((f) => f.size > MAX_FILE_BYTES);
    if (oversized) {
      setConfirmDialogOpen(false);
      setFileError(
        `File "${oversized.name}" is ${formatFileSize(oversized.size)}. ` +
          `Maximum allowed per file is 600 KB. Please select a smaller file.`,
      );
      scrollToError();
      return;
    }

    setConfirmLoading(true);
    try {
      const form = new FormData();
      form.append("ServiceId", serviceId);
      form.append("ReferenceNumber", referenceNumber);

      // For Reject, preserve the current record's withheld state.
      form.append(
        "IsWithheld",
        submittedIsReject
          ? application?.isWithheld
            ? "true"
            : "false"
          : formData.isWithheld === "no"
            ? "false"
            : "true",
      );

      // For Reject, preserve the current record's withheld type.
      form.append(
        "WithheldType",
        submittedIsReject
          ? application?.withheldType || formData.withheldType
          : formData.withheldType,
      );

      form.append("WithheldReason", formData.withheldReason);
      form.append("Action", submittedAction);

      if (existingFilesToKeep.length > 0)
        form.append("ExistingFiles", existingFilesToKeep.join(","));

      formData.files.forEach((file) => {
        if (file instanceof File) form.append("Files", file);
      });

      const res = hasActiveRecord
        ? await axiosInstance.post("/Officer/UpdateWithheldApplication", form, {
            timeout: 120000,
          })
        : await axiosInstance.post("/Officer/CreateWithheldApplication", form, {
            timeout: 120000,
          });

      if (!res.data || res.data.status === false) {
        throw new Error(
          res.data?.message || res.data?.response || "Operation failed.",
        );
      }

      // Return / Reject specific success fallback
      setSuccessMessage(
        res.data.message ||
          (submittedIsReject
            ? "Application rejected successfully."
            : submittedIsReturn
              ? "Application returned to the previous officer successfully."
              : "Operation completed successfully."),
      );

      setFormData({
        withheldType: "",
        withheldReason: "",
        files: [],
        isWithheld: "yes",
      });
      setInitialFormData(null);
      setReferenceNumber("");
      setRecordExists(false);
      setHasActiveRecord(false);
      setHasChecked(false);
      setCanCreate(false);
      setApplicationDetails(null);
      setError("");
      setTableData([]);
      setTableColumns([]);
      setAllOfficerFiles([]);
      setModalOpen(false);
      setSelectedPdfUrl("");
      setAction("");
      setActionOptions([]);
      setExistingFilesToKeep([]);
      setHasPendingReleaseRequest(false);
      setPendingReleaseFromPlayer("");
      setCanChooseWithheldType(false);
      setIsFirstOfficer(false);
      setCanChooseIsWithheld(false);
      setFileError("");
      setIsNewRecordMode(false);
      setIsWithholdingOfficer(false);
      setIsLastPlayer(false);
      setCanDirectWithheld(false);
      setCanWithhold(false);
      setCanRelease(true);
      setReleaseBlockerRef("");
      setReleaseBlockerMessage("");
    } catch (err) {
      console.error("SAVE FAILED", {
        status: err.response?.status,
        statusText: err.response?.statusText,
        dataType: typeof err.response?.data,
        data: err.response?.data,
        code: err.code,
        message: err.message,
      });

      let msg;
      if (!err.response) {
        msg = `Network error: ${err.message || err.code || "no response from server"}.`;
      } else if (err.response.data == null || err.response.data === "") {
        msg = `HTTP ${err.response.status} with empty body.`;
      } else if (typeof err.response.data === "string") {
        const snippet = String(err.response.data)
          .replace(/\s+/g, " ")
          .slice(0, 200);
        msg = `HTTP ${err.response.status} — non-JSON response: "${snippet}"`;
      } else {
        msg =
          err.response.data?.message ||
          err.response.data?.response ||
          `HTTP ${err.response.status} — no message.`;
      }
      setError(msg);
    } finally {
      setConfirmLoading(false);
      setConfirmDialogOpen(false);
    }
  };

  const handleClearForm = () => {
    setFormData({
      withheldType: "",
      withheldReason: "",
      files: [],
      isWithheld: "yes",
    });
    setSelectedService(null);
    setReferenceNumber("");
    setError("");
    setSuccessMessage("");
    setHasChecked(false);
    setCanCreate(false);
    setRecordExists(false);
    setHasActiveRecord(false);
    setApplicationDetails(null);
    setTableData([]);
    setTableColumns([]);
    setAllOfficerFiles([]);
    setInitialFormData(null);
    setAction("");
    setActionOptions([]);
    setExistingFilesToKeep([]);
    setHasPendingReleaseRequest(false);
    setPendingReleaseFromPlayer("");
    setCanChooseWithheldType(false);
    setIsFirstOfficer(false);
    setCanChooseIsWithheld(false);
    setFileError("");
    setIsNewRecordMode(false);
    setIsWithholdingOfficer(false);
    setIsLastPlayer(false);
    setCanDirectWithheld(false);
    setCanWithhold(false);
    setCanRelease(true);
    setReleaseBlockerRef("");
    setReleaseBlockerMessage("");
    hasAutoSearchedRef.current = false;
  };

  const formatKey = (key) => {
    if (key === "r/o") return "Residence";
    return key
      .replace(/([A-Z])/g, " $1")
      .replace(/^./, (str) => str.toUpperCase())
      .trim();
  };
  const getWithheldStatusColor = (status) =>
    status === "yes" || status === "Yes" ? "#DC2626" : "#10B981";
  const getWithheldTypeColor = (type) =>
    type === "Permanent" ? "#DC2626" : "#F59E0B";

  // ── Dialog title helper (adapts to Return / Reject) ─────────────
  const dialogTitle = isLockedReleaseAction
    ? canReleaseApprove
      ? "Release Withheld Application"
      : "Request Release (Forward)"
    : isRejectAction
      ? "Reject Withheld Application"
      : isReturnAction
        ? "Confirm Return to Previous Officer"
        : isReleaseCycleInProgress
          ? "Confirm Release Workflow Action"
          : isNewRecordMode
            ? "Create New Withheld Record"
            : hasActiveRecord
              ? "Update Withheld Application"
              : "Create Withheld Application";

  // ── Form card heading helper ────────────────────────────────────
  const formHeading = isLockedReleaseAction
    ? canReleaseApprove
      ? "Release Withheld Application"
      : "Request Release (Forward to Next Officer)"
    : isRejectAction
      ? "Reject Withheld Application"
      : isReturnAction
        ? "Return Application to Previous Officer"
        : isReleaseCycleInProgress
          ? "Release Workflow in Progress"
          : isNewRecordMode
            ? "Create New Withheld Record"
            : hasActiveRecord
              ? "Update Withheld Application"
              : "Create Withheld Application";

  // ── Form card subtitle helper ───────────────────────────────────
  const formSubtitle = isLockedReleaseAction
    ? "Withheld Type and Status are locked during release. Provide a reason and submit."
    : isRejectAction
      ? "Withheld Type and Status are preserved when rejecting. Provide a reason and submit."
      : isReturnAction
        ? "The workflow will return to the previous officer. Withheld status is not changed."
        : isReleaseCycleInProgress
          ? "The release cycle is already in progress. Choose to approve, forward, or return."
          : isNewRecordMode
            ? "Previous record is preserved in history. Create a new withhold entry."
            : isFirstOfficer
              ? "You are the first officer – you can modify all fields"
              : "You can only add remarks and take action";

  return (
    <Box sx={{ bgcolor: "#F8FAFC", minHeight: "100vh", py: 4 }}>
      <Box sx={{ maxWidth: 1400, mx: "auto", px: { xs: 2, md: 4 } }}>
        <GovPageHeader
          title="Withheld Application Management"
          hindiTitle="अधिलंबित आवेदन प्रबंधन"
          subtitle="Manage application withholding status and workflow"
          crumbs={[
            { label: "Dashboard", path: "/officer/home" },
            { label: "Withheld Management", path: "" },
          ]}
        />

        {/* Search Section */}
        <Paper
          elevation={0}
          sx={{
            p: 3,
            mb: 4,
            borderRadius: 3,
            border: "1px solid #E2E8F0",
            bgcolor: "white",
          }}
        >
          <Box sx={{ display: "flex", alignItems: "center", gap: 1, mb: 3 }}>
            <SearchIcon sx={{ color: "#2562E9" }} />
            <Typography variant="h6" sx={{ fontWeight: 700, color: "#0F172A" }}>
              Search Application
            </Typography>
          </Box>
          <Grid container spacing={3}>
            <Grid item xs={12} md={12}>
              <Autocomplete
                fullWidth
                options={services}
                value={selectedService}
                isOptionEqualToValue={(option, value) => option === value}
                getOptionLabel={(option) => {
                  if (!option) return "";
                  const name = pickServiceName(option);
                  if (name) return name;
                  return (
                    option.ServiceId?.toString() ||
                    option.serviceId?.toString() ||
                    option.Serviceid?.toString() ||
                    option.serviceid?.toString() ||
                    option.id?.toString() ||
                    option.Id?.toString() ||
                    JSON.stringify(option)
                  );
                }}
                onChange={(event, newValue) =>
                  setSelectedService(newValue || null)
                }
                renderInput={(params) => (
                  <TextField
                    {...params}
                    label="Select Service"
                    variant="outlined"
                  />
                )}
                disableClearable
                disabled={loading}
              />
            </Grid>
            <Grid item xs={12} md={12}>
              <TextField
                fullWidth
                label="Reference Number"
                value={referenceNumber}
                onChange={(e) => setReferenceNumber(e.target.value)}
                placeholder="Enter application reference number"
                variant="outlined"
                onKeyDown={(e) => {
                  if (e.key === "Enter") {
                    e.preventDefault();
                    if (!loading) handleCheck();
                  }
                }}
              />
            </Grid>
          </Grid>
          <Stack direction="row" spacing={2} sx={{ mt: 3 }}>
            <Button
              variant="contained"
              size="large"
              startIcon={
                loading ? (
                  <CircularProgress size={20} color="inherit" />
                ) : (
                  <SearchIcon />
                )
              }
              onClick={handleCheck}
              disabled={loading || !services.length}
              sx={{
                bgcolor: "#2562E9",
                "&:hover": { bgcolor: "#1D4ED8" },
                textTransform: "none",
                fontWeight: 600,
                px: 4,
              }}
            >
              {loading ? "Searching..." : "Search Application"}
            </Button>
            <Button
              variant="outlined"
              size="large"
              startIcon={<ClearIcon />}
              onClick={handleClearForm}
              sx={{
                textTransform: "none",
                borderColor: "#CBD5E1",
                color: "#475569",
                "&:hover": { borderColor: "#2562E9", color: "#2562E9" },
                px: 4,
              }}
            >
              Clear
            </Button>
          </Stack>
        </Paper>

        {successMessage && (
          <Alert
            severity="success"
            sx={{ mb: 3, borderRadius: 2, border: "1px solid #A7F3D0" }}
            icon={<CheckCircleIcon fontSize="inherit" />}
          >
            <Typography fontWeight={600}>{successMessage}</Typography>
          </Alert>
        )}
        {error && (
          <Alert
            severity="error"
            sx={{ mb: 3, borderRadius: 2, border: "1px solid #FECACA" }}
            icon={<WarningIcon />}
          >
            <Typography fontWeight={600}>{error}</Typography>
          </Alert>
        )}

        {hasChecked && (
          <>
            {applicationDetails && (
              <Paper
                elevation={0}
                sx={{
                  p: 3,
                  mb: 4,
                  borderRadius: 3,
                  border: "1px solid #E2E8F0",
                  bgcolor: "white",
                }}
              >
                <Box
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    gap: 1,
                    mb: 3,
                    pb: 2,
                    borderBottom: "1px solid #E2E8F0",
                  }}
                >
                  <DescriptionIcon sx={{ color: "#2562E9" }} />
                  <Typography
                    variant="h6"
                    sx={{ fontWeight: 700, color: "#0F172A" }}
                  >
                    Application Details
                  </Typography>
                </Box>
                <Grid container spacing={2}>
                  {Object.entries(applicationDetails).map(
                    ([key, value]) =>
                      key !== "files" && (
                        <Grid item xs={12} md={6} key={key}>
                          <Paper
                            variant="outlined"
                            sx={{
                              p: 2,
                              borderRadius: 2,
                              bgcolor: "#F8FAFC",
                              border: "1px solid #E2E8F0",
                            }}
                          >
                            <Typography
                              variant="caption"
                              sx={{
                                color: "#64748B",
                                fontWeight: 600,
                                textTransform: "uppercase",
                                letterSpacing: 0.5,
                                display: "block",
                                mb: 0.5,
                              }}
                            >
                              {formatKey(key)}
                            </Typography>
                            <Typography
                              variant="body1"
                              sx={{ fontWeight: 600, color: "#0F172A" }}
                            >
                              {value || "N/A"}
                            </Typography>
                          </Paper>
                        </Grid>
                      ),
                  )}
                </Grid>

                {recordExists && application && (
                  <>
                    <Divider sx={{ my: 3 }} />
                    <Typography
                      variant="h6"
                      sx={{ mb: 2, fontWeight: 700, color: "#0F172A" }}
                    >
                      {isNewRecordMode
                        ? "Previous Withheld Summary"
                        : "Withheld Status Summary"}
                    </Typography>
                    <Grid container spacing={2}>
                      <Grid item xs={12} md={6}>
                        <Paper
                          variant="outlined"
                          sx={{
                            p: 2.5,
                            borderRadius: 2,
                            display: "flex",
                            alignItems: "center",
                            gap: 2,
                            border: `2px solid ${getWithheldTypeColor(application.withheldType)}`,
                          }}
                        >
                          <Avatar
                            sx={{
                              bgcolor: `${getWithheldTypeColor(application.withheldType)}15`,
                              color: getWithheldTypeColor(
                                application.withheldType,
                              ),
                              width: 48,
                              height: 48,
                            }}
                          >
                            {application.withheldType === "Permanent" ? (
                              <LockIcon />
                            ) : (
                              <HistoryIcon />
                            )}
                          </Avatar>
                          <Box>
                            <Typography
                              variant="caption"
                              sx={{ color: "#64748B" }}
                            >
                              Withheld Type
                            </Typography>
                            <Typography
                              variant="h6"
                              sx={{ fontWeight: 700, color: "#0F172A" }}
                            >
                              {application.withheldType === "Permanent"
                                ? "Permanent (Weedout)"
                                : "Temporary"}
                            </Typography>
                          </Box>
                        </Paper>
                      </Grid>
                      <Grid item xs={12} md={6}>
                        <Paper
                          variant="outlined"
                          sx={{
                            p: 2.5,
                            borderRadius: 2,
                            display: "flex",
                            alignItems: "center",
                            gap: 2,
                            border: `2px solid ${getWithheldStatusColor(application.isWithheld ? "yes" : "no")}`,
                          }}
                        >
                          <Avatar
                            sx={{
                              bgcolor: `${getWithheldStatusColor(application.isWithheld ? "yes" : "no")}15`,
                              color: getWithheldStatusColor(
                                application.isWithheld ? "yes" : "no",
                              ),
                              width: 48,
                              height: 48,
                            }}
                          >
                            {application.isWithheld ? (
                              <LockIcon />
                            ) : (
                              <LockOpenIcon />
                            )}
                          </Avatar>
                          <Box>
                            <Typography
                              variant="caption"
                              sx={{ color: "#64748B" }}
                            >
                              Current Status
                            </Typography>
                            <Typography
                              variant="h6"
                              sx={{ fontWeight: 700, color: "#0F172A" }}
                            >
                              {application.isWithheld
                                ? "Withheld"
                                : "Not Withheld"}
                            </Typography>
                          </Box>
                        </Paper>
                      </Grid>
                    </Grid>
                  </>
                )}

                {existingFilesToKeep.length > 0 && (
                  <>
                    <Divider sx={{ my: 3 }} />
                    <Typography
                      variant="h6"
                      sx={{ mb: 2, fontWeight: 700, color: "#0F172A" }}
                    >
                      Attached Documents
                    </Typography>
                    <Stack
                      direction="row"
                      spacing={1}
                      flexWrap="wrap"
                      useFlexGap
                    >
                      {existingFilesToKeep.map((file, index) => (
                        <Chip
                          key={index}
                          label={file}
                          onClick={() => handleFileClick(file)}
                          onDelete={() => handleRemoveFile(file)}
                          deleteIcon={<DeleteIcon />}
                          icon={<VisibilityIcon />}
                          variant="outlined"
                          sx={{
                            mb: 1,
                            borderRadius: 1,
                            borderColor: "#CBD5E1",
                            "&:hover": {
                              bgcolor: "#F1F5F9",
                              borderColor: "#2562E9",
                            },
                          }}
                        />
                      ))}
                    </Stack>
                  </>
                )}
              </Paper>
            )}

            {tableData.length > 0 && (
              <Paper
                elevation={0}
                sx={{
                  p: 3,
                  mb: 4,
                  borderRadius: 3,
                  border: "1px solid #E2E8F0",
                  bgcolor: "white",
                }}
              >
                <Box
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    gap: 1,
                    mb: 3,
                    pb: 2,
                    borderBottom: "1px solid #E2E8F0",
                  }}
                >
                  <HistoryIcon sx={{ color: "#2562E9" }} />
                  <Typography
                    variant="h6"
                    sx={{ fontWeight: 700, color: "#0F172A" }}
                  >
                    Action History
                  </Typography>
                </Box>
                <TableContainer
                  sx={{ borderRadius: 2, border: "1px solid #E2E8F0" }}
                >
                  <Table>
                    <TableHead>
                      <TableRow>
                        {tableColumns.map((column, index) => (
                          <TableCell
                            key={index}
                            sx={{
                              bgcolor: "#E2E8F0",
                              color: "#0F172A",
                              fontWeight: 800,
                              fontSize: "0.85rem",
                              textTransform: "uppercase",
                              letterSpacing: 0.6,
                              py: 2,
                              borderBottom: "2px solid #94A3B8",
                            }}
                          >
                            {column.header}
                          </TableCell>
                        ))}
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {tableData.map((row, index) => (
                        <TableRow
                          key={index}
                          hover
                          sx={{
                            "&:hover": { bgcolor: "#F8FAFC" },
                            "&:nth-of-type(even)": { bgcolor: "#FAFAFA" },
                          }}
                        >
                          {tableColumns.map((column, colIndex) => (
                            <TableCell
                              key={colIndex}
                              sx={{ py: 2, color: "#1E293B" }}
                            >
                              {row[column.accessorKey] || "N/A"}
                            </TableCell>
                          ))}
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TableContainer>
              </Paper>
            )}

            {allOfficerFiles.length > 0 && (
              <Paper
                elevation={0}
                sx={{
                  p: 3,
                  mb: 4,
                  borderRadius: 3,
                  border: "1px solid #E2E8F0",
                  bgcolor: "white",
                }}
              >
                <Box
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    gap: 1,
                    mb: 3,
                    pb: 2,
                    borderBottom: "1px solid #E2E8F0",
                  }}
                >
                  <FolderSharedIcon sx={{ color: "#2562E9" }} />
                  <Typography
                    variant="h6"
                    sx={{ fontWeight: 700, color: "#0F172A" }}
                  >
                    Documents Uploaded by Officers ({allOfficerFiles.length})
                  </Typography>
                </Box>
                <TableContainer
                  sx={{ borderRadius: 2, border: "1px solid #E2E8F0" }}
                >
                  <Table size="small">
                    <TableHead>
                      <TableRow>
                        {[
                          "File",
                          "Cycle",
                          "Withheld Type",
                          "Status",
                          "Action",
                        ].map((h, i) => (
                          <TableCell
                            key={i}
                            align={h === "Action" ? "right" : "left"}
                            sx={{
                              bgcolor: "#E2E8F0",
                              color: "#0F172A",
                              fontWeight: 800,
                              fontSize: "0.8rem",
                              textTransform: "uppercase",
                              letterSpacing: 0.6,
                              py: 1.5,
                              borderBottom: "2px solid #94A3B8",
                            }}
                          >
                            {h}
                          </TableCell>
                        ))}
                      </TableRow>
                    </TableHead>
                    <TableBody>
                      {allOfficerFiles.map((row, idx) => (
                        <TableRow
                          key={`${row.withheldId}-${idx}`}
                          hover
                          sx={{ "&:nth-of-type(even)": { bgcolor: "#FAFAFA" } }}
                        >
                          <TableCell sx={{ color: "#1E293B", maxWidth: 360 }}>
                            <Typography
                              variant="body2"
                              sx={{
                                whiteSpace: "nowrap",
                                overflow: "hidden",
                                textOverflow: "ellipsis",
                                fontWeight: 500,
                              }}
                              title={row.fileName}
                            >
                              {row.fileName}
                            </Typography>
                          </TableCell>
                          <TableCell sx={{ color: "#334155", fontWeight: 600 }}>
                            {row.cycleLabel || "N/A"}
                          </TableCell>
                          <TableCell>
                            <Chip
                              size="small"
                              label={row.withheldType || "N/A"}
                              color={
                                row.withheldType === "Permanent"
                                  ? "error"
                                  : "warning"
                              }
                              variant="outlined"
                            />
                          </TableCell>
                          <TableCell>
                            <Chip
                              size="small"
                              label={row.status || "N/A"}
                              variant="outlined"
                              sx={{ textTransform: "capitalize" }}
                            />
                          </TableCell>
                          <TableCell align="right">
                            <Tooltip title="View document">
                              <IconButton
                                size="small"
                                onClick={() => handleFileClick(row.fileName)}
                                sx={{ color: "#2562E9" }}
                              >
                                <VisibilityIcon fontSize="small" />
                              </IconButton>
                            </Tooltip>
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </TableContainer>
              </Paper>
            )}

            {canCreate && (
              <Paper
                elevation={0}
                sx={{
                  p: 4,
                  mb: 4,
                  borderRadius: 3,
                  border: "1px solid #E2E8F0",
                  bgcolor: "white",
                }}
              >
                <Box
                  sx={{
                    display: "flex",
                    alignItems: "center",
                    gap: 1.5,
                    mb: 4,
                    pb: 3,
                    borderBottom: "1px solid #E2E8F0",
                  }}
                >
                  <GavelIcon sx={{ color: "#2562E9", fontSize: 32 }} />
                  <Box sx={{ flex: 1 }}>
                    <Typography
                      variant="h5"
                      sx={{ fontWeight: 800, color: "#0F172A", mb: 0.5 }}
                    >
                      {formHeading}
                    </Typography>
                    <Typography variant="body2" sx={{ color: "#64748B" }}>
                      {formSubtitle}
                    </Typography>
                  </Box>
                </Box>

                {isReleaseMode && (
                  <Alert
                    severity={
                      application?.withheldType === "Permanent"
                        ? "error"
                        : "warning"
                    }
                    icon={
                      application?.withheldType === "Permanent" ? (
                        <WarningIcon />
                      ) : (
                        <LockOpenIcon />
                      )
                    }
                    sx={{ mb: 4, borderRadius: 2 }}
                  >
                    <Typography variant="subtitle2" fontWeight={700}>
                      {hasPendingReleaseRequest
                        ? "Pending Release Request"
                        : isReleaseCycleInProgress
                          ? "Release Workflow In Progress"
                          : canReleaseApprove
                            ? "Release Mode"
                            : "Request-Release Mode"}
                    </Typography>
                    <Typography variant="body2">
                      {hasPendingReleaseRequest
                        ? `A release request from ${pendingReleaseFromPlayer} is pending. ${canReleaseApprove ? "Approving will release the application." : "Forwarding will send it to the next officer."}`
                        : isReleaseCycleInProgress
                          ? "This release cycle is already in progress. Confirm the workflow action to finalize or return it."
                          : canReleaseApprove
                            ? "This will release the application from withheld status."
                            : "This will create a release request and forward it to the next officer."}{" "}
                      Withheld Type is locked to{" "}
                      <strong>{application?.withheldType}</strong>.
                    </Typography>
                    {application?.withheldType === "Permanent" && (
                      <Typography
                        variant="body2"
                        sx={{ mt: 1, fontWeight: 700, color: "#991B1B" }}
                      >
                        ⚠ Permanent (Weedout) record — releasing it is an
                        exceptional action that will reinstate the applicant.
                      </Typography>
                    )}
                  </Alert>
                )}

                {/* ── Reject-specific alert ─────────────────────── */}
                {isRejectAction && (
                  <Alert
                    severity="error"
                    icon={<WarningIcon />}
                    sx={{
                      mb: 4,
                      borderRadius: 2,
                      border: "2px solid #FECACA",
                    }}
                  >
                    <Typography
                      variant="subtitle2"
                      fontWeight={700}
                      sx={{ mb: 1 }}
                    >
                      Reject Application
                    </Typography>
                    <Typography variant="body2">
                      This will reject the withheld application. The withheld
                      type and status are preserved as currently recorded.
                    </Typography>
                    {application?.withheldType === "Permanent" && (
                      <Typography
                        variant="body2"
                        sx={{ mt: 1, fontWeight: 700, color: "#991B1B" }}
                      >
                        ⚠ Permanent (Weedout) record — rejecting is an
                        exceptional action.
                      </Typography>
                    )}
                  </Alert>
                )}

                {/* ── Return-specific alert ─────────────────────── */}
                {isReturnAction && (
                  <Alert
                    severity="info"
                    icon={
                      <ArrowForwardIcon sx={{ transform: "rotate(180deg)" }} />
                    }
                    sx={{
                      mb: 4,
                      borderRadius: 2,
                      border: "1px solid #BFDBFE",
                    }}
                  >
                    <Typography
                      variant="subtitle2"
                      fontWeight={700}
                      sx={{ mb: 1 }}
                    >
                      Return to Previous Officer
                    </Typography>
                    <Typography variant="body2">
                      This will send the application back to the previous
                      officer in the workflow. The withheld status is
                      <strong> not changed</strong>.
                    </Typography>
                  </Alert>
                )}

                {/* ── duplicate-payment conflict alert ──────── */}
                {isLockedReleaseAction && !canRelease && (
                  <Alert
                    severity="error"
                    icon={<WarningIcon />}
                    sx={{
                      mb: 4,
                      borderRadius: 2,
                      border: "2px solid #FECACA",
                    }}
                  >
                    <Typography
                      variant="subtitle2"
                      fontWeight={700}
                      sx={{ mb: 1 }}
                    >
                      Cannot Release — Duplicate Payment Risk
                    </Typography>
                    <Typography variant="body2" sx={{ mb: 1 }}>
                      {releaseBlockerMessage ||
                        "Another sanctioned application on the same bank account is not withheld."}
                    </Typography>
                    {releaseBlockerRef && (
                      <Typography variant="body2" fontWeight={700}>
                        Conflicting Reference:{" "}
                        <strong>{releaseBlockerRef}</strong>
                      </Typography>
                    )}
                    <Typography
                      variant="caption"
                      sx={{ mt: 1, display: "block", color: "#64748B" }}
                    >
                      Wait until the conflicting application is withdrawn or
                      otherwise deactivated, then retry.
                    </Typography>
                  </Alert>
                )}

                {isLockedReleaseAction && !canPerformRelease && (
                  <Alert
                    severity="error"
                    icon={<WarningIcon />}
                    sx={{ mb: 4, borderRadius: 2 }}
                  >
                    <Typography variant="subtitle2" fontWeight={700}>
                      Insufficient Authority
                    </Typography>
                    <Typography variant="body2">
                      You are the current player but do not have authority to
                      approve or forward a release. Contact the sanctioning
                      officer.
                    </Typography>
                  </Alert>
                )}

                {isNewRecordMode && (
                  <Alert
                    severity="info"
                    icon={<HistoryIcon />}
                    sx={{ mb: 4, borderRadius: 2, border: "1px solid #BFDBFE" }}
                  >
                    <Typography variant="subtitle2" fontWeight={700}>
                      {isAlreadyWithheld
                        ? "New Release Cycle"
                        : "New Withhold Cycle"}
                    </Typography>
                    <Typography variant="body2">
                      {isAlreadyWithheld
                        ? "The application is currently withheld. Submitting will create a new cycle that releases it, while preserving the previous cycle in history."
                        : "The previous withhold cycle is preserved in Action History above. Submitting will create a new withhold cycle."}
                    </Typography>
                  </Alert>
                )}

                {hasPendingReleaseRequest && !isReleaseMode && (
                  <Alert
                    severity="info"
                    sx={{ mb: 4, borderRadius: 2, border: "1px solid #BFDBFE" }}
                    icon={<InfoIcon />}
                  >
                    <Typography variant="subtitle2" fontWeight={700}>
                      Pending Release Request
                    </Typography>
                    <Typography variant="body2">
                      There's a pending release request from{" "}
                      {pendingReleaseFromPlayer}.
                    </Typography>
                  </Alert>
                )}

                <Grid container spacing={3}>
                  {/* Withheld Type */}
                  <Grid item xs={12} md={6}>
                    {isRejectAction ? (
                      <FormControl fullWidth disabled>
                        <InputLabel>
                          Withheld Type (Preserved on Reject)
                        </InputLabel>
                        <Select
                          label="Withheld Type (Preserved on Reject)"
                          value={
                            application?.withheldType ||
                            formData.withheldType ||
                            ""
                          }
                          renderValue={(selected) => (
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                              }}
                            >
                              <Typography
                                sx={{
                                  fontWeight: 700,
                                  color:
                                    selected === "Permanent"
                                      ? "#DC2626"
                                      : selected === "Temporary"
                                        ? "#F59E0B"
                                        : "#0F172A",
                                }}
                              >
                                {selected === "Permanent"
                                  ? "Permanent (Weedout)"
                                  : selected === "Temporary"
                                    ? "Temporary"
                                    : "Not set"}
                              </Typography>
                              <LockIcon
                                fontSize="small"
                                sx={{ color: "#64748B" }}
                              />
                            </Box>
                          )}
                          sx={{
                            "&.Mui-disabled": {
                              WebkitTextFillColor: "unset",
                            },
                            "& .MuiOutlinedInput-notchedOutline": {
                              borderColor:
                                application?.withheldType === "Permanent"
                                  ? "#DC2626"
                                  : "#F59E0B",
                            },
                          }}
                        >
                          <MenuItem value="Permanent">
                            Permanent (Weedout)
                          </MenuItem>
                          <MenuItem value="Temporary">Temporary</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          🔒 Withheld type is preserved when rejecting.
                        </FormHelperText>
                      </FormControl>
                    ) : isReleaseMode || !canChooseWithheldType ? (
                      <FormControl fullWidth disabled>
                        <InputLabel
                          sx={{
                            "&.Mui-disabled": { color: "#64748B" },
                          }}
                        >
                          Withheld Type (Locked)
                        </InputLabel>
                        <Select
                          label="Withheld Type (Locked)"
                          value={formData.withheldType}
                          renderValue={(selected) => (
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                              }}
                            >
                              <Typography
                                sx={{
                                  fontWeight: 700,
                                  color:
                                    selected === "Permanent"
                                      ? "#DC2626"
                                      : selected === "Temporary"
                                        ? "#F59E0B"
                                        : "#0F172A",
                                }}
                              >
                                {selected === "Permanent"
                                  ? "Permanent (Weedout)"
                                  : selected === "Temporary"
                                    ? "Temporary"
                                    : "Not set"}
                              </Typography>
                              <LockIcon
                                fontSize="small"
                                sx={{ color: "#64748B" }}
                              />
                            </Box>
                          )}
                          sx={{
                            "&.Mui-disabled": {
                              WebkitTextFillColor: "unset",
                            },
                            "& .MuiOutlinedInput-notchedOutline": {
                              borderColor:
                                formData.withheldType === "Permanent"
                                  ? "#DC2626"
                                  : formData.withheldType === "Temporary"
                                    ? "#F59E0B"
                                    : "#CBD5E1",
                            },
                          }}
                        >
                          <MenuItem value="Permanent">
                            Permanent (Weedout)
                          </MenuItem>
                          <MenuItem value="Temporary">Temporary</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          🔒 Withheld Type is fixed for this cycle.
                        </FormHelperText>
                      </FormControl>
                    ) : (
                      <FormControl fullWidth>
                        <InputLabel>
                          {isNewRecordMode
                            ? "Withheld Type for New Cycle *"
                            : "Withheld Type *"}
                        </InputLabel>
                        <Select
                          label={
                            isNewRecordMode
                              ? "Withheld Type for New Cycle *"
                              : "Withheld Type *"
                          }
                          value={formData.withheldType}
                          onChange={(e) =>
                            setFormData((prev) => ({
                              ...prev,
                              withheldType: e.target.value,
                            }))
                          }
                        >
                          <MenuItem value="Permanent">
                            Permanent (Weedout)
                          </MenuItem>
                          <MenuItem value="Temporary">Temporary</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          {isNewRecordMode
                            ? "🆕 Pre-filled from the previous cycle — change if needed."
                            : formData.withheldType === "Permanent"
                              ? "⚠️ Permanent (Weedout) — release requires confirmation."
                              : "⏳ Application will be temporarily withheld."}
                        </FormHelperText>
                      </FormControl>
                    )}
                  </Grid>

                  {/* Withheld Status */}
                  <Grid item xs={12} md={6}>
                    {isRejectAction ? (
                      <FormControl fullWidth disabled>
                        <InputLabel>
                          Withheld Status (Preserved on Reject)
                        </InputLabel>
                        <Select
                          label="Withheld Status (Preserved on Reject)"
                          value={application?.isWithheld ? "yes" : "no"}
                          renderValue={(selected) => (
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                              }}
                            >
                              <Typography
                                sx={{
                                  fontWeight: 700,
                                  color:
                                    selected === "yes" ? "#DC2626" : "#10B981",
                                }}
                              >
                                {selected === "yes"
                                  ? "Withheld"
                                  : "Not Withheld"}
                              </Typography>
                              <LockIcon
                                fontSize="small"
                                sx={{ color: "#64748B" }}
                              />
                            </Box>
                          )}
                          sx={{
                            "&.Mui-disabled": {
                              WebkitTextFillColor: "unset",
                            },
                            "& .MuiOutlinedInput-notchedOutline": {
                              borderColor:
                                application?.isWithheld === true
                                  ? "#DC2626"
                                  : "#10B981",
                            },
                          }}
                        >
                          <MenuItem value="yes">Withheld</MenuItem>
                          <MenuItem value="no">Not Withheld</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          🔒 Withheld status is preserved when rejecting.
                        </FormHelperText>
                      </FormControl>
                    ) : isLockedReleaseAction ? (
                      <FormControl fullWidth>
                        <InputLabel>Withheld Status (Release Only)</InputLabel>
                        <Select
                          label="Withheld Status (Release Only)"
                          value="no"
                          onChange={() => {}}
                        >
                          <MenuItem value="no">Release from Withheld</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          🔓 Application is currently withheld — the only
                          available option is to release it.
                        </FormHelperText>
                      </FormControl>
                    ) : hasActiveRecord && !canChooseIsWithheld ? (
                      <FormControl fullWidth disabled>
                        <InputLabel>Withheld Status (Locked)</InputLabel>
                        <Select
                          label="Withheld Status (Locked)"
                          value={application?.isWithheld ? "yes" : "no"}
                          renderValue={(selected) => (
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                                color: "rgba(0, 0, 0, 0.38)",
                              }}
                            >
                              {selected === "yes"
                                ? "Keep Withheld"
                                : "Release from Withheld"}
                              <LockIcon
                                fontSize="small"
                                sx={{ color: "rgba(0, 0, 0, 0.38)" }}
                              />
                            </Box>
                          )}
                        >
                          <MenuItem value="yes">Keep Withheld</MenuItem>
                          <MenuItem value="no">Release from Withheld</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          {application?.isWithheld
                            ? "🔒 Set by the initiating officer — only they can change this."
                            : "🔒 Submitted as 'not withheld' — only the initiating officer can change this."}
                        </FormHelperText>
                      </FormControl>
                    ) : hasActiveRecord ? (
                      <FormControl fullWidth>
                        <InputLabel>Withheld Status</InputLabel>
                        <Select
                          label="Withheld Status"
                          value={formData.isWithheld}
                          onChange={(e) =>
                            setFormData((prev) => ({
                              ...prev,
                              isWithheld: e.target.value,
                            }))
                          }
                        >
                          <MenuItem value="yes">Keep Withheld</MenuItem>
                          <MenuItem value="no">Release from Withheld</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          {application?.isWithheld === true
                            ? "🔒 Application is currently withheld — you can keep it withheld or change the decision."
                            : "🔒 Application is currently not withheld — you can change the decision back to withheld."}
                        </FormHelperText>
                      </FormControl>
                    ) : (
                      <FormControl fullWidth>
                        <InputLabel>Withheld Status</InputLabel>
                        <Select
                          label="Withheld Status"
                          value="yes"
                          onChange={() => {}}
                        >
                          <MenuItem value="yes">Keep Withheld</MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          🔒 Creating a new withhold cycle — the application
                          will be withheld on submit.
                        </FormHelperText>
                      </FormControl>
                    )}
                  </Grid>

                  <Grid item xs={12}>
                    <TextField
                      label={
                        isRejectAction
                          ? "Reject Reason / Remarks *"
                          : isReleaseMode
                            ? "Release Reason *"
                            : "Withheld Reason / Remarks *"
                      }
                      fullWidth
                      multiline
                      rows={4}
                      value={formData.withheldReason}
                      error={Boolean(reasonError)}
                      onChange={(e) => {
                        const newValue = e.target.value;
                        setFormData((prev) => ({
                          ...prev,
                          withheldReason: newValue,
                        }));

                        // Optional: Clear the error immediately once the user fixes the invalid characters
                        if (reasonError) {
                          setReasonError(validateReason(newValue));
                        }
                      }}
                      onBlur={(e) => {
                        setReasonError(validateReason(e.target.value));
                      }}
                      helperText={
                        reasonError ||
                        (isRejectAction
                          ? "Provide a clear reason for rejecting this application."
                          : isReleaseMode
                            ? "Provide a clear reason for releasing this application."
                            : "Provide a detailed reason for withholding this application.")
                      }
                    />
                  </Grid>

                  {/* Action */}
                  <Grid item xs={12} md={6}>
                    {isLockedReleaseAction ? (
                      <FormControl fullWidth>
                        <InputLabel>Action (Release)</InputLabel>
                        <Select
                          label="Action (Release)"
                          value={releaseAction}
                          onChange={() => {}}
                        >
                          <MenuItem value={releaseAction}>
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                              }}
                            >
                              {canReleaseApprove ? (
                                <CheckCircleIcon />
                              ) : (
                                <ArrowForwardIcon />
                              )}
                              <Typography>
                                {canReleaseApprove
                                  ? "Approve Release"
                                  : "Forward Release Request"}
                              </Typography>
                            </Box>
                          </MenuItem>
                        </Select>
                        <FormHelperText sx={{ mt: 1 }}>
                          {canReleaseApprove
                            ? "You have authority to approve the release directly."
                            : "You can only forward this release request to the next officer."}
                        </FormHelperText>
                      </FormControl>
                    ) : (
                      <FormControl fullWidth error={error.includes("action")}>
                        <InputLabel>Select Action *</InputLabel>
                        <Select
                          label="Select Action *"
                          value={action}
                          onChange={(e) => setAction(e.target.value)}
                        >
                          {displayActionOptions.map((option, index) => (
                            <MenuItem
                              key={index}
                              value={option.value}
                              sx={{ py: 1.5 }}
                            >
                              <Box
                                sx={{
                                  display: "flex",
                                  alignItems: "center",
                                  gap: 1,
                                }}
                              >
                                {option.value === "forward" ? (
                                  <ArrowForwardIcon />
                                ) : option.value === "return" ? (
                                  <ArrowForwardIcon
                                    sx={{ transform: "rotate(180deg)" }}
                                  />
                                ) : option.value === "reject" ? (
                                  <WarningIcon color="error" />
                                ) : (
                                  <CheckCircleIcon />
                                )}
                                <Typography>{option.label}</Typography>
                              </Box>
                            </MenuItem>
                          ))}
                        </Select>
                        {action && (
                          <FormHelperText sx={{ mt: 1 }}>
                            <Box
                              sx={{
                                display: "flex",
                                alignItems: "center",
                                gap: 1,
                              }}
                            >
                              {action === "forward" ? (
                                <>
                                  <ArrowForwardIcon
                                    fontSize="small"
                                    color="primary"
                                  />
                                  <Typography variant="body2">
                                    Forward to next officer in workflow
                                  </Typography>
                                </>
                              ) : action === "return" ? (
                                <>
                                  <ArrowForwardIcon
                                    fontSize="small"
                                    color="primary"
                                    sx={{ transform: "rotate(180deg)" }}
                                  />
                                  <Typography variant="body2">
                                    Return to previous officer (status
                                    unchanged)
                                  </Typography>
                                </>
                              ) : action === "reject" ? (
                                <>
                                  <WarningIcon fontSize="small" color="error" />
                                  <Typography variant="body2">
                                    Reject this application
                                  </Typography>
                                </>
                              ) : (
                                <>
                                  <CheckCircleIcon
                                    fontSize="small"
                                    color="success"
                                  />
                                  <Typography variant="body2">
                                    Approve the withheld action immediately
                                  </Typography>
                                </>
                              )}
                            </Box>
                          </FormHelperText>
                        )}
                      </FormControl>
                    )}
                  </Grid>

                  <Grid item xs={12}>
                    <Box>
                      <Typography
                        variant="subtitle1"
                        sx={{
                          mb: 2,
                          fontWeight: 700,
                          display: "flex",
                          alignItems: "center",
                          gap: 1,
                          color: "#0F172A",
                        }}
                      >
                        <AttachFileIcon /> Supporting Documents (Required)
                      </Typography>

                      {existingFilesToKeep.length > 0 && (
                        <Box sx={{ mb: 3 }}>
                          <Typography
                            variant="body2"
                            sx={{ color: "#64748B", mb: 1, fontWeight: 600 }}
                          >
                            Current Documents
                          </Typography>
                          <Stack
                            direction="row"
                            spacing={1}
                            flexWrap="wrap"
                            useFlexGap
                          >
                            {existingFilesToKeep.map((file, index) => (
                              <Chip
                                key={index}
                                label={file}
                                onClick={() => handleFileClick(file)}
                                onDelete={() => handleRemoveFile(file)}
                                deleteIcon={<DeleteIcon />}
                                icon={<VisibilityIcon />}
                                variant="outlined"
                                sx={{
                                  mb: 1,
                                  borderRadius: 1,
                                  borderColor: "#CBD5E1",
                                  "&:hover": { bgcolor: "#F1F5F9" },
                                }}
                              />
                            ))}
                          </Stack>
                        </Box>
                      )}

                      <Paper
                        variant="outlined"
                        onClick={() =>
                          document.getElementById("file-upload").click()
                        }
                        data-error={!!fileError}
                        sx={{
                          p: 4,
                          textAlign: "center",
                          borderStyle: "dashed",
                          borderWidth: 2,
                          borderColor: fileError ? "#DC2626" : "#CBD5E1",
                          bgcolor: fileError ? "#FEF2F2" : "#F8FAFC",
                          borderRadius: 2,
                          cursor: "pointer",
                          transition: "all 0.2s",
                          "&:hover": {
                            borderColor: "#2562E9",
                            bgcolor: "#EFF6FF",
                          },
                        }}
                      >
                        <input
                          id="file-upload"
                          type="file"
                          accept="application/pdf"
                          multiple
                          onChange={handleFileChange}
                          style={{ display: "none" }}
                        />
                        <UploadFileIcon
                          sx={{
                            fontSize: 56,
                            color: fileError ? "#DC2626" : "#94A3B8",
                            mb: 2,
                          }}
                        />
                        <Typography
                          variant="h6"
                          sx={{ fontWeight: 600, color: "#0F172A", mb: 1 }}
                        >
                          Click to upload or drag and drop
                        </Typography>
                        <Typography variant="body2" sx={{ color: "#64748B" }}>
                          PDF files only • Maximum file size: 600 KB per file
                        </Typography>
                        {fileError && (
                          <Typography
                            variant="body2"
                            sx={{ mt: 2, color: "#DC2626", fontWeight: 600 }}
                          >
                            {fileError}
                          </Typography>
                        )}
                      </Paper>

                      {formData.files.length > 0 && (
                        <Box sx={{ mt: 3 }}>
                          <Typography
                            variant="body2"
                            sx={{ color: "#64748B", mb: 1, fontWeight: 600 }}
                          >
                            New files to upload:
                          </Typography>
                          <Paper
                            variant="outlined"
                            sx={{
                              borderRadius: 2,
                              border: "1px solid #E2E8F0",
                            }}
                          >
                            <List dense>
                              {formData.files.map((file, index) => (
                                <ListItem
                                  key={index}
                                  secondaryAction={
                                    <IconButton
                                      edge="end"
                                      onClick={() => handleRemoveFile(file)}
                                      size="small"
                                      sx={{ color: "#DC2626" }}
                                    >
                                      <DeleteIcon fontSize="small" />
                                    </IconButton>
                                  }
                                  sx={{
                                    py: 1.5,
                                    borderBottom:
                                      index < formData.files.length - 1
                                        ? "1px solid #E2E8F0"
                                        : "none",
                                    "&:hover": { bgcolor: "#F8FAFC" },
                                  }}
                                >
                                  <ListItemText
                                    primary={
                                      <Typography
                                        variant="body2"
                                        sx={{
                                          fontWeight: 500,
                                          color: "#0F172A",
                                        }}
                                      >
                                        {file.name}
                                      </Typography>
                                    }
                                    secondary={formatFileSize(file.size)}
                                  />
                                </ListItem>
                              ))}
                            </List>
                          </Paper>
                        </Box>
                      )}
                    </Box>
                  </Grid>

                  <Grid item xs={12}>
                    <Divider sx={{ my: 3 }} />
                    <Stack
                      direction="row"
                      spacing={2}
                      justifyContent="flex-end"
                    >
                      <Button
                        variant="outlined"
                        onClick={handleClearForm}
                        startIcon={<ClearIcon />}
                        size="large"
                        sx={{
                          textTransform: "none",
                          borderColor: "#CBD5E1",
                          color: "#475569",
                          px: 4,
                        }}
                      >
                        Cancel
                      </Button>
                      <Button
                        variant="contained"
                        onClick={handleSave}
                        disabled={
                          loading ||
                          !effectiveAction ||
                          (isLockedReleaseAction && !canPerformRelease) ||
                          (isLockedReleaseAction && !canRelease)
                        }
                        startIcon={
                          loading ? (
                            <CircularProgress size={20} color="inherit" />
                          ) : (
                            <SaveIcon />
                          )
                        }
                        size="large"
                        sx={{
                          bgcolor: isRejectAction
                            ? "#991B1B"
                            : isReleaseMode
                              ? "#DC2626"
                              : "#10B981",
                          "&:hover": {
                            bgcolor: isRejectAction
                              ? "#7F1D1D"
                              : isReleaseMode
                                ? "#B91C1C"
                                : "#059669",
                          },
                          textTransform: "none",
                          fontWeight: 700,
                          px: 4,
                          boxShadow: isDestructiveAction
                            ? "0 4px 12px rgba(153, 27, 27, 0.3)"
                            : "0 4px 12px rgba(16, 185, 129, 0.3)",
                        }}
                      >
                        {isRejectAction
                          ? "Reject Application"
                          : isLockedReleaseAction
                            ? canReleaseApprove
                              ? "Release Application"
                              : "Request Release"
                            : isReturnAction
                              ? "Return Application"
                              : isReleaseCycleInProgress
                                ? effectiveAction === "forward"
                                  ? "Forward Application"
                                  : "Approve Application"
                                : isNewRecordMode
                                  ? "Create New Record"
                                  : hasActiveRecord
                                    ? "Update Application"
                                    : "Submit Application"}
                      </Button>
                    </Stack>
                  </Grid>
                </Grid>
              </Paper>
            )}
          </>
        )}

        <BasicModal
          open={modalOpen}
          handleClose={handleModalClose}
          Title="View Document"
          pdf={selectedPdfUrl}
        />

        <Dialog
          open={confirmDialogOpen}
          onClose={() => {
            if (!confirmLoading) setConfirmDialogOpen(false);
          }}
          maxWidth="sm"
          fullWidth
          PaperProps={{ sx: { borderRadius: 3 } }}
        >
          <DialogTitle
            sx={{
              bgcolor: isRejectAction
                ? "#991B1B"
                : isReleaseMode
                  ? "#B91C1C"
                  : isReturnAction
                    ? "#2562E9"
                    : "#2562E9",
              color: "white",
              fontWeight: 700,
              borderTopLeftRadius: 3,
              borderTopRightRadius: 3,
            }}
          >
            {dialogTitle}
          </DialogTitle>
          <DialogContent sx={{ p: 4 }}>
            {confirmLoading ? (
              <Stack
                alignItems="center"
                justifyContent="center"
                spacing={2}
                sx={{ py: 6 }}
              >
                <CircularProgress size={56} sx={{ color: "#2562E9" }} />
                <Typography
                  variant="h6"
                  sx={{ fontWeight: 700, color: "#0F172A" }}
                >
                  Submitting...
                </Typography>
                <Typography
                  variant="body2"
                  sx={{ color: "#64748B", textAlign: "center" }}
                >
                  Please wait while we process your request. Do not close or
                  refresh this window.
                </Typography>
              </Stack>
            ) : (
              <>
                <Typography sx={{ mb: 3, fontWeight: 600, color: "#0F172A" }}>
                  Please confirm the following details before proceeding:
                </Typography>
                <Stack
                  spacing={3}
                  sx={{
                    p: 3,
                    bgcolor: "#F8FAFC",
                    borderRadius: 2,
                    border: "1px solid #E2E8F0",
                  }}
                >
                  <Box>
                    <Typography
                      variant="body2"
                      sx={{ color: "#64748B", fontWeight: 600 }}
                    >
                      Action
                    </Typography>
                    <Box
                      sx={{
                        display: "flex",
                        alignItems: "center",
                        gap: 1,
                        mt: 0.5,
                      }}
                    >
                      {effectiveAction === "forward" ? (
                        <ArrowForwardIcon color="primary" />
                      ) : effectiveAction === "return" ? (
                        <ArrowForwardIcon
                          color="primary"
                          sx={{ transform: "rotate(180deg)" }}
                        />
                      ) : effectiveAction === "reject" ? (
                        <WarningIcon color="error" />
                      ) : (
                        <CheckCircleIcon color="success" />
                      )}
                      <Typography
                        fontWeight={700}
                        variant="h6"
                        sx={{ color: "#0F172A" }}
                      >
                        {isLockedReleaseAction
                          ? canReleaseApprove
                            ? "Release Application"
                            : "Request Release (Forward)"
                          : effectiveAction === "forward"
                            ? "Forward"
                            : effectiveAction === "return"
                              ? "Return"
                              : effectiveAction === "reject"
                                ? "Reject"
                                : "Approve"}
                      </Typography>
                    </Box>
                  </Box>
                  <Box>
                    <Typography
                      variant="body2"
                      sx={{ color: "#64748B", fontWeight: 600 }}
                    >
                      Withheld Type
                    </Typography>
                    <Chip
                      label={
                        preservedWithheldType === "Permanent"
                          ? "Permanent (Weedout)"
                          : preservedWithheldType === "Temporary"
                            ? "Temporary"
                            : "Not selected"
                      }
                      color={
                        preservedWithheldType === "Permanent"
                          ? "error"
                          : "warning"
                      }
                      variant="outlined"
                      sx={{ mt: 1 }}
                    />
                  </Box>
                  <Box>
                    <Typography
                      variant="body2"
                      sx={{ color: "#64748B", fontWeight: 600 }}
                    >
                      Withheld Status
                    </Typography>
                    <Chip
                      label={
                        isLockedReleaseAction
                          ? canReleaseApprove
                            ? "Release Application"
                            : "Request Release"
                          : isRejectAction
                            ? "Status Preserved (Reject)"
                            : isReturnAction
                              ? "Status Unchanged (Return)"
                              : formData.isWithheld === "yes"
                                ? "Keep Withheld"
                                : "Release (Locked)"
                      }
                      color={
                        isLockedReleaseAction
                          ? "success"
                          : isRejectAction
                            ? "error"
                            : isReturnAction
                              ? "default"
                              : formData.isWithheld === "yes"
                                ? "error"
                                : "default"
                      }
                      icon={
                        isLockedReleaseAction || isRejectAction ? (
                          preservedIsWithheld === "no" ? (
                            <LockOpenIcon />
                          ) : (
                            <LockIcon />
                          )
                        ) : isReturnAction || formData.isWithheld === "yes" ? (
                          <LockIcon />
                        ) : (
                          <LockOpenIcon />
                        )
                      }
                      sx={{ mt: 1 }}
                    />
                  </Box>
                  <Box>
                    <Typography
                      variant="body2"
                      sx={{ color: "#64748B", fontWeight: 600 }}
                    >
                      Documents
                    </Typography>
                    <Typography
                      variant="body2"
                      sx={{ mt: 1, color: "#0F172A" }}
                    >
                      Total documents:{" "}
                      {existingFilesToKeep.length + formData.files.length}
                    </Typography>
                  </Box>

                  {isRejectAction && (
                    <Alert
                      severity="error"
                      icon={<WarningIcon />}
                      sx={{ borderRadius: 2 }}
                    >
                      <Typography variant="subtitle2" fontWeight={700}>
                        Reject Application
                      </Typography>
                      <Typography variant="body2">
                        This will reject the withheld application. The withheld
                        type and status are preserved as currently recorded.
                      </Typography>
                      {application?.withheldType === "Permanent" && (
                        <Typography
                          variant="body2"
                          sx={{ mt: 1, fontWeight: 700 }}
                        >
                          ⚠ Permanent (Weedout) record — rejecting is an
                          exceptional action.
                        </Typography>
                      )}
                    </Alert>
                  )}

                  {isReturnAction && (
                    <Alert
                      severity="info"
                      icon={
                        <ArrowForwardIcon
                          sx={{ transform: "rotate(180deg)" }}
                        />
                      }
                      sx={{ borderRadius: 2 }}
                    >
                      <Typography variant="subtitle2" fontWeight={700}>
                        Return to Previous Officer
                      </Typography>
                      <Typography variant="body2">
                        This will send the application back to the previous
                        officer in the workflow. The withheld status is{" "}
                        <strong>not changed</strong>.
                      </Typography>
                    </Alert>
                  )}

                  {isReleaseMode && (
                    <Alert
                      severity={
                        application?.withheldType === "Permanent"
                          ? "error"
                          : "warning"
                      }
                      icon={<LockOpenIcon />}
                      sx={{ borderRadius: 2 }}
                    >
                      <Typography variant="subtitle2" fontWeight={700}>
                        {application?.withheldType === "Permanent"
                          ? "Permanent Record Release"
                          : isReleaseCycleInProgress
                            ? "Release Workflow In Progress"
                            : canReleaseApprove
                              ? "Release Action"
                              : "Release Request"}
                      </Typography>
                      <Typography variant="body2">
                        {application?.withheldType === "Permanent"
                          ? "You are releasing a Permanent (Weedout) application. This is an exceptional action and will reinstate the applicant."
                          : isReleaseCycleInProgress
                            ? "This release cycle is already in progress. Confirm the workflow action to finalize or return it."
                            : canReleaseApprove
                              ? "This will remove the application from withheld status."
                              : "This will forward a release request to the next officer."}
                      </Typography>
                    </Alert>
                  )}

                  {willReWithhold && (
                    <Alert severity="info" sx={{ borderRadius: 2 }}>
                      <Typography variant="subtitle2" fontWeight={600}>
                        Re-withhold Application
                      </Typography>
                      <Typography variant="body2">
                        Application is currently not withheld. This will
                        re-withhold it.
                      </Typography>
                    </Alert>
                  )}

                  {isNewRecordMode && (
                    <Alert severity="info" sx={{ borderRadius: 2 }}>
                      <Typography variant="subtitle2" fontWeight={600}>
                        {isAlreadyWithheld
                          ? "New Release Cycle"
                          : "New Withhold Cycle"}
                      </Typography>
                      <Typography variant="body2">
                        {isAlreadyWithheld
                          ? "This will create a new cycle that releases the application. The previous withheld cycle remains in history."
                          : "This will create a new withhold cycle. The previous cycle remains in history."}
                      </Typography>
                    </Alert>
                  )}
                </Stack>
              </>
            )}
          </DialogContent>
          <DialogActions sx={{ p: 3, borderTop: "1px solid #E2E8F0" }}>
            <Button
              onClick={() => setConfirmDialogOpen(false)}
              disabled={confirmLoading}
              sx={{ textTransform: "none", color: "#64748B", px: 3 }}
            >
              Cancel
            </Button>
            <Button
              onClick={confirmSave}
              variant="contained"
              autoFocus
              disabled={confirmLoading}
              startIcon={
                confirmLoading ? (
                  <CircularProgress size={20} color="inherit" />
                ) : null
              }
              sx={{
                textTransform: "none",
                bgcolor: isRejectAction
                  ? "#991B1B"
                  : isReleaseMode
                    ? "#DC2626"
                    : "#2562E9",
                "&:hover": {
                  bgcolor: isRejectAction
                    ? "#7F1D1D"
                    : isReleaseMode
                      ? "#B91C1C"
                      : "#1D4ED8",
                },
                "&.Mui-disabled": {
                  bgcolor: isRejectAction
                    ? "#991B1B"
                    : isReleaseMode
                      ? "#DC2626"
                      : "#2562E9",
                  color: "#FFFFFF",
                  opacity: 0.7,
                },
                fontWeight: 700,
                px: 4,
              }}
            >
              {confirmLoading
                ? "Submitting..."
                : isRejectAction
                  ? "Confirm & Reject"
                  : isReturnAction
                    ? "Confirm & Return"
                    : isLockedReleaseAction && canReleaseApprove
                      ? "Confirm & Release"
                      : "Confirm & Submit"}
            </Button>
          </DialogActions>
        </Dialog>
      </Box>
    </Box>
  );
}
