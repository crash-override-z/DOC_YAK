using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Diagnostics;
using System.Globalization;

string receiptsPath = Path.GetFullPath(
    args.Length > 0 ? args[0] : "Sample_pdf.pdf");

if (!Directory.Exists(receiptsPath) && !File.Exists(receiptsPath))
{
    Console.Error.WriteLine($"Could not find '{receiptsPath}'.");
    Environment.ExitCode = 1;
    return;
}

string[] inputPaths = Directory.Exists(receiptsPath)
    ? Directory.EnumerateFiles(receiptsPath)
        .Where(path => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        .Where(path => !Path.GetFileNameWithoutExtension(path)
            .EndsWith("-cropped", StringComparison.OrdinalIgnoreCase))
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .ToArray()
    : Path.GetExtension(receiptsPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
        && !Path.GetFileNameWithoutExtension(receiptsPath)
            .EndsWith("-cropped", StringComparison.OrdinalIgnoreCase)
            ? [receiptsPath]
            : [];

if (inputPaths.Length == 0)
{
    Console.Error.WriteLine($"No uncropped PDF receipts found in '{receiptsPath}'.");
    Environment.ExitCode = 1;
    return;
}

int succeeded = 0;
int failed = 0;

foreach (string inputPath in inputPaths)
{
    string outputPath = Path.Combine(
        Path.GetDirectoryName(inputPath)!,
        $"{Path.GetFileNameWithoutExtension(inputPath)}-cropped.pdf");

    try
    {
        CropPdf(inputPath, outputPath);
        succeeded++;
    }
    catch (Exception exception) when (
        exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or ArgumentException
            or System.ComponentModel.Win32Exception
            or SixLabors.ImageSharp.UnknownImageFormatException)
    {
        Console.Error.WriteLine($"Failed to crop '{inputPath}': {exception.Message}");
        failed++;
    }
}

Console.WriteLine($"Finished: {succeeded} cropped, {failed} failed.");
if (failed > 0)
{
    Environment.ExitCode = 1;
}

static void CropPdf(string inputPath, string outputPath)
{
    if (!IsPdf(inputPath))
    {
        throw new InvalidDataException("The file does not contain a PDF.");
    }

    string? temporaryPng = null;
    string? temporaryOutputPng = null;

    try
    {
        temporaryPng = RenderPdfWithSips(inputPath);
        using Image<Rgba32> image = Image.Load<Rgba32>(temporaryPng);
        Console.WriteLine($"Cropping '{Path.GetFileName(inputPath)}' ({image.Width}x{image.Height})");

        Rectangle cropBox = FindContentBounds(image);
        image.Mutate(ctx => ctx.Crop(cropBox));

        temporaryOutputPng = Path.Combine(
            Path.GetTempPath(),
            $"HelloFresh-{Guid.NewGuid():N}.png");
        image.SaveAsPng(temporaryOutputPng);
        int outputDpi = (int)Math.Round(image.Width * 25.4 / 80);
        string dpiValue = outputDpi.ToString(CultureInfo.InvariantCulture);
        RunSips(
            "-s", "dpiWidth", dpiValue,
            "-s", "dpiHeight", dpiValue,
            temporaryOutputPng);
        RunSips("-s", "format", "pdf", temporaryOutputPng, "--out", outputPath);
        Console.WriteLine($"Saved -> {outputPath} ({image.Width}x{image.Height})");
    }
    finally
    {
        if (temporaryPng is not null)
        {
            File.Delete(temporaryPng);
        }

        if (temporaryOutputPng is not null)
        {
            File.Delete(temporaryOutputPng);
        }
    }
}

static bool IsPdf(string path)
{
    using FileStream stream = File.OpenRead(path);
    Span<byte> header = stackalloc byte[5];
    int bytesRead = stream.Read(header);
    return bytesRead == 5 && header.SequenceEqual("%PDF-"u8);
}

static Rectangle FindContentBounds(Image<Rgba32> image)
{
    const byte backgroundThreshold = 230;
    int minX = image.Width;
    int minY = image.Height;
    int maxX = -1;
    int maxY = -1;

    image.ProcessPixelRows(accessor =>
    {
        for (int y = 0; y < accessor.Height; y++)
        {
            Span<Rgba32> row = accessor.GetRowSpan(y);
            for (int x = 0; x < row.Length; x++)
            {
                Rgba32 pixel = row[x];
                if (pixel.R >= backgroundThreshold
                    && pixel.G >= backgroundThreshold
                    && pixel.B >= backgroundThreshold)
                {
                    continue;
                }

                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
        }
    });

    if (maxX < minX || maxY < minY)
    {
        throw new InvalidOperationException("No printable content was found to crop.");
    }

    int horizontalPadding = Math.Max(4, (maxX - minX + 1) / 100);
    int verticalPadding = Math.Max(4, (maxY - minY + 1) / 100);
    int left = Math.Max(0, minX - horizontalPadding);
    int top = Math.Max(0, minY - verticalPadding);
    int right = Math.Min(image.Width, maxX + horizontalPadding + 1);
    int bottom = Math.Min(image.Height, maxY + verticalPadding + 1);

    return new Rectangle(left, top, right - left, bottom - top);
}

static string RenderPdfWithSips(string pdfPath)
{
    string outputPath = Path.Combine(
        Path.GetTempPath(),
        $"HelloFresh-{Guid.NewGuid():N}.png");

    try
    {
        RunSips("-s", "format", "png", pdfPath, "--out", outputPath);
        return outputPath;
    }
    catch
    {
        File.Delete(outputPath);
        throw;
    }
}

static void RunSips(params string[] arguments)
{
    var startInfo = new ProcessStartInfo
    {
        FileName = "/usr/bin/sips",
        RedirectStandardError = true,
        UseShellExecute = false
    };

    foreach (string argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    using Process process = Process.Start(startInfo)
        ?? throw new InvalidOperationException("Could not start macOS sips.");
    string error = process.StandardError.ReadToEnd();
    process.WaitForExit();

    if (process.ExitCode != 0)
    {
        throw new InvalidOperationException(
            $"Could not convert the PDF with sips: {error.Trim()}");
    }
}