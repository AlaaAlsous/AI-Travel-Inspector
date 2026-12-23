namespace AI_Travel_Inspector.Services;

public interface IDocumentAnalysisService
{
    Task<DocumentTextResult> ExtractTextAsync(Stream fileStream, string extension);
}

public record DocumentTextResult(string Text, int PageCount);
