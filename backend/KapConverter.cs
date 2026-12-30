using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ScanChart;

public sealed record KapConversion(byte[] Image, string FileStem);

public sealed class KapConverter(IWebHostEnvironment environment, ILogger<KapConverter> logger)
{
    private const int MaxImageBytes = 20 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = JsonSerializerOptions.Web;

    public async Task<KapConversion> ConvertAsync(Stream input, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + read > MaxImageBytes)
                throw new BrowserControlException("PNG exceeds the 20 MB conversion limit.", 413);
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        var png = buffer.ToArray();
        ViewportCoordinatesResponse coordinates;
        DateTimeOffset captureDate;
        try
        {
            using var metadata = JsonDocument.Parse(PngMetadata.ReadScanChart(png));
            coordinates = metadata.RootElement.GetProperty("coordinates").Deserialize<ViewportCoordinatesResponse>(JsonOptions)
                ?? throw new JsonException("Missing coordinates.");
            captureDate = metadata.RootElement.GetProperty("capturedAt").GetDateTimeOffset();
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException or FormatException or DecoderFallbackException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Invalid PNG metadata for KAP conversion.");
            throw new BrowserControlException("The PNG has invalid or missing ScanChart capture metadata.", 400);
        }
        Validate(png, coordinates);
        var fileStem = ChartFileNames.FromCoordinates(coordinates)
            ?? throw new BrowserControlException("KAP skipped: verified corner coordinates are required for its filename.", 409);
        var converter = Path.Combine(environment.ContentRootPath, "tools", "imgkap", "imgkap.exe");
        if (!File.Exists(converter))
            throw new BrowserControlException("KAP converter is not installed. See the ScanChart setup instructions.", 503);

        var directory = Path.Combine(Path.GetTempPath(), "ScanChart-kap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "capture.png");
            var output = Path.Combine(directory, "TEST-ONLY-NOT-FOR-NAVIGATION.kap");
            await File.WriteAllBytesAsync(source, png, ct);
            var result = await RunConverterAsync(converter, source, output, coordinates, captureDate, false, ct);
            if (result.ExitCode != 0 && result.Error.Contains("Can't process the palette, reduce it before using imgkap.", StringComparison.Ordinal))
            {
                logger.LogWarning("KAP converter could not process the palette; retrying with color reduction.");
                if (File.Exists(output)) File.Delete(output);
                result = await RunConverterAsync(converter, source, output, coordinates, captureDate, true, ct);
            }
            if (result.ExitCode != 0 && result.Error.Contains("Can't process the palette, reduce it before using imgkap.", StringComparison.Ordinal))
            {
                logger.LogWarning("KAP converter color reduction failed; retrying with a 64-color RGB image.");
                var reduced = Path.Combine(directory, "reduced.png");
                ct.ThrowIfCancellationRequested();
                try { ReducedColorImage.Create(source, reduced, Path.Combine(Path.GetDirectoryName(converter)!, "FreeImage.dll")); }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or InvalidOperationException)
                {
                    logger.LogWarning(ex, "Could not prepare the reduced-color image.");
                    throw new BrowserControlException("KAP conversion failed while preparing a reduced-color image; check the backend log.", 502);
                }
                ct.ThrowIfCancellationRequested();
                if (File.Exists(output)) File.Delete(output);
                result = await RunConverterAsync(converter, reduced, output, coordinates, captureDate, false, ct);
            }
            if (result.ExitCode != 0 || !File.Exists(output))
            {
                logger.LogWarning("KAP converter failed with exit code {ExitCode}: {Error}", result.ExitCode, result.Error);
                throw new BrowserControlException("KAP conversion failed; check the backend log.", 502);
            }
            var kap = await File.ReadAllBytesAsync(output, ct);
            if (kap.Length == 0) throw new BrowserControlException("KAP converter returned an empty file.", 502);
            return new(kap, fileStem);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private async Task<(int ExitCode, string Error)> RunConverterAsync(string converter, string source, string output,
        ViewportCoordinatesResponse coordinates, DateTimeOffset captureDate, bool reduceColors, CancellationToken ct)
    {
        var start = new ProcessStartInfo(converter) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
        if (reduceColors) start.ArgumentList.Add("-c");
        foreach (var argument in new[] {
            "-w", "-n", "-t", "TEST ONLY - NOT FOR NAVIGATION", "-u", captureDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            source, Number(coordinates.Corners!.NorthWest.Latitude), Number(coordinates.Corners.NorthWest.Longitude),
            Number(coordinates.Corners.SouthEast.Latitude), Number(coordinates.Corners.SouthEast.Longitude), output })
            start.ArgumentList.Add(argument);
        Process process;
        try { process = Process.Start(start) ?? throw new Win32Exception("The KAP converter could not start."); }
        catch (Win32Exception ex)
        {
            logger.LogWarning(ex, "KAP converter could not start.");
            throw new BrowserControlException("Could not start the KAP converter. Check its installation.", 503);
        }
        using var ownedProcess = process;
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            throw new BrowserControlException("KAP conversion timed out.", 504);
        }
        await Task.WhenAll(stdout, stderr);
        return (process.ExitCode, await stderr);
    }

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    internal static MercatorBounds ReadReferenceBounds(byte[] kap, ViewportCoordinatesResponse source)
    {
        var marker = Array.IndexOf(kap, (byte)0x1a);
        if (marker <= 0 || marker > 65536 || source.Canvas is null)
            throw new BrowserControlException("KAP reference header is missing or invalid.", 502);
        var refs = Encoding.ASCII.GetString(kap, 0, marker).Split('\n')
            .Select(line => line.Trim()).Where(line => line.StartsWith("REF/", StringComparison.Ordinal)).ToArray();
        if (refs.Length != 4) throw new BrowserControlException("KAP reference points are missing or invalid.", 502);
        var width = (int)Math.Round(source.Canvas.Width);
        var height = (int)Math.Round(source.Canvas.Height);
        var expected = new[] { (0, 0), (width, 0), (width, height), (0, height) };
        var positions = new GeographicPositionResponse[4];
        for (var index = 0; index < refs.Length; index++)
        {
            var parts = refs[index].Split(',');
            if (parts.Length != 5 || parts[0] != $"REF/{index + 1}" ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) ||
                !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ||
                (x, y) != expected[index] ||
                !double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude) ||
                !double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude))
                throw new BrowserControlException("KAP reference points are missing or invalid.", 502);
            positions[index] = new(longitude, latitude);
        }
        return MercatorBounds.FromCoordinates(source with {
            Corners = new(positions[0], positions[1], positions[3], positions[2])
        });
    }

    private static void Validate(byte[] png, ViewportCoordinatesResponse c)
    {
        var p = c.Corners;
        var canvas = c.Canvas;
        if (c.Status != "available" || p is null || p.NorthWest is null || p.NorthEast is null ||
            p.SouthWest is null || p.SouthEast is null || canvas is null || c.Bearing is null || c.Pitch is null ||
            !double.IsFinite(c.Bearing.Value) || !double.IsFinite(c.Pitch.Value) ||
            Math.Abs(c.Bearing.Value) > 0.001 || Math.Abs(c.Pitch.Value) > 0.001)
            throw new BrowserControlException("KAP skipped: verified coordinates and a north-up, untilted map are required.", 409);
        var points = new[] { p.NorthWest, p.NorthEast, p.SouthWest, p.SouthEast };
        if (points.Any(x => !double.IsFinite(x.Latitude) || !double.IsFinite(x.Longitude) || Math.Abs(x.Latitude) > 85 || Math.Abs(x.Longitude) > 180) ||
            p.NorthWest.Latitude <= p.SouthWest.Latitude || p.NorthWest.Longitude >= p.NorthEast.Longitude ||
            Math.Abs(p.NorthWest.Latitude - p.NorthEast.Latitude) > 0.000001 ||
            Math.Abs(p.SouthWest.Latitude - p.SouthEast.Latitude) > 0.000001 ||
            Math.Abs(p.NorthWest.Longitude - p.SouthWest.Longitude) > 0.000001 ||
            Math.Abs(p.NorthEast.Longitude - p.SouthEast.Longitude) > 0.000001)
            throw new BrowserControlException("KAP skipped: map corners are unsupported or cross the antimeridian.", 409);
        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (Math.Abs(canvas.X) > 0.01 || Math.Abs(canvas.Y) > 0.01 ||
            Math.Abs(canvas.Width - width) > 0.01 || Math.Abs(canvas.Height - height) > 0.01 ||
            Math.Abs(canvas.ViewportWidth - width) > 0.01 || Math.Abs(canvas.ViewportHeight - height) > 0.01)
            throw new BrowserControlException("KAP skipped: the chart canvas does not fill the screenshot.", 409);
    }
}
