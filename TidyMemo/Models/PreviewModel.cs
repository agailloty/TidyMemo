using System.IO;
using TidyMemo.Services;

namespace TidyMemo.Models;

public class PreviewModel
{
    public string? FolderPath { get; set; }
    public string? OldFilename { get; set; }
    public string? NewFilename { get; set; }
    public string? Extension { get; set; }
    public string? DestinationFolderPath { get; set; }
    public bool IsDisambiguated { get; set; }
    public string? DisambiguationSuffix { get; set; }
    public string SourcePath => Path.Combine(FolderPath ?? string.Empty, OldFilename ?? string.Empty);
    public string NewNameWithExtension => $"{NewFilename}{Extension}";
    public string DestinationPath => Path.Combine(DestinationFolderPath ?? FolderPath ?? string.Empty, NewNameWithExtension);
    public string StatusLabel => IsDisambiguated
        ? LocalizationService.Instance.Format("Images.StatusDisambiguated", DisambiguationSuffix ?? string.Empty)
        : LocalizationService.Instance.Get("Images.StatusReady");
}
