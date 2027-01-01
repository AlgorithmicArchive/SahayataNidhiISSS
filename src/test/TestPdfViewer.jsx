import React, { useState, useEffect } from "react";
import { Viewer } from "@react-pdf-viewer/core";
import "@react-pdf-viewer/core/lib/styles/index.css";
import CustomButton from "../components/CustomButton";
import axiosInstance from "../axiosConfig";

const API_BASE = window.__CONFIG__?.API_URL || "";

// TEST: copy of components/PdfViewer.jsx that reads from /Sandbox/DisplayFile
// (userdocuments_test first, then the real userdocuments read-only) instead of /Base/DisplayFile.
export const downloadTestFile = async (filePath) => {
  try {
    const response = await axiosInstance.get("Sandbox/DisplayFile", {
      params: { fileName: filePath },
      responseType: "blob",
    });
    const url = window.URL.createObjectURL(new Blob([response.data]));
    const link = document.createElement("a");
    link.href = url;
    link.setAttribute("download", filePath);
    document.body.appendChild(link);
    link.click();
    link.parentNode.removeChild(link);
  } catch (error) {
    console.error("Error downloading the file", error);
  }
};

const TestPdfViewer = ({ pdfUrl, path, exportButton = null, width }) => {
  const [fileExists, setFileExists] = useState(null);

  useEffect(() => {
    const isNoFile =
      !pdfUrl ||
      pdfUrl.trim() === "" ||
      pdfUrl.trim().toUpperCase() === "NO FILES" ||
      pdfUrl.trim().toUpperCase() === "NO FILE";

    if (isNoFile) {
      setFileExists(false);
      return;
    }

    setFileExists(null);
    const checkFile = async () => {
      try {
        const response = await fetch(
          `${API_BASE}/Sandbox/DisplayFile?filename=${encodeURIComponent(pdfUrl)}`,
          { method: "HEAD" },
        );
        setFileExists(response.ok);
      } catch {
        setFileExists(false);
      }
    };

    checkFile();
  }, [pdfUrl]);

  if (fileExists === null) {
    return <div style={{ textAlign: "center", marginTop: 50 }}>Loading...</div>;
  }

  if (fileExists === false) {
    return (
      <div style={{ textAlign: "center", marginTop: 50 }}>
        {exportButton && (
          <CustomButton text="Export PDF" onClick={() => downloadTestFile(path)} />
        )}
        <div
          style={{
            height: "750px",
            width: width || "600px",
            margin: "0 auto",
            display: "flex",
            alignItems: "center",
            justifyContent: "center",
            border: "2px dashed #ccc",
            borderRadius: "8px",
            color: "#888",
            fontSize: "18px",
            fontWeight: "500",
          }}
        >
          NO DOCUMENT AVAILABLE
        </div>
      </div>
    );
  }

  return (
    <div style={{ textAlign: "center", marginTop: 50 }}>
      {exportButton && (
        <CustomButton text="Export PDF" onClick={() => downloadTestFile(path)} />
      )}

      <div
        style={{ height: "750px", width: width || "600px", margin: "0 auto" }}
      >
        <Viewer
          fileUrl={`${API_BASE}/Sandbox/DisplayFile?filename=${encodeURIComponent(pdfUrl)}`}
        />
      </div>
    </div>
  );
};

export default TestPdfViewer;
