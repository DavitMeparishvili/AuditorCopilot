using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

string repoRoot = FindRepoRoot();
string goldenDir = Path.Combine(repoRoot, "tests", "fixtures", "golden");
string ledgerCsv = Path.Combine(goldenDir, "ledger.csv");

TryWrite("demo.xlsx",  () => WriteWorkbook(Path.Combine(goldenDir, "demo.xlsx"),  "Recon"));
TryWrite("ledger.xlsx", () => WriteWorkbook(Path.Combine(goldenDir, "ledger.xlsx"), "Sheet1"));
TryWrite("letter_template.docx",
    () => WriteLetterTemplate(Path.Combine(goldenDir, "confirmation_letters", "letter_template.docx")));

static void TryWrite(string label, Action write)
{
    try { write(); }
    catch (IOException ex) { Console.WriteLine($"SKIPPED {label} (file in use): {ex.Message}"); }
}

void WriteWorkbook(string outputXlsx, string sheetName)
{
    using var workbook = new XLWorkbook();
    var ws = workbook.Worksheets.Add(sheetName);

    var headers = new[] { "date", "reference", "vendor", "amount" };
    for (int col = 0; col < headers.Length; col++)
    {
        var cell = ws.Cell(1, col + 1);
        cell.Value = headers[col];
        cell.Style.Font.Bold = true;
        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
        cell.Style.Border.BottomBorder = XLBorderStyleValues.Medium;
    }

    int row = 2;
    foreach (var line in File.ReadLines(ledgerCsv).Skip(1))
    {
        if (string.IsNullOrWhiteSpace(line)) continue;

        var parts = line.Split(',', 4);
        ws.Cell(row, 1).Value = parts[0]; // date  (string — keeps ISO format)
        ws.Cell(row, 2).Value = parts[1]; // reference
        ws.Cell(row, 3).Value = parts[2]; // vendor

        // Amount: strip accounting parens before parsing, re-apply sign
        var rawAmount = parts[3].Trim();
        bool negative = rawAmount.StartsWith('(') && rawAmount.EndsWith(')');
        var numeric = rawAmount.Trim('(', ')');
        if (decimal.TryParse(numeric, out decimal amount))
        {
            ws.Cell(row, 4).Value = negative ? -amount : amount;
            ws.Cell(row, 4).Style.NumberFormat.Format = "#,##0.00";
        }
        else
        {
            ws.Cell(row, 4).Value = rawAmount; // keep raw if unparseable
        }

        row++;
    }

    ws.SheetView.FreezeRows(1);
    ws.Columns().AdjustToContents();
    if (ws.Column(4).Width < 12) ws.Column(4).Width = 12;

    workbook.SaveAs(outputXlsx);
    Console.WriteLine($"Wrote {row - 2} data rows → {outputXlsx}");
}

void WriteLetterTemplate(string outputPath)
{
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

    using var doc = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
    var main = doc.AddMainDocumentPart();
    var body = new Body();

    // Each paragraph is a natural section of the letter.
    // All {{Placeholder}} tokens are in a single run per paragraph — no split-run issue.
    var paragraphs = new[]
    {
        "{{LetterDate}}",
        "",
        "{{ContactName}}",
        "{{AccountName}}",
        "{{Address}}",
        "",
        "Dear {{ContactName}},",
        "",
        "As part of our annual audit, we are requesting confirmation of the balance " +
            "shown in our records as at {{BalanceAsOfDate}}.",
        "",
        "Our records show the following outstanding balance for account {{AccountRef}}:",
        "",
        "    Balance: {{Balance}}  (as of {{BalanceAsOfDate}})",
        "",
        "Please confirm whether the above balance agrees with your records as at " +
            "{{BalanceAsOfDate}}. If there are any differences, please provide details.",
        "",
        "Please reply by {{ConfirmationDeadline}} to {{ConfirmationReplyEmail}}.",
        "",
        "Yours faithfully,",
        "",
        "{{AuditFirmName}}",
    };

    foreach (var text in paragraphs)
    {
        var para = new Paragraph();
        if (text.Length > 0)
            para.AppendChild(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        body.AppendChild(para);
    }

    main.Document = new Document(body);
    main.Document.Save();
    Console.WriteLine($"Wrote letter template → {outputPath}");
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir != null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "AuditorCopilot.sln")))
            return dir.FullName;
        dir = dir.Parent;
    }
    throw new InvalidOperationException(
        "Cannot locate AuditorCopilot.sln — run this tool from inside the repo.");
}
