namespace Poe2Assistant.Core.Ocr;

/// <summary>
/// Rebuilds text rows from OCR words (text, left X, top Y, height): the game draws a label and its value far apart
/// on one row, which OCR may report as separate lines.
/// </summary>
public static class OcrRows
{
    public static string Join(IEnumerable<(string Text, double X, double Y, double H)> words)
    {
        var rows = new List<List<(string Text, double X, double Cy, double H)>>();
        foreach (var w in words.Select(w => (w.Text, w.X, Cy: w.Y + w.H / 2, w.H)).OrderBy(w => w.Cy))
        {
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(row.Average(r => r.Cy) - w.Cy) < w.H * 0.6) row.Add(w);
            else rows.Add([w]);
        }
        return string.Join('\n', rows.Select(r => string.Join(' ', r.OrderBy(w => w.X).Select(w => w.Text))));
    }
}
