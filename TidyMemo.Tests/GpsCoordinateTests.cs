using TidyMemo.Models;
using Xunit;

namespace TidyMemo.Tests;

public class GpsCoordinateTests
{
    [Theory]
    [InlineData("48.858370, 2.294481", 48.858370, 2.294481)]
    [InlineData("-33.8688 151.2093", -33.8688, 151.2093)]
    [InlineData("48.858370 N, 2.294481 E", 48.858370, 2.294481)]
    [InlineData("33.8688 S, 151.2093 E", -33.8688, 151.2093)]
    [InlineData("48°51'30.1\"N 2°17'40.1\"E", 48.858361, 2.294472)]
    [InlineData("https://www.google.com/maps/@48.85837,2.294481,17z", 48.85837, 2.294481)]
    [InlineData("https://maps.google.com/?q=45.764043,4.835659", 45.764043, 4.835659)]
    public void TryParsePair_SupportsMultipleFormats(string input, double expectedLat, double expectedLon)
    {
        var ok = GpsCoordinate.TryParsePair(input, out var lat, out var lon);

        Assert.True(ok);
        Assert.InRange(lat, expectedLat - 0.0005, expectedLat + 0.0005);
        Assert.InRange(lon, expectedLon - 0.0005, expectedLon + 0.0005);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not coordinates")]
    [InlineData("95.0, 2.0")]
    [InlineData("48.0, 200.0")]
    public void TryParsePair_RejectsInvalidInputs(string input)
    {
        Assert.False(GpsCoordinate.TryParsePair(input, out _, out _));
    }

    [Fact]
    public void FormatDms_FormatsHemispheresProperly()
    {
        var coord = new GpsCoordinate(48.85837, -2.294481);
        var dms = coord.FormatDms();
        Assert.Contains("N", dms);
        Assert.Contains("W", dms);
    }

    [Fact]
    public void DistanceMeters_ComputesReasonableParisToLyonDistance()
    {
        var meters = GpsCoordinate.DistanceMeters(48.8566, 2.3522, 45.7640, 4.8357);
        Assert.InRange(meters / 1000.0, 385, 405);
    }
}
