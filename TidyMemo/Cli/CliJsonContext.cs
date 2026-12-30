using System.Collections.Generic;
using System.Text.Json.Serialization;
using TidyMemo.Models;

namespace TidyMemo.Cli;

public sealed record CliRenameItemDto(
    string SourcePath,
    string DestinationPath,
    string OldFilename,
    string NewFilename,
    bool IsDisambiguated,
    bool Applied);

public sealed record CliRenameReportDto(
    bool DryRun,
    int TotalFiles,
    int RenamedFiles,
    int SkippedUnchanged,
    int DisambiguatedFiles,
    IReadOnlyList<CliRenameItemDto> Items);

public sealed record CliPatternDto(string Name, string Description, bool IsCustomDateFormat);

public sealed record CliExifTokenDto(string TagName, string Token);

public sealed record CliExifInspectItemDto(
    string FilePath,
    string MediaKind,
    string? DateTaken,
    double? Latitude,
    double? Longitude,
    double? Altitude,
    double? Direction,
    string LocationSummary,
    string Camera,
    string Lens,
    string Exposure,
    string Dimensions,
    long FileSizeBytes,
    string Title,
    string Description,
    string Artist,
    string Copyright,
    string Keywords,
    int? Rating,
    IReadOnlyList<ExifTagEntry> Tags);

public sealed record CliExifWriteItemDto(string FilePath, bool Success, string Message);

public sealed record CliExifWriteReportDto(
    bool DryRun,
    int TotalFiles,
    int Succeeded,
    int Failed,
    IReadOnlyList<CliExifWriteItemDto> Results);

public sealed record CliTrackSyncItemDto(
    string FilePath,
    string Status,
    double? Latitude,
    double? Longitude,
    double? Altitude,
    double? TimeDeltaSeconds,
    string Message);

public sealed record CliTrackSyncReportDto(
    bool DryRun,
    int TotalFiles,
    int Matched,
    int Written,
    int Failed,
    IReadOnlyList<CliTrackSyncItemDto> Items);

public sealed record CliVideoPresetDto(
    string Slug,
    string Name,
    string Description,
    int Crf,
    string FfmpegPreset,
    bool UseEncoderDefaults,
    string? ScaleFilter);

public sealed record CliVideoPresetsReportDto(
    IReadOnlyList<CliVideoPresetDto> Presets,
    IReadOnlyList<string> Codecs,
    IReadOnlyList<string> OutputFormats,
    IReadOnlyList<int> GifWidths,
    IReadOnlyList<int> GifFrameRates);

public sealed record CliVideoJobResultDto(
    string InputPath,
    string OutputPath,
    bool Success,
    long InputSize,
    long OutputSize,
    string? ErrorMessage);

public sealed record CliVideoBatchReportDto(
    bool DryRun,
    string Operation,
    int TotalFiles,
    int Succeeded,
    int Failed,
    IReadOnlyList<CliVideoJobResultDto> Results);

public sealed record CliTransitionDto(string Id, string DisplayName, string Category, string Description);
public sealed record CliMotionDto(string Id, string DisplayName, string Category, string Description);

public sealed record CliSlideshowResultDto(
    bool DryRun,
    bool Success,
    string? OutputFile,
    string? ProjectFile,
    int ImageCount,
    string? ErrorMessage);

public sealed record CliConfigDto(
    string Language,
    string ThemeVariant,
    string FfmpegPath,
    bool IsFfmpegConfigured,
    string ExifToolPath,
    bool IsExifToolConfigured,
    string ExifToolCacheDirectory,
    bool ExifToolCreateBackups,
    bool ExifToolPreserveModifyDate,
    string OutputSubfolderName,
    bool IsVideoCompressionEnabled);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CliRenameReportDto))]
[JsonSerializable(typeof(List<CliPatternDto>))]
[JsonSerializable(typeof(List<CliExifTokenDto>))]
[JsonSerializable(typeof(List<CliExifInspectItemDto>))]
[JsonSerializable(typeof(CliExifWriteReportDto))]
[JsonSerializable(typeof(CliTrackSyncReportDto))]
[JsonSerializable(typeof(List<FavoriteGpsLocation>))]
[JsonSerializable(typeof(FavoriteGpsLocation))]
[JsonSerializable(typeof(CliVideoPresetsReportDto))]
[JsonSerializable(typeof(CliVideoBatchReportDto))]
[JsonSerializable(typeof(List<CliTransitionDto>))]
[JsonSerializable(typeof(List<CliMotionDto>))]
[JsonSerializable(typeof(CliSlideshowResultDto))]
[JsonSerializable(typeof(CliConfigDto))]
internal partial class CliJsonContext : JsonSerializerContext
{
}
