import React, { useEffect, useState } from "react";
import GovPageHeader from "../../components/gov/GovPageHeader";
import { Box, CircularProgress, Typography } from "@mui/material";
import PdfViewer from "../../components/PdfViewer";
import { useLocation, useSearchParams } from "react-router-dom"; // 🌟 ADDED useSearchParams

export default function Acknowledgement() {
  const [pdfBlobUrl, setPdfBlobUrl] = useState(null);
  const [path, setPath] = useState("");
  const [loading, setLoading] = useState(true);

  const { state } = useLocation();
  const [searchParams] = useSearchParams(); // 🌟 ADDED

  // 🌟 Support BOTH state (Citizen flow) and query param (Kiosk Payment Success flow)
  const applicationId = state?.applicationId || searchParams.get("ref");

  useEffect(() => {
    if (!applicationId) {
      setLoading(false);
      return;
    }

    const getPdfBlob = async () => {
      try {
        const fileName =
          applicationId.replace(/\//g, "_") + "Acknowledgement.pdf";
        setPath(fileName);
        setPdfBlobUrl(fileName);
      } catch (error) {
        console.error("Error loading PDF:", error);
      } finally {
        setLoading(false);
      }
    };

    getPdfBlob();
  }, [applicationId]);

  if (!applicationId) {
    return (
      <Box sx={{ p: 5, textAlign: "center" }}>
        <Typography variant="h6">No application reference found.</Typography>
      </Box>
    );
  }

  return (
    <Box
      sx={{
        display: "flex",
        justifyContent: "center",
        alignItems: "center",
        flexDirection: "column",
        padding: 3,
        marginTop: "100px",
        width: "100%",
      }}
    >
      {loading ? (
        <Box
          sx={{
            width: "100%",
            height: "100vh",
            display: "flex",
            justifyContent: "center",
            alignItems: "center",
            bgcolor: "#f8f9fa",
          }}
        >
          <CircularProgress size={60} />
        </Box>
      ) : (
        <>
          <GovPageHeader
            title="Acknowledgement"
            hindiTitle="पावती"
            crumbs={[{ label: "Acknowledgement", path: "" }]}
          />
          {pdfBlobUrl ? (
            <Box sx={{ width: "80%" }}>
              <PdfViewer
                pdfUrl={pdfBlobUrl}
                path={path}
                exportButton={true}
                width={"100%"}
              />
            </Box>
          ) : (
            <Typography variant="body1" color="error">
              Unable to load PDF.
            </Typography>
          )}
        </>
      )}
    </Box>
  );
}
