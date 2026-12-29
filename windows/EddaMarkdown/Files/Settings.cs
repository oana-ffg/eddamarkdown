using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using EddaMarkdown.Core;

namespace EddaMarkdown.Files;

/// <summary>The settings file. The spec documents the keys, which both apps share.</summary>
[DataContract]
internal sealed class Settings
{
    public const double SmallestFont = 9;
    public const double LargestFont = 40;

    public Settings() => SetDefaults(default);

    [DataMember(Name = "folders", Order = 0)]
    public List<string> Folders { get; set; } = [];

    [DataMember(Name = "theme", Order = 1)]
    private string ThemeName { get; set; } = "";

    [DataMember(Name = "fontSize", Order = 2)]
    public double FontSize { get; set; }

    [DataMember(Name = "reopenLast", Order = 3)]
    public bool ReopenLast { get; set; }

    [DataMember(Name = "lastFile", Order = 4, EmitDefaultValue = false)]
    public string? LastFile { get; set; }

    [DataMember(Name = "automaticUpdates", Order = 5)]
    public bool AutomaticUpdates { get; set; }

    public ThemeChoice Theme
    {
        get => (ThemeChoice)Enum.Parse(typeof(ThemeChoice), ThemeName, ignoreCase: true);
        set => ThemeName = value.ToString().ToLowerInvariant();
    }

    public static Settings Parse(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var settings = (Settings?)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
        if (settings?.Folders is null || !settings.Folders.All(IsAbsolute))
        {
            throw new FormatException("“folders” must be a list of absolute paths.");
        }
        try
        {
            settings.Folders = [.. settings.Folders.Select(LocalPath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            throw new FormatException($"“folders” has a path that Windows does not allow. {error.Message}");
        }
        if (!Enum.GetNames(typeof(ThemeChoice)).Contains(settings.ThemeName, StringComparer.OrdinalIgnoreCase))
        {
            throw new FormatException("“theme” must be “system”, “dark” or “light”.");
        }
        settings.FontSize = Math.Min(LargestFont, Math.Max(SmallestFont, settings.FontSize));
        return settings;
    }

    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, ownsStream: false, indent: true))
        {
            new DataContractJsonSerializer(typeof(Settings)).WriteObject(writer, this);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool IsAbsolute(string? path) =>
        path?.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(path);

    /// <summary>The serializer skips constructors, so keys that are missing in the file get their value here.</summary>
    [OnDeserializing]
    private void SetDefaults(StreamingContext context)
    {
        Folders = [];
        Theme = ThemeChoice.System;
        FontSize = 15;
        ReopenLast = true;
        AutomaticUpdates = true;
    }
}

internal enum ThemeChoice
{
    System,
    Dark,
    Light,
}

/// <summary>Keeps the settings file in step with <see cref="Current"/>.</summary>
internal sealed class SettingsStore
{
    private readonly string path;
    private ulong? stamp;

    public SettingsStore(string path)
    {
        this.path = path;
        if (!File.Exists(path))
        {
            return;
        }
        try
        {
            var file = EddaCore.Read(path);
            Current = Settings.Parse(file.Text);
            stamp = file.Stamp;
        }
        catch (Exception error) when (error is EddaFileException or SerializationException or FormatException)
        {
            Problem = "The settings could not be read, so the defaults are used and nothing is saved over them. "
                + $"Fix or remove {path} and start the app again. ({error.Message})";
        }
    }

    public event Action? Changed;

    /// <summary>The settings could not be saved. The message is for the user.</summary>
    public event Action<string>? Failed;

    /// <summary>EDDA_SETTINGS replaces the location, for tests.</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("EDDA_SETTINGS")
        ?? Environment.ExpandEnvironmentVariables(@"%APPDATA%\EddaMarkdown\settings.json");

    public Settings Current { get; } = new();

    /// <summary>Why the file could not be read. While set, nothing is saved over it.</summary>
    public string? Problem { get; }

    public void Update(Action<Settings> change)
    {
        change(Current);
        Changed?.Invoke();
        Save();
    }

    /// <summary>Remembers the open document. Nothing on screen depends on it.</summary>
    public void RememberFile(string? file)
    {
        Current.LastFile = file;
        Save();
    }

    private void Save()
    {
        if (Problem is not null)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            stamp = EddaCore.Write(path, Current.ToJson(), bom: false, stamp);
        }
        catch (Exception error) when (error is EddaFileException or IOException or UnauthorizedAccessException)
        {
            Failed?.Invoke($"The settings could not be saved. {error.Message}");
        }
    }
}
