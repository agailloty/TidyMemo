using System;
using System.IO;
using TidyMemo.Models;
using TidyMemo.Services;
using Xunit;

namespace TidyMemo.Tests;

public class FavoriteGpsStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"tidymemo-fav-{Guid.NewGuid():N}");

    public FavoriteGpsStoreTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void SaveLoadExportImport_RoundTripsFavorites()
    {
        var storePath = Path.Combine(_tempDir, "gps-favorites.json");
        var store = new FavoriteGpsStore(storePath);

        var favorites = new[]
        {
            new FavoriteGpsLocation
            {
                Name = "Tour Eiffel",
                Category = "Paris",
                Latitude = 48.85837,
                Longitude = 2.294481,
                Altitude = 35,
                Sublocation = "Champ de Mars",
                City = "Paris",
                Country = "France",
                CountryCode = "FRA"
            }
        };

        store.Save(favorites);
        var loaded = store.Load();
        var item = Assert.Single(loaded);
        Assert.Equal("Tour Eiffel", item.Name);
        Assert.Equal(48.85837, item.Latitude, 5);
        Assert.Equal("Paris", item.City);

        var exportPath = Path.Combine(_tempDir, "exported.json");
        store.ExportToFile(exportPath, loaded);
        var imported = store.ImportFromFile(exportPath);
        Assert.Single(imported);
        Assert.Equal("FRA", imported[0].CountryCode);
    }
}
