using iText.Barcodes;
using iText.IO.Image;
using iText.Kernel.Colors;
using iText.Kernel.Geom;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Xobject;
using iText.Layout;
using iText.Layout.Borders;
using iText.Layout.Element;
using iText.Layout.Properties;

namespace SahayataNidhi.Controllers.Test
{
    /// <summary>
    /// Copy of PdfService.CreateSanctionPdf's layout that RETURNS the bytes instead of saving them to
    /// userdocuments, so the test sandbox can store the letter in userdocuments_test.
    /// The sanction letter produced here is identical to the real one.
    /// </summary>
    internal static class TestSanctionPdf
    {
        internal static byte[] Build(
            Dictionary<string, string> details,
            string sanctionLetterFor,
            string information,
            string? role,
            string? accessLevel,
            string areaName,
            string applicationId,
            string emblemPath)
        {
            using var memoryStream = new MemoryStream();

            string sanctionedFromWhere = accessLevel != "State"
                ? $"Office of The {role}, {areaName}"
                : "SOCIAL WELFARE DEPARTMENT\nCIVIL SECRETARIAT, JAMMU / SRINAGAR";

            using (PdfWriter writer = new(memoryStream))
            using (PdfDocument pdf = new(writer))
            {
                writer.SetCloseStream(false);
                pdf.SetDefaultPageSize(PageSize.A4);
                pdf.AddNewPage();

                using Document document = new(pdf);

                // --- Header with image ---
                Image image = new Image(ImageDataFactory.Create(emblemPath))
                    .ScaleToFit(50, 50)
                    .SetHorizontalAlignment(HorizontalAlignment.CENTER);
                document.Add(image);

                document.Add(new Paragraph("Union Territory of Jammu and Kashmir")
                    .SetBold().SetTextAlignment(TextAlignment.CENTER).SetFontSize(16).SetMarginBottom(5));

                document.Add(new Paragraph(sanctionedFromWhere)
                    .SetTextAlignment(TextAlignment.CENTER).SetFontSize(16).SetMarginBottom(5));

                document.Add(new Paragraph($"Sanction Letter for {sanctionLetterFor}")
                    .SetTextAlignment(TextAlignment.CENTER).SetFontSize(16).SetMarginBottom(10));

                // --- Number and Date ---
                Table headerInfoTable = new Table(UnitValue.CreatePercentArray(new float[] { 50, 50 }))
                    .UseAllAvailableWidth().SetMarginBottom(10);
                headerInfoTable.AddCell(new Cell().SetBorder(Border.NO_BORDER));
                headerInfoTable.AddCell(new Cell()
                    .Add(new Paragraph($"No: {applicationId}\nDate: {DateTime.Today:dd/MM/yyyy}")
                        .SetFontSize(10).SetTextAlignment(TextAlignment.RIGHT).SetBold())
                    .SetBorder(Border.NO_BORDER));
                document.Add(headerInfoTable);

                // --- Beneficiary table ---
                document.Add(new Paragraph("Please Find the Particulars of Beneficiary given below:")
                    .SetFontSize(11).SetMarginBottom(5));

                Table table = new Table(UnitValue.CreatePercentArray(2)).UseAllAvailableWidth();
                table.SetFontSize(9);
                foreach (var item in details)
                {
                    table.AddCell(new Cell().Add(new Paragraph(item.Key).SetFontSize(9)).SetPadding(2));
                    table.AddCell(new Cell().Add(new Paragraph(item.Value).SetFontSize(9)).SetPadding(2));
                }
                document.Add(table);

                // --- Additional information ---
                if (!string.IsNullOrEmpty(information))
                {
                    document.Add(new Paragraph(information)
                        .SetFontSize(9).SetMarginTop(8).SetMarginBottom(15));
                }

                document.Add(new Paragraph("\n").SetHeight(30));

                // --- Footer: issuing authority (the DSC signature is placed next to this text) ---
                Table footerTable = new Table(UnitValue.CreatePercentArray(new float[] { 50, 50 }))
                    .UseAllAvailableWidth().SetMarginTop(10);
                footerTable.AddCell(new Cell().SetBorder(Border.NO_BORDER).SetTextAlignment(TextAlignment.LEFT));
                footerTable.AddCell(new Cell()
                    .Add(new Paragraph("ISSUING AUTHORITY").SetFontSize(10).SetBold().SetMarginBottom(1))
                    .Add(new Paragraph($"{role}, {areaName}").SetFontSize(10).SetBold())
                    .SetBorder(Border.NO_BORDER)
                    .SetTextAlignment(TextAlignment.RIGHT));
                document.Add(footerTable);

                // --- QR code ---
                string qrContent = string.Join("\n", details
                    .Where(kv => new[] { "NAME OF APPLICANT", "FATHER / HUSBAND / GUARDIAN", "ApplicationId" }.Contains(kv.Key))
                    .Select(kv => $"{kv.Key}: {kv.Value}"));
                qrContent = string.IsNullOrEmpty(qrContent)
                    ? $"ApplicationId: {applicationId}"
                    : qrContent + $"\nApplicationId: {applicationId}";

                BarcodeQRCode qrCode = new(qrContent);
                PdfFormXObject qrXObject = qrCode.CreateFormXObject(ColorConstants.BLACK, pdf);
                document.Add(new Image(qrXObject).ScaleToFit(90, 90).SetFixedPosition(30, 40));
            }

            return memoryStream.ToArray();
        }
    }
}
