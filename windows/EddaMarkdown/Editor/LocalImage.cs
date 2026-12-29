using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EddaMarkdown.Files;
using ICSharpCode.AvalonEdit.Rendering;

namespace EddaMarkdown.Editor;

/// <summary>An image file. The size is known at once; the picture follows when it is decoded.</summary>
internal sealed class LocalImage
{
    /// <summary>Larger pictures are decoded at this width, which keeps a photo to a few megabytes.</summary>
    private const int LargestDecodedWidth = 1640;

    private const string OrientationQuery = "/app1/ifd/{ushort=274}";

    /// <param name="path">The image file.</param>
    /// <param name="folders">The file is only read when it is in one of these. Otherwise a message takes its place.</param>
    public LocalImage(string path, IReadOnlyList<string> folders)
    {
        try
        {
            Check(path, folders);
            using var stream = File.OpenRead(path);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var (width, height, angle) = (frame.PixelWidth, frame.PixelHeight, Rotation(frame));
            Size = angle % 180 == 0 ? new Size(width, height) : new Size(height, width);
            Picture = Task.Run(() =>
            {
                // The file could have been replaced by a link since then.
                Check(path, folders);
                return Decode(path, Math.Min(width, LargestDecodedWidth), angle);
            });
        }
        catch (Exception error)
        {
            // The editor shows the message in place of the picture.
            Picture = Task.FromException<BitmapSource>(error);
        }
    }

    public Size Size { get; }

    public Task<BitmapSource> Picture { get; }

    private static void Check(string path, IReadOnlyList<string> folders)
    {
        if (!folders.Any(folder => FolderContents.HasFile(folder, path)))
        {
            throw new UnauthorizedAccessException("The file is missing, or outside the folder of this note and the project folders.");
        }
    }

    private static BitmapSource Decode(string path, int width, int angle)
    {
        var picture = new BitmapImage();
        picture.BeginInit();
        picture.CacheOption = BitmapCacheOption.OnLoad;
        picture.CreateOptions = BitmapCreateOptions.IgnoreImageCache | BitmapCreateOptions.IgnoreColorProfile;
        picture.DecodePixelWidth = width;
        picture.UriSource = new Uri(path);
        picture.EndInit();
        BitmapSource result = angle == 0 ? picture : new TransformedBitmap(picture, new RotateTransform(angle));
        result.Freeze();
        return result;
    }

    /// <summary>How far to turn a photo clockwise, from the camera's orientation tag.</summary>
    private static int Rotation(BitmapFrame frame)
    {
        var orientation = frame.Metadata is BitmapMetadata { Format: "jpg" } metadata && metadata.ContainsQuery(OrientationQuery)
            ? metadata.GetQuery(OrientationQuery)
            : null;
        return orientation switch { (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0 };
    }
}

/// <summary>The images of a document. It keeps only those that are on screen in memory.</summary>
internal sealed class ImageStore(TextView textView)
{
    private readonly Dictionary<string, WeakReference<LocalImage>> images = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The document whose folder relative paths start from.</summary>
    public string DocumentPath
    {
        get;
        set
        {
            field = value;
            images.Clear();
        }
    } = "";

    /// <summary>Notes may show images from these folders, besides their own.</summary>
    public IReadOnlyList<string> ProjectFolders
    {
        get;
        set
        {
            if (!value.SequenceEqual(field))
            {
                // Not the list itself, which the settings go on changing.
                field = [.. value];
                images.Clear();
                textView.Redraw();
            }
        }
    } = [];

    /// <summary>Returns the image that a destination points to, or null when it is remote.</summary>
    public LocalImage? Find(string destination)
    {
        if (LocalPath.Resolve(DocumentPath, destination) is not { } path)
        {
            return null;
        }
        if (images.TryGetValue(path, out var known) && known.TryGetTarget(out var image))
        {
            return image;
        }
        image = new LocalImage(path, [.. ProjectFolders, Path.GetDirectoryName(DocumentPath)!]);
        // A picture that cannot be opened is tried again the next time, because the file may appear later.
        if (!image.Picture.IsFaulted)
        {
            images[path] = new WeakReference<LocalImage>(image);
            image.Picture.ContinueWith(
                _ => textView.Dispatcher.BeginInvoke(() => textView.Redraw()), TaskScheduler.Default);
        }
        return image;
    }
}
