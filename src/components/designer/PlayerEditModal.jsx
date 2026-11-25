import React, {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import {
  Box,
  Button,
  Modal,
  FormControlLabel,
  Checkbox,
  Typography,
  InputLabel,
  Select,
  FormControl,
  MenuItem,
  Grid,
  Divider,
  TextField,
  Tooltip,
  Autocomplete,
} from "@mui/material";
import FieldEditModal from "./FieldEditModal";
import AdditionalFieldsModal from "./AdditionalFieldsModal";
import SortableField from "./SortableField";
import {
  closestCenter,
  DndContext,
  PointerSensor,
  useSensor,
  useSensors,
} from "@dnd-kit/core";
import {
  arrayMove,
  SortableContext,
  verticalListSortingStrategy,
} from "@dnd-kit/sortable";
import { toast } from "react-toastify";
import axiosInstance from "../../axiosConfig";

/* ------------------------------------------------------------------ */
/* Constants                                                           */
/* ------------------------------------------------------------------ */

const DIVISIONS = [
  { id: 1, name: "Jammu" },
  { id: 2, name: "Kashmir" },
];

const BUILT_IN_AUTHORITIES = [
  { key: "canSanction", label: "Can Sanction" },
  { key: "canReturnToPlayer", label: "Can Return to Player" },
  { key: "canReturnToCitizen", label: "Can Return to Citizen" },
  { key: "canForwardToPlayer", label: "Can Forward to Player" },
  { key: "canReject", label: "Can Reject" },
  { key: "canPull", label: "Can Pull" },
  { key: "canHavePool", label: "Can Bulk Applications" },
  { key: "canCorrigendum", label: "Can Corrigendum" },
  { key: "canManageBankFiles", label: "Can Manage Bank Files" },
  { key: "canWithhold", label: "Can Withhold" },
  { key: "canPushToPool", label: "Can Push to Pool" },
  { key: "canValidateAadhaar", label: "Can Validate Aadhaar" },
  { key: "canDirectWithheld", label: "Can Direct Withheld" },
  { key: "canViewWebServiceLogs", label: "Can View Web Service Logs" },
  { key: "canResendWebServiceLogs", label: "Can Resend Web Service Logs" },
];

/* ------------------------------------------------------------------ */
/* Sanitizers / helpers                                                */
/* ------------------------------------------------------------------ */

const cleanDeclarationData = (fieldData) => {
  if (fieldData.isConsentCheckbox && fieldData.type === "checkbox") {
    return {
      ...fieldData,
      isConsentCheckbox: true,
      isDeclaration: true,
      declaration: fieldData.declaration || "",
      declarationFields: Array.isArray(fieldData.declarationFields)
        ? fieldData.declarationFields.map((f) => ({
            id: f.id || f.name,
            name: f.name,
            label: f.label || f.name,
            type: f.type || "text",
            required: f.required || false,
          }))
        : [],
    };
  }
  return fieldData;
};

const sanitizeActionForm = (actionForm) => {
  return (actionForm || []).map((field) => {
    const sanitizedField = {
      ...field,
      isConsentCheckbox: field.isConsentCheckbox || false,
      isDeclaration: field.isDeclaration || false,
      declaration: field.declaration || "",
      declarationFields: Array.isArray(field.declarationFields)
        ? field.declarationFields
        : [],
      editable: field.editable ?? true,
    };
    if (field.options) sanitizedField.options = field.options;
    if (field.dependentOptions) {
      sanitizedField.dependentOptions = Object.fromEntries(
        Object.entries(field.dependentOptions).map(([k, v]) => [k, v]),
      );
    }
    if (field.additionalFields) {
      sanitizedField.additionalFields = Object.fromEntries(
        Object.entries(field.additionalFields).map(([k, v]) => [
          k,
          v.map((f) => cleanDeclarationData(f)),
        ]),
      );
    }
    return sanitizedField;
  });
};

const formatColumnLabel = (columnName) => {
  if (!columnName) return "";
  return columnName
    .replace(/([A-Z])/g, " $1")
    .replace(/_/g, " ")
    .replace(/^./, (str) => str.toUpperCase())
    .trim();
};

const shouldSkipField = (fieldName) => {
  if (!fieldName) return true;
  const lowerName = fieldName.toLowerCase();
  const skipPatterns = [
    "id$",
    "^created",
    "^updated",
    "^deleted",
    "password",
    "token",
    "hash",
    "salt",
    "secret",
    "withhold",
  ];
  return skipPatterns.some((p) => new RegExp(p).test(lowerName));
};

/* ------------------------------------------------------------------ */
/* Component                                                           */
/* ------------------------------------------------------------------ */

const PlayerEditModal = ({
  player,
  onClose,
  onSave,
  players,
  serviceId,
  services,
}) => {
  const fieldCounter = useRef(0);

  const [editedPlayer, setEditedPlayer] = useState({
    ...player,
    accessLevel: player.accessLevel || "",
    canHavePool: player.canHavePool || false,
    canManageBankFiles: player.canManageBankFiles || false,
    canWithhold: player.canWithhold || false,
    canPushToPool: player.canPushToPool || false,
    canValidateAadhaar: player.canValidateAadhaar || false,
    canDirectWithheld: player.canDirectWithheld || false,
    canViewWebServiceLogs: player.canViewWebServiceLogs || false,
    canResendWebServiceLogs: player.canResendWebServiceLogs || false,
    actionForm: sanitizeActionForm(player.actionForm || []),
    customPermissions: player.customPermissions || [],
    authorityAreas: player.authorityAreas || {},
  });

  /* ---- Reference data ---- */
  const [districts, setDistricts] = useState([]);
  // Tehsils keyed by district id: { [districtId]: [{id, name, districtId}] }
  const [tehsilsByDistrict, setTehsilsByDistrict] = useState({});
  const [tehsilsLoaded, setTehsilsLoaded] = useState(false);

  /* ---- UI-only filter state per authority ---- */
  // District filter selected by the user in the Step-1 autocomplete.
  // NOT persisted to the workflow JSON — only `authorityAreas` is.
  const [authorityDistricts, setAuthorityDistricts] = useState({});

  const isTehsilLevel =
    (editedPlayer.accessLevel || "").toLowerCase() === "tehsil";

  const allLoadedTehsils = useMemo(
    () => Object.values(tehsilsByDistrict).flat(),
    [tehsilsByDistrict],
  );

  /* -------------------------------------------------------------- */
  /* Reference data loaders                                          */
  /* -------------------------------------------------------------- */

  // Districts (used both for the area restriction and for filtering tehsils)
  useEffect(() => {
    let isMounted = true;
    (async () => {
      try {
        const res = await axiosInstance.get("/Base/GetDistricts");
        if (!isMounted) return;
        if (res.data?.status) {
          setDistricts(
            (res.data.districts || [])
              .map((d) => ({
                id: d.districtid,
                name: d.districtname,
                division: d.division,
                uuid: d.uuid,
              }))
              .filter((d) => d.id != null && d.name),
          );
        }
      } catch (err) {
        console.error("Failed to load districts", err);
        toast.error("Failed to load districts");
      }
    })();
    return () => {
      isMounted = false;
    };
  }, []);

  /* -------------------------------------------------------------- */
  /* Tehsil lazy load + helpers                                      */
  /* -------------------------------------------------------------- */

  // Fetch tehsils for every district exactly once.
  // Returns the map (so callers can use the result immediately, before
  // React has applied the state update).
  const tehsilsLoadingRef = useRef(false);

  const ensureTehsilsLoaded = useCallback(async () => {
    if (tehsilsLoaded) return tehsilsByDistrict;
    if (tehsilsLoadingRef.current) return tehsilsByDistrict;
    if (districts.length === 0) return {};

    tehsilsLoadingRef.current = true;
    try {
      const results = {};
      await Promise.all(
        districts.map(async (d) => {
          try {
            const res = await axiosInstance.get("/Base/GetTeshilForDistrict", {
              params: { districtId: d.id },
            });
            if (res.data?.status) {
              results[d.id] = (res.data.tehsils || [])
                .map((t) => ({
                  id: t.tehsilId ?? t.tehsilUid ?? t.tehsilid ?? t.value,
                  name: t.tehsilName ?? t.tehsilname ?? t.name ?? t.label,
                  districtId: d.id,
                }))
                .filter((t) => t.id != null && t.name);
            }
          } catch (err) {
            console.error("Failed to load tehsils for district", d.id, err);
          }
        }),
      );
      setTehsilsByDistrict(results);
      setTehsilsLoaded(true);
      return results;
    } finally {
      tehsilsLoadingRef.current = false;
    }
  }, [districts, tehsilsLoaded, tehsilsByDistrict]);

  // NEW — on mount, if any saved tehsil restriction exists, trigger loading
  // so the prefill effect below can derive district filters.
  useEffect(() => {
    if (!isTehsilLevel) return;
    if (tehsilsLoaded) return;
    if (districts.length === 0) return;

    const keys = [
      ...BUILT_IN_AUTHORITIES.map((a) => a.key),
      ...(editedPlayer.customPermissions || []).map((p) => p.name),
    ];
    const hasSavedTehsils = keys.some(
      (key) => (editedPlayer.authorityAreas?.[key] || []).length > 0,
    );

    if (hasSavedTehsils) {
      ensureTehsilsLoaded();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isTehsilLevel, tehsilsLoaded, districts.length]);

  const getTehsilById = (id) =>
    allLoadedTehsils.find((t) => String(t.id) === String(id));

  // Tehsil options visible for a given authority = union of its
  // selected districts' tehsils.
  const getTehsilOptionsForAuthority = (key) => {
    const districtIds = authorityDistricts[key] || [];
    if (districtIds.length === 0) return [];
    return districtIds.flatMap((id) => tehsilsByDistrict[id] || []);
  };

  // When a user changes the district filter for an authority, prune
  // any tehsil selections that no longer belong to the new district set.
  const handleAuthorityDistrictsChange = (key, newDistrictIds) => {
    setAuthorityDistricts((prev) => ({ ...prev, [key]: newDistrictIds }));

    const validTehsilIds = new Set(
      newDistrictIds.flatMap((id) =>
        (tehsilsByDistrict[id] || []).map((t) => String(t.id)),
      ),
    );

    setEditedPlayer((prev) => {
      const existing = prev.authorityAreas?.[key] || [];
      const filtered = existing.filter((tid) =>
        validTehsilIds.has(String(tid)),
      );
      return {
        ...prev,
        authorityAreas: {
          ...(prev.authorityAreas || {}),
          [key]: filtered, // keep [] — restriction stays checked
        },
      };
    });
  };

  /* -------------------------------------------------------------- */
  /* Prefill district filter from existing tehsil selections         */
  /* -------------------------------------------------------------- */
  useEffect(() => {
    if (!tehsilsLoaded) return;

    const keys = [
      ...BUILT_IN_AUTHORITIES.map((a) => a.key),
      ...(editedPlayer.customPermissions || []).map((p) => p.name),
    ];

    const updates = {};
    keys.forEach((key) => {
      const tehsilIds = editedPlayer.authorityAreas?.[key] || [];
      if (tehsilIds.length === 0) return;
      if ((authorityDistricts[key] || []).length > 0) return;

      const derivedDistricts = [
        ...new Set(
          tehsilIds.map((id) => getTehsilById(id)?.districtId).filter(Boolean),
        ),
      ];
      if (derivedDistricts.length > 0) {
        updates[key] = derivedDistricts;
      }
    });

    if (Object.keys(updates).length > 0) {
      setAuthorityDistricts((prev) => ({ ...prev, ...updates }));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tehsilsLoaded]);

  /* -------------------------------------------------------------- */
  /* Other loaders (designations / form fields)                      */
  /* -------------------------------------------------------------- */

  const [actionFormOptions, setActionFormOptions] = useState(() => {
    const saved = player.actionFormOptions || {};
    const getCustomPermState = () => {
      if (saved.customPermissions) return saved.customPermissions;
      if (!player.customPermissions) return {};
      return player.customPermissions
        .filter((p) => p.enabled)
        .reduce((acc, p) => ({ ...acc, [p.name]: true }), {});
    };
    return {
      canForwardToPlayer: saved.canForwardToPlayer ?? player.canForwardToPlayer,
      canSanction: saved.canSanction ?? player.canSanction,
      canReturnToPlayer: saved.canReturnToPlayer ?? player.canReturnToPlayer,
      canReturnToCitizen: saved.canReturnToCitizen ?? player.canReturnToCitizen,
      canReject: saved.canReject ?? player.canReject,
      canWithhold: saved.canWithhold ?? player.canWithhold,
      canPushToPool: saved.canPushToPool ?? player.canPushToPool,
      canDirectWithheld:
        saved.canDirectWithheld ?? (player.canDirectWithheld || false),
      customPermissions: getCustomPermState(),
    };
  });

  const [isFieldModalOpen, setIsFieldModalOpen] = useState(false);
  const [selectedField, setSelectedField] = useState(null);
  const [designations, setDesignations] = useState([]);
  const [isLoadingDesignations, setIsLoadingDesignations] = useState(true);
  const [formFields, setFormFields] = useState([]);
  const [isFetchingFormFields, setIsFetchingFormFields] = useState(false);
  const [hasFetchedFormFields, setHasFetchedFormFields] = useState(false);
  const [isAdditionalModalOpen, setIsAdditionalModalOpen] = useState(false);
  const [fieldForAdditionalModal, setFieldForAdditionalModal] = useState(null);

  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
  );

  const getServiceInfo = () => {
    if (!serviceId || !Array.isArray(services)) {
      return { serviceName: "Unknown Service", departmentId: null };
    }
    const s =
      services.find((x) => x.ServiceId === serviceId) ||
      services.find((x) => x.serviceId === serviceId);
    return {
      serviceName: s?.serviceName || "Unknown Service",
      departmentId: s?.departmentId ?? null,
    };
  };
  const { serviceName, departmentId } = getServiceInfo();

  useEffect(() => {
    async function getDesignations() {
      if (!departmentId) {
        setIsLoadingDesignations(false);
        return;
      }
      try {
        const res = await axiosInstance.get(`/Base/GetDesignations`, {
          params: { departmentId },
        });
        if (res.data.status && res.data.designations) {
          setDesignations(res.data.designations);
        } else {
          toast.error("Failed to load designations");
        }
      } catch (err) {
        console.error("Error fetching designations:", err);
        toast.error("Error loading designations");
      } finally {
        setIsLoadingDesignations(false);
      }
    }
    getDesignations();
  }, [departmentId]);

  useEffect(() => {
    async function fetchFormFields() {
      if (!serviceId) {
        setFormFields([]);
        setHasFetchedFormFields(false);
        return;
      }
      try {
        setIsFetchingFormFields(true);
        const res = await axiosInstance.get(`/Designer/GetFormElements`, {
          params: { serviceId },
        });
        if (!res.data.status) {
          toast.warning("No form fields found for this service");
          setFormFields([]);
          return;
        }
        const allFields = [];
        const fieldMap = new Map();
        (res.data.sections || []).forEach((section) => {
          (section.fields || []).forEach((field) => {
            if (field.name && field.label && !fieldMap.has(field.name)) {
              const fd = {
                id: field.name,
                name: field.name,
                label: field.label,
                type: field.type || "text",
                source: "form_designer",
              };
              fieldMap.set(field.name, fd);
              allFields.push(fd);
            }
          });
        });
        (res.data.columnNames || []).forEach((col) => {
          if (shouldSkipField(col) || fieldMap.has(col)) return;
          const fd = {
            id: col,
            name: col,
            label: formatColumnLabel(col),
            type: "text",
            source: "application_table",
          };
          fieldMap.set(col, fd);
          allFields.push(fd);
        });
        setFormFields(allFields);
        setHasFetchedFormFields(true);
      } catch (err) {
        console.error("Error fetching form fields:", err);
        toast.error("Failed to load form fields");
        setFormFields([]);
      } finally {
        setIsFetchingFormFields(false);
      }
    }
    fetchFormFields();
  }, [serviceId]);

  /* -------------------------------------------------------------- */
  /* Drag & field helpers                                            */
  /* -------------------------------------------------------------- */

  const handleDragEnd = (event) => {
    const { active, over } = event;
    if (!over || active.id === over.id) return;
    const oldIndex = editedPlayer.actionForm.findIndex(
      (f) => f.id === active.id,
    );
    const newIndex = editedPlayer.actionForm.findIndex((f) => f.id === over.id);
    setEditedPlayer((prev) => ({
      ...prev,
      actionForm: arrayMove(prev.actionForm, oldIndex, newIndex),
    }));
  };

  const handleChange = (field, value) => {
    if (field === "canResendWebServiceLogs" && value) {
      setEditedPlayer((prev) => ({
        ...prev,
        canViewWebServiceLogs: true, // auto-check
        canResendWebServiceLogs: true,
      }));
      return;
    }

    // View off ⇒ Resend must go off too
    if (field === "canViewWebServiceLogs" && !value) {
      setEditedPlayer((prev) => ({
        ...prev,
        canViewWebServiceLogs: false,
        canResendWebServiceLogs: false, // auto-uncheck
      }));
      return;
    }

    if (field === "canCorrigendum" && value) {
      const other = players.find(
        (p) => p.playerId !== editedPlayer.playerId && p.canCorrigendum,
      );
      if (other) {
        toast.error(
          `Another player (${other.designation}) already has Can Corrigendum authority.`,
        );
        return;
      }
    }
    if (field === "canManageBankFiles" && value) {
      const other = players.find(
        (p) => p.playerId !== editedPlayer.playerId && p.canManageBankFiles,
      );
      if (other) {
        toast.error(
          `Another player (${other.designation}) already has Can Manage Bank Files authority.`,
        );
        return;
      }
    }
    if (field === "canValidateAadhaar" && value) {
      const other = players.find(
        (p) => p.playerId !== editedPlayer.playerId && p.canValidateAadhaar,
      );
      if (other) {
        toast.error(
          `Another player (${other.designation}) already has Can Validate Aadhaar authority.`,
        );
        return;
      }
    }

    if (field.startsWith("custom_")) {
      setEditedPlayer((prev) => ({
        ...prev,
        customPermissions: prev.customPermissions.map((perm) =>
          perm.name === field ? { ...perm, enabled: value } : perm,
        ),
      }));
      return;
    }

    if (field === "designation" && value) {
      const selected = designations.find((d) => d.designation === value);
      if (selected) {
        setEditedPlayer((prev) => ({
          ...prev,
          designation: value,
          accessLevel: selected.accessLevel || "",
        }));
        return;
      }
    }

    setEditedPlayer((prev) => ({ ...prev, [field]: value }));
  };

  /* -------------------------------------------------------------- */
  /* Area restriction logic                                          */
  /* -------------------------------------------------------------- */

  const getAreaOptions = () => {
    const level = (editedPlayer.accessLevel || "").toLowerCase();
    if (level === "division") return DIVISIONS;
    if (level === "district") return districts;
    return [];
  };

  const selectedAreaOptions = (key) => {
    const options = getAreaOptions();
    const selectedIds = editedPlayer.authorityAreas?.[key] || [];
    return options.filter((o) =>
      selectedIds.some((s) => String(s) === String(o.id)),
    );
  };

  // Enable / disable restriction for a single authority.
  // Tehsil level also kicks off tehsil loading and derives the district filter.
  const toggleAreaRestriction = async (key, isRestricted) => {
    if (!isRestricted) {
      setEditedPlayer((prev) => {
        const next = { ...(prev.authorityAreas || {}) };
        delete next[key];
        return { ...prev, authorityAreas: next };
      });
      setAuthorityDistricts((prev) => {
        const next = { ...prev };
        delete next[key];
        return next;
      });
      return;
    }

    let tehsilData = tehsilsByDistrict;
    if (isTehsilLevel && !tehsilsLoaded) {
      tehsilData = await ensureTehsilsLoaded();
    }

    const initialAreaId =
      editedPlayer.accessCode != null && editedPlayer.accessCode !== ""
        ? editedPlayer.accessCode
        : null;

    setEditedPlayer((prev) => {
      const next = { ...(prev.authorityAreas || {}) };
      next[key] = initialAreaId ? [initialAreaId] : [];
      return { ...prev, authorityAreas: next };
    });

    if (isTehsilLevel && initialAreaId) {
      const all = Object.values(tehsilData).flat();
      const t = all.find((x) => String(x.id) === String(initialAreaId));
      if (t?.districtId) {
        setAuthorityDistricts((prev) => ({
          ...prev,
          [key]: [t.districtId],
        }));
      }
    }
  };

  // Update tehsil selections for an authority.
  const updateAuthorityAreas = (key, selectedIds) => {
    setEditedPlayer((prev) => ({
      ...prev,
      authorityAreas: {
        ...(prev.authorityAreas || {}),
        [key]: selectedIds || [],
      },
    }));
  };

  /* -------------------------------------------------------------- */
  /* Bulk permission toggles                                        */
  /* -------------------------------------------------------------- */

  const selectAllPermissions = () => {
    setEditedPlayer((prev) => ({
      ...prev,
      canSanction: true,
      canReturnToPlayer: true,
      canReturnToCitizen: true,
      canForwardToPlayer: true,
      canReject: true,
      canPull: true,
      canHavePool: true,
      canCorrigendum: true,
      canManageBankFiles: true,
      canWithhold: true,
      canPushToPool: true,
      canValidateAadhaar: true,
      canDirectWithheld: true,
      canViewWebServiceLogs: true,
      canResendWebServiceLogs: true,
      customPermissions: (prev.customPermissions || []).map((p) => ({
        ...p,
        enabled: true,
      })),
    }));
  };

  const deselectAllPermissions = () => {
    setEditedPlayer((prev) => ({
      ...prev,
      canSanction: false,
      canReturnToPlayer: false,
      canReturnToCitizen: false,
      canForwardToPlayer: false,
      canReject: false,
      canPull: false,
      canHavePool: false,
      canCorrigendum: false,
      canManageBankFiles: false,
      canWithhold: false,
      canPushToPool: false,
      canValidateAadhaar: false,
      canDirectWithheld: false,
      canViewWebServiceLogs: false,
      canResendWebServiceLogs: false,
      customPermissions: (prev.customPermissions || []).map((p) => ({
        ...p,
        enabled: false,
      })),
    }));
  };

  const selectAllActionFormOptions = () => {
    setActionFormOptions({
      canSanction: editedPlayer.canSanction,
      canReturnToPlayer: editedPlayer.canReturnToPlayer,
      canReturnToCitizen: editedPlayer.canReturnToCitizen,
      canForwardToPlayer: editedPlayer.canForwardToPlayer,
      canReject: editedPlayer.canReject,
      canWithhold: editedPlayer.canWithhold,
      canPushToPool: editedPlayer.canPushToPool,
      canDirectWithheld: editedPlayer.canDirectWithheld || false,
      customPermissions: (editedPlayer.customPermissions || [])
        .filter((p) => p.enabled)
        .reduce((acc, p) => ({ ...acc, [p.name]: true }), {}),
    });
  };

  const deselectAllActionFormOptions = () => {
    setActionFormOptions({
      canSanction: false,
      canReturnToPlayer: false,
      canReturnToCitizen: false,
      canForwardToPlayer: false,
      canReject: false,
      canWithhold: false,
      canPushToPool: false,
      canDirectWithheld: false,
      customPermissions: {},
    });
  };

  /* -------------------------------------------------------------- */
  /* Action form field helpers                                      */
  /* -------------------------------------------------------------- */

  const addActionFormField = () => {
    fieldCounter.current += 1;
    const newField = {
      id: `custom-field-${fieldCounter.current}`,
      type: "text",
      label: "New Field",
      name: `NewField_${fieldCounter.current}`,
      minLength: 5,
      maxLength: 50,
      options: [],
      span: 12,
      validationFunctions: [],
      transformationFunctions: [],
      additionalFields: {},
      accept: "",
      isDeclaration: false,
      declaration: "",
      declarationFields: [],
      editable: true,
      isConsentCheckbox: false,
    };
    setEditedPlayer((prev) => ({
      ...prev,
      actionForm: [...prev.actionForm, newField],
    }));
  };

  const handleEditField = (field) => {
    setSelectedField({
      ...field,
      editable: field.editable ?? true,
      sectionId: "actionForm",
    });
    setIsFieldModalOpen(true);
  };

  const handleAdditionalModal = (field) => {
    setFieldForAdditionalModal(field);
    setIsAdditionalModalOpen(true);
  };

  const handleFieldUpdateFromAdditional = (updatedField) => {
    const cleaned = cleanDeclarationData(updatedField);
    setEditedPlayer((prev) => ({
      ...prev,
      actionForm: sanitizeActionForm(
        prev.actionForm.map((f) => (f.id === cleaned.id ? cleaned : f)),
      ),
    }));
    toast.success("Field updated successfully");
  };

  const handleRemoveField = (fieldId) => {
    setEditedPlayer((prev) => ({
      ...prev,
      actionForm: prev.actionForm.filter((f) => f.id !== fieldId),
    }));
  };

  const updateField = (updatedField) => {
    const cleaned = cleanDeclarationData(updatedField);
    setEditedPlayer((prev) => ({
      ...prev,
      actionForm: sanitizeActionForm(
        prev.actionForm.map((f) => (f.id === cleaned.id ? cleaned : f)),
      ),
    }));
    setIsFieldModalOpen(false);
    setSelectedField(null);
  };

  /* -------------------------------------------------------------- */
  /* Action form option generation                                  */
  /* -------------------------------------------------------------- */

  const generateActionFormOptions = () => {
    const options = [];
    if (
      actionFormOptions.canForwardToPlayer &&
      editedPlayer.canForwardToPlayer
    ) {
      let label = "Forward to Player";
      if (editedPlayer.nextPlayerId !== null) {
        const next = players.find(
          (p) => p.playerId === editedPlayer.nextPlayerId,
        );
        if (next?.designation) label = `Forward to ${next.designation}`;
      }
      options.push({ value: "Forward", label });
    }
    if (actionFormOptions.canSanction && editedPlayer.canSanction)
      options.push({ value: "Sanction", label: "Sanction" });
    if (actionFormOptions.canReturnToPlayer && editedPlayer.canReturnToPlayer) {
      let label = "Return to Player";
      if (editedPlayer.prevPlayerId !== null) {
        const prev = players.find(
          (p) => p.playerId === editedPlayer.prevPlayerId,
        );
        if (prev?.designation) label = `Return to ${prev.designation}`;
      }
      options.push({ value: "ReturnToPlayer", label });
    }
    if (actionFormOptions.canReturnToCitizen && editedPlayer.canReturnToCitizen)
      options.push({ value: "ReturnToCitizen", label: "Return to Citizen" });
    if (actionFormOptions.canReject && editedPlayer.canReject)
      options.push({ value: "Reject", label: "Reject" });
    if (actionFormOptions.canWithhold && editedPlayer.canWithhold)
      options.push({ value: "Withhold", label: "Withhold" });
    if (actionFormOptions.canPushToPool && editedPlayer.canPushToPool)
      options.push({ value: "PushToPool", label: "Push to Pool" });
    if (actionFormOptions.canDirectWithheld && editedPlayer.canDirectWithheld)
      options.push({ value: "DirectWithheld", label: "Direct Withheld" });

    editedPlayer.customPermissions?.forEach((perm) => {
      if (perm.enabled && actionFormOptions.customPermissions?.[perm.name]) {
        options.push({
          value: perm.name.replace("custom_", ""),
          label: perm.label,
        });
      }
    });
    return options;
  };

  /* -------------------------------------------------------------- */
  /* Save                                                            */
  /* -------------------------------------------------------------- */

  const handleSave = () => {
    // Validate: any active restriction must have at least one area selected
    const restrictedKeys = Object.keys(editedPlayer.authorityAreas || {});
    for (const key of restrictedKeys) {
      const enabled = key.startsWith("custom_")
        ? editedPlayer.customPermissions?.find((p) => p.name === key)?.enabled
        : editedPlayer[key];
      if (!enabled) continue; // restriction on a disabled authority — ignore

      const areas = editedPlayer.authorityAreas[key];
      if (!Array.isArray(areas) || areas.length === 0) {
        const label =
          BUILT_IN_AUTHORITIES.find((a) => a.key === key)?.label ||
          editedPlayer.customPermissions?.find((p) => p.name === key)?.label ||
          key;
        toast.error(
          `"${label}" is restricted but no areas are selected. Pick at least one area, or uncheck the restriction.`,
        );
        return;
      }
    }

    const actionOptions = generateActionFormOptions();

    let updatedActionForm = editedPlayer.actionForm.map((field) =>
      field.name === "defaultAction"
        ? { ...field, options: actionOptions, label: "Action" }
        : field,
    );

    if (!updatedActionForm.some((f) => f.name === "defaultAction")) {
      updatedActionForm = [
        ...updatedActionForm,
        {
          id: `default-action-${Date.now()}`,
          type: "select",
          label: "Action",
          name: "defaultAction",
          minLength: 0,
          maxLength: 0,
          options: actionOptions,
          span: 12,
          validationFunctions: [],
          transformationFunctions: [],
          additionalFields: {},
          accept: "",
          isDeclaration: false,
          declaration: "",
          declarationFields: [],
          editable: true,
          isConsentCheckbox: false,
        },
      ];
    }

    const finalPlayer = {
      ...editedPlayer,
      actionFormOptions,
      actionForm: sanitizeActionForm(updatedActionForm),
    };

    onSave(finalPlayer);
    onClose();
  };

  /* -------------------------------------------------------------- */
  /* Area restriction — extracted renderer                          */
  /* -------------------------------------------------------------- */

  const renderAreaRestriction = (key, isRestricted, accessLevel) => {
    if (!isRestricted) return null;

    const canRestrict = ["Division", "District", "Tehsil"].includes(
      accessLevel,
    );
    if (!canRestrict) return null;

    const areaLabel = accessLevel ? `${accessLevel}s` : "Areas";

    // ── Division / District: single multi-select (unchanged) ─────
    if (accessLevel !== "Tehsil") {
      const areaOptions = getAreaOptions();
      return (
        <Box sx={{ mt: 1, pl: 4 }}>
          <Autocomplete
            multiple
            size="small"
            options={areaOptions}
            getOptionLabel={(o) => o.name || ""}
            value={selectedAreaOptions(key)}
            onChange={(_, selected) =>
              updateAuthorityAreas(
                key,
                selected.map((o) => o.id),
              )
            }
            isOptionEqualToValue={(o, v) => String(o.id) === String(v.id)}
            renderInput={(params) => (
              <TextField
                {...params}
                placeholder={`Select ${areaLabel}`}
                helperText={
                  areaOptions.length === 0
                    ? `No ${areaLabel.toLowerCase()} available`
                    : `Select at least one ${areaLabel.toLowerCase()} (required)`
                }
                sx={{ mt: 1, mb: 2 }}
              />
            )}
          />
        </Box>
      );
    }

    // ── Tehsil: Step 1 (District filter) + Step 2 (Tehsils) ──────
    const selectedDistricts = districts.filter((d) =>
      (authorityDistricts[key] || []).some((id) => String(id) === String(d.id)),
    );
    const tehsilOptions = getTehsilOptionsForAuthority(key);
    const selectedTehsilIds = editedPlayer.authorityAreas?.[key] || [];
    const selectedTehsils = tehsilOptions.filter((t) =>
      selectedTehsilIds.some((id) => String(id) === String(t.id)),
    );
    const hasDistrictsSelected = selectedDistricts.length > 0;

    return (
      <Box sx={{ mt: 1, pl: 4 }}>
        {/* Step 1 — District filter */}
        <Autocomplete
          multiple
          size="small"
          options={districts}
          getOptionLabel={(o) => o.name || ""}
          value={selectedDistricts}
          onChange={(_, selected) =>
            handleAuthorityDistrictsChange(
              key,
              selected.map((d) => d.id),
            )
          }
          isOptionEqualToValue={(o, v) => String(o.id) === String(v.id)}
          renderInput={(params) => (
            <TextField
              {...params}
              placeholder="Step 1 — Select districts"
              helperText="Pick one or more districts, then choose tehsils below"
              sx={{ mt: 1 }}
            />
          )}
        />

        {/* Step 2 — Tehsil picker (options narrowed to selected districts) */}
        <Autocomplete
          multiple
          size="small"
          options={tehsilOptions}
          getOptionLabel={(o) => o.name || ""}
          value={selectedTehsils}
          onChange={(_, selected) =>
            updateAuthorityAreas(
              key,
              selected.map((t) => t.id),
            )
          }
          isOptionEqualToValue={(o, v) => String(o.id) === String(v.id)}
          disabled={!hasDistrictsSelected}
          renderInput={(params) => (
            <TextField
              {...params}
              placeholder={
                hasDistrictsSelected
                  ? "Step 2 — Select tehsils"
                  : "Select districts first"
              }
              helperText={
                !hasDistrictsSelected
                  ? "Choose at least one district above to enable tehsil selection"
                  : tehsilOptions.length === 0
                    ? "No tehsils found for the selected districts"
                    : "Select at least one tehsil (required)"
              }
              sx={{ mt: 1, mb: 2 }}
            />
          )}
        />
      </Box>
    );
  };

  /* -------------------------------------------------------------- */
  /* Render                                                          */
  /* -------------------------------------------------------------- */

  return (
    <Modal open onClose={onClose}>
      <Box
        sx={{
          position: "absolute",
          top: "50%",
          left: "50%",
          transform: "translate(-50%, -50%)",
          width: { xs: "90%", md: 1000 },
          maxHeight: "90vh",
          overflowY: "auto",
          bgcolor: "background.paper",
          boxShadow: 24,
          p: 4,
          borderRadius: 2,
        }}
      >
        <Typography
          variant="h5"
          sx={{ mb: 3, fontWeight: 600, color: "primary.main" }}
        >
          Edit Player
        </Typography>

        {serviceId && (
          <Box sx={{ mb: 3, p: 2, bgcolor: "#EFF6FF", borderRadius: 2 }}>
            <Typography variant="body2">
              <strong>Service:</strong> {serviceName}
            </Typography>
            <Typography variant="body2">
              <strong>Service ID:</strong> {serviceId}
            </Typography>
            {hasFetchedFormFields && (
              <Typography variant="body2">
                <strong>Available Form Fields:</strong> {formFields.length}{" "}
                fields loaded
              </Typography>
            )}
          </Box>
        )}

        {isLoadingDesignations ? (
          <Typography>Loading designations...</Typography>
        ) : (
          <FormControl fullWidth margin="normal" sx={{ mb: 2 }}>
            <InputLabel>Designation</InputLabel>
            <Select
              label="Designation"
              value={editedPlayer.designation || ""}
              onChange={(e) => handleChange("designation", e.target.value)}
            >
              <MenuItem value="">
                <em>Select Designation</em>
              </MenuItem>
              {designations.map((des, i) => (
                <MenuItem key={i} value={des.designation}>
                  {des.designation} ({des.accessLevel})
                </MenuItem>
              ))}
            </Select>
          </FormControl>
        )}
        <Typography variant="body2" color="text.secondary" sx={{ mb: 2 }}>
          Access Level: {editedPlayer.accessLevel || "Not selected"}
        </Typography>

        {/* ---- Permissions ---- */}
        <Typography variant="h6" sx={{ mt: 3, mb: 1 }}>
          Permissions
        </Typography>
        <Divider sx={{ mb: 2 }} />
        <Grid container spacing={2} sx={{ pl: 2 }}>
          {BUILT_IN_AUTHORITIES.map((authority) => {
            const isRestricted = Object.prototype.hasOwnProperty.call(
              editedPlayer.authorityAreas || {},
              authority.key,
            );
            const accessLevel = editedPlayer.accessLevel || "";

            return (
              <Grid item xs={12} md={6} key={authority.key}>
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={!!editedPlayer[authority.key]}
                      onChange={(e) =>
                        handleChange(authority.key, e.target.checked)
                      }
                    />
                  }
                  label={authority.label}
                />

                {editedPlayer[authority.key] && (
                  <>
                    <FormControlLabel
                      control={
                        <Checkbox
                          size="small"
                          checked={isRestricted}
                          onChange={(e) =>
                            toggleAreaRestriction(
                              authority.key,
                              e.target.checked,
                            )
                          }
                        />
                      }
                      label={
                        <Typography variant="body2" color="text.secondary">
                          Restrict to specific {accessLevel || "Areas"}
                        </Typography>
                      }
                    />
                    {renderAreaRestriction(
                      authority.key,
                      isRestricted,
                      accessLevel,
                    )}
                  </>
                )}
              </Grid>
            );
          })}

          {editedPlayer.customPermissions?.map((permission) => {
            const isRestricted = Object.prototype.hasOwnProperty.call(
              editedPlayer.authorityAreas || {},
              permission.name,
            );
            const accessLevel = editedPlayer.accessLevel || "";

            return (
              <Grid item xs={12} md={6} key={permission.name}>
                <FormControlLabel
                  control={
                    <Checkbox
                      checked={!!permission.enabled}
                      onChange={(e) =>
                        handleChange(permission.name, e.target.checked)
                      }
                    />
                  }
                  label={permission.label}
                />

                {permission.enabled && (
                  <>
                    <FormControlLabel
                      control={
                        <Checkbox
                          size="small"
                          checked={isRestricted}
                          onChange={(e) =>
                            toggleAreaRestriction(
                              permission.name,
                              e.target.checked,
                            )
                          }
                        />
                      }
                      label={
                        <Typography variant="body2" color="text.secondary">
                          Restrict to specific {accessLevel || "Areas"}
                        </Typography>
                      }
                    />
                    {renderAreaRestriction(
                      permission.name,
                      isRestricted,
                      accessLevel,
                    )}
                  </>
                )}
              </Grid>
            );
          })}
        </Grid>
        <Box sx={{ display: "flex", gap: 2, mt: 2, mb: 3 }}>
          <Button variant="outlined" onClick={selectAllPermissions}>
            Select All
          </Button>
          <Button variant="outlined" onClick={deselectAllPermissions}>
            Deselect All
          </Button>
        </Box>

        {/* ---- Action form options ---- */}
        <Typography variant="h6" sx={{ mt: 3, mb: 1 }}>
          Action Form Options
        </Typography>
        <Divider sx={{ mb: 2 }} />
        <Grid container spacing={1} sx={{ pl: 2 }}>
          {[
            {
              key: "canSanction",
              label: "Include Sanction",
              enabled: editedPlayer.canSanction,
            },
            {
              key: "canReturnToPlayer",
              label: "Include Return to Player",
              enabled: editedPlayer.canReturnToPlayer,
            },
            {
              key: "canReturnToCitizen",
              label: "Include Return to Citizen",
              enabled: editedPlayer.canReturnToCitizen,
            },
            {
              key: "canForwardToPlayer",
              label: "Include Forward to Player",
              enabled: editedPlayer.canForwardToPlayer,
            },
            {
              key: "canReject",
              label: "Include Reject",
              enabled: editedPlayer.canReject,
            },
            {
              key: "canWithhold",
              label: "Include Withhold",
              enabled: editedPlayer.canWithhold,
            },
            {
              key: "canPushToPool",
              label: "Include Push to Pool",
              enabled: editedPlayer.canPushToPool,
            },
            {
              key: "canDirectWithheld",
              label: "Include Direct Withheld",
              enabled: editedPlayer.canDirectWithheld,
            },
          ].map((opt) => (
            <Grid item xs={6} key={opt.key}>
              <FormControlLabel
                control={
                  <Checkbox
                    checked={!!actionFormOptions[opt.key]}
                    onChange={(e) =>
                      handleActionFormOptionChange(opt.key, e.target.checked)
                    }
                    disabled={!opt.enabled}
                  />
                }
                label={opt.label}
              />
            </Grid>
          ))}
          {editedPlayer.customPermissions?.map((perm) => (
            <Grid item xs={6} key={perm.name}>
              <FormControlLabel
                control={
                  <Checkbox
                    checked={!!actionFormOptions.customPermissions?.[perm.name]}
                    onChange={(e) =>
                      handleActionFormOptionChange(perm.name, e.target.checked)
                    }
                    disabled={!perm.enabled}
                  />
                }
                label={`Include ${perm.label}`}
              />
            </Grid>
          ))}
        </Grid>
        <Box sx={{ display: "flex", gap: 2, mt: 2, mb: 3 }}>
          <Button variant="outlined" onClick={selectAllActionFormOptions}>
            Select All
          </Button>
          <Button variant="outlined" onClick={deselectAllActionFormOptions}>
            Deselect All
          </Button>
        </Box>

        {/* ---- Action form fields ---- */}
        <Typography variant="h6" sx={{ mt: 3, mb: 1 }}>
          Action Form Fields
        </Typography>
        <Divider sx={{ mb: 2 }} />
        <DndContext
          sensors={sensors}
          collisionDetection={closestCenter}
          onDragEnd={handleDragEnd}
        >
          <SortableContext
            items={editedPlayer.actionForm.map((f) => f.id)}
            strategy={verticalListSortingStrategy}
          >
            {editedPlayer.actionForm.length > 0 ? (
              editedPlayer.actionForm.map((field) => (
                <SortableField
                  key={field.id}
                  id={field.id}
                  field={{ ...field, editable: field.editable ?? true }}
                  sectionId="actionForm"
                  onEditField={handleEditField}
                  onAdditonalModal={handleAdditionalModal}
                  onFieldChange={() => {}}
                  onRemoveField={handleRemoveField}
                />
              ))
            ) : (
              <Typography color="text.secondary">
                No fields added yet.
              </Typography>
            )}
          </SortableContext>
        </DndContext>

        <Button variant="contained" onClick={addActionFormField} sx={{ mt: 2 }}>
          Add Field
        </Button>

        <Box
          sx={{ mt: 4, display: "flex", justifyContent: "flex-end", gap: 2 }}
        >
          <Button variant="contained" onClick={handleSave}>
            Save
          </Button>
          <Button variant="outlined" onClick={onClose}>
            Cancel
          </Button>
        </Box>

        {isFieldModalOpen && selectedField && (
          <FieldEditModal
            selectedField={selectedField}
            sections={[{ fields: editedPlayer.actionForm }]}
            actionForm={editedPlayer.actionForm}
            onClose={() => {
              setIsFieldModalOpen(false);
              setSelectedField(null);
            }}
            updateField={updateField}
            serviceId={serviceId}
            availableFormFields={formFields}
          />
        )}

        {isAdditionalModalOpen && fieldForAdditionalModal && (
          <AdditionalFieldsModal
            sections={[{ fields: editedPlayer.actionForm }]}
            selectedField={fieldForAdditionalModal}
            banks={[]}
            onClose={() => {
              setIsAdditionalModalOpen(false);
              setFieldForAdditionalModal(null);
            }}
            updateField={updateField}
            onFieldUpdate={handleFieldUpdateFromAdditional}
            serviceId={serviceId}
            availableFormFields={formFields}
          />
        )}
      </Box>
    </Modal>
  );
};

export default PlayerEditModal;
