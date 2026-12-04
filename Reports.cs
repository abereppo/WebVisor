using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace WherePath;

public record ReportRow(string Name, int Depth, long Size, long? Allocated, long Files);

public static class Reports
{
    public static void WritePdf(string path, string title, IReadOnlyList<ReportRow> rows,
        bool partial = false, CancellationToken token = default)
    {
        string target = Path.GetFullPath(path);
        string temp = Path.Combine(Path.GetDirectoryName(target)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using var document = new PdfDocument();
            document.Info.Title = $"WherePath • {title}";
            var header = new XFont("Segoe UI", 21, XFontStyleEx.Bold);
            var bold = new XFont("Segoe UI", 9, XFontStyleEx.Bold);
            var normal = new XFont("Segoe UI", 9);
            var color = new XSolidBrush(XColor.FromArgb(24, 35, 55));
            const int perPage = 40;
            int pageCount = Math.Max(1, (rows.Count + perPage - 1) / perPage);
            for (int pageNumber = 0; pageNumber < pageCount; pageNumber++)
            {
                token.ThrowIfCancellationRequested();
                var page = document.AddPage();
                using XGraphics graphic = XGraphics.FromPdfPage(page);
                graphic.DrawString("WherePath", header, color, 40, 47);
                graphic.DrawString(Truncate(graphic, title, normal, 500), normal, color, 40, 67);
                if (partial) graphic.DrawString("Resultados parciais", normal, color, 40, 83);
                graphic.DrawLine(XPens.LightGray, 40, 99, 555, 99);
                graphic.DrawString("Item", bold, color, 40, 114);
                graphic.DrawString("Tamanho", bold, color, 374, 114);
                graphic.DrawString("Alocado", bold, color, 446, 114);
                graphic.DrawString("Arquivos", bold, color, 517, 114);
                int start = pageNumber * perPage;
                for (int index = start; index < Math.Min(rows.Count, start + perPage); index++)
                {
                    var row = rows[index];
                    double y = 137 + (index - start) * 15.7;
                    double x = 40 + Math.Clamp(row.Depth, 0, 14) * 8;
                    graphic.DrawString(Truncate(graphic, row.Name, normal, 365 - x), normal, color, x, y);
                    graphic.DrawString(Storage.Format(row.Size), normal, color, 374, y);
                    graphic.DrawString(row.Allocated is long added ? Storage.Format(added) : "—", normal, color, 446, y);
                    graphic.DrawString(row.Files.ToString("N0"), normal, color, 517, y);
                }
                graphic.DrawString($"{pageNumber + 1} / {pageCount}", normal, color, 515, page.Height.Point - 31);
            }
            document.Save(temp);
            token.ThrowIfCancellationRequested();
            File.Move(temp, target, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string Truncate(XGraphics graphic, string text, XFont font, double width)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        if (graphic.MeasureString(text, font).Width <= width) return text;
        var indices = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        int low = 0, high = indices.Length - 1;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (graphic.MeasureString(text[..indices[mid]] + "…", font).Width <= width) low = mid;
            else high = mid - 1;
        }
        return text[..indices[low]] + "…";
    }
}
