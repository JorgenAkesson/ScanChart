#:project ..\backend\ScanChart.Api.csproj

using System.Buffers.Binary;
using System.Text;
using ScanChart;

var original = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
var json = "{\"test\":1}";
var result = PngMetadata.Embed(original, json);
var start = original.Length - 12;
var length = (int)BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(start, 4));
Check(result.AsSpan(0, start).SequenceEqual(original.AsSpan(0, start)), "Original image chunks must be unchanged.");
Check(result.AsSpan(start + length + 12).SequenceEqual(original.AsSpan(start)), "IEND must be preserved.");
Check(result.AsSpan(start + 4, 4).SequenceEqual("iTXt"u8), "Expected an iTXt metadata chunk.");
Check(Encoding.UTF8.GetString(result, start + 8, length) == "ScanChart\0\0\0\0\0" + json, "Metadata keyword, flags and JSON must round trip.");
Check(BinaryPrimitives.ReadUInt32BigEndian(result.AsSpan(start + length + 8, 4)) == 0x1e825cfa, "CRC must match independent Python binascii reference.");
Console.WriteLine("PASS: JSON metadata, reference CRC and unchanged image chunks.");

var unicode = "{\"reason\":\"\u00e9\"}";
var unicodeResult = PngMetadata.Embed(original, unicode);
var unicodeLength = (int)BinaryPrimitives.ReadUInt32BigEndian(unicodeResult.AsSpan(start, 4));
Check(Encoding.UTF8.GetString(unicodeResult, start + 8, unicodeLength) == "ScanChart\0\0\0\0\0" + unicode, "UTF-8 metadata must round trip.");
Console.WriteLine("PASS: UTF-8 metadata.");

var validPng = (byte[])original.Clone();
var idat = Array.IndexOf(validPng, (byte)'I', 20);
var idatLength = (int)BinaryPrimitives.ReadUInt32BigEndian(validPng.AsSpan(idat - 4, 4));
BinaryPrimitives.WriteUInt32BigEndian(validPng.AsSpan(idat + 4 + idatLength, 4), 0xefa2a75b);
var readable = PngMetadata.Embed(validPng, unicode);
Check(PngMetadata.ReadScanChart(readable) == unicode, "Embedded metadata must be readable.");
try { PngMetadata.ReadScanChart(original); throw new InvalidOperationException("Bad PNG CRC was accepted."); }
catch (InvalidDataException) { }
var corrupted = (byte[])readable.Clone();
corrupted[start + 8 + 14] ^= 1;
try { PngMetadata.ReadScanChart(corrupted); throw new InvalidOperationException("Bad metadata CRC was accepted."); }
catch (InvalidDataException) { }
Console.WriteLine("PASS: PNG metadata reading and CRC validation.");

Reject(original[..^1]);
Reject(original[..^12]);
Reject([1, 2, 3]);
var invalidLength = (byte[])original.Clone();
BinaryPrimitives.WriteUInt32BigEndian(invalidLength.AsSpan(8, 4), uint.MaxValue);
Reject(invalidLength);
Console.WriteLine("PASS: Truncated, missing-end and invalid PNG inputs are rejected.");

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}

static void Reject(byte[] png)
{
    try { PngMetadata.Embed(png, "{}"); }
    catch (InvalidDataException) { return; }
    throw new InvalidOperationException("Invalid PNG input was accepted.");
}
