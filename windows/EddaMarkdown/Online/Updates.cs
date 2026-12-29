using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using EddaMarkdown.Core;

namespace EddaMarkdown.Online;

/// <summary>
/// Finds and downloads the next version, and installs it after the app has ended. The owner of the key in
/// this app signs the feed, and the feed has the hash of the installer. Nothing else is ever started.
/// </summary>
internal sealed class Updates
{
    private const string Releases = "https://github.com/oana-ffg/eddamarkdown/releases/";
    private readonly HttpClient client;
    private readonly byte[] key;
    private readonly string downloads;
    private (string Installer, string Hash)? ready;
    private bool isBusy;

    /// <param name="handler">What requests go through.</param>
    /// <param name="key">The public key that the feed must be signed with.</param>
    /// <param name="current">The version that is running.</param>
    /// <param name="downloads">The folder for downloaded installers.</param>
    public Updates(HttpMessageHandler handler, byte[] key, Version current, string downloads)
    {
        if (key.Length != 32)
        {
            throw new ArgumentException("This is not an Ed25519 key.", nameof(key));
        }
        client = new HttpClient(handler) { MaxResponseContentBufferSize = 50_000_000 };
        this.key = key;
        this.downloads = downloads;
        Current = current;
        Status = "";
    }

    /// <summary>The result of a check changed.</summary>
    public event Action? Changed;

    /// <summary>
    /// An update did not work. Without a connection there is only a <see cref="Status"/>, because that happens
    /// all the time.
    /// </summary>
    public event Action<string>? Failed;

    public Version Current { get; }

    /// <summary>What the last check found, for the user.</summary>
    public string Status { get; private set; }

    /// <summary>Whether this is the copy that the installer replaces.</summary>
    public static bool IsInstalled { get; } =
        File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "uninstall.exe"))
        && string.Equals(
            AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\EddaMarkdown"),
            StringComparison.OrdinalIgnoreCase);

    public static Updates ForThisApp()
    {
        var app = typeof(Updates).Assembly;
        var key = app.GetCustomAttributes<AssemblyMetadataAttribute>().Single(data => data.Key == "UpdateKey").Value;
        return new Updates(
            new HttpClientHandler(), Convert.FromBase64String(key), new Version(app.GetName().Version.ToString(3)),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EddaMarkdown Updates"));
    }

    /// <summary>
    /// Removes what the last update left. An installer that is newer than the app did not get to replace it.
    /// </summary>
    public void FinishLast()
    {
        if (!Directory.Exists(downloads))
        {
            return;
        }
        foreach (var installer in Directory.GetFiles(downloads, "*.exe"))
        {
            if (!Version.TryParse(Path.GetFileNameWithoutExtension(installer), out var version))
            {
                continue;
            }
            if (version > Current)
            {
                Failed?.Invoke($"Version {version} could not be installed when EddaMarkdown closed.");
            }
            try
            {
                File.Delete(installer);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // It is still running. The next start removes it.
            }
        }
    }

    public async Task Check()
    {
        if (isBusy || ready is not null)
        {
            return;
        }
        isBusy = true;
        Report("Looking for a new version…");
        try
        {
            Report(await Download());
        }
        catch (Exception error) when (error is HttpRequestException { InnerException: not null } or TaskCanceledException)
        {
            Report($"Could not look for a new version. {(error.InnerException ?? error).Message}");
        }
        catch (Exception error) when (error
            is HttpRequestException or InvalidDataException or FormatException or SerializationException or IOException or UnauthorizedAccessException)
        {
            Report($"The update failed. {error.Message}");
            Failed?.Invoke(Status);
        }
        finally
        {
            isBusy = false;
        }
    }

    /// <summary>Starts the installer if there is one. It waits until the app has ended.</summary>
    public void Install()
    {
        if (ready is not var (installer, hash))
        {
            return;
        }
        // Nobody can change the file between this look and the start.
        using var file = File.Open(installer, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (Hash(file) != hash)
        {
            throw new InvalidDataException("Another program changed the downloaded installer.");
        }
        Process.Start(new ProcessStartInfo(installer, "/S") { UseShellExecute = false })!.Dispose();
    }

    /// <summary>Returns what to tell the user.</summary>
    private async Task<string> Download()
    {
        var feed = await client.GetByteArrayAsync(Releases + "latest/download/windows.json");
        var signature = await client.GetStringAsync(Releases + "latest/download/windows.json.sig");
        if (!EddaCore.IsSigned(feed, Convert.FromBase64String(signature), key))
        {
            throw new InvalidDataException("Its signature is wrong, so nothing was installed.");
        }
        var latest = Json.Read<Feed>(feed);
        var version = Version.Parse(latest.Version);
        if (version <= Current)
        {
            return "This is the newest version.";
        }
        var installer = Path.Combine(downloads, $"{version}.exe");
        if (!IsDownloaded(installer, latest.Sha256))
        {
            var setup = await client.GetByteArrayAsync($"{Releases}download/v{version}/EddaMarkdown-{version}-setup.exe");
            using (var stream = new MemoryStream(setup))
            {
                if (Hash(stream) != latest.Sha256)
                {
                    throw new InvalidDataException("The download is damaged, so nothing was installed.");
                }
            }
            Directory.CreateDirectory(downloads);
            File.WriteAllBytes(installer, setup);
        }
        ready = (installer, latest.Sha256);
        return $"Version {version} is ready. It is installed when you close EddaMarkdown.";
    }

    private static bool IsDownloaded(string installer, string hash)
    {
        if (!File.Exists(installer))
        {
            return false;
        }
        using var file = File.OpenRead(installer);
        return Hash(file) == hash;
    }

    private void Report(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    private static string Hash(Stream data)
    {
        using var hash = SHA256.Create();
        return string.Concat(hash.ComputeHash(data).Select(value => value.ToString("x2")));
    }

    [DataContract]
    private sealed class Feed
    {
        [DataMember(Name = "version", IsRequired = true)]
        public string Version { get; set; } = "";

        /// <summary>Of the installer, in lowercase.</summary>
        [DataMember(Name = "sha256", IsRequired = true)]
        public string Sha256 { get; set; } = "";
    }
}
