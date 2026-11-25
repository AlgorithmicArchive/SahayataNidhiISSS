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
  Menu, // 🌟 ADDED
} from "@mui/material";
import { MaterialReactTable } from "material-react-table";
import { LocalizationProvider, DatePicker } from "@mui/x-date-pickers";
import { AdapterDateFns } from "@mui/x-date-pickers/AdapterDateFns";
import TableChartIcon from "@mui/icons-material/TableChart"; // 🌟 ADDED
import DescriptionIcon from "@mui/icons-material/Description"; // 🌟 ADDED
import axiosInstance from "../../axiosConfig";
import { toast } from "react-toastify";

export default function CscDashboard() {
  const [data, setData] = useState([]);
  const [loading, setLoading] = useState(false);

  // 🌟 ADDED: Download menu state
  const [anchorEl, setAnchorEl] = useState(null);
  const [downloadType, setDownloadType] = useState(null);

  const [filters, setFilters] = useState({
    serviceId: "",
    districtId: "",
    cscId: "",
    fromDate: null,
    toDate: null,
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
        setServices([{ serviceid: 1, servicename: "Revenue Plus Fard" }]);
        setDistricts([{ districtid: 5, districtname: "Srinagar" }]);
      }
    };
    fetchDropdowns();
    fetchData();
  }, []);

  const fetchData = async () => {
    setLoading(true);
    try {
      const params = new URLSearchParams();
      if (filters.serviceId) params.append("serviceId", filters.serviceId);
      if (filters.districtId) params.append("districtId", filters.districtId);
      if (filters.cscId) params.append("cscId", filters.cscId);
      if (filters.fromDate)
        params.append("fromDate", filters.fromDate.toISOString().split("T")[0]);
      if (filters.toDate)
        params.append("toDate", filters.toDate.toISOString().split("T")[0]);

      const res = await axiosInstance.get(
        `/Viewer/GetCscDashboard?${params.toString()}`,
      );
      if (res.data.status) {
        setData(res.data.data);
      } else {
        toast.error(res.data.message || "Failed to fetch data");
      }
    } catch (error) {
      console.error("Dashboard fetch error:", error);
      toast.error("An error occurred while fetching dashboard data.");
    } finally {
      setLoading(false);
    }
  };

  const handleFilterChange = (e) => {
    setFilters({ ...filters, [e.target.name]: e.target.value });
  };

  const handleDateChange = (name, date) => {
    setFilters({ ...filters, [name]: date });
  };

  const handleReset = () => {
    setFilters({
      serviceId: "",
      districtId: "",
      cscId: "",
      fromDate: null,
      toDate: null,
    });
    setTimeout(fetchData, 100);
  };

  // 🌟 ADDED: Download handlers
  const handleMenuOpen = (event, format) => {
    setAnchorEl(event.currentTarget);
    setDownloadType(format);
  };

  const handleMenuClose = () => {
    setAnchorEl(null);
    setDownloadType(null);
  };

  const handleDownload = async (format, scope) => {
    setAnchorEl(null);
    setDownloadType(null);
    setLoading(true);
    try {
      const formData = new FormData();
      formData.append("function", "GetCscDashboard");
      formData.append("format", format);
      formData.append("scope", scope);

      if (scope === "InView") {
        formData.append("pageIndex", "0"); // MaterialReactTable default page
        formData.append("pageSize", "15"); // MaterialReactTable default size
      }

      if (filters.serviceId) formData.append("serviceId", filters.serviceId);
      if (filters.districtId) formData.append("districtId", filters.districtId);
      if (filters.cscId) formData.append("cscId", filters.cscId);
      if (filters.fromDate)
        formData.append(
          "fromDate",
          filters.fromDate.toISOString().split("T")[0],
        );
      if (filters.toDate)
        formData.append("toDate", filters.toDate.toISOString().split("T")[0]);

      const response = await axiosInstance.post("/Base/ExportData", formData, {
        responseType: "blob",
      });

      const extension = format === "Excel" ? "xlsx" : "csv";
      const fileName = `CSC_Dashboard_${scope}_${new Date().toISOString().split("T")[0]}.${extension}`;

      const blobUrl = window.URL.createObjectURL(new Blob([response.data]));
      const link = document.createElement("a");
      link.href = blobUrl;
      link.setAttribute("download", fileName);
      document.body.appendChild(link);
      link.click();
      document.body.removeChild(link);
      window.URL.revokeObjectURL(blobUrl);

      toast.success(`${format} file downloaded successfully!`);
    } catch (error) {
      console.error("Download error:", error);
      toast.error(`Failed to download ${format} file.`);
    } finally {
      setLoading(false);
    }
  };

  const columns = useMemo(
    () => [
      { accessorKey: "district", header: "District" },
      { accessorKey: "referenceId", header: "Reference ID" },
      { accessorKey: "serviceName", header: "Service Name" },
      {
        accessorKey: "txnDate",
        header: "Date",
        Cell: ({ cell }) =>
          cell.getValue()
            ? new Date(cell.getValue()).toLocaleDateString()
            : "N/A",
      },
      { accessorKey: "cscId", header: "CSC ID" },
      { accessorKey: "productId", header: "Product ID" },
      { accessorKey: "merchantTxn", header: "Merchant Txn" },
      {
        accessorKey: "merchantTxnDateTime",
        header: "Merchant Txn Date",
        Cell: ({ cell }) =>
          cell.getValue() ? new Date(cell.getValue()).toLocaleString() : "N/A",
      },
      { accessorKey: "cscTxn", header: "CSC Txn" },
      {
        accessorKey: "cscTxnDateTime",
        header: "CSC Txn Date",
        Cell: ({ cell }) =>
          cell.getValue() ? new Date(cell.getValue()).toLocaleString() : "N/A",
      },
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
                letterSpacing: "0.05em",
                display: "inline-block",
              }}
            >
              {status}
            </span>
          );
        },
      },
      { accessorKey: "amount", header: "Total Amount (₹)" },
      { accessorKey: "applicationFee", header: "App Fee (₹)" },
      { accessorKey: "cscCharges", header: "CSC Charges (₹)" },
      { accessorKey: "remarks", header: "Remarks" },
    ],
    [],
  );

  return (
    <Box sx={{ p: 3, bgcolor: "#f8fafc", minHeight: "100vh" }}>
      <Typography
        variant="h5"
        fontWeight="bold"
        gutterBottom
        sx={{ mb: 3, color: "#0f172a" }}
      >
        CSC Payment Dashboard
      </Typography>

      <Paper
        sx={{
          p: 3,
          mb: 3,
          borderRadius: 3,
          boxShadow: "0 1px 3px rgba(0,0,0,0.1)",
        }}
      >
        <Grid container spacing={2} alignItems="center">
          <Grid item xs={12} sm={6} md={2.4}>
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

          <Grid item xs={12} sm={6} md={2.4}>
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

          <Grid item xs={12} sm={6} md={2.4}>
            <TextField
              fullWidth
              size="small"
              label="CSC ID"
              name="cscId"
              value={filters.cscId}
              onChange={handleFilterChange}
              placeholder="e.g., 500100100014"
            />
          </Grid>

          <Grid item xs={12} sm={6} md={2.4}>
            <LocalizationProvider dateAdapter={AdapterDateFns}>
              <DatePicker
                label="From Date"
                value={filters.fromDate}
                onChange={(date) => handleDateChange("fromDate", date)}
                slotProps={{ textField: { size: "small", fullWidth: true } }}
              />
            </LocalizationProvider>
          </Grid>

          <Grid item xs={12} sm={6} md={2.4}>
            <LocalizationProvider dateAdapter={AdapterDateFns}>
              <DatePicker
                label="To Date"
                value={filters.toDate}
                onChange={(date) => handleDateChange("toDate", date)}
                slotProps={{ textField: { size: "small", fullWidth: true } }}
              />
            </LocalizationProvider>
          </Grid>

          <Grid
            item
            xs={12}
            sm={12}
            md={12}
            sx={{ display: "flex", gap: 2, justifyContent: "flex-end", mt: 1 }}
          >
            <Button
              variant="outlined"
              onClick={handleReset}
              sx={{ borderRadius: 2 }}
            >
              Reset Filters
            </Button>

            {/* 🌟 ADDED: Download Buttons */}
            <Tooltip title="Download Excel" arrow>
              <IconButton
                onClick={(e) => handleMenuOpen(e, "Excel")}
                size="small"
                sx={{
                  border: "1px solid #cbd5e1",
                  bgcolor: "#fff",
                  "&:hover": {
                    bgcolor: "#f1f5f9",
                    borderColor: "#2562e9",
                    color: "#2562e9",
                  },
                }}
              >
                <TableChartIcon fontSize="small" />
              </IconButton>
            </Tooltip>
            <Tooltip title="Download CSV" arrow>
              <IconButton
                onClick={(e) => handleMenuOpen(e, "Csv")}
                size="small"
                sx={{
                  border: "1px solid #cbd5e1",
                  bgcolor: "#fff",
                  "&:hover": {
                    bgcolor: "#f1f5f9",
                    borderColor: "#2562e9",
                    color: "#2562e9",
                  },
                }}
              >
                <DescriptionIcon fontSize="small" />
              </IconButton>
            </Tooltip>

            <Button
              variant="contained"
              onClick={fetchData}
              disabled={loading}
              sx={{ borderRadius: 2, px: 3 }}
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

      {/* 🌟 ADDED: Download Menu */}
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
        <MenuItem onClick={() => handleDownload(downloadType, "InView")}>
          Visible Screen Data
        </MenuItem>
      </Menu>

      <Paper
        sx={{
          width: "100%",
          borderRadius: 3,
          overflow: "hidden",
          boxShadow: "0 4px 6px -1px rgba(0, 0, 0, 0.1)",
        }}
      >
        <MaterialReactTable
          columns={columns}
          data={data}
          state={{ isLoading: loading }}
          enablePagination
          initialState={{ pagination: { pageIndex: 0, pageSize: 15 } }}
          enableColumnFilters={false}
          enableSorting
          muiTableHeadCellProps={{
            sx: {
              backgroundColor: "#f1f5f9",
              color: "#0f172a",
              fontWeight: 700,
              fontSize: "0.8rem",
              textTransform: "uppercase",
              letterSpacing: "0.05em",
              borderBottom: "2px solid #cbd5e1",
            },
          }}
          muiTableBodyCellProps={{
            sx: {
              borderBottom: "1px solid #f1f5f9",
              fontSize: "0.9rem",
              color: "#334155",
              py: 1.5,
            },
          }}
          muiTableBodyRowProps={{
            sx: {
              "&:hover": {
                backgroundColor: "#f8fafc",
                transition: "background-color 0.2s ease",
              },
            },
          }}
          muiTablePaperProps={{ sx: { borderRadius: 3, boxShadow: "none" } }}
          muiTableContainerProps={{
            sx: { maxHeight: "600px", borderRadius: 3 },
          }}
        />
      </Paper>
    </Box>
  );
}
