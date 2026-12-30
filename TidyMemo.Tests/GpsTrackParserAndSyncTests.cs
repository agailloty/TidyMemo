using System;
using TidyMemo.Models;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public class GpsTrackParserAndSyncTests
{
    private const string SampleGpx = """
        <?xml version="1.0" encoding="UTF-8"?>
        <gpx version="1.1" creator="TidyMemoTest" xmlns="http://www.topografix.com/GPX/1/1">
          <trk>
            <name>Paris Morning Walk</name>
            <trkseg>
              <trkpt lat="48.850000" lon="2.290000">
                <ele>30.0</ele>
                <time>2026-06-15T08:00:00Z</time>
              </trkpt>
              <trkpt lat="48.860000" lon="2.300000">
                <ele>50.0</ele>
                <time>2026-06-15T08:10:00Z</time>
              </trkpt>
            </trkseg>
          </trk>
        </gpx>
        """;

    private const string SampleKml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <kml xmlns="http://www.opengis.net/kml/2.2" xmlns:gx="http://www.google.com/kml/ext/2.2">
          <Document>
            <name>Lyon Track</name>
            <Placemark>
              <gx:Track>
                <when>2026-06-15T10:00:00Z</when>
                <when>2026-06-15T10:05:00Z</when>
                <gx:coord>4.8357 45.7640 175</gx:coord>
                <gx:coord>4.8500 45.7700 185</gx:coord>
              </gx:Track>
            </Placemark>
          </Document>
        </kml>
        """;

    private const string SampleNmea = """
        $GPGGA,080000.00,4851.0000,N,00217.4000,E,1,08,0.9,35.5,M,46.9,M,,*47
        $GPRMC,080000.00,A,4851.0000,N,00217.4000,E,0.0,0.0,150626,0.0,E*6A
        $GPGGA,080500.00,4851.6000,N,00218.0000,E,1,08,0.9,42.0,M,46.9,M,,*48
        $GPRMC,080500.00,A,4851.6000,N,00218.0000,E,0.0,0.0,150626,0.0,E*6B
        """;

    [Fact]
    public void ParseGpx_ReadsTrackNameCoordinatesElevationAndTime()
    {
        var parser = new GpsTrackParser();
        var track = parser.ParseContent(SampleGpx, "walk.gpx", ".gpx");

        Assert.Equal("Paris Morning Walk", track.Name);
        Assert.Equal(2, track.Points.Count);
        Assert.Equal(48.85, track.Points[0].Latitude, 5);
        Assert.Equal(30.0, track.Points[0].Altitude);
        Assert.Equal(new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc), track.Points[0].TimestampUtc);
    }

    [Fact]
    public void ParseKml_ReadsGxTrackCoordinatesAndTimestamps()
    {
        var parser = new GpsTrackParser();
        var track = parser.ParseContent(SampleKml, "lyon.kml", ".kml");

        Assert.Equal("Lyon Track", track.Name);
        Assert.Equal(2, track.Points.Count);
        Assert.Equal(45.7640, track.Points[0].Latitude, 4);
        Assert.Equal(4.8357, track.Points[0].Longitude, 4);
        Assert.Equal(175.0, track.Points[0].Altitude);
    }

    [Fact]
    public void ParseNmea_MergesGgaAltitudeIntoRmcFixes()
    {
        var parser = new GpsTrackParser();
        var track = parser.ParseContent(SampleNmea, "logger.nmea", ".nmea");

        Assert.Equal(2, track.Points.Count);
        Assert.InRange(track.Points[0].Latitude, 48.849, 48.851);
        Assert.InRange(track.Points[0].Longitude, 2.289, 2.291);
        Assert.Equal(35.5, track.Points[0].Altitude);
        Assert.Equal(new DateTime(2026, 6, 15, 8, 0, 0, DateTimeKind.Utc), track.Points[0].TimestampUtc);
    }

    [Fact]
    public void Synchronizer_LinearInterpolationWithTimezoneAndClockOffset()
    {
        var parser = new GpsTrackParser();
        var track = parser.ParseContent(SampleGpx, "walk.gpx", ".gpx");
        var sync = new GpsTrackSynchronizer();

        // Photo taken at 10:04:30 in UTC+2, with camera clock 30s slow -> effective UTC is 08:05:00 (exact midpoint!)
        var candidate = new SyncMediaCandidate(
            FilePath: "/photos/IMG_0001.jpg",
            FileName: "IMG_0001.jpg",
            DateTaken: new DateTime(2026, 6, 15, 10, 4, 30),
            DateTakenUtcOffset: null,
            DateTakenIsUtc: false,
            HasExistingGps: false);

        var options = new GpsSyncOptions
        {
            TimeZoneOffsetMinutes = 120,
            CameraClockOffsetSeconds = 30,
            InterpolationMode = GpsInterpolationMode.Linear,
            MaxTimeGapSeconds = 600
        };

        var results = sync.Match(new[] { candidate }, new[] { track }, options);
        var match = Assert.Single(results);

        Assert.Equal(GpsSyncMatchStatus.Interpolated, match.Status);
        Assert.NotNull(match.Coordinate);
        Assert.Equal(48.855, match.Coordinate!.Latitude, 5);
        Assert.Equal(2.295, match.Coordinate.Longitude, 5);
        Assert.Equal(40.0, match.Coordinate.Altitude!.Value, 3);
    }

    [Fact]
    public void Synchronizer_RespectsMaxGapAndSkipExistingGps()
    {
        var parser = new GpsTrackParser();
        var track = parser.ParseContent(SampleGpx, "walk.gpx", ".gpx");
        var sync = new GpsTrackSynchronizer();

        var candidates = new[]
        {
            new SyncMediaCandidate("/p/far.jpg", "far.jpg", new DateTime(2026, 6, 15, 12, 0, 0), null, true, false),
            new SyncMediaCandidate("/p/hasgps.jpg", "hasgps.jpg", new DateTime(2026, 6, 15, 8, 5, 0), null, true, true),
            new SyncMediaCandidate("/p/nodate.jpg", "nodate.jpg", null, null, false, false)
        };

        var options = new GpsSyncOptions
        {
            TimeZoneOffsetMinutes = 0,
            MaxTimeGapSeconds = 300,
            OnlyFilesWithoutGps = true
        };

        var results = sync.Match(candidates, new[] { track }, options);

        Assert.Equal(GpsSyncMatchStatus.OutOfRange, results[0].Status);
        Assert.Equal(GpsSyncMatchStatus.SkippedExistingGps, results[1].Status);
        Assert.Equal(GpsSyncMatchStatus.NoCaptureDate, results[2].Status);
    }
}
