using System;
using TidyMemo.Models;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public class ExifToolServiceTests
{
    [Fact]
    public void BuildWriteArgLines_Photo_EmitsExifGpsXmpAndIptcTags()
    {
        var request = new MediaMetadataWriteRequest
        {
            FilePath = "/photos/éiffel.jpg",
            MediaKind = MediaKind.Photo,
            UpdateGps = true,
            Gps = new GpsCoordinate(-33.8688, -151.2093, -12.5, 95.0),
            UpdateLocation = true,
            Location = new GpsLocationInfo
            {
                Sublocation = "Harbour",
                City = "Sydney",
                State = "NSW",
                Country = "Australia",
                CountryCode = "AUS"
            },
            UpdateDateTaken = true,
            DateTaken = new DateTime(2026, 7, 1, 14, 30, 0),
            CustomTags = new[]
            {
                new CustomTagEdit { TagName = "EXIF:UserComment", Value = "Nice shot" },
                new CustomTagEdit { TagName = "bad tag with spaces", Value = "ignored" }
            }
        };

        var args = ExifToolService.BuildWriteArgLines(
            request,
            new ExifToolWriteOptions { CreateBackups = false, PreserveFileModifyDate = true });

        Assert.Contains("-overwrite_original", args);
        Assert.Contains("-P", args);
        Assert.Contains("-GPSLatitude=33.86880000", args);
        Assert.Contains("-GPSLatitudeRef=S", args);
        Assert.Contains("-GPSLongitude=151.20930000", args);
        Assert.Contains("-GPSLongitudeRef=W", args);
        Assert.Contains("-GPSAltitude=12.50", args);
        Assert.Contains("-GPSAltitudeRef=1", args);
        Assert.Contains("-GPSImgDirection=95.00", args);
        Assert.Contains("-IPTC:City=Sydney", args);
        Assert.Contains("-XMP-photoshop:Country=Australia", args);
        Assert.Contains("-DateTimeOriginal=2026:07:01 14:30:00", args);
        Assert.Contains("-EXIF:UserComment=Nice shot", args);
        Assert.DoesNotContain(args, a => a.Contains("bad tag"));
        Assert.Equal("/photos/éiffel.jpg", args[^1]);
    }

    [Fact]
    public void BuildWriteArgLines_Video_EmitsQuickTimeAndXmpGpsTags()
    {
        var request = new MediaMetadataWriteRequest
        {
            FilePath = "/videos/clip.mp4",
            MediaKind = MediaKind.Video,
            UpdateGps = true,
            Gps = new GpsCoordinate(48.85837, 2.294481, 42.0)
        };

        var args = ExifToolService.BuildWriteArgLines(
            request,
            new ExifToolWriteOptions { CreateBackups = true, PreserveFileModifyDate = false });

        Assert.DoesNotContain("-overwrite_original", args);
        Assert.DoesNotContain("-P", args);
        Assert.Contains("-api", args);
        Assert.Contains("LargeFileSupport=1", args);
        Assert.Contains("-Keys:GPSCoordinates=48.858370, 2.294481, 42.00", args);
        Assert.Contains("-UserData:GPSCoordinates=48.858370, 2.294481, 42.00", args);
        Assert.Contains("-XMP:GPSLatitude=48.85837000", args);
        Assert.Contains("-XMP:GPSLongitude=2.29448100", args);
        Assert.Contains("-XMP:GPSAltitude=42.00", args);
    }

    [Fact]
    public void ParseExifToolJson_ParsesPhotoAndVideoMetadata()
    {
        const string json = """
        [
          {
            "SourceFile": "/tmp/photo.jpg",
            "Composite:GPSLatitude": 48.85837,
            "Composite:GPSLongitude": 2.294481,
            "Composite:GPSAltitude": 35.2,
            "ExifIFD:DateTimeOriginal": "2026:06:15 10:15:00",
            "ExifIFD:OffsetTimeOriginal": "+02:00",
            "IFD0:Make": "Canon",
            "IFD0:Model": "EOS R6",
            "XMP-photoshop:City": "Paris",
            "XMP-photoshop:Country": "France",
            "XMP-dc:Subject": ["travel", "architecture"]
          },
          {
            "SourceFile": "/tmp/clip.mp4",
            "Keys:GPSCoordinates": "45.764043 4.835659 175",
            "QuickTime:CreateDate": "2026:06:15 08:20:00",
            "QuickTime:ImageWidth": 1920,
            "QuickTime:ImageHeight": 1080
          }
        ]
        """;

        var snapshots = ExifToolService.ParseExifToolJson(json);
        Assert.Equal(2, snapshots.Count);

        var photo = snapshots[0];
        Assert.Equal(MediaKind.Photo, photo.MediaKind);
        Assert.NotNull(photo.Gps);
        Assert.Equal(48.85837, photo.Gps!.Latitude, 5);
        Assert.Equal(35.2, photo.Gps.Altitude!.Value, 1);
        Assert.Equal(TimeSpan.FromHours(2), photo.DateTakenUtcOffset);
        Assert.Equal("Paris", photo.Location.City);
        Assert.Equal("travel, architecture", photo.Keywords);

        var video = snapshots[1];
        Assert.Equal(MediaKind.Video, video.MediaKind);
        Assert.NotNull(video.Gps);
        Assert.Equal(45.764043, video.Gps!.Latitude, 5);
        Assert.Equal(175, video.Gps.Altitude!.Value, 1);
        Assert.True(video.DateTakenIsUtc);
        Assert.Equal("1920 × 1080", video.Dimensions);
    }
}
