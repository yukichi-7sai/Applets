using System.Drawing.Imaging;

namespace at365.Frame;

internal static class ImageLoader
{
    public static Size? ReadSize(string path, CancellationToken token = default)
        => ReadSize(path, token, null, out _);

    internal static Size? ReadSize(string path, CancellationToken token, string? expected, out bool stable)
    {
        stable = false;
        try {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var matches = expected != null && expected == TileFileStamp.Inspect(path, stream.SafeFileHandle);
            var size = ImageSizeHeader.Read(stream, token);
            if (size == null) {
                token.ThrowIfCancellationRequested();
                stream.Position = 0;
                using var image = Image.FromStream(stream);
                size = image.Size;
            }
            stable = matches && expected == TileFileStamp.Inspect(path, stream.SafeFileHandle) && expected == TileFileStamp.Inspect(path);
            return size;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) {
            AppLog.Error(AppletText.Text("native.imageSize", ("path", path)), ex); return null;
        }
    }
    // Materialize pixels while both the decoder and its stream are still alive.
    public static Bitmap? Load(string path, Size? maximumSize = null)
        => Load(path, maximumSize, out _);

    public static Bitmap? Load(string path, Size? maximumSize, out Size originalSize)
        => Load(path, maximumSize, false, out originalSize, out _);

    internal static Bitmap? Load(string path, Size? maximumSize, bool inspectRevision, out Size originalSize, out string? revision)
    {
        originalSize = Size.Empty;
        revision = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var source = Image.FromStream(stream);
            originalSize = source.Size;
            var size = source.Size;
            if (maximumSize is { } maximum)
            {
                var scale = Math.Min(1d, Math.Min((double)maximum.Width / size.Width,
                    (double)maximum.Height / size.Height));
                size = new Size(Math.Max(1, (int)(size.Width * scale)),
                    Math.Max(1, (int)(size.Height * scale)));
            }

            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            try
            {
                using var graphics = Graphics.FromImage(bitmap);
                graphics.DrawImage(source, new Rectangle(Point.Empty, size));
                if (inspectRevision) revision = TileFileStamp.Inspect(path, stream.SafeFileHandle);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            AppLog.Error(AppletText.Text("native.loadImage", ("path", path)), ex);
            return null;
        }
    }
}
