using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using TidyMemo.Views.Resources;

namespace TidyMemo.Services;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed class LocalizationService : INotifyPropertyChanged
{
    private IResourceProvider? _activeDictionary;
    private string _configuredLanguage = "auto";
    private string _resolvedLanguage = "en";

    public static LocalizationService Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public string ConfiguredLanguage => _configuredLanguage;
    public string ResolvedLanguage => _resolvedLanguage;
    public bool IsFrench => _resolvedLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<LanguageOption> SupportedLanguages => new[]
    {
        new LanguageOption("auto", IsFrench ? "Système (Auto)" : "System (Auto)"),
        new LanguageOption("fr", "Français"),
        new LanguageOption("en", "English")
    };

    private LocalizationService()
    {
        _resolvedLanguage = ResolveLanguageCode("auto");
    }

    public static string ResolveLanguageCode(string? configured)
    {
        if (string.Equals(configured, "fr", StringComparison.OrdinalIgnoreCase))
            return "fr";
        if (string.Equals(configured, "en", StringComparison.OrdinalIgnoreCase))
            return "en";

        var osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(osLang, "fr", StringComparison.OrdinalIgnoreCase) ? "fr" : "en";
    }

    public void ApplyLanguage(string? languageCode)
    {
        var normalized = string.IsNullOrWhiteSpace(languageCode) ? "auto" : languageCode.Trim().ToLowerInvariant();
        if (normalized is not ("auto" or "fr" or "en"))
            normalized = "auto";

        var resolved = ResolveLanguageCode(normalized);
        _configuredLanguage = normalized;
        _resolvedLanguage = resolved;

        if (Application.Current is { } app)
        {
            IResourceProvider newDict = resolved == "fr" ? new LangFr() : new LangEn();
            var merged = app.Resources.MergedDictionaries;
            if (_activeDictionary is not null)
                merged.Remove(_activeDictionary);
            merged.Add(newDict);
            _activeDictionary = newDict;
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key)
    {
        if (Application.Current is { } app &&
            app.Resources.TryGetResource(key, app.ActualThemeVariant, out var value) &&
            value is string text)
        {
            return text;
        }

        var fallback = IsFrench ? FrenchFallback : EnglishFallback;
        if (fallback.TryGetValue(key, out var localized))
            return localized;
        if (EnglishFallback.TryGetValue(key, out var enFallback))
            return enFallback;
        return key;
    }

    public string Format(string key, params object[] args) =>
        string.Format(IsFrench ? CultureInfo.GetCultureInfo("fr-FR") : CultureInfo.InvariantCulture, Get(key), args);

    // Strongly-typed properties for NativeMenu (which is not a StyledElement and cannot use DynamicResource)
    public string MenuFile => Get("Menu.File").Replace("_", string.Empty);
    public string MenuAddFolder => Get("Menu.File.AddFolder");
    public string MenuAddFiles => Get("Menu.File.AddFiles");
    public string MenuNewSlideshow => Get("Menu.File.NewSlideshow");
    public string MenuOpenSlideshow => Get("Menu.File.OpenSlideshow");
    public string MenuSave => Get("Menu.File.Save");
    public string MenuSaveAs => Get("Menu.File.SaveAs");
    public string MenuPreferences => Get("Menu.File.Preferences");
    public string MenuEdit => Get("Menu.Edit").Replace("_", string.Empty);
    public string MenuSelectAll => Get("Menu.Edit.SelectAll");
    public string MenuSelectNoGps => Get("Menu.Edit.SelectNoGps");
    public string MenuClearSelection => Get("Menu.Edit.ClearSelection");
    public string MenuCopyGps => Get("Menu.Edit.CopyGps");
    public string MenuPasteGps => Get("Menu.Edit.PasteGps");
    public string MenuRemoveGps => Get("Menu.Edit.RemoveGps");
    public string MenuDiscardExif => Get("Menu.Edit.DiscardExif");
    public string MenuResetWorkspace => Get("Menu.Edit.ResetWorkspace");
    public string MenuWorkspace => Get("Menu.Workspace").Replace("_", string.Empty);
    public string MenuHome => Get("Menu.Workspace.Home");
    public string MenuImages => Get("Menu.Workspace.Images");
    public string MenuExifGps => Get("Menu.Workspace.ExifGps");
    public string MenuVideos => Get("Menu.Workspace.Videos");
    public string MenuSlideTune => Get("Menu.Workspace.SlideTune");
    public string MenuView => Get("Menu.View").Replace("_", string.Empty);
    public string MenuToggleLeft => Get("Menu.View.ToggleLeft");
    public string MenuToggleTimeline => Get("Menu.View.ToggleTimeline");
    public string MenuToggleInspector => Get("Menu.View.ToggleInspector");
    public string MenuFitMap => Get("Menu.View.FitMap");
    public string MenuCenterActive => Get("Menu.View.CenterActive");
    public string MenuThemeDark => Get("Menu.View.ThemeDark");
    public string MenuThemeLight => Get("Menu.View.ThemeLight");
    public string MenuTools => Get("Menu.Tools").Replace("_", string.Empty);
    public string MenuExifExplorer => Get("Menu.Tools.ExifExplorer");
    public string MenuLoadTrack => Get("Menu.Tools.LoadTrack");
    public string MenuImportFavs => Get("Menu.Tools.ImportFavs");
    public string MenuExportFavs => Get("Menu.Tools.ExportFavs");
    public string MenuDetectExifTool => Get("Menu.Tools.DetectExifTool");
    public string MenuDownloadExifTool => Get("Menu.Tools.DownloadExifTool");
    public string MenuDownloadFfmpeg => Get("Menu.Tools.DownloadFfmpeg");
    public string MenuCopyCli => Get("Menu.Tools.CopyCli");
    public string MenuHelp => Get("Menu.Help").Replace("_", string.Empty);
    public string MenuCliRef => Get("Menu.Help.CliRef");
    public string MenuShortcuts => Get("Menu.Help.Shortcuts");
    public string MenuAbout => Get("Menu.Help.About");

    // Headless / ViewModel fallback strings (no em-dashes anywhere)
    private static readonly Dictionary<string, string> EnglishFallback = new(StringComparer.Ordinal)
    {
        ["Status.Ready"] = "Ready",
        ["Status.NothingToSave"] = "Nothing to save in this workspace.",
        ["Status.CliCopied"] = "CLI command copied: {0}",
        ["Status.Copied"] = "Copied: {0}",
        ["Status.AddFolderForExif"] = "Add a photo folder first to inspect EXIF metadata.",
        ["Status.RenamedCount"] = "{0} photo(s) renamed successfully.",
        ["Status.ImagesReset"] = "Media workspace reset.",
        ["Window.Title.Home"] = "TidyMemo | Home",
        ["Window.Title.Images"] = "TidyMemo | Media & Renaming",
        ["Window.Title.ExifGps"] = "TidyMemo | EXIF & GPS",
        ["Window.Title.Videos"] = "TidyMemo | Videos",
        ["Window.Title.SlideTune"] = "TidyMemo | SlideTune",
        ["Window.Title.SlideTuneProject"] = "TidyMemo | SlideTune | {0}",
        ["Images.DateType.Creation"] = "Creation date",
        ["Images.DateType.PhotoTaken"] = "Photo taken date (EXIF)",
        ["Images.DateType.Modification"] = "Modification date",
        ["Images.RenameBtn"] = "Rename",
        ["Images.RenameBtnCount"] = "Rename ({0})",
        ["Images.SummaryEmpty"] = "No files loaded · No overwrites",
        ["Images.SummaryCount"] = "{0} file(s) · {1} duplicate(s) avoided · No overwrites",
        ["Images.StatusReady"] = "Ready",
        ["Images.StatusDisambiguated"] = "{0} (Duplicate avoided)",
        ["Exif.SaveBtn"] = "Save",
        ["Exif.SaveBtnCount"] = "Save ({0})",
        ["Exif.TargetNone"] = "No target selected",
        ["Exif.TargetSingle"] = "Target: {0}",
        ["Exif.TargetMulti"] = "Targets: {0} files",
        ["Exif.ClickMap"] = "Click map to place marker",
        ["Exif.StatusInitial"] = "Add a folder or photo/video files to inspect and edit EXIF & GPS metadata.",
        ["Exif.TrackInitial"] = "No GPS track loaded. Load a .gpx, .kml or .nmea file to synchronize.",
        ["Video.Action.Compress"] = "▶ Compress",
        ["Video.Action.CompressCount"] = "▶ Run batch ({0})",
        ["Video.Action.SpeedUp"] = "▶ Speed up",
        ["Video.Action.Convert"] = "▶ Convert",
        ["Video.Action.ExportGif"] = "▶ Export GIF",
        ["Video.Action.SpeedGif"] = "▶ Speed up + GIF",
        ["Video.QueueEmpty"] = "No videos in queue. Add files or a folder.",
        ["Video.QueueReady"] = "{0} video(s) queued · Ready",
        ["Video.QueueStats"] = "{0} video(s) · {1} done · -{2:F0}% ({3:F1} MB saved)",
        ["Video.DoneOk"] = "Done: {0} file(s) processed out of {1}",
        ["Video.DoneErrors"] = "Done: {0} processed, {1} error(s) out of {2}",
        ["Video.Job.Queued"] = "Queued",
        ["Video.Job.Processing"] = "Encoding...",
        ["Video.Job.Done"] = "Done",
        ["Video.Job.DoneWithReduction"] = "Done · {0}",
        ["Video.Job.Failed"] = "Error",
        ["Video.Job.Skipped"] = "Skipped",
        ["Video.Job.Cancelled"] = "Cancelled",
        ["Video.Op.Compress.Name"] = "Compress",
        ["Video.Op.Compress.Desc"] = "Reduce file size while controlling quality.",
        ["Video.Op.SpeedUp.Name"] = "Speed up",
        ["Video.Op.SpeedUp.Desc"] = "Create a faster MP4 video and preserve audio when present.",
        ["Video.Op.Convert.Name"] = "Convert format",
        ["Video.Op.Convert.Desc"] = "Convert to MP4, MKV, MOV, WebM or AVI.",
        ["Video.Op.Gif.Name"] = "Export as GIF",
        ["Video.Op.Gif.Desc"] = "Create an optimized animated GIF from an existing video.",
        ["Video.Op.SpeedGif.Name"] = "Speed up and export GIF",
        ["Video.Op.SpeedGif.Desc"] = "Accelerate the source while generating the GIF.",
        ["Video.Codec.Default.Name"] = "According to preset (default)",
        ["Video.Codec.Default.Desc"] = "Preserves the current behavior of existing presets",
        ["Video.Codec.H264.Name"] = "H.264 (AVC)",
        ["Video.Codec.H264.Desc"] = "Broad compatibility",
        ["Video.Codec.H265.Name"] = "H.265 (HEVC)",
        ["Video.Codec.H265.Desc"] = "Smaller files, slower encoding, newer-device compatibility",
        ["Slide.Position"] = "Slide {0} / {1}",
        ["Slide.MotionStatic"] = "Static",
        ["Slide.MotionRandom"] = "Random motion ({0})",
        ["Slide.TransitionCut"] = "Hard cut",
        ["Slide.AudioNone"] = "No audio track (open Audio tab in Inspector)",
        ["Slide.AudioTrack"] = "{0} · Vol {1}%",
        ["Slide.OutputUnset"] = "Output not set...",
        ["Slide.ImageCount"] = "{0} image(s) · approx. {1}",
        ["Settings.FfmpegMissing"] = "No FFmpeg executable has been configured yet.",
        ["Settings.FfmpegNotFound"] = "The configured FFmpeg executable could not be found. Select another file or download it again.",
        ["Settings.ExifToolMissing"] = "ExifTool is required to write EXIF/GPS metadata and read video tags. Download the verified release or select an existing binary.",
        ["Settings.ExifToolNotFound"] = "The configured ExifTool executable could not be found. Select another file or download it from the manifest."
    };

    private static readonly Dictionary<string, string> FrenchFallback = new(StringComparer.Ordinal)
    {
        ["Status.Ready"] = "Prêt",
        ["Status.NothingToSave"] = "Rien à enregistrer dans cet atelier.",
        ["Status.CliCopied"] = "Commande CLI copiée : {0}",
        ["Status.Copied"] = "Copié : {0}",
        ["Status.AddFolderForExif"] = "Ajoutez d'abord un dossier de photos pour explorer les métadonnées EXIF.",
        ["Status.RenamedCount"] = "{0} photo(s) renommée(s) avec succès.",
        ["Status.ImagesReset"] = "Atelier Médias réinitialisé.",
        ["Window.Title.Home"] = "TidyMemo | Accueil",
        ["Window.Title.Images"] = "TidyMemo | Médias & Renommage",
        ["Window.Title.ExifGps"] = "TidyMemo | EXIF & GPS",
        ["Window.Title.Videos"] = "TidyMemo | Vidéos",
        ["Window.Title.SlideTune"] = "TidyMemo | SlideTune",
        ["Window.Title.SlideTuneProject"] = "TidyMemo | SlideTune | {0}",
        ["Images.DateType.Creation"] = "Date de création",
        ["Images.DateType.PhotoTaken"] = "Date de prise de vue (EXIF)",
        ["Images.DateType.Modification"] = "Date de modification",
        ["Images.RenameBtn"] = "Renommer",
        ["Images.RenameBtnCount"] = "Renommer ({0})",
        ["Images.SummaryEmpty"] = "Aucun fichier chargé · Aucun écrasement",
        ["Images.SummaryCount"] = "{0} fichier(s) · {1} doublon(s) évité(s) · Aucun écrasement",
        ["Images.StatusReady"] = "Prêt",
        ["Images.StatusDisambiguated"] = "{0} (Doublon évité)",
        ["Exif.SaveBtn"] = "Enregistrer",
        ["Exif.SaveBtnCount"] = "Enregistrer ({0})",
        ["Exif.TargetNone"] = "Aucune cible sélectionnée",
        ["Exif.TargetSingle"] = "Cible : {0}",
        ["Exif.TargetMulti"] = "Cibles : {0} fichiers",
        ["Exif.ClickMap"] = "Cliquez sur la carte pour placer le marqueur",
        ["Exif.StatusInitial"] = "Ajoutez un dossier ou des fichiers photo/vidéo pour inspecter et éditer les métadonnées EXIF & GPS.",
        ["Exif.TrackInitial"] = "Aucune trace GPS chargée. Chargez un fichier .gpx, .kml ou .nmea pour synchroniser.",
        ["Video.Action.Compress"] = "▶ Compresser",
        ["Video.Action.CompressCount"] = "▶ Lancer le lot ({0})",
        ["Video.Action.SpeedUp"] = "▶ Accélérer",
        ["Video.Action.Convert"] = "▶ Convertir",
        ["Video.Action.ExportGif"] = "▶ Exporter GIF",
        ["Video.Action.SpeedGif"] = "▶ Accélérer + GIF",
        ["Video.QueueEmpty"] = "Aucune vidéo dans la file. Ajoutez des fichiers ou un dossier.",
        ["Video.QueueReady"] = "{0} vidéo(s) en file · Prêt",
        ["Video.QueueStats"] = "{0} vidéo(s) · {1} terminée(s) · -{2:F0}% ({3:F1} Mo libérés)",
        ["Video.DoneOk"] = "Terminé : {0} fichier(s) traité(s) sur {1}",
        ["Video.DoneErrors"] = "Terminé : {0} traité(s), {1} erreur(s) sur {2}",
        ["Video.Job.Queued"] = "En attente",
        ["Video.Job.Processing"] = "Encodage en cours...",
        ["Video.Job.Done"] = "Terminé",
        ["Video.Job.DoneWithReduction"] = "Terminé · {0}",
        ["Video.Job.Failed"] = "Erreur",
        ["Video.Job.Skipped"] = "Ignoré",
        ["Video.Job.Cancelled"] = "Annulé",
        ["Video.Op.Compress.Name"] = "Compresser",
        ["Video.Op.Compress.Desc"] = "Réduire la taille des fichiers tout en contrôlant la qualité.",
        ["Video.Op.SpeedUp.Name"] = "Accélérer",
        ["Video.Op.SpeedUp.Desc"] = "Créer une vidéo MP4 plus rapide en préservant l'audio.",
        ["Video.Op.Convert.Name"] = "Convertir le format",
        ["Video.Op.Convert.Desc"] = "Convertir en MP4, MKV, MOV, WebM ou AVI.",
        ["Video.Op.Gif.Name"] = "Exporter en GIF",
        ["Video.Op.Gif.Desc"] = "Créer un GIF animé optimisé depuis une vidéo.",
        ["Video.Op.SpeedGif.Name"] = "Accélérer et exporter en GIF",
        ["Video.Op.SpeedGif.Desc"] = "Accélérer la source tout en générant le GIF.",
        ["Video.Codec.Default.Name"] = "Selon le préréglage (défaut)",
        ["Video.Codec.Default.Desc"] = "Conserve le comportement de chaque préréglage",
        ["Video.Codec.H264.Name"] = "H.264 (AVC)",
        ["Video.Codec.H264.Desc"] = "Large compatibilité",
        ["Video.Codec.H265.Name"] = "H.265 (HEVC)",
        ["Video.Codec.H265.Desc"] = "Fichiers plus légers, encodage plus lent, appareils récents",
        ["Slide.Position"] = "Diapositive {0} / {1}",
        ["Slide.MotionStatic"] = "Statique",
        ["Slide.MotionRandom"] = "Mouvement aléatoire ({0})",
        ["Slide.TransitionCut"] = "Coupe franche",
        ["Slide.AudioNone"] = "Aucune piste audio (onglet Audio de l'Inspecteur)",
        ["Slide.AudioTrack"] = "{0} · Vol {1}%",
        ["Slide.OutputUnset"] = "Sortie non définie...",
        ["Slide.ImageCount"] = "{0} image(s) · environ {1}",
        ["Settings.FfmpegMissing"] = "Aucun exécutable FFmpeg n'est encore configuré.",
        ["Settings.FfmpegNotFound"] = "L'exécutable FFmpeg configuré est introuvable. Sélectionnez un autre fichier ou téléchargez-le à nouveau.",
        ["Settings.ExifToolMissing"] = "ExifTool est requis pour écrire les métadonnées EXIF/GPS et lire les tags vidéo. Téléchargez la version vérifiée ou choisissez un binaire existant.",
        ["Settings.ExifToolNotFound"] = "L'exécutable ExifTool configuré est introuvable. Sélectionnez un autre fichier ou téléchargez-le depuis le manifeste."
    };
}
