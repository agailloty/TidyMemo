using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TidyMemo.Models;

public sealed class ExifToolManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("tool")]
    public string Tool { get; set; } = "exiftool";

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("homepage")]
    public string Homepage { get; set; } = string.Empty;

    [JsonPropertyName("checksumSource")]
    public string ChecksumSource { get; set; } = string.Empty;

    [JsonPropertyName("license")]
    public string License { get; set; } = string.Empty;

    [JsonPropertyName("platforms")]
    public Dictionary<string, ExifToolPlatformAsset> Platforms { get; set; } = new();
}

public sealed class ExifToolPlatformAsset
{
    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("archiveType")]
    public string ArchiveType { get; set; } = string.Empty;

    [JsonPropertyName("archiveName")]
    public string ArchiveName { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("executableRelativePath")]
    public string ExecutableRelativePath { get; set; } = string.Empty;

    [JsonPropertyName("renameExecutableFrom")]
    public string? RenameExecutableFrom { get; set; }

    [JsonPropertyName("urls")]
    public List<string> Urls { get; set; } = new();
}

[JsonSerializable(typeof(ExifToolManifest))]
internal partial class ExifToolManifestJsonContext : JsonSerializerContext
{
}
