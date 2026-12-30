using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TidyMemo.Models;

namespace TidyMemo.Services;

public sealed class FavoriteGpsStore
{
    private readonly string _storagePath;

    public FavoriteGpsStore(string? storagePath = null)
    {
        if (!string.IsNullOrWhiteSpace(storagePath))
        {
            _storagePath = storagePath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var folder = Path.Combine(appData, "TidyMemo");
            Directory.CreateDirectory(folder);
            _storagePath = Path.Combine(folder, "gps-favorites.json");
        }
    }

    public string StoragePath => _storagePath;

    public List<FavoriteGpsLocation> Load()
    {
        if (!File.Exists(_storagePath))
            return new List<FavoriteGpsLocation>();

        try
        {
            var json = File.ReadAllText(_storagePath);
            return JsonSerializer.Deserialize(json, FavoriteGpsJsonContext.Default.ListFavoriteGpsLocation)
                   ?? new List<FavoriteGpsLocation>();
        }
        catch
        {
            return new List<FavoriteGpsLocation>();
        }
    }

    public void Save(IEnumerable<FavoriteGpsLocation> favorites)
    {
        var dir = Path.GetDirectoryName(_storagePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var list = favorites.ToList();
        var json = JsonSerializer.Serialize(list, FavoriteGpsJsonContext.Default.ListFavoriteGpsLocation);
        File.WriteAllText(_storagePath, json);
    }

    public void ExportToFile(string path, IEnumerable<FavoriteGpsLocation> favorites)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var list = favorites.ToList();
        var json = JsonSerializer.Serialize(list, FavoriteGpsJsonContext.Default.ListFavoriteGpsLocation);
        File.WriteAllText(path, json);
    }

    public List<FavoriteGpsLocation> ImportFromFile(string path)
    {
        var json = File.ReadAllText(path);
        var imported = JsonSerializer.Deserialize(json, FavoriteGpsJsonContext.Default.ListFavoriteGpsLocation)
                       ?? new List<FavoriteGpsLocation>();

        foreach (var fav in imported)
        {
            if (string.IsNullOrWhiteSpace(fav.Id))
                fav.Id = Guid.NewGuid().ToString("N");
        }

        return imported;
    }
}
