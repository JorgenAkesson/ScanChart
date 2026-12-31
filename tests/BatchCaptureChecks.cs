#:project ..\backend\ScanChart.Api.csproj

using ScanChart;

var area = new MercatorBounds(0, 0, 10, 6);
var frame = new MercatorBounds(0, 0, 4, 3);
var grid = new CaptureGrid(area, frame);
Check(grid.Columns == 3 && grid.Rows == 3 && grid.Count == 9, "Expected a 3 by 3 grid.");
var cells = Enumerable.Range(0, (int)grid.Count).Select(i => grid.Cell(i)).ToArray();
for (var index = 0; index < cells.Length; index++)
{
    var cell = cells[index];
    var capture = new MercatorBounds(cell.CenterX - frame.Width / 2, cell.CenterY - frame.Height / 2,
        cell.CenterX + frame.Width / 2, cell.CenterY + frame.Height / 2);
    Check(capture.Contains(cell), $"Frame must cover cell {index}.");
}
Check(cells[0].West == area.West && cells[0].North == area.North, "First cell reaches the northwest corner.");
Check(cells[^1].East == area.East && cells[^1].South == area.South, "Last cell reaches the southeast corner.");
Check(cells[2].East == cells[3].East, "Alternate rows must reverse direction.");
var single = new CaptureGrid(area, area);
Check(single.Count == 4, "An unchanged viewport must retain overlap for rounded KAP reference points.");
var efficient = new CaptureGrid(new(0, 0, 7.8, 5.85), frame);
Check(efficient.Count == 4, "A two-by-two grid must suffice when each cell retains reference and gesture margins.");
for (long index = 0; index < efficient.Count; index++)
{
    var cell = efficient.Cell(index);
    Check(cell.Width + frame.Width * 0.02 <= frame.Width &&
        cell.Height + frame.Height * 0.02 <= frame.Height,
        "The smaller grid must still reserve both reference margins and gesture drift.");
}
var large = new CaptureGrid(area, new MercatorBounds(0, 0, 0.1, 0.1));
Check(large.Count > 100, "A detailed capture must plan more than 100 files.");
try { _ = new CaptureGrid(area, new MercatorBounds(0, 0, 0, 1)); throw new InvalidOperationException("Zero-sized frame accepted."); }
catch (BrowserControlException) { }
var viewport = new ViewportCoordinatesResponse("available", null, new(
    new(10, 5), new(12, 5), new(10, 3), new(12, 3)),
    Canvas: new(0, 0, 1280, 800, 1280, 800), Bearing: 0, Pitch: 0);
var bounds = MercatorBounds.FromCoordinates(viewport);
Check(bounds.Width > 0 && bounds.Height > 0, "North-up viewport must have positive projected size.");
Reject(viewport with { Bearing = 5 });
Reject(viewport with { Canvas = new(0, 0, 1200, 800, 1280, 800) });
Reject(viewport with { Corners = new(new(179, 5), new(-179, 5), new(179, 3), new(-179, 3)) });
Console.WriteLine("PASS: Grid coverage, row order, unchanged viewport and large/invalid areas.");

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Reject(ViewportCoordinatesResponse viewport)
{
    try { _ = MercatorBounds.FromCoordinates(viewport); }
    catch (BrowserControlException) { return; }
    throw new InvalidOperationException("Unsupported viewport was accepted.");
}
