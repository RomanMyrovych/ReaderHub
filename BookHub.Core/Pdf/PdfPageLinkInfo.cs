namespace BookHub.Core.Pdf;

public sealed class PdfPageLinkInfo
{
    // Normalized coordinates on the page: (0.0 .. 1.0), where (0,0) is top-left
    public double NormLeft { get; init; }
    public double NormTop { get; init; }
    public double NormWidth { get; init; }
    public double NormHeight { get; init; }

    public int SourcePage { get; init; }

    // Internal link destination (TargetPage is 1-based)
    public int? TargetPage { get; init; }
    public double? TargetNormX { get; init; }
    public double? TargetNormY { get; init; }

    // External URL link destination
    public string? ExternalUrl { get; init; }
    public bool IsExternal => !string.IsNullOrWhiteSpace(ExternalUrl);

    public string TooltipText => IsExternal
        ? $"🌐 {ExternalUrl}"
        : (TargetPage.HasValue ? $"📄 Сторінка {TargetPage.Value}" : "Посилання");
}
