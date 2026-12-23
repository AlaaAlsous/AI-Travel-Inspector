using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AI_Travel_Inspector.Services;

public class LocalDocumentAnalysisService : IDocumentAnalysisService
{
    private const int MinTextCharactersPerPage = 20;

    // Cloudflare drops requests that take longer than 100 seconds.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly string _languages = Environment.GetEnvironmentVariable("OCR_LANGUAGES") ?? "eng+swe";

    public async Task<DocumentTextResult> ExtractTextAsync(Stream fileStream, string extension)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var token = cancellation.Token;
        var directory = Directory.CreateTempSubdirectory("travel-");

        try
        {
            var filePath = Path.Combine(directory.FullName, "document" + extension);
            await using (var file = File.Create(filePath))
                await fileStream.CopyToAsync(file, token);

            await _lock.WaitAsync(token);
            try
            {
                return extension == ".pdf"
                    ? await ReadPdfAsync(filePath, directory.FullName, token)
                    : await ReadImageAsync(filePath, token);
            }
            finally { _lock.Release(); }
        }
        catch (OperationCanceledException ex)
        {
            throw new InvalidOperationException("Reading the document took too long.", ex);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private async Task<DocumentTextResult> ReadPdfAsync(string filePath, string directory, CancellationToken token)
    {
        var output = await RunAsync("pdftotext", token, "-layout", "-enc", "UTF-8", filePath, "-");
        var pages = SplitPages(output);

        for (var i = 0; i < pages.Count; i++)
        {
            if (pages[i].Count(char.IsLetterOrDigit) >= MinTextCharactersPerPage)
                continue;

            var pageNumber = (i + 1).ToString();
            var imagePath = Path.Combine(directory, "page");
            await RunAsync("pdftoppm", token,
                "-f", pageNumber, "-l", pageNumber, "-scale-to", "2600", "-gray", "-png", "-singlefile",
                filePath, imagePath);

            pages[i] = await RunOcrAsync(imagePath + ".png", token);
        }

        return CreateResult(pages);
    }

    private async Task<DocumentTextResult> ReadImageAsync(string filePath, CancellationToken token)
        => CreateResult(SplitPages(await RunOcrAsync(filePath, token)));

    private Task<string> RunOcrAsync(string imagePath, CancellationToken token)
        => RunAsync("tesseract", token, imagePath, "stdout", "-l", _languages, "--psm", "1");

    private static List<string> SplitPages(string output)
    {
        var pages = output.Split('\f').ToList();
        if (pages.Count > 1 && string.IsNullOrWhiteSpace(pages[^1]))
            pages.RemoveAt(pages.Count - 1);
        return pages;
    }

    private static DocumentTextResult CreateResult(List<string> pages)
    {
        var text = string.Join("\n\n", pages.Select(page => page.Replace("\f", "").Trim()));
        text = Regex.Replace(text, @"[ \t]{3,}", "  ");
        text = Regex.Replace(text, @"(\r?\n\s*){3,}", "\n\n");
        return new DocumentTextResult(text.Trim(), pages.Count);
    }

    private static async Task<string> RunAsync(string program, CancellationToken token, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(program, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        using var process = StartProcess(startInfo);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(token);
            var error = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);

            if (process.ExitCode != 0)
                throw new InvalidOperationException($"{program} failed: {await error}");

            return await output;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
    }

    private static Process StartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException($"{startInfo.FileName} could not be started.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"{startInfo.FileName} is not installed. Install it, run the app with Docker, or set DOCUMENT_ENDPOINT and DOCUMENT_KEY.",
                ex);
        }
    }
}
