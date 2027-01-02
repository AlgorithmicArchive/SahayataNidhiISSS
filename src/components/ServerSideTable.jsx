// ServerSideTable.jsx
import React, {
  useState,
  useEffect,
  useCallback,
  useMemo,
  useRef,
  useImperativeHandle,
} from "react";
import { MaterialReactTable } from "material-react-table";
import {
  Box,
  Button,
  CircularProgress,
  Tooltip,
  Typography,
  FormControl,
  InputLabel,
  Select,
  MenuItem,
  Menu,
  IconButton,
  TextField,
  Chip,
  Alert,
} from "@mui/material";
import RefreshIcon from "@mui/icons-material/Refresh";
import DescriptionIcon from "@mui/icons-material/Description";
import TableChartIcon from "@mui/icons-material/TableChart";
import PictureAsPdfIcon from "@mui/icons-material/PictureAsPdf";
import SearchOffIcon from "@mui/icons-material/SearchOff";
import ArrowUpwardIcon from "@mui/icons-material/ArrowUpward";
import ArrowDownwardIcon from "@mui/icons-material/ArrowDownward";
import { toast } from "react-toastify";
import "react-toastify/dist/ReactToastify.css";
import axiosInstance from "../axiosConfig";
import styled from "@emotion/styled";

// ==================== Helpers ====================

const ACTIONS_KEY = "mrt-row-actions";

const getColumnId = (col) => col?.id ?? col?.accessorKey;

const resolveAccessorKey = (row, accessorKey) => {
  if (!row || !accessorKey) return undefined;
  if (Object.prototype.hasOwnProperty.call(row, accessorKey)) {
    return row[accessorKey];
  }
  const lower = String(accessorKey).toLowerCase();
  const actualKey = Object.keys(row).find((k) => k.toLowerCase() === lower);
  return actualKey ? row[actualKey] : undefined;
};

const normalizeColumnsAgainstSample = (columns, sampleRow) => {
  if (!Array.isArray(columns) || columns.length === 0) return columns || [];
  if (!sampleRow || typeof sampleRow !== "object") return columns;

  const sampleKeys = Object.keys(sampleRow);
  const lowerKeyMap = new Map(sampleKeys.map((k) => [k.toLowerCase(), k]));

  return columns.map((col) => {
    const accessorKey = col?.accessorKey;
    if (!accessorKey) return col;
    if (sampleKeys.includes(accessorKey)) return col;

    const actualKey = lowerKeyMap.get(String(accessorKey).toLowerCase());
    if (!actualKey) return col;

    const { accessorKey: _omit, ...rest } = col;
    return {
      ...rest,
      id: accessorKey,
      accessorFn: (row) => resolveAccessorKey(row, accessorKey),
    };
  });
};

const getRowIdOf = (row) => String(row.referenceNumber ?? row.sno);

const arraysEqual = (a, b) => {
  if (a === b) return true;
  if (!a || !b) return false;
  if (a.length !== b.length) return false;
  for (let i = 0; i < a.length; i++) {
    if (a[i] !== b[i]) return false;
  }
  return true;
};

// ==================== Styled Components ====================
const TableContainer = styled(Box)`
  background: #f8fafc;
  display: flex;
  justify-content: center;
  padding: 2rem 1rem;
  box-sizing: border-box;
  width: 100%;
  @media (max-width: 600px) {
    padding: 1rem 0.5rem;
  }
`;

const TableCard = styled(Box)`
  background: #ffffff;
  border-radius: 12px;
  padding: 1.5rem;
  box-shadow:
    0 1px 3px rgba(0, 0, 0, 0.05),
    0 4px 12px rgba(0, 0, 0, 0.03);
  width: 100%;
  max-width: 1400px;
  border: 1px solid #e2e8f0;
  overflow: hidden;
  @media (max-width: 600px) {
    padding: 1rem;
    border-radius: 8px;
  }
`;

const PoolSection = styled(Box)`
  margin-bottom: 1.5rem;
  border: 1px solid #fcd34d;
  background: #fffbeb;
  border-radius: 10px;
  overflow: hidden;
`;

const PoolHeader = styled(Box)`
  display: flex;
  flex-wrap: wrap;
  gap: 0.5rem;
  align-items: center;
  justify-content: space-between;
  padding: 0.75rem 1rem;
  border-bottom: 1px solid #fde68a;
  background: #fef3c7;
`;

const PoolScroll = styled(Box)`
  max-height: 340px;
  overflow: auto;
`;

const ActionButton = styled(Button)`
  background: #2562e9;
  color: #ffffff;
  font-weight: 600;
  text-transform: none;
  border-radius: 6px;
  box-shadow: 0 1px 2px rgba(0, 0, 0, 0.05);
  transition: all 0.2s ease;
  &:hover {
    background: #1d4ed8;
    box-shadow: 0 4px 8px rgba(37, 98, 233, 0.2);
    transform: translateY(-1px);
  }
  &.Mui-disabled {
    background: #e2e8f0;
    color: #94a3b8;
    box-shadow: none;
  }
`;

const StyledIconButton = styled(IconButton)`
  color: #475569;
  border: 1px solid #cbd5e1;
  border-radius: 6px;
  padding: 0.5rem;
  transition: all 0.2s ease;
  background: #ffffff;
  &:hover {
    background: #f1f5f9;
    color: #2562e9;
    border-color: #2562e9;
    transform: translateY(-1px);
  }
  @media (max-width: 600px) {
    padding: 0.35rem;
  }
`;

const StyledFormControl = styled(FormControl)`
  & .MuiOutlinedInput-root {
    border-radius: 6px;
    background: #ffffff;
    &:hover .MuiOutlinedInput-notchedOutline {
      border-color: #2562e9;
    }
    &.Mui-focused .MuiOutlinedInput-notchedOutline {
      border-color: #2562e9;
      border-width: 1px;
    }
  }
  & .MuiInputLabel-root {
    color: #64748b;
    &.Mui-focused {
      color: #2562e9;
    }
  }
  min-width: 160px;
  margin-right: 1rem;
`;

// ==================== Sub-components (Memoized) ====================
const InputCell = React.memo(({ row, inputValues, setInputValues }) => {
  const [localValue, setLocalValue] = useState(
    inputValues[row.original.sno] || "",
  );

  useEffect(() => {
    if (inputValues[row.original.sno] !== localValue) {
      setLocalValue(inputValues[row.original.sno] || "");
    }
  }, [inputValues, row.original.sno, localValue]);

  const handleInputChange = useCallback(
    (e) => {
      const value = e.target.value;
      setLocalValue(value);
      setInputValues((prev) => ({
        ...prev,
        [row.original.sno]: value,
      }));
    },
    [row.original.sno, setInputValues],
  );

  return (
    <TextField
      type="text"
      variant="outlined"
      size="small"
      value={localValue}
      onChange={handleInputChange}
      fullWidth
      autoComplete="off"
      placeholder="Aadhaar No."
      inputProps={{ maxLength: 12, pattern: "[0-9]*" }}
      onFocus={(e) => e.target.select()}
      sx={{
        "& .MuiOutlinedInput-root": {
          borderRadius: "6px",
          fontSize: "0.875rem",
          "& fieldset": { borderColor: "#cbd5e1" },
          "&:hover fieldset": { borderColor: "#2562e9" },
          "&.Mui-focused fieldset": {
            borderColor: "#2562e9",
            borderWidth: "1.5px",
          },
        },
      }}
    />
  );
});

const UserTypeSelect = React.memo(({ row, onChange }) => {
  const [value, setValue] = useState(row.original.userType || "Officer");

  useEffect(() => {
    setValue(row.original.userType || "Officer");
  }, [row.original.userType]);

  const handleChange = useCallback(
    (e) => {
      const newValue = e.target.value;
      setValue(newValue);
      onChange(row.original.username, newValue);
    },
    [row.original.username, onChange],
  );

  return (
    <FormControl size="small" sx={{ minWidth: 100 }}>
      <Select
        value={value}
        onChange={handleChange}
        sx={{
          borderRadius: "6px",
          fontSize: "0.875rem",
          "& .MuiOutlinedInput-notchedOutline": { borderColor: "#cbd5e1" },
          "&:hover .MuiOutlinedInput-notchedOutline": {
            borderColor: "#2562e9",
          },
          "&.Mui-focused .MuiOutlinedInput-notchedOutline": {
            borderColor: "#2562e9",
            borderWidth: "1.5px",
          },
        }}
      >
        <MenuItem value="Officer">Officer</MenuItem>
        <MenuItem value="Admin">Admin</MenuItem>
      </Select>
    </FormControl>
  );
});

const ActionsCell = React.memo(({ row, actionFunctions, inputValues }) => {
  const actions = row.original.customActions;

  if (!Array.isArray(actions)) {
    return (
      <Typography
        variant="body2"
        sx={{ fontWeight: 500, color: "#64748b", fontStyle: "italic" }}
      >
        {actions}
      </Typography>
    );
  }

  return (
    <Box sx={{ display: "flex", gap: 0.5, flexWrap: "wrap" }}>
      {actions.map((action, index) => {
        const buttonColor = action.color || "#10B582";
        const buttonLabel =
          action.label || action.name || action.tooltip || action.type || "";
        const buttonTooltip =
          action.tooltip || action.tooltipText || buttonLabel;

        return (
          <Tooltip key={index} title={buttonTooltip} arrow placement="top">
            <Button
              size="small"
              variant="contained"
              disableElevation
              sx={{
                minWidth: "auto",
                px: 1.5,
                py: 0.5,
                background: buttonColor,
                color: "#fff",
                fontWeight: 500,
                fontSize: "0.75rem",
                textTransform: "none",
                borderRadius: "4px",
                boxShadow: "0 1px 2px rgba(0,0,0,0.08)",
                "&:hover": {
                  background: buttonColor,
                  filter: "brightness(0.9)",
                },
              }}
              onClick={() =>
                actionFunctions[action.actionFunction]?.(row, action, {
                  inputValue: inputValues[row.original.sno] || "",
                  allInputValues: inputValues,
                })
              }
              aria-label={`${buttonLabel} for row ${row.original.sno}`}
            >
              {buttonLabel}
            </Button>
          </Tooltip>
        );
      })}
    </Box>
  );
});

const TimelineCell = React.memo(
  ({ timeline, timelineStatus, deadlineDate }) => {
    if (!timelineStatus || timelineStatus === "none" || !timeline) {
      return null;
    }

    const palette = {
      safe: { bg: "#D1FAE5", fg: "#059669" },
      warning: { bg: "#FEF3C7", fg: "#B45309" },
      overdue: { bg: "#FEE2E2", fg: "#DC2626" },
    }[timelineStatus] || { bg: "#f1f5f9", fg: "#64748b" };

    return (
      <Tooltip
        title={deadlineDate ? `Deadline: ${deadlineDate}` : ""}
        arrow
        placement="top"
      >
        <Chip
          size="small"
          label={timeline}
          sx={{
            bgcolor: palette.bg,
            color: palette.fg,
            fontWeight: 600,
            fontSize: "0.72rem",
            height: 22,
            "& .MuiChip-label": { px: 1 },
          }}
        />
      </Tooltip>
    );
  },
);

// ==================== Debounce Hook ====================
const useDebounce = (value, delay) => {
  const [debouncedValue, setDebouncedValue] = useState(value);

  useEffect(() => {
    const handler = setTimeout(() => {
      setDebouncedValue(value);
    }, delay);

    return () => {
      clearTimeout(handler);
    };
  }, [value, delay]);

  return debouncedValue;
};

// ==================== Main Component ====================
const ServerSideTable = React.forwardRef(
  (
    {
      url,
      actionFunctions,
      extraParams = {},
      canSanction = false,
      canHavePool = false,
      pendingApplications = false,
      serviceId,
      refreshTrigger,
      onPushToPool,
      onExecuteAction,
      actionOptions = [],
      selectedAction,
      setSelectedAction,
      Title,
      searchableFields = ["referenceNumber", "applicantName"],
      showDownloadButtons = false,
      poolSanctionBatchLimit = 5,
    },
    ref,
  ) => {
    // ===== PAGINATION PERSISTENCE =====
    const storageKey = Title.toLowerCase()
      .replace(/(?:^\w|[A-Z]|\b\w)/g, (word, index) =>
        index === 0 ? word.toLowerCase() : word.toUpperCase(),
      )
      .replace(/\s+/g, "");

    const paginationStorageKey = `${storageKey}__pagination`;

    // ---------- State ----------
    const [columns, setColumns] = useState([]);
    const [inboxData, setInboxData] = useState([]);
    const [poolData, setPoolData] = useState([]);
    const [poolTotalRecords, setPoolTotalRecords] = useState(0);
    const [pageCount, setPageCount] = useState(0);
    const [totalRecords, setTotalRecords] = useState(0);
    const [isLoading, setIsLoading] = useState(false);
    const [hasLoadedOnce, setHasLoadedOnce] = useState(false);
    const [mainRowSelection, setMainRowSelection] = useState({});
    const [poolRowSelection, setPoolRowSelection] = useState({});

    // ===== PAGINATION PERSISTENCE =====
    const [pagination, setPagination] = useState(() => {
      try {
        const raw = sessionStorage.getItem(paginationStorageKey);
        if (raw) {
          const parsed = JSON.parse(raw);
          if (
            Number.isInteger(parsed?.pageIndex) &&
            parsed.pageIndex >= 0 &&
            Number.isInteger(parsed?.pageSize) &&
            parsed.pageSize > 0
          ) {
            return { pageIndex: parsed.pageIndex, pageSize: parsed.pageSize };
          }
        }
      } catch (err) {
        console.warn("[PAGINATION] restore failed:", err);
      }
      return { pageIndex: 0, pageSize: 10 };
    });

    const [hasActions, setHasActions] = useState(false);
    const [columnOrder, setColumnOrder] = useState([]);
    const [columnVisibility, setColumnVisibility] = useState({});
    const [columnFilters, setColumnFilters] = useState([]);
    const [sorting, setSorting] = useState([]); // ★ Sorting state
    // Pending list only: wait for the user's saved submission-date order before the
    // first fetch, so the list doesn't load newest-first and then jump to oldest-first.
    const [sortReady, setSortReady] = useState(!pendingApplications);
    const sortStorageKey = `${storageKey}__submissionSort`;
    const [anchorEl, setAnchorEl] = useState(null);
    const [downloadType, setDownloadType] = useState(null);
    const [inputValues, setInputValues] = useState({});
    const [globalFilter, setGlobalFilter] = useState("");
    // Separate search box for the pinned pool (filters the pool client-side;
    // the global search box above only searches the main list on the server).
    const [poolSearch, setPoolSearch] = useState("");

    const debouncedGlobalFilter = useDebounce(globalFilter, 500);
    const debouncedColumnFilters = useDebounce(columnFilters, 500);

    const [settingsLoaded, setSettingsLoaded] = useState(false);
    const [settingsLoadSuccess, setSettingsLoadSuccess] = useState(false);

    // ---------- Refs ----------
    const paginationRef = useRef(pagination);
    const globalFilterRef = useRef(debouncedGlobalFilter);
    const columnFiltersRef = useRef(debouncedColumnFilters);
    const sortingRef = useRef(sorting); // ★ Ref for sorting
    const extraParamsRef = useRef(extraParams);
    const urlRef = useRef(url);
    const searchableFieldsRef = useRef(searchableFields);

    const actionFunctionsRef = useRef(actionFunctions);
    const columnOrderRef = useRef(columnOrder);
    const settingsLoadedRef = useRef(settingsLoaded);
    const hasActionsRef = useRef(hasActions);
    const handleUserTypeChangeRef = useRef(null);

    const inputValuesRef = useRef(inputValues);
    inputValuesRef.current = inputValues;

    const saveDebounceRef = useRef(null);

    useEffect(() => {
      paginationRef.current = pagination;
    }, [pagination]);

    useEffect(() => {
      if (!hasLoadedOnce) return;
      try {
        sessionStorage.setItem(
          paginationStorageKey,
          JSON.stringify(pagination),
        );
      } catch (err) {
        console.warn("[PAGINATION] persist failed:", err);
      }
    }, [pagination, paginationStorageKey, hasLoadedOnce]);

    useEffect(() => {
      globalFilterRef.current = debouncedGlobalFilter;
    }, [debouncedGlobalFilter]);
    useEffect(() => {
      columnFiltersRef.current = debouncedColumnFilters;
    }, [debouncedColumnFilters]);
    useEffect(() => {
      sortingRef.current = sorting;
    }, [sorting]); // ★ Sync sorting ref
    useEffect(() => {
      extraParamsRef.current = extraParams;
    }, [extraParams]);
    useEffect(() => {
      urlRef.current = url;
    }, [url]);
    useEffect(() => {
      searchableFieldsRef.current = searchableFields;
    }, [searchableFields]);
    useEffect(() => {
      actionFunctionsRef.current = actionFunctions;
    }, [actionFunctions]);
    useEffect(() => {
      columnOrderRef.current = columnOrder;
    }, [columnOrder]);
    useEffect(() => {
      settingsLoadedRef.current = settingsLoaded;
    }, [settingsLoaded]);
    useEffect(() => {
      hasActionsRef.current = hasActions;
    }, [hasActions]);

    // ---------- Load saved submission-date order (pending list only) ----------
    useEffect(() => {
      if (!pendingApplications) {
        setSortReady(true);
        return;
      }
      let cancelled = false;
      const loadSavedSort = async () => {
        try {
          const response = await axiosInstance.get("/Base/GetTableSettings", {
            params: { storageKey: sortStorageKey },
          });
          let saved = response.data?.tableSettings;
          if (typeof saved === "string" && saved.trim() !== "") {
            try {
              saved = JSON.parse(saved);
            } catch {
              saved = null;
            }
          }
          if (!cancelled && saved?.order === "oldest") {
            setSorting([{ id: "submissionDate", desc: false }]);
          }
        } catch {
          /* no saved order: keep the default (latest submitted first) */
        } finally {
          if (!cancelled) setSortReady(true);
        }
      };
      loadSavedSort();
      return () => {
        cancelled = true;
      };
    }, [pendingApplications, sortStorageKey]);

    // Current submission-date order shown on the button. Anything other than an
    // ascending submission-date sort is the default: latest submitted first.
    const submissionOrder =
      sorting[0]?.id === "submissionDate" && sorting[0].desc === false
        ? "oldest"
        : "newest";

    const handleToggleSubmissionOrder = useCallback(async () => {
      const next = submissionOrder === "newest" ? "oldest" : "newest";
      setPagination((prev) => ({ ...prev, pageIndex: 0 }));
      setSorting(next === "oldest" ? [{ id: "submissionDate", desc: false }] : []);
      try {
        const formData = new FormData();
        formData.append("storageKey", sortStorageKey);
        formData.append("storageValue", JSON.stringify({ order: next }));
        await axiosInstance.post("/Base/SaveTableSettings", formData);
      } catch {
        /* silent: the choice still applies for this session */
      }
    }, [submissionOrder, sortStorageKey]);

    // ---------- Load saved column settings ----------
    useEffect(() => {
      const fetchTableSettings = async () => {
        try {
          const response = await axiosInstance.get("/Base/GetTableSettings", {
            params: { storageKey },
          });
          if (response.data?.status && response.data?.tableSettings) {
            const raw = response.data.tableSettings;
            if (typeof raw === "object" && raw !== null) {
              if (raw.savedColumnOrder) setColumnOrder(raw.savedColumnOrder);
              if (raw.savedColumnVisibility)
                setColumnVisibility(raw.savedColumnVisibility);
              setSettingsLoadSuccess(true);
            } else if (typeof raw === "string" && raw.trim() !== "") {
              try {
                const savedSettings = JSON.parse(raw);
                if (savedSettings.savedColumnOrder)
                  setColumnOrder(savedSettings.savedColumnOrder);
                if (savedSettings.savedColumnVisibility)
                  setColumnVisibility(savedSettings.savedColumnVisibility);
                setSettingsLoadSuccess(true);
              } catch {
                setSettingsLoadSuccess(false);
              }
            } else {
              setSettingsLoadSuccess(false);
            }
          } else {
            setSettingsLoadSuccess(false);
          }
        } catch {
          setSettingsLoadSuccess(false);
        } finally {
          setSettingsLoaded(true);
        }
      };
      fetchTableSettings();
    }, [storageKey]);

    // ---------- Reconcile columnOrder / columnVisibility ----------
    useEffect(() => {
      if (!settingsLoaded || columns.length === 0) return;

      const columnIds = columns.map(getColumnId);
      const columnIdSet = new Set(columnIds);
      const hasActionsKey = columnIdSet.has(ACTIONS_KEY);

      setColumnOrder((prevOrder) => {
        let next;

        if (prevOrder.length === 0) {
          next = columnIds.slice();
        } else {
          const adjustedPrev = prevOrder.map((k) =>
            k === "actions" ? ACTIONS_KEY : k,
          );
          const alreadyHasActions = adjustedPrev.includes(ACTIONS_KEY);

          const seen = new Set(adjustedPrev);
          const merged = adjustedPrev.slice();
          for (let i = 0; i < columnIds.length; i++) {
            const key = columnIds[i];
            if (key && !seen.has(key)) {
              merged.push(key);
              seen.add(key);
            }
          }
          next = merged.filter((k) => columnIdSet.has(k));

          if (hasActionsKey && !alreadyHasActions) {
            const withoutActions = next.filter((k) => k !== ACTIONS_KEY);
            next = [ACTIONS_KEY, ...withoutActions];
          }
        }

        return arraysEqual(next, prevOrder) ? prevOrder : next;
      });

      setColumnVisibility((prev) => {
        let changed = false;
        const next = { ...prev };

        for (let i = 0; i < columnIds.length; i++) {
          const id = columnIds[i];
          if (id && !(id in next)) {
            next[id] = true;
            changed = true;
          }
        }
        for (const key of Object.keys(next)) {
          if (!columnIdSet.has(key)) {
            delete next[key];
            changed = true;
          }
        }
        return changed ? next : prev;
      });
    }, [settingsLoaded, columns]);

    // ---------- Persist settings (debounced) ----------
    const persistColumnSettings = useCallback(
      async (orderToSave, visibilityToSave) => {
        if (!settingsLoadSuccess) return;
        const formData = new FormData();
        formData.append("storageKey", storageKey);
        formData.append(
          "storageValue",
          JSON.stringify({
            savedColumnOrder: orderToSave,
            savedColumnVisibility: visibilityToSave,
          }),
        );
        try {
          await axiosInstance.post("/Base/SaveTableSettings", formData);
        } catch {
          /* silent */
        }
      },
      [storageKey, settingsLoadSuccess],
    );

    useEffect(() => {
      if (!settingsLoadSuccess) return;
      if (
        columnOrder.length === 0 &&
        Object.keys(columnVisibility).length === 0
      )
        return;

      if (saveDebounceRef.current) clearTimeout(saveDebounceRef.current);
      saveDebounceRef.current = setTimeout(() => {
        persistColumnSettings(columnOrder, columnVisibility);
      }, 600);

      return () => {
        if (saveDebounceRef.current) clearTimeout(saveDebounceRef.current);
      };
    }, [
      columnOrder,
      columnVisibility,
      persistColumnSettings,
      settingsLoadSuccess,
    ]);

    // ---------- Data fetching ----------
    const fetchData = useCallback(async () => {
      const currentUrl = urlRef.current;
      if (!currentUrl) {
        toast.error("URL is missing.", { position: "top-center" });
        return;
      }

      setIsLoading(true);
      try {
        const params = {
          pageIndex: paginationRef.current.pageIndex,
          pageSize: paginationRef.current.pageSize,
          ...extraParamsRef.current,
        };

        if (globalFilterRef.current) {
          params.searchQuery = globalFilterRef.current;
          params.searchFields = JSON.stringify(searchableFieldsRef.current);
        }

        if (columnFiltersRef.current && columnFiltersRef.current.length > 0) {
          params.columnFilters = JSON.stringify(columnFiltersRef.current);
        }

        // ★ Send sorting params to backend
        if (sortingRef.current && sortingRef.current.length > 0) {
          params.sortBy = sortingRef.current[0].id;
          params.sortOrder = sortingRef.current[0].desc ? "desc" : "asc";
        }

        const response = await axiosInstance.get(currentUrl, { params });
        const json = response.data;

        const hasAnyActions =
          json.data?.some((row) => row.customActions?.length > 0) ||
          json.poolData?.some((row) => row.customActions?.length > 0) ||
          false;

        const rawColumns = Array.isArray(json.columns)
          ? json.columns
          : Object.values(json.columns || {});

        const sampleRow =
          (Array.isArray(json.poolData) && json.poolData[0]) ||
          (Array.isArray(json.data) && json.data[0]) ||
          null;

        const normalizedColumns = normalizeColumnsAgainstSample(
          rawColumns,
          sampleRow,
        );

        let updatedColumns = normalizedColumns.map((col) => {
          const colId = getColumnId(col);

          if (colId === "sno") {
            return { ...col, size: 20 };
          }

          // ★ Calculate dynamic width based on the header text length
          // 8.5px per character + 40px padding for the sort/filter icons
          let dynamicSize = 180; // Default MRT width
          if (col.header) {
            const calculatedWidth = String(col.header).length * 8.5 + 40;
            // Set a minimum width of 120px to prevent overly squished columns
            dynamicSize = Math.max(calculatedWidth, 120);
          }

          // Timeline column specific styling
          if (colId === "timeline") {
            return {
              ...col,
              size: dynamicSize,
              Header: () => (
                <Box sx={{ display: "flex", alignItems: "center", gap: 0.5 }}>
                  <span>{col.header}</span>
                  {json.orderDocumentId && (
                    <Tooltip title="View Official Order PDF">
                      <IconButton
                        size="small"
                        color="primary"
                        onClick={() =>
                          window.open(
                            `/Base/DisplayFile?filename=${json.orderDocumentId}`,
                            "_blank",
                          )
                        }
                      >
                        <PictureAsPdfIcon fontSize="small" />
                      </IconButton>
                    </Tooltip>
                  )}
                </Box>
              ),
              Cell: ({ row }) => (
                <TimelineCell
                  timeline={row.original.timeline}
                  timelineStatus={row.original.timelineStatus}
                  deadlineDate={row.original.deadlineDate}
                />
              ),
            };
          }

          // Apply the dynamic size to all other standard columns
          return { ...col, size: dynamicSize };
        });

        const hasInputColumn = json.data?.some((row) => row.input === true);
        if (hasInputColumn) {
          updatedColumns.push({
            accessorKey: "customInput",
            header: "Aadhaar Number",
            size: 150,
            enableSorting: false,
            enableColumnFilter: false,
            Cell: ({ row }) => (
              <InputCell
                row={row}
                inputValues={inputValuesRef.current}
                setInputValues={setInputValues}
              />
            ),
          });
        }

        if (hasAnyActions) {
          updatedColumns.unshift({
            accessorKey: ACTIONS_KEY,
            header: "Actions",
            size: 200,
            enableSorting: false,
            enableColumnFilter: false,
            Cell: ({ row }) => (
              <ActionsCell
                row={row}
                actionFunctions={actionFunctionsRef.current}
                inputValues={inputValuesRef.current}
              />
            ),
          });
        }

        const total = json.totalRecords ?? json.totalCount ?? 0;
        const poolTotal = json.poolTotalRecords ?? json.poolData?.length ?? 0;

        const serverPageCount = Math.ceil(
          total / paginationRef.current.pageSize,
        );
        const maxPageIndex = Math.max(0, serverPageCount - 1);
        if (paginationRef.current.pageIndex > maxPageIndex) {
          setPagination((prev) => ({ ...prev, pageIndex: maxPageIndex }));
          return;
        }

        setHasActions(hasAnyActions);
        setColumns(updatedColumns);
        setInboxData(json.data || []);
        setPoolData(json.poolData || []);
        setTotalRecords(total);
        setPoolTotalRecords(poolTotal);
        setPageCount(Math.ceil(total / paginationRef.current.pageSize));

        if (globalFilterRef.current && total > 0) {
          toast.info(`Found ${total} matching records`, {
            position: "top-center",
            autoClose: 2000,
          });
        } else if (globalFilterRef.current && total === 0) {
          toast.info("No matching records found", {
            position: "top-center",
            autoClose: 2000,
          });
        }
      } catch {
        toast.error("Failed to load table data. Please try again.", {
          position: "top-center",
        });
      } finally {
        setIsLoading(false);
        setHasLoadedOnce((prev) => true);
      }
    }, []);

    const handleUserTypeChange = useCallback(
      async (username, newType) => {
        const formdata = new FormData();
        formdata.append("username", username);
        formdata.append("userType", newType);
        try {
          const response = await axiosInstance.post(
            "/api/updateusertype",
            formdata,
          );
          if (response.data.status) {
            toast.success(response.data.message, { position: "top-center" });
            fetchData();
          } else {
            toast.error(response.data.message || "Update failed.", {
              position: "top-center",
            });
          }
        } catch {
          toast.error("An error occurred while updating user type.", {
            position: "top-center",
          });
        }
      },
      [fetchData],
    );

    useEffect(() => {
      handleUserTypeChangeRef.current = handleUserTypeChange;
    }, [handleUserTypeChange]);

    useEffect(() => {
      if (!sortReady) return;
      fetchData();
    }, [
      sortReady,
      fetchData,
      pagination.pageIndex,
      pagination.pageSize,
      debouncedGlobalFilter,
      debouncedColumnFilters,
      sorting, // ★ Add sorting dependency
      extraParams,
      url,
      refreshTrigger,
    ]);

    useImperativeHandle(ref, () => ({ refetch: fetchData }), [fetchData]);

    // ---------- Pool sanction limit enforcement ----------
    const isSanctionAction =
      String(selectedAction).toLowerCase() === "sanction";

    const poolSelectedCount = useMemo(
      () => Object.values(poolRowSelection).filter(Boolean).length,
      [poolRowSelection],
    );

    const exceedsLimit =
      isSanctionAction &&
      poolData.length > 0 &&
      poolSelectedCount > poolSanctionBatchLimit;

    const handlePoolRowSelectionChange = useCallback(
      (updater) => {
        const next =
          typeof updater === "function" ? updater(poolRowSelection) : updater;
        const nextCount = Object.values(next).filter(Boolean).length;

        if (isSanctionAction && nextCount > poolSanctionBatchLimit) {
          toast.warn(
            `Maximum Sanction Limit allowed ${poolSanctionBatchLimit} application${
              poolSanctionBatchLimit === 1 ? "" : "s"
            } at a time.`,
            {
              position: "top-center",
              autoClose: 3000,
              theme: "colored",
            },
          );
          return;
        }

        setPoolRowSelection(next);
      },
      [poolRowSelection, isSanctionAction, poolSanctionBatchLimit],
    );

    const handleMainRowSelectionChange = useCallback(
      (updater) => {
        const next =
          typeof updater === "function" ? updater(mainRowSelection) : updater;
        setMainRowSelection(next);
      },
      [mainRowSelection],
    );

    // ---------- Download ----------
    const handleDownload = async (format, scope) => {
      if (!url) {
        toast.error("URL is missing.");
        return;
      }
      setIsLoading(true);
      setAnchorEl(null);
      setDownloadType(null);

      try {
        const formData = new FormData();
        formData.append("columnOrder", JSON.stringify(columnOrder));
        formData.append("columnVisibility", JSON.stringify(columnVisibility));
        formData.append("columnFilters", JSON.stringify(columnFilters));
        formData.append("scope", scope);
        formData.append("format", format);
        formData.append("function", url.split("/").filter(Boolean).pop());

        // ★ Append sorting params
        if (sorting && sorting.length > 0) {
          formData.append("sortBy", sorting[0].id);
          formData.append("sortOrder", sorting[0].desc ? "desc" : "asc");
        }

        if (scope === "InView") {
          formData.append("pageIndex", pagination.pageIndex.toString());
          formData.append("pageSize", pagination.pageSize.toString());
        }

        Object.entries(extraParams).forEach(([key, value]) => {
          formData.append(key, value?.toString() ?? "");
        });

        if (globalFilter) {
          formData.append("searchQuery", globalFilter);
          formData.append("searchFields", JSON.stringify(searchableFields));
        }

        if (Object.keys(inputValues).length > 0) {
          formData.append("inputValues", JSON.stringify(inputValues));
        }

        const response = await axiosInstance.post(
          "/Base/ExportData",
          formData,
          { responseType: "blob" },
        );

        const extension = { Excel: "xlsx", Csv: "csv", Pdf: "pdf" }[format];
        const fileName = `${Title.replace(/\s+/g, "_")}_${scope}_${
          new Date().toISOString().split("T")[0]
        }${globalFilter ? "_search_results" : ""}.${extension}`;

        const blobUrl = window.URL.createObjectURL(new Blob([response.data]));
        const link = document.createElement("a");
        link.href = blobUrl;
        link.setAttribute("download", fileName);
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
        window.URL.revokeObjectURL(blobUrl);

        toast.success(`${format} file downloaded successfully!`, {
          position: "top-center",
        });
      } catch {
        toast.error(`Failed to download ${format} file.`, {
          position: "top-center",
        });
      } finally {
        setIsLoading(false);
      }
    };

    const handleMenuOpen = (event, format) => {
      setAnchorEl(event.currentTarget);
      setDownloadType(format);
    };

    const handleMenuClose = () => {
      setAnchorEl(null);
      setDownloadType(null);
    };

    // ---------- Memoized data / columns ----------
    const memoizedPoolData = useMemo(() => {
      const q = poolSearch.trim().toLowerCase();
      if (!q) return poolData;
      const fields = Array.from(
        new Set([...(searchableFields || []), "mobileNumber"]),
      );
      return poolData.filter((row) =>
        fields.some((f) =>
          String(resolveAccessorKey(row, f) ?? "")
            .toLowerCase()
            .includes(q),
        ),
      );
      // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [poolData, poolSearch]);

    // Drop selections of pool rows hidden by the pool search, so the
    // Execute count / batch limit only ever refer to visible rows.
    useEffect(() => {
      if (!poolSearch.trim()) return;
      const visible = new Set(memoizedPoolData.map((r) => getRowIdOf(r)));
      setPoolRowSelection((prev) => {
        const next = {};
        let changed = false;
        Object.keys(prev).forEach((k) => {
          if (prev[k] && visible.has(k)) next[k] = true;
          else if (prev[k]) changed = true;
        });
        return changed ? next : prev;
      });
    }, [memoizedPoolData, poolSearch]);
    const memoizedInboxData = useMemo(() => inboxData, [inboxData]);
    const memoizedColumns = useMemo(() => columns, [columns]);

    const getRowId = useCallback((row) => getRowIdOf(row), []);

    const showPool = poolData.length > 0;
    const showPushToPoolToolbar =
      canSanction && pendingApplications && inboxData.length > 0;
    const showExecuteToolbar = canHavePool && actionOptions?.length > 0;

    return (
      <TableContainer>
        <TableCard>
          {/* Header */}
          <Box sx={{ mb: 3, borderBottom: "1px solid #f1f5f9", pb: 2 }}>
            <Typography
              variant="h5"
              component="h1"
              sx={{
                fontWeight: 700,
                color: "primary.dark",
                mb: 0.5,
                fontSize: { xs: "1.25rem", sm: "1.5rem" },
              }}
            >
              {Title}
            </Typography>
            <Box
              sx={{
                display: "flex",
                alignItems: "center",
                gap: 1,
                flexWrap: "wrap",
              }}
            >
              <Chip
                label={`${totalRecords} Records`}
                size="small"
                sx={{
                  bgcolor: "#f1f5f9",
                  color: "#475569",
                  fontWeight: 600,
                  fontSize: "0.75rem",
                }}
              />
              {poolTotalRecords > 0 && (
                <Chip
                  label={`Pool: ${poolTotalRecords}`}
                  size="small"
                  sx={{
                    bgcolor: "#fef3c7",
                    color: "#92400e",
                    fontWeight: 600,
                    fontSize: "0.75rem",
                  }}
                />
              )}
              {globalFilter && (
                <Chip
                  label={`Search: "${globalFilter}"`}
                  size="small"
                  color="primary"
                  onDelete={() => setGlobalFilter("")}
                  sx={{ fontSize: "0.75rem" }}
                />
              )}
            </Box>
          </Box>

          {/* Over-limit warning */}
          {exceedsLimit && (
            <Alert severity="warning" sx={{ mb: 2 }}>
              You have selected {poolSelectedCount} applications but the
              sanction batch limit for this service is {poolSanctionBatchLimit}.
              Please reduce your selection to continue.
            </Alert>
          )}

          {/* ── Pinned pool section ─────────────────────────────────────── */}
          {showPool && (
            <PoolSection>
              <PoolHeader>
                <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
                  <Typography
                    sx={{
                      fontWeight: 700,
                      color: "#92400e",
                      fontSize: "0.95rem",
                    }}
                  >
                    Your Pool
                  </Typography>
                  <Chip
                    size="small"
                    label={
                      poolSearch.trim()
                        ? `${memoizedPoolData.length} / ${poolData.length}`
                        : poolData.length
                    }
                    sx={{
                      bgcolor: "#fde68a",
                      color: "#78350f",
                      fontWeight: 700,
                      height: 20,
                    }}
                  />
                </Box>
                <TextField
                  size="small"
                  placeholder="Search pool…"
                  value={poolSearch}
                  onChange={(e) => setPoolSearch(e.target.value)}
                  sx={{
                    minWidth: 220,
                    flex: "0 1 320px",
                    "& .MuiOutlinedInput-root": { background: "#ffffff" },
                  }}
                  inputProps={{ "aria-label": "Search pool" }}
                />
                <Typography
                  variant="caption"
                  sx={{ color: "#92400e", display: { xs: "none", md: "block" } }}
                >
                  Pinned — stays visible across all pages.
                </Typography>
              </PoolHeader>

              <PoolScroll>
                <MaterialReactTable
                  key={`pool-${Title}`}
                  columns={memoizedColumns}
                  data={memoizedPoolData}
                  enableStickyHeader
                  enablePagination={false}
                  enableBottomToolbar={false}
                  enableTopToolbar
                  enableColumnOrdering
                  enableColumnHiding
                  enableRowSelection={canHavePool}
                  enableSelectAll={canHavePool}
                  getRowId={getRowId}
                  manualFiltering // ★
                  manualSorting // ★ Enable manual sorting
                  state={{
                    isLoading,
                    columnOrder,
                    columnVisibility,
                    columnFilters,
                    sorting, // ★ Bind sorting state
                    ...(canHavePool && { rowSelection: poolRowSelection }),
                  }}
                  onRowSelectionChange={
                    canHavePool ? handlePoolRowSelectionChange : undefined
                  }
                  onColumnOrderChange={setColumnOrder}
                  onColumnVisibilityChange={setColumnVisibility}
                  onColumnFiltersChange={setColumnFilters}
                  onSortingChange={setSorting} // ★
                  muiTablePaperProps={{
                    sx: {
                      borderRadius: 0,
                      background: "transparent",
                      border: 0,
                      boxShadow: "none",
                    },
                  }}
                  muiTableContainerProps={{
                    sx: { background: "transparent" },
                  }}
                  muiTableHeadCellProps={{
                    sx: {
                      background: "#fef3c7",
                      color: "#78350f",
                      fontWeight: 600,
                      fontSize: "0.72rem",
                      textTransform: "uppercase",
                      letterSpacing: "0.05em",
                      borderBottom: "1px solid #fde68a",
                      borderRight: "1px solid #fde68a",
                      "&:last-child": { borderRight: "none" },
                      py: 1.1,
                      position: "sticky",
                      top: 0,
                      zIndex: 2,
                      whiteSpace: "normal",
                      wordBreak: "break-word",
                    },
                  }}
                  muiTableBodyRowProps={{
                    sx: {
                      "&:hover": { background: "#fefce8" },
                      "&.Mui-selected": { background: "#fde68a !important" },
                      "&:last-child td": { borderBottom: "none" },
                    },
                  }}
                  muiTableBodyCellProps={{
                    sx: {
                      color: "#1e293b",
                      background: "#fffdf5",
                      fontSize: "0.85rem",
                      borderRight: "1px solid #fef3c7",
                      borderBottom: "1px solid #fef3c7",
                      py: 1,
                      "&:last-child": { borderRight: "none" },
                    },
                  }}
                  renderTopToolbarCustomActions={({ table }) => {
                    if (!showExecuteToolbar) return null;
                    const selectedRows = table.getSelectedRowModel().rows;
                    const overCap =
                      isSanctionAction &&
                      selectedRows.length > poolSanctionBatchLimit;

                    return (
                      <Box
                        sx={{
                          display: "flex",
                          alignItems: "center",
                          gap: 1,
                          px: 1,
                          flexWrap: "wrap",
                        }}
                      >
                        <StyledFormControl size="small">
                          <InputLabel
                            id="bulk-action-label"
                            sx={{ fontSize: "0.875rem" }}
                          >
                            Bulk Action
                          </InputLabel>
                          <Select
                            labelId="bulk-action-label"
                            value={selectedAction}
                            label="Bulk Action"
                            onChange={(e) => setSelectedAction(e.target.value)}
                            size="small"
                            sx={{ fontSize: "0.875rem" }}
                          >
                            {actionOptions.map((option) => (
                              <MenuItem
                                key={option.value}
                                value={option.value}
                                sx={{ fontSize: "0.875rem" }}
                              >
                                {option.label}
                              </MenuItem>
                            ))}
                          </Select>
                        </StyledFormControl>
                        <Tooltip
                          arrow
                          title={
                            overCap
                              ? `You can sanction at most ${poolSanctionBatchLimit} application${
                                  poolSanctionBatchLimit === 1 ? "" : "s"
                                } at a time.`
                              : ""
                          }
                        >
                          <span>
                            <ActionButton
                              size="small"
                              disabled={selectedRows.length === 0 || overCap}
                              onClick={() => {
                                if (overCap) {
                                  toast.error(
                                    `Sanction batch limit exceeded. Maximum ${poolSanctionBatchLimit} application${
                                      poolSanctionBatchLimit === 1 ? "" : "s"
                                    } per batch.`,
                                    {
                                      position: "top-center",
                                      autoClose: 4000,
                                      theme: "colored",
                                    },
                                  );
                                  return;
                                }
                                onExecuteAction(selectedRows, inputValues);
                              }}
                            >
                              Execute ({selectedRows.length})
                              {isSanctionAction
                                ? ` / ${poolSanctionBatchLimit}`
                                : ""}
                            </ActionButton>
                          </span>
                        </Tooltip>
                      </Box>
                    );
                  }}
                />
              </PoolScroll>
            </PoolSection>
          )}

          {/* Global toolbar: search + download + refresh */}
          <Box
            sx={{
              display: "flex",
              flexDirection: { xs: "column", sm: "row" },
              justifyContent: "space-between",
              alignItems: { xs: "flex-start", sm: "center" },
              mb: 2,
              gap: { xs: 2, sm: 1 },
            }}
          >
            <TextField
              size="small"
              placeholder={
                showPool
                  ? "Search pending list (pool has its own search)…"
                  : "Search reference / applicant…"
              }
              value={globalFilter}
              onChange={(e) => setGlobalFilter(e.target.value)}
              sx={{ minWidth: 280, flex: "1 1 320px", maxWidth: 480 }}
            />

            {pendingApplications && (
              <Tooltip
                title={
                  submissionOrder === "newest"
                    ? "Showing latest submitted first. Click to show oldest first."
                    : "Showing oldest submitted first. Click to show latest first."
                }
                arrow
              >
                <Button
                  size="small"
                  variant="outlined"
                  onClick={handleToggleSubmissionOrder}
                  startIcon={
                    submissionOrder === "newest" ? (
                      <ArrowDownwardIcon fontSize="small" />
                    ) : (
                      <ArrowUpwardIcon fontSize="small" />
                    )
                  }
                  sx={{ textTransform: "none", whiteSpace: "nowrap" }}
                >
                  {submissionOrder === "newest"
                    ? "Submitted: Newest first"
                    : "Submitted: Oldest first"}
                </Button>
              </Tooltip>
            )}

            <Box
              sx={{
                display: "flex",
                gap: 1,
                flexWrap: "wrap",
                ml: { sm: "auto" },
              }}
            >
              {showDownloadButtons && (
                <>
                  <Tooltip title="Download Excel" arrow>
                    <StyledIconButton
                      onClick={(e) => handleMenuOpen(e, "Excel")}
                      size="small"
                    >
                      <TableChartIcon fontSize="small" />
                    </StyledIconButton>
                  </Tooltip>
                  <Tooltip title="Download CSV" arrow>
                    <StyledIconButton
                      onClick={(e) => handleMenuOpen(e, "Csv")}
                      size="small"
                    >
                      <DescriptionIcon fontSize="small" />
                    </StyledIconButton>
                  </Tooltip>
                  <Tooltip title="Download PDF" arrow>
                    <StyledIconButton
                      onClick={(e) => handleMenuOpen(e, "Pdf")}
                      size="small"
                    >
                      <PictureAsPdfIcon fontSize="small" />
                    </StyledIconButton>
                  </Tooltip>
                </>
              )}
              <Tooltip title="Refresh Data" arrow>
                <StyledIconButton onClick={fetchData} size="small">
                  <RefreshIcon fontSize="small" />
                </StyledIconButton>
              </Tooltip>
              <Menu
                anchorEl={anchorEl}
                open={Boolean(anchorEl)}
                onClose={handleMenuClose}
                anchorOrigin={{ vertical: "bottom", horizontal: "right" }}
                transformOrigin={{ vertical: "top", horizontal: "right" }}
                PaperProps={{
                  sx: {
                    borderRadius: "8px",
                    boxShadow: "0 4px 12px rgba(0,0,0,0.1)",
                    mt: 1,
                  },
                }}
              >
                <MenuItem onClick={() => handleDownload(downloadType, "All")}>
                  All Data
                </MenuItem>
                <MenuItem
                  onClick={() => handleDownload(downloadType, "InView")}
                >
                  Visible Screen Data
                </MenuItem>
              </Menu>
            </Box>
          </Box>

          {/* ── Main table — server-side paginated ─────────────────────── */}
          {hasLoadedOnce ? (
            <MaterialReactTable
              key={`main-${Title}`}
              columns={memoizedColumns}
              data={memoizedInboxData}
              enableStickyHeader
              autoResetPageIndex={false}
              manualPagination
              manualFiltering // ★
              manualSorting // ★ Enable manual sorting
              state={{
                pagination,
                isLoading,
                columnOrder,
                columnVisibility,
                columnFilters,
                sorting, // ★ Bind sorting state
                ...(canSanction &&
                  pendingApplications && {
                    rowSelection: mainRowSelection,
                  }),
              }}
              onPaginationChange={(updater) => {
                const next =
                  typeof updater === "function" ? updater(pagination) : updater;
                setPagination(next);
              }}
              onRowSelectionChange={
                canSanction && pendingApplications
                  ? handleMainRowSelectionChange
                  : undefined
              }
              onColumnOrderChange={setColumnOrder}
              onColumnVisibilityChange={setColumnVisibility}
              onColumnFiltersChange={setColumnFilters}
              onSortingChange={setSorting} // ★
              enableRowSelection={canSanction && pendingApplications}
              enableColumnOrdering
              enableColumnHiding
              enablePagination
              getRowId={getRowId}
              pageCount={pageCount}
              rowCount={totalRecords}
              muiTablePaperProps={{
                sx: {
                  borderRadius: "8px",
                  background: "#ffffff",
                  border: "1px solid #e2e8f0",
                  boxShadow: "none",
                },
              }}
              muiTableContainerProps={{
                sx: {
                  maxHeight: "65vh",
                  background: "#ffffff",
                  "&::-webkit-scrollbar": { width: "8px", height: "8px" },
                  "&::-webkit-scrollbar-thumb": {
                    background: "#cbd5e1",
                    borderRadius: "4px",
                  },
                  "&::-webkit-scrollbar-track": { background: "#f1f5f9" },
                },
              }}
              muiTableHeadCellProps={{
                sx: {
                  background: "#f8fafc",
                  color: "#475569",
                  fontWeight: 600,
                  fontSize: "0.75rem",
                  textTransform: "uppercase",
                  letterSpacing: "0.05em",
                  borderBottom: "2px solid #e2e8f0",
                  borderRight: "1px solid #e2e8f0",
                  "&:last-child": { borderRight: "none" },
                  py: 1.5,
                  position: "sticky",
                  top: 0,
                  zIndex: 2,
                  // ★ ADDED: Allow header text to wrap so the full text is visible
                  whiteSpace: "normal",
                  wordBreak: "break-word",
                },
              }}
              muiTableBodyRowProps={{
                sx: {
                  "&:hover": {
                    background: "#f8fafc",
                    transition: "background-color 0.2s ease",
                  },
                  "&.Mui-selected": { background: "#eff6ff !important" },
                  "&:last-child td": { borderBottom: "none" },
                },
              }}
              muiTableBodyCellProps={{
                sx: {
                  color: "#1e293b",
                  background: "transparent",
                  fontSize: "0.875rem",
                  borderRight: "1px solid #e2e8f0",
                  borderBottom: "1px solid #e2e8f0",
                  py: 1.5,
                  "&:last-child": { borderRight: "none" },
                },
              }}
              muiTableFooterRowProps={{
                sx: {
                  borderTop: "2px solid #e2e8f0",
                  background: "#f8fafc",
                },
              }}
              muiTablePaginationProps={{
                rowsPerPageOptions: [10, 25, 50, 100],
                showFirstButton: true,
                showLastButton: true,
                sx: {
                  color: "#475569",
                  background: "#ffffff",
                  borderTop: "1px solid #e2e8f0",
                  fontSize: "0.875rem",
                  "& .MuiTablePagination-select": { borderRadius: "4px" },
                },
              }}
              renderEmptyRowsFallback={() => (
                <Box sx={{ textAlign: "center", py: 8, color: "#94a3b8" }}>
                  <SearchOffIcon
                    sx={{ fontSize: 48, mb: 2, color: "#cbd5e1" }}
                  />
                  <Typography
                    variant="h6"
                    sx={{ fontWeight: 500, color: "#64748b", mb: 1 }}
                  >
                    {globalFilter
                      ? `No results found for "${globalFilter}"`
                      : "No records available"}
                  </Typography>
                  <Typography variant="body2">
                    {globalFilter
                      ? "Try adjusting your search terms."
                      : "No applications found."}
                  </Typography>
                </Box>
              )}
              renderBottomToolbarCustomActions={() =>
                isLoading && (
                  <Box sx={{ display: "flex", alignItems: "center", gap: 1 }}>
                    <CircularProgress size={16} sx={{ color: "#2562e9" }} />
                    <Typography variant="body2" sx={{ color: "#64748b" }}>
                      Loading data...
                    </Typography>
                  </Box>
                )
              }
              renderTopToolbarCustomActions={({ table }) => {
                const selectedRows = table.getSelectedRowModel().rows;
                if (!showPushToPoolToolbar) return null;
                return (
                  <Box
                    sx={{
                      display: "flex",
                      alignItems: "center",
                      gap: 1,
                      px: 1,
                    }}
                  >
                    <ActionButton
                      size="small"
                      disabled={selectedRows.length === 0}
                      onClick={() => onPushToPool(selectedRows, inputValues)}
                    >
                      Push to Pool ({selectedRows.length})
                    </ActionButton>
                  </Box>
                );
              }}
            />
          ) : (
            <Box
              sx={{
                display: "flex",
                flexDirection: "column",
                alignItems: "center",
                justifyContent: "center",
                py: 10,
                gap: 2,
                border: "1px solid #e2e8f0",
                borderRadius: "8px",
                background: "#ffffff",
              }}
            >
              <CircularProgress size={32} sx={{ color: "#2562e9" }} />
              <Typography variant="body2" sx={{ color: "#64748b" }}>
                Loading data…
              </Typography>
            </Box>
          )}
        </TableCard>
      </TableContainer>
    );
  },
);

export default ServerSideTable;
