#:project ..\backend\ScanChart.Api.csproj

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ScanChart;

AppContext.SetSwitch("System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault", true);
var root = Path.Combine(Path.GetTempPath(), "ScanChart-retry-test-" + Guid.NewGuid().ToString("N"));
var toolDirectory = Path.Combine(root, "tools", "imgkap");
Directory.CreateDirectory(toolDirectory);
try
{
    var source = Path.Combine(root, "fixture.cs");
    var executable = Path.Combine(toolDirectory, "imgkap.exe");
    await File.WriteAllTextAsync(source, """
        using System;
        using System.IO;
        using System.Reflection;
        public static class Fixture
        {
            public static int Main(string[] args)
            {
                if (args.Length == 2 && args[0] == "--make-image")
                {
                    using (var image = new System.Drawing.Bitmap(320, 200))
                    {
                        for (int y = 0; y < image.Height; y++)
                            for (int x = 0; x < image.Width; x++)
                                image.SetPixel(x, y, System.Drawing.Color.FromArgb((x + y) % 256, x % 256, y % 256));
                        image.Save(args[1], System.Drawing.Imaging.ImageFormat.Png);
                    }
                    return 0;
                }
                var folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                bool reduced = Array.IndexOf(args, "-c") >= 0;
                bool prepared = Array.Exists(args, arg => Path.GetFileName(arg) == "reduced.png");
                File.AppendAllText(Path.Combine(folder, "calls.txt"), prepared ? "prepared\n" : reduced ? "reduced\n" : "original\n");
                if (File.Exists(Path.Combine(folder, "other-error")))
                {
                    Console.Error.WriteLine("A different converter error.");
                    return 2;
                }
                var output = args[args.Length - 1];
                if (!reduced || (File.Exists(Path.Combine(folder, "repeat-palette")) && !prepared))
                {
                    if (prepared)
                    {
                        if (File.Exists(output)) return 3;
                        if (File.Exists(Path.Combine(folder, "real-converter")))
                        {
                            using (var image = new System.Drawing.Bitmap(Array.Find(args, arg => Path.GetFileName(arg) == "reduced.png")))
                            {
                                if (image.PixelFormat != System.Drawing.Imaging.PixelFormat.Format24bppRgb) return 4;
                                var colors = new System.Collections.Generic.HashSet<int>();
                                for (int y = 0; y < image.Height; y++)
                                    for (int x = 0; x < image.Width; x++)
                                        colors.Add(image.GetPixel(x, y).ToArgb());
                                if (colors.Count > 64) return 4;
                            }
                            var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(folder, "real-imgkap.exe"));
                            start.UseShellExecute = false;
                            start.RedirectStandardError = true;
                            start.Arguments = string.Join(" ", Array.ConvertAll(args, arg => "\"" + arg.Replace("\"", "\\\"") + "\""));
                            using (var converter = System.Diagnostics.Process.Start(start))
                            {
                                Console.Error.Write(converter.StandardError.ReadToEnd());
                                converter.WaitForExit();
                                return converter.ExitCode;
                            }
                        }
                        File.WriteAllText(output, "prepared");
                        return 0;
                    }
                    File.WriteAllText(output, "partial");
                    Console.Error.WriteLine("Can't process the palette, reduce it before using imgkap.");
                    return 2;
                }
                if (File.Exists(output)) return 3;
                File.WriteAllText(output, "retried");
                return 0;
            }
        }
        """);
    var compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
    var start = new ProcessStartInfo(compiler) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
    start.ArgumentList.Add("/nologo");
    start.ArgumentList.Add("/target:exe");
    start.ArgumentList.Add("/r:System.Drawing.dll");
    start.ArgumentList.Add("/out:" + executable);
    start.ArgumentList.Add(source);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start fixture compiler.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    Check(process.ExitCode == 0, $"Fixture compilation failed: {await stdout} {await stderr}");

    var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
    var idat = Array.IndexOf(image, (byte)'I', 20);
    var idatLength = (int)BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(idat - 4, 4));
    BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(idat + 4 + idatLength, 4), 0xefa2a75b);
    var png = PngMetadata.Embed(image, """
        {"capturedAt":"2026-01-01T00:00:00Z","coordinates":{"status":"available","bearing":0,"pitch":0,
        "corners":{"northWest":{"longitude":-1,"latitude":1},"northEast":{"longitude":1,"latitude":1},
        "southWest":{"longitude":-1,"latitude":-1},"southEast":{"longitude":1,"latitude":-1}},
        "canvas":{"x":0,"y":0,"width":1,"height":1,"viewportWidth":1,"viewportHeight":1}}}
        """);
    using var logs = LoggerFactory.Create(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
    var converter = new KapConverter(new TestEnvironment { ContentRootPath = root }, logs.CreateLogger<KapConverter>());
    var result = await converter.ConvertAsync(new MemoryStream(png), CancellationToken.None);
    Check(Encoding.ASCII.GetString(result.Image) == "retried", "Palette failure must retry with a clean output.");
    var calls = Path.Combine(toolDirectory, "calls.txt");
    Check(await File.ReadAllTextAsync(calls) == "original\nreduced\n", "Palette reduction must be requested on the second attempt.");

    File.Delete(calls);
    var freeImage = Path.GetFullPath(Path.Combine("backend", "tools", "imgkap", "FreeImage.dll"));
    if (File.Exists(freeImage))
    {
        File.Copy(freeImage, Path.Combine(toolDirectory, "FreeImage.dll"));
        var runtime = Path.Combine(Path.GetDirectoryName(freeImage)!, "VCOMP120.DLL");
        if (File.Exists(runtime)) File.Copy(runtime, Path.Combine(toolDirectory, "VCOMP120.DLL"));
        await File.WriteAllTextAsync(Path.Combine(toolDirectory, "repeat-palette"), "");
        var fallback = await converter.ConvertAsync(new MemoryStream(png), CancellationToken.None);
        Check(Encoding.ASCII.GetString(fallback.Image) == "prepared", "Repeated palette failures must retry with a prepared image.");
        Check(await File.ReadAllTextAsync(calls) == "original\nreduced\nprepared\n", "The prepared image must be used after both palette failures.");
        var actualConverter = Path.Combine(Path.GetDirectoryName(freeImage)!, "imgkap.exe");
        if (File.Exists(actualConverter))
        {
            File.Copy(actualConverter, Path.Combine(toolDirectory, "real-imgkap.exe"));
            await File.WriteAllTextAsync(Path.Combine(toolDirectory, "real-converter"), "");
            var generated = Path.Combine(root, "fixture.png");
            var makeImage = new ProcessStartInfo(executable) { UseShellExecute = false };
            makeImage.ArgumentList.Add("--make-image");
            makeImage.ArgumentList.Add(generated);
            using (var imageProcess = Process.Start(makeImage) ?? throw new InvalidOperationException("Could not create fixture PNG."))
            {
                await imageProcess.WaitForExitAsync();
                Check(imageProcess.ExitCode == 0, "Could not create fixture PNG.");
            }
            var synthetic = PngMetadata.Embed(await File.ReadAllBytesAsync(generated), """
                {"capturedAt":"2026-01-01T00:00:00Z","coordinates":{"status":"available","bearing":0,"pitch":0,
                "corners":{"northWest":{"longitude":10,"latitude":58},"northEast":{"longitude":11,"latitude":58},
                "southWest":{"longitude":10,"latitude":57.67},"southEast":{"longitude":11,"latitude":57.67}},
                "canvas":{"x":0,"y":0,"width":320,"height":200,"viewportWidth":320,"viewportHeight":200}}}
                """);
            async Task CheckRealConversion(byte[] input)
            {
                using var realInput = new MemoryStream(input);
                var realResult = await converter.ConvertAsync(realInput, CancellationToken.None);
                var headerEnd = Array.IndexOf(realResult.Image, (byte)0x1a);
                Check(headerEnd > 0, "The actual converter must produce a KAP header.");
                var header = Encoding.ASCII.GetString(realResult.Image, 0, headerEnd);
                var width = BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(16, 4));
                var height = BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(20, 4));
                Check(header.Contains($"RA={width},{height}", StringComparison.Ordinal), "The image dimensions must be preserved.");
                Check(header.Contains("TEST ONLY - NOT FOR NAVIGATION", StringComparison.Ordinal), "The KAP warning must be retained.");
                var refs = header.Split('\n').Where(line => line.StartsWith("REF/", StringComparison.Ordinal)).ToArray();
                Check(refs.Length == 4, "The KAP must have four reference points.");
                using var metadata = JsonDocument.Parse(PngMetadata.ReadScanChart(input));
                var corners = metadata.RootElement.GetProperty("coordinates").GetProperty("corners");
                foreach (var (index, corner) in new[] { (0, "northWest"), (2, "southEast") })
                {
                    var fields = refs[index].Split(',');
                    var position = corners.GetProperty(corner);
                    Check(Math.Abs(double.Parse(fields[3], CultureInfo.InvariantCulture) - position.GetProperty("latitude").GetDouble()) <= 0.000001 &&
                          Math.Abs(double.Parse(fields[4], CultureInfo.InvariantCulture) - position.GetProperty("longitude").GetDouble()) <= 0.000001,
                        "The KAP corner coordinates must be preserved.");
                }
            }
            await CheckRealConversion(synthetic);
            var realImage = Environment.GetEnvironmentVariable("SCANCHART_PALETTE_TEST_IMAGE");
            if (!string.IsNullOrEmpty(realImage)) await CheckRealConversion(await File.ReadAllBytesAsync(realImage));
            File.Delete(Path.Combine(toolDirectory, "real-converter"));
            Console.WriteLine("PASS: Real imgkap converted the fallback image with warning and reference points.");
        }
        File.Delete(Path.Combine(toolDirectory, "repeat-palette"));
        File.Delete(calls);
    }
    else Console.WriteLine("SKIP: FreeImage-dependent palette fallback check (FreeImage.dll not installed).");

    await File.WriteAllTextAsync(Path.Combine(toolDirectory, "other-error"), "");
    try
    {
        await converter.ConvertAsync(new MemoryStream(png), CancellationToken.None);
        throw new InvalidOperationException("An unrelated converter error was accepted.");
    }
    catch (BrowserControlException ex) when (ex.StatusCode == 502) { }
    Check(await File.ReadAllTextAsync(calls) == "original\n", "Unrelated converter errors must not be retried.");
    Console.WriteLine("PASS: Palette errors retry with reduced colors; unrelated errors remain failures.");
}
finally { Directory.Delete(root, recursive: true); }

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class TestEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "ScanChart";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public string EnvironmentName { get; set; } = "Testing";
    public string ContentRootPath { get; set; } = "";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}
