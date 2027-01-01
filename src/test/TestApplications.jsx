import React, { useCallback, useEffect, useState } from "react";
import {
  Alert,
  Box,
  Button,
  Chip,
  MenuItem,
  Paper,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TablePagination,
  TextField,
  Typography,
} from "@mui/material";
import { useNavigate } from "react-router-dom";
import { toast } from "react-toastify";
import axiosInstance from "../axiosConfig";

const TABS = [
  ["total", "Total", "totalApplications"],
  ["pending", "Pending", "pendingCount"],
  ["forwarded", "Forwarded", "forwardedCount"],
  ["returned", "Returned", "returnedCount"],
  ["returntoedit", "Returned to citizen", "returnToEditCount"],
  ["sanctioned", "Sanctioned", "sanctionedCount"],
  ["rejected", "Rejected", "rejectCount"],
];

/**
 * Test sandbox – officer side. Lists come from get_applications_for_officer_test,
 * counts from get_dashboard_counts_test; actions update citizen_applications_test only.
 */
export default function TestApplications() {
  const navigate = useNavigate();
  const [ctx, setCtx] = useState(null);
  const [serviceId, setServiceId] = useState("");
  const [counts, setCounts] = useState({});
  const [type, setType] = useState("pending");
  const [page, setPage] = useState(0);
  const [pageSize, setPageSize] = useState(10);
  const [rows, setRows] = useState([]);
  const [total, setTotal] = useState(0);

  useEffect(() => {
    axiosInstance
      .get("/Sandbox/GetContext")
      .then(({ data }) => {
        setCtx(data);
        if (data.services?.length) setServiceId(data.services[0].serviceId);
      })
      .catch(() => toast.error("Could not load officer context"));
  }, []);

  const refresh = useCallback(async () => {
    if (!serviceId) return;
    const [c, l] = await Promise.all([
      axiosInstance.get("/Sandbox/GetCounts", { params: { serviceId } }),
      axiosInstance.get("/Sandbox/GetApplications", {
        params: { serviceId, type, pageIndex: page, pageSize },
      }),
    ]);
    setCounts(c.data.counts || {});
    setRows(l.data.applications || []);
    setTotal(Number(l.data.total || 0));
  }, [serviceId, type, page, pageSize]);

  useEffect(() => {
    refresh().catch(() => toast.error("Could not load applications"));
  }, [refresh]);

  // Opens the real officer details/action screen (UserDetails) in test mode.
  const open = (applicationId) =>
    navigate("/officer/sandboxdetails", { state: { applicationId } });

  const wipe = async () => {
    if (!window.confirm("Delete ALL test applications (every citizen)?"))
      return;
    const { data } = await axiosInstance.post("/Sandbox/DeleteAll");
    toast.info(`Deleted ${data.deleted} test application(s)`);
    refresh();
  };

  return (
    <Box sx={{ p: { xs: 1, md: 3 }, maxWidth: 1200, mx: "auto" }}>
      <Alert severity="warning" sx={{ mb: 2 }}>
        TEST MODE — this page works on the test table only. Real applications
        are not shown or changed.
      </Alert>

      <Paper sx={{ p: 2, mb: 2 }}>
        <Stack direction={{ xs: "column", sm: "row" }} spacing={2} alignItems="center">
          <Typography>
            {ctx?.role} · {ctx?.accessLevel}
          </Typography>
          <TextField
            select
            size="small"
            label="Service"
            value={serviceId}
            onChange={(e) => {
              setServiceId(e.target.value);
              setPage(0);
            }}
            sx={{ minWidth: 260 }}
          >
            {(ctx?.services || []).map((s) => (
              <MenuItem key={s.serviceId} value={s.serviceId}>
                {s.serviceName}
              </MenuItem>
            ))}
          </TextField>
          <Box flexGrow={1} />
          <Button size="small" onClick={refresh}>
            Refresh
          </Button>
          <Button size="small" color="error" onClick={wipe}>
            Delete all test data
          </Button>
        </Stack>
        <Stack direction="row" spacing={1} mt={2} flexWrap="wrap" useFlexGap>
          {TABS.map(([key, label, countKey]) => (
            <Chip
              key={key}
              label={`${label}: ${counts[countKey] ?? 0}`}
              color={type === key ? "primary" : "default"}
              onClick={() => {
                setType(key);
                setPage(0);
              }}
            />
          ))}
        </Stack>
      </Paper>

      <Paper>
        <Table size="small">
          <TableHead>
            <TableRow>
              <TableCell>Reference</TableCell>
              <TableCell>Applicant</TableCell>
              <TableCell>District</TableCell>
              <TableCell>Tehsil</TableCell>
              <TableCell>My step</TableCell>
              <TableCell>Application</TableCell>
              <TableCell>Created</TableCell>
              <TableCell />
            </TableRow>
          </TableHead>
          <TableBody>
            {rows.length === 0 && (
              <TableRow>
                <TableCell colSpan={8} align="center">
                  No applications.
                </TableCell>
              </TableRow>
            )}
            {rows.map((r) => (
              <TableRow key={r.referenceNumber} hover>
                <TableCell>{r.referenceNumber}</TableCell>
                <TableCell>{r.applicantName}</TableCell>
                <TableCell>{r.district}</TableCell>
                <TableCell>{r.tehsil}</TableCell>
                <TableCell>{r.workflowStatus}</TableCell>
                <TableCell>{r.status}</TableCell>
                <TableCell>{r.createdAt}</TableCell>
                <TableCell>
                  <Button size="small" onClick={() => open(r.referenceNumber)}>
                    Open
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
        <TablePagination
          component="div"
          count={total}
          page={page}
          rowsPerPage={pageSize}
          onPageChange={(_, p) => setPage(p)}
          onRowsPerPageChange={(e) => {
            setPageSize(Number(e.target.value));
            setPage(0);
          }}
        />
      </Paper>
    </Box>
  );
}
