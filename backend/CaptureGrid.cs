namespace ScanChart;

public readonly record struct MercatorBounds(double West, double South, double East, double North)
{
    public double Width => East - West;
    public double Height => North - South;
    public double CenterX => (West + East) / 2;
    public double CenterY => (South + North) / 2;
    public bool Contains(MercatorBounds other) =>
        West <= other.West && East >= other.East && South <= other.South && North >= other.North;

    public static MercatorBounds FromCoordinates(ViewportCoordinatesResponse coordinates)
    {
        var c = coordinates.Corners;
        var canvas = coordinates.Canvas;
        if (coordinates.Status != "available" || c is null || canvas is null ||
            c.NorthWest is null || c.NorthEast is null || c.SouthWest is null || c.SouthEast is null ||
            coordinates.Bearing is null || coordinates.Pitch is null ||
            !double.IsFinite(coordinates.Bearing.Value) || !double.IsFinite(coordinates.Pitch.Value) ||
            Math.Abs(coordinates.Bearing.Value) > 0.001 || Math.Abs(coordinates.Pitch.Value) > 0.001 ||
            Math.Abs(canvas.X) > 0.01 || Math.Abs(canvas.Y) > 0.01 ||
            Math.Abs(canvas.Width - canvas.ViewportWidth) > 0.01 || Math.Abs(canvas.Height - canvas.ViewportHeight) > 0.01 ||
            canvas.Width < 200 || canvas.Height < 200)
            throw new BrowserControlException("Batch capture requires a full-screen, north-up, untilted map with verified corners.", 409);

        var points = new[] { c.NorthWest, c.NorthEast, c.SouthWest, c.SouthEast };
        if (points.Any(p => !double.IsFinite(p.Latitude) || !double.IsFinite(p.Longitude) ||
            Math.Abs(p.Latitude) > 85 || Math.Abs(p.Longitude) > 180) ||
            c.NorthWest.Latitude <= c.SouthWest.Latitude || c.NorthWest.Longitude >= c.NorthEast.Longitude ||
            Math.Abs(c.NorthWest.Latitude - c.NorthEast.Latitude) > 0.000001 ||
            Math.Abs(c.SouthWest.Latitude - c.SouthEast.Latitude) > 0.000001 ||
            Math.Abs(c.NorthWest.Longitude - c.SouthWest.Longitude) > 0.000001 ||
            Math.Abs(c.NorthEast.Longitude - c.SouthEast.Longitude) > 0.000001)
            throw new BrowserControlException("Batch capture does not support invalid corners or an area crossing the antimeridian.", 409);
        static double X(double lon) => lon * Math.PI / 180;
        static double Y(double lat) => Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360));
        return new(X(c.NorthWest.Longitude), Y(c.SouthWest.Latitude), X(c.NorthEast.Longitude), Y(c.NorthWest.Latitude));
    }
}

public sealed class CaptureGrid
{
    private readonly MercatorBounds area;
    public int Columns { get; }
    public int Rows { get; }
    public long Count => (long)Columns * Rows;

    public CaptureGrid(MercatorBounds area, MercatorBounds frame)
    {
        this.area = area;
        if (!double.IsFinite(area.Width) || !double.IsFinite(area.Height) ||
            !double.IsFinite(frame.Width) || !double.IsFinite(frame.Height) ||
            area.Width <= 0 || area.Height <= 0 || frame.Width <= 0 || frame.Height <= 0)
            throw new BrowserControlException("Cannot plan a capture grid from invalid map bounds.", 409);
        // Reserve 0.5% per edge for KAP references and another 0.5% for gesture drift.
        var columns = Math.Ceiling(area.Width / (frame.Width * 0.98));
        var rows = Math.Ceiling(area.Height / (frame.Height * 0.98));
        if (columns > int.MaxValue || rows > int.MaxValue)
            throw new BrowserControlException("The selected area is too large for this zoom level.", 400);
        Columns = Math.Max(1, (int)columns);
        Rows = Math.Max(1, (int)rows);
    }

    public MercatorBounds Cell(long index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        var row = index / Columns;
        var column = index % Columns;
        if (row % 2 != 0) column = Columns - 1 - column;
        var width = area.Width / Columns;
        var height = area.Height / Rows;
        return new(column == 0 ? area.West : area.West + column * width,
            row == Rows - 1 ? area.South : area.North - (row + 1) * height,
            column == Columns - 1 ? area.East : area.West + (column + 1) * width,
            row == 0 ? area.North : area.North - row * height);
    }
}
