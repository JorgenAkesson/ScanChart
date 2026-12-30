using System.Globalization;

namespace ScanChart;

internal static class ChartFileNames
{
    public static string? FromCoordinates(ViewportCoordinatesResponse coordinates)
    {
        var northWest = coordinates.Corners?.NorthWest;
        var southEast = coordinates.Corners?.SouthEast;
        if (coordinates.Status != "available" || northWest is null || southEast is null ||
            !Valid(northWest) || !Valid(southEast))
            return null;

        return $"NW_{Number(northWest.Latitude)}_{Number(northWest.Longitude)}" +
            $"_SE_{Number(southEast.Latitude)}_{Number(southEast.Longitude)}";
    }

    private static bool Valid(GeographicPositionResponse position) =>
        double.IsFinite(position.Latitude) && Math.Abs(position.Latitude) <= 90 &&
        double.IsFinite(position.Longitude) && Math.Abs(position.Longitude) <= 180;

    private static string Number(double value) =>
        (Math.Round(value, 2) == 0 ? 0 : value).ToString("F2", CultureInfo.InvariantCulture);
}
