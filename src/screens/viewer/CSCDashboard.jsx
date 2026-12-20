import React, { useState, useEffect, useMemo } from "react";
import {
  Box,
  Paper,
  Typography,
  TextField,
  Button,
  Grid,
  MenuItem,
  CircularProgress,
  Tooltip,
  IconButton,
  Menu,
  Card,
} from "@mui/material";
import { MaterialReactTable } from "material-react-table";
import { LocalizationProvider, DatePicker } from "@mui/x-date-pickers";
import { AdapterDateFns } from "@mui/x-date-pickers/AdapterDateFns";
import TableChartIcon from "@mui/icons-material/TableChart";
import DescriptionIcon from "@mui/icons-material/Description";
import SyncIcon from "@mui/icons-material/Sync";
import AccountBalanceWalletIcon from "@mui/icons-material/AccountBalanceWallet";
import CheckCircleIcon from "@mui/icons-material/CheckCircle";
import PendingIcon from "@mui/icons-material/Pending";
import ErrorIcon from "@mui/icons-material/Error";
import axiosInstance from "../../axiosConfig";
import { toast } from "react-toastify";
import { format } from "date-fns";

// 🌟 MODERN COLORFUL STAT CARD COMPONENT
const StatCard = ({ title, value, icon: Icon, colorTheme, loading }) => {
  const themes = {
    blue: {
      bg: "linear-gradient(135deg, #3b82f6 0%, #1d4ed8 100%)",
      text: "#ffffff",
      iconBg: "rgba(255, 255, 255, 0.25)",
    },
    green: {
      bg: "linear-gradient(135deg, #10b981 0%, #047857 100%)",
      text: "#ffffff",
      iconBg: "rgba(255, 255, 255, 0.25)",
    },
    amber: {
      bg: "linear-gradient(135deg, #f59e0b 0%, #b45309 100%)",
      text: "#ffffff",
      iconBg: "rgba(255, 255, 255, 0.25)",
    },
    red: {
      bg: "linear-gradient(135deg, #ef4444 0%, #b91c1c 100%)",
      text: "#ffffff",
      iconBg: "rgba(255, 255, 255, 0.25)",
    },
  };
  const theme = themes[colorTheme] || themes.blue;

  return (
    <Card
      sx={{
        borderRadius: 4,
        background: theme.bg,
        color: theme.text,
        p: 3,
        height: "100%",
        boxShadow: "0 10px 15px -3px rgba(0,0,0,0.1)",
        transition: "all 0.3s cubic-bezier(0.4, 0, 0.2, 1)",
        position: "relative",
        overflow: "hidden",
        "&:hover": {
          transform: "translateY(-6px)",
          boxShadow: "0 20px 25px -5px rgba(0,0,0,0.2)",
        },
        "&::after": {
          content: '""',
          position: "absolute",
          top: "-20%",
          right: "-10%",
          width: "150px",
          height: "150px",
          borderRadius: "50%",
          background: "rgba(255,255,255,0.05)",
          pointerEvents: "none",
        },
      }}
    >
      <Box
        display="flex"
        justifyContent="space-between"
        alignItems="flex-start"
        sx={{ position: "relative", zIndex: 1 }}
      >
        <Box>
          <Typography
            variant="subtitle2"
            sx={{
              color: "rgba(255,255,255,0.9)",
              fontWeight: 600,
              textTransform: "uppercase",
              letterSpacing: 1.2,
              fontSize: "0.75rem",
              mb: 1,
            }}
          >
            {title}
          </Typography>
          <Typography
            variant="h3"
            sx={{
              fontWeight: 800,
              color: theme.text,
              lineHeight: 1.1,
              letterSpacing: "-0.02em",
              textShadow: "0 2px 4px rgba(0,0,0,0.1)",
            }}
          >
            {loading ? (
              <CircularProgress
                size={32}
                thickness={5}
                sx={{ color: theme.text }}
              />
            ) : (
              value
            )}
          </Typography>
        </Box>
        <Box
          sx={{
            p: 1.5,
            borderRadius: 3,
            bgcolor: theme.iconBg,
            color: theme.text,
            display: "flex",
            alignItems: "center",
            justifyContent: "center",
            backdropFilter: "blur(4px)",
            border: "1px solid rgba(255,255,255,0.1)",
            transition: "transform 0.3s ease",
            "&:hover": { transform: "scale(1.1) rotate(5deg)" },
          }}
        >
          <Icon sx={{ fontSize: 28 }} />
        </Box>
      </Box>
    </Card>
  );
};

export default function CscDashboard() {
  const [data, setData] = useState([]);
  const [loading, setLoading] = useState(false);
  const [reconcilingId, setReconcilingId] = useState(null);
  const [anchorEl, setAnchorEl] = useState(null);
  const [downloadType, setDownloadType] = useState(null);
  const [stats, setStats] = useState({
    total: 0,
    success: 0,
    pending: 0,
    failed: 0,
  });
  const [statsLoading, setStatsLoading] = useState(false);

  const [filters, setFilters] = useState(() => {
    const today = new Date();
    return {
      serviceId: "",
      districtId: "",
      cscId: "",
      status: "",
      fromDate: today,
      toDate: today,
    };
  });

  const [services, setServices] = useState([]);
  const [districts, setDistricts] = useState([]);

  useEffect(() => {
    const fetchDropdowns = async () => {
      try {
        const [resServices, resDistricts] = await Promise.all([
          axiosInstance.get("/Viewer/GetServices"),
          axiosInstance.get("/Base/GetDistricts"),
        ]);
        if (resServices.data.status)
          setServices(resServices.data.services || []);
        if (resDistricts.data.status)
          setDistricts(resDistricts.data.districts || []);
      } catch (error) {
        console.error("Failed to load dropdowns", error);
      }
    };
    fetchDropdowns();
    fetchData();
    fetchStats();
  }, []);

  // 🌟 FIX: Accept overrideFilters to avoid React stale closure issues
  const fetchData = async (overrideFilters = null) => {
    const currentFilters = overrideFilters || filters;
    setLoading(true);
    try {
      const params = new URLSearchParams();
      if (currentFilters.serviceId)
        params.append("serviceId", currentFilters.serviceId);
      if (currentFilters.districtId)
        params.append("districtId", currentFilters.districtId);
      if (currentFilters.cscId) params.append("cscId", currentFilters.cscId);
      if (currentFilters.status) params.append("status", currentFilters.status);
      if (currentFilters.fromDate)
        params.append(
          "fromDate",
          format(currentFilters.fromDate, "yyyy-MM-dd"),
        );
      if (currentFilters.toDate)
        params.append("toDate", format(currentFilters.toDate, "yyyy-MM-dd"));

      const res = await axiosInstance.get(
        `/Viewer/GetCscDashboard?${params.toString()}`,
      );
      if (res.data.status) setData(res.data.data);
      else toast.error(res.data.message || "Failed to fetch data");
    } catch (error) {
      console.error("Dashboard fetch error:", error);
      toast.error("An error occurred while fetching dashboard data.");
    } finally {
      setLoading(false);
    }
  };

  const fetchStats = async () => {
    setStatsLoading(true);
    try {
      const res = await axiosInstance.get(`/Viewer/GetCscDashboardCounts`);
      if (res.data.status) setStats(res.data.data);
    } catch (error) {
      console.error("Failed to fetch stats", error);
    } finally {
      setStatsLoading(false);
    }
  };

  // 🌟 FIX: Pass new filters directly to fetchData
  const handleFilterChange = (e) => {
    const newFilters = { ...filters, [e.target.name]: e.target.value };
    setFilters(newFilters);
    fetchData(newFilters);
  };

  const handleDateChange = (name, date) => {
    const newFilters = { ...filters, [name]: date };
    setFilters(newFilters);
    fetchData(newFilters);
  };

  const handleReset = () => {
    const today = new Date();
    const newFilters = {
      serviceId: "",
      districtId: "",
      cscId: "",
      status: "",
      fromDate: today,
      toDate: today,
    };
    setFilters(newFilters);
    fetchData(newFilters);
    fetchStats();
  };

  const handleReconcile = async (referenceNumber) => {
    setReconcilingId(referenceNumber);
    try {
      const res = await axiosInstance.post("/api/payment/reconcile", {
        referenceNumber,
      });
      if (res.data.status) {
        if (res.data.reconciled && res.data.paymentStatus === "SUCCESS")
          toast.success("Payment confirmed successful!");
        else if (res.data.reconciled && res.data.paymentStatus === "FAILED")
          toast.error(
            "Payment confirmed failed. Kiosk Operator can now retry.",
          );
        else if (res.data.alreadyFinal)
          toast.info(`Transaction is already ${res.data.txnStatus}.`);
        else
          toast.warning(
            res.data.message || "Payment status is still pending with CSC.",
            { autoClose: 6000 },
          );

        // 🌟 FIX: Explicitly pass current filters to prevent fetching all data
        fetchData(filters);
        fetchStats();
      } else {
        toast.error(res.data.message || "Reconciliation failed.");
      }
    } catch (error) {
      console.error("Reconciliation error:", error);
      const msg =
        error?.response?.status === 503
          ? "CSC is currently not responding."
          : error?.response?.data?.message || "An error occurred.";
      toast.error(msg);
    } finally {
      setReconcilingId(null);
    }
  };

  const handleMenuOpen = (event, formatType) => {
    setAnchorEl(event.currentTarget);
    setDownloadType(formatType);
  };
  const handleMenuClose = () => {
    setAnchorEl(null);
    setDownloadType(null);
  };

  const handleDownload = async (formatType, scope) => {
    setAnchorEl(null);
    setDownloadType(null);
    setLoading(true);
    try {
      const formData = new FormData();
      formData.append("function", "GetCscDashboard");
      formData.append("format", formatType);
      formData.append("scope", scope);
      if (scope === "InView") {
        formData.append("pageIndex", "0");
        formData.append("pageSize", "15");
      }

      if (filters.serviceId) formData.append("serviceId", filters.serviceId);
      if (filters.districtId) formData.append("districtId", filters.districtId);
      if (filters.cscId) formData.append("cscId", filters.cscId);
      if (filters.status) formData.append("status", filters.status);
      if (filters.fromDate)
        formData.append("fromDate", format(filters.fromDate, "yyyy-MM-dd"));
      if (filters.toDate)
        formData.append("toDate", format(filters.toDate, "yyyy-MM-dd"));

      const response = await axiosInstance.post("/Base/ExportData", formData, {
        responseType: "blob",
      });
      if (response.headers["content-type"]?.includes("application/json")) {
        const text = await response.data.text();
        const err = JSON.parse(text);
        toast.error(err.error || "Export failed.");
        return;
      }
      const extension = formatType === "Excel" ? "xlsx" : "csv";
      const fileName = `CSC_Dashboard_${scope}_${format(new Date(), "yyyy-MM-dd")}.${extension}`;
      const blobUrl = window.URL.createObjectURL(new Blob([response.data]));
      const link = document.createElement("a");
      link.href = blobUrl;
      link.setAttribute("download", fileName);
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);
      window.URL.revokeObjectURL(blobUrl);
      toast.success(`${formatType} file downloaded successfully!`);
    } catch (error) {
      console.error("Download error:", error);
      toast.error(`Failed to download ${formatType} file.`);
    } finally {
      setLoading(false);
    }
  };

  // 🌟 THE ACTUAL FIX: Added 'filters' to the dependency array below
  const columns = useMemo(
    () => [
      {
        header: "S.No",
        accessorKey: "sno",
        enableSorting: false,
        Cell: ({ row, table }) => {
          const pageIndex = table.getState().pagination.pageIndex;
          const pageSize = table.getState().pagination.pageSize;
          return pageIndex * pageSize + row.index + 1;
        },
      },
      { accessorKey: "district", header: "District" },
      { accessorKey: "referenceId", header: "Reference ID" },
      { accessorKey: "serviceName", header: "Service Name" },
      {
        accessorKey: "txnDate",
        header: "Date & Time", // 🌟 UPDATED: Changed header to reflect time inclusion
        Cell: ({ cell }) =>
          cell.getValue()
            ? format(new Date(cell.getValue()), "dd/MM/yyyy hh:mm:ss") // 🌟 UPDATED: Added HH:mm:ss for 24-hour time (or use "hh:mm:ss a" for 12-hour AM/PM)
            : "N/A",
      },
      { accessorKey: "cscId", header: "CSC ID" },
      { accessorKey: "cscTxn", header: "CSC Txn" },
      {
        accessorKey: "status",
        header: "Status",
        Cell: ({ cell }) => {
          const status = cell.getValue() || "PENDING";
          let color = "#d97706";
          let bgColor = "#fffbeb";
          if (status === "SUCCESS") {
            color = "#059669";
            bgColor = "#ecfdf5";
          } else if (status === "FAILED") {
            color = "#dc2626";
            bgColor = "#fef2f2";
          }
          return (
            <span
              style={{
                color,
                backgroundColor: bgColor,
                fontWeight: 700,
                padding: "4px 12px",
                borderRadius: "9999px",
                fontSize: "0.75rem",
                textTransform: "uppercase",
              }}
            >
              {status}
            </span>
          );
        },
      },
      {
        id: "actions",
        header: "Actions",
        enableSorting: false,
        Cell: ({ row }) => {
          const status = row.original.status;
          const refId = row.original.referenceId;
          if (status === "PENDING") {
            return (
              <Button
                variant="outlined"
                size="small"
                color="warning"
                startIcon={
                  reconcilingId === refId ? (
                    <CircularProgress size={16} />
                  ) : (
                    <SyncIcon />
                  )
                }
                disabled={reconcilingId === refId}
                onClick={() => handleReconcile(refId)}
                sx={{ textTransform: "none", borderRadius: 2 }}
              >
                Reconcile
              </Button>
            );
          }
          return null;
        },
      },
      { accessorKey: "amount", header: "Amount (₹)" },
      { accessorKey: "remarks", header: "Remarks" },
      { accessorKey: "merchantTxn", header: "Merchant Txn" },
    ],
    [reconcilingId, filters],
  );

  const iconBtnSx = {
    border: "1px solid #e2e8f0",
    bgcolor: "#fff",
    color: "#64748b",
    "&:hover": { bgcolor: "#f8fafc", color: "#2563eb", borderColor: "#2563eb" },
  };

  return (
    <Box sx={{ p: 3, bgcolor: "#f8fafc", minHeight: "100vh" }}>
      <Typography
        variant="h5"
        fontWeight={700}
        gutterBottom
        sx={{ mb: 3, color: "#0f172a", letterSpacing: "-0.02em" }}
      >
        CSC Payment Dashboard
      </Typography>

      <Paper
        sx={{
          p: 3,
          mb: 3,
          borderRadius: 3,
          boxShadow: "0 1px 3px rgba(0,0,0,0.05)",
          border: "1px solid",
          borderColor: "grey.100",
        }}
      >
        <Grid container spacing={2} alignItems="center">
          <Grid item xs={12} sm={6} md={2}>
            <TextField
              select
              fullWidth
              size="small"
              label="Service"
              name="serviceId"
              value={filters.serviceId}
              onChange={handleFilterChange}
            >
              <MenuItem value="">All Services</MenuItem>
              {services.map((s) => (
                <MenuItem key={s.serviceid} value={s.serviceid}>
                  {s.servicename}
                </MenuItem>
              ))}
            </TextField>
          </Grid>
          <Grid item xs={12} sm={6} md={2}>
            <TextField
              select
              fullWidth
              size="small"
              label="District"
              name="districtId"
              value={filters.districtId}
              onChange={handleFilterChange}
            >
              <MenuItem value="">All Districts</MenuItem>
              {districts.map((d) => (
                <MenuItem key={d.districtid} value={d.districtid}>
                  {d.districtname}
                </MenuItem>
              ))}
            </TextField>
          </Grid>
          <Grid item xs={12} sm={6} md={2}>
            <TextField
              fullWidth
              size="small"
              label="CSC ID"
              name="cscId"
              value={filters.cscId}
              onChange={handleFilterChange}
            />
          </Grid>
          <Grid item xs={12} sm={6} md={2}>
            <TextField
              select
              fullWidth
              size="small"
              label="Status"
              name="status"
              value={filters.status}
              onChange={handleFilterChange}
            >
              <MenuItem value="">All Statuses</MenuItem>
              <MenuItem value="PENDING">PENDING</MenuItem>
              <MenuItem value="SUCCESS">SUCCESS</MenuItem>
              <MenuItem value="FAILED">FAILED</MenuItem>
            </TextField>
          </Grid>
          <Grid item xs={12} sm={6} md={2}>
            <LocalizationProvider dateAdapter={AdapterDateFns}>
              <DatePicker
                label="From Date"
                value={filters.fromDate}
                format="dd/MM/yyyy"
                onChange={(d) => handleDateChange("fromDate", d)}
                slotProps={{ textField: { size: "small", fullWidth: true } }}
              />
            </LocalizationProvider>
          </Grid>
          <Grid item xs={12} sm={6} md={2}>
            <LocalizationProvider dateAdapter={AdapterDateFns}>
              <DatePicker
                label="To Date"
                value={filters.toDate}
                format="dd/MM/yyyy"
                onChange={(d) => handleDateChange("toDate", d)}
                slotProps={{ textField: { size: "small", fullWidth: true } }}
              />
            </LocalizationProvider>
          </Grid>
          <Grid
            item
            xs={12}
            sx={{
              display: "flex",
              gap: 2,
              justifyContent: "flex-end",
              mt: 1,
              alignItems: "center",
            }}
          >
            <Tooltip title="Download Excel" arrow>
              <IconButton
                size="small"
                sx={iconBtnSx}
                onClick={(e) => handleMenuOpen(e, "Excel")}
              >
                <TableChartIcon fontSize="small" />
              </IconButton>
            </Tooltip>
            <Tooltip title="Download CSV" arrow>
              <IconButton
                size="small"
                sx={iconBtnSx}
                onClick={(e) => handleMenuOpen(e, "Csv")}
              >
                <DescriptionIcon fontSize="small" />
              </IconButton>
            </Tooltip>
            <Button
              variant="outlined"
              onClick={handleReset}
              sx={{ borderRadius: 2, textTransform: "none" }}
            >
              Reset Filters
            </Button>
            {/* 🌟 FIX: Apply Filters updates both table and stats with explicit filters */}
            <Button
              variant="contained"
              onClick={() => {
                fetchData(filters);
                fetchStats();
              }}
              disabled={loading}
              sx={{
                borderRadius: 2,
                px: 3,
                textTransform: "none",
                boxShadow: "none",
              }}
            >
              {loading ? (
                <CircularProgress size={24} color="inherit" />
              ) : (
                "Apply Filters"
              )}
            </Button>
          </Grid>
        </Grid>
      </Paper>

      <Grid container spacing={3} sx={{ mb: 4 }}>
        <Grid item xs={12} sm={6} md={3}>
          <StatCard
            title="Total Transactions"
            value={stats.total}
            icon={AccountBalanceWalletIcon}
            colorTheme="blue"
            loading={statsLoading}
          />
        </Grid>
        <Grid item xs={12} sm={6} md={3}>
          <StatCard
            title="Successful"
            value={stats.success}
            icon={CheckCircleIcon}
            colorTheme="green"
            loading={statsLoading}
          />
        </Grid>
        <Grid item xs={12} sm={6} md={3}>
          <StatCard
            title="Pending"
            value={stats.pending}
            icon={PendingIcon}
            colorTheme="amber"
            loading={statsLoading}
          />
        </Grid>
        <Grid item xs={12} sm={6} md={3}>
          <StatCard
            title="Failed"
            value={stats.failed}
            icon={ErrorIcon}
            colorTheme="red"
            loading={statsLoading}
          />
        </Grid>
      </Grid>

      <Menu
        anchorEl={anchorEl}
        open={Boolean(anchorEl)}
        onClose={handleMenuClose}
        anchorOrigin={{ vertical: "bottom", horizontal: "right" }}
        transformOrigin={{ vertical: "top", horizontal: "right" }}
        PaperProps={{
          sx: {
            borderRadius: 2,
            boxShadow: "0 4px 12px rgba(0,0,0,0.1)",
            mt: 1,
          },
        }}
      >
        <MenuItem onClick={() => handleDownload(downloadType, "All")}>
          All Data
        </MenuItem>
        <MenuItem onClick={() => handleDownload(downloadType, "InView")}>
          Visible Screen Data
        </MenuItem>
      </Menu>

      <Paper
        sx={{
          width: "100%",
          borderRadius: 3,
          overflow: "hidden",
          border: "1px solid",
          borderColor: "grey.100",
        }}
      >
        <MaterialReactTable
          columns={columns}
          data={data}
          state={{ isLoading: loading }}
          enablePagination
          initialState={{ pagination: { pageIndex: 0, pageSize: 15 } }}
          muiTableHeadRowProps={{ sx: { backgroundColor: "#f8fafc" } }}
          muiTableHeadCellProps={{
            sx: {
              backgroundColor: "#f8fafc !important",
              color: "#64748b !important",
              fontWeight: 600,
              fontSize: "0.75rem",
              textTransform: "uppercase",
              letterSpacing: "0.05em",
              borderBottom: "1px solid #e2e8f0",
            },
          }}
          muiTableBodyCellProps={{
            sx: {
              borderBottom: "1px solid #f1f5f9",
              fontSize: "0.875rem",
              color: "#334155",
              py: 1.5,
            },
          }}
        />
      </Paper>
    </Box>
  );
}
