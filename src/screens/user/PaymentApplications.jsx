import React, { useState } from "react";
import { Box, styled } from "@mui/material";
import { useNavigate } from "react-router-dom";
import ServerSideTable from "../../components/ServerSideTable";
import axiosInstance from "../../axiosConfig";
import { toast } from "react-toastify";

const MainContainer = styled(Box)`
  min-height: 100vh;
  background: linear-gradient(to bottom right, #f4f9ff 0%, #f9f3ec 100%);
  display: flex;
  justify-content: center;
  padding: 2rem 1rem;
  width: 100%;
`;

export default function PaymentApplications() {
  const navigate = useNavigate();
  const [refreshKey, setRefreshKey] = useState(0);

  const submitCscForm = (url, message) => {
    const form = document.createElement("form");
    form.method = "POST";
    form.action = url;
    form.style.display = "none";
    const input = document.createElement("input");
    input.type = "hidden";
    input.name = "message";
    input.value = message;
    form.appendChild(input);
    document.body.appendChild(form);
    form.submit();
  };

  const actionFunctions = {
    // 🌟 RECONCILE: Only called for PENDING rows
    ReconcilePayment: async (row) => {
      const userdata = row.original;
      try {
        const res = await axiosInstance.post("/api/payment/reconcile", {
          referenceNumber: userdata.referenceNumber,
        });

        if (res.data.status) {
          // If backend marked it as FAILED (e.g., due to 905), refresh to show Retry button
          if (res.data.paymentStatus === "FAILED") {
            toast.error("Payment confirmed failed. You can now retry.");
            setRefreshKey((k) => k + 1);
          }
          // If backend marked it as SUCCESS
          else if (res.data.paymentStatus === "SUCCESS") {
            toast.success("Payment confirmed successful!");
            setTimeout(
              () =>
                navigate("/user/acknowledge", {
                  state: { applicationId: userdata.referenceNumber },
                }),
              1500,
            );
          }
          // Still PENDING
          else {
            toast.warning(
              res.data.message || "Payment status is still pending.",
            );
            setRefreshKey((k) => k + 1);
          }
        } else {
          toast.error(res.data.message || "Reconciliation failed.");
        }
      } catch (error) {
        console.error("Reconciliation error:", error);
        const message =
          error?.response?.data?.message ||
          error?.message ||
          "An error occurred during reconciliation.";
        toast.error(message);
      }
    },

    // 🌟 RETRY: Only called for FAILED rows
    RetryPayment: async (row) => {
      const userdata = row.original;
      try {
        const res = await axiosInstance.post("/api/payment/initiate-from-ref", {
          referenceNumber: userdata.referenceNumber,
        });

        if (res.data.status) {
          submitCscForm(res.data.url, res.data.message);
        } else {
          toast.error(res.data.message || "Failed to initiate payment.");
        }
      } catch (error) {
        console.error("Payment initiation error:", error);
        const message =
          error?.response?.data?.message ||
          error?.message ||
          "An error occurred while initiating payment.";
        toast.error(message);
      }
    },

    ViewAcknowledgement: (row) => {
      const userdata = row.original;
      navigate("/user/acknowledge", {
        state: { applicationId: userdata.referenceNumber },
      });
    },
  };

  return (
    <MainContainer>
      <ServerSideTable
        key={refreshKey}
        url="/User/PaymentApplications"
        extraParams={{}}
        actionFunctions={actionFunctions}
        Title={"Payment History & Reconciliation"}
      />
    </MainContainer>
  );
}
