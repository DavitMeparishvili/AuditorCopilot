using ClosedXML.Excel;

string repoRoot = FindRepoRoot();
string goldenDir = Path.Combine(repoRoot, "tests", "fixtures", "golden");
string ledgerCsv = Path.Combine(goldenDir, "ledger.csv");

// demo.xlsx — the manual-E2E workbook (ledger on a "Recon" sheet).
WriteWorkbook(Path.Combine(goldenDir, "demo.xlsx"), "Recon");
// ledger.xlsx — faithful mirror of ledger.csv so read_xlsx totals match the CSV path (T-201/§5).
WriteWorkbook(Path.Combine(goldenDir, "ledger.xlsx"), "Sheet1");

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
