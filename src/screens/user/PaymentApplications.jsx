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
    ReconcilePayment: async (row) => {
      const userdata = row.original;
      try {
        const res = await axiosInstance.post("/api/payment/reconcile", {
          referenceNumber: userdata.referenceNumber,
        });

        if (res.data.status) {
          if (res.data.reconciled && res.data.txnStatus === "100") {
            toast.success("Payment confirmed successful!");
            setTimeout(
              () =>
                navigate("/user/acknowledge", {
                  state: { applicationId: userdata.referenceNumber },
                }),
              1500,
            );
          } else {
            toast.warning(
              res.data.message || "Reconciliation complete. Status updated.",
            );
            setRefreshKey((k) => k + 1);
          }
        } else {
          toast.error(res.data.message || "Reconciliation failed.");
        }
      } catch (error) {
        toast.error("An error occurred during reconciliation.");
      }
    },

    RetryPayment: async (row) => {
      const userdata = row.original;
      try {
        const payload = {
          referenceNumber: userdata.referenceNumber,
          amount: "0",
          cscId: sessionStorage.getItem("cscId") || "500100100014",
        };
        const res = await axiosInstance.post("/api/payment/initiate", payload);
        if (res.data.status) {
          submitCscForm(res.data.url, res.data.message);
        } else {
          toast.error(res.data.message || "Failed to initiate payment.");
        }
      } catch (error) {
        toast.error("An error occurred while initiating payment.");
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
