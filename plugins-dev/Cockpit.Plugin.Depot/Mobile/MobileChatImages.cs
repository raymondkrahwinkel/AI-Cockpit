using Cockpit.Plugins.Abstractions.Channels;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Cockpit.Plugin.Depot.Mobile;

// AC-2445: the images of a chat row go to the phone on request, as a display copy (PROTOCOL.md § 10). A row names its
// images by id; the bytes stay here until the phone asks, so a page of history costs no image traffic.
internal sealed partial class MobileAssistantChannel
{
    public const int MaxImageEdge = 1280;

    // shortcut: the oldest image ids are forgotten past this, and the phone shows "Image unavailable" for them until a
    // history page names them again; raise it if a long conversation's older images go missing too often.
    private const long _MaxImageBytes = 64L * 1024 * 1024;

    private readonly Lock _imageGate = new();
    private readonly Dictionary<string, byte[]> _images = new(StringComparer.Ordinal);
    private readonly Queue<string> _imageOrder = new();
    private long _imageBytes;

    // The ids of a row's images, kept so the phone can ask for them: the operator's own, then the assistant's.
    private List<string>? _ImageIds(AssistantChannelRow row)
    {
        var images = row.Images.Concat(row.Attachments.Where(file => file.IsImage)).ToList();
        if (images.Count == 0)
        {
            return null;
        }

        List<string> ids = [];
        lock (_imageGate)
        {
            for (var index = 0; index < images.Count; index++)
            {
                var id = $"{row.Id:n}-{index}";
                if (_images.TryGetValue(id, out var known))
                {
                    _imageBytes -= known.Length;
                }
                else
                {
                    _imageOrder.Enqueue(id);
                }

                _images[id] = images[index].Content;
                _imageBytes += images[index].Content.Length;
                ids.Add(id);
            }

            while (_imageBytes > _MaxImageBytes && _imageOrder.Count > ids.Count && _imageOrder.TryDequeue(out var oldest))
            {
                if (_images.Remove(oldest, out var dropped))
                {
                    _imageBytes -= dropped.Length;
                }
            }
        }

        return ids;
    }

    private void _ClearImages()
    {
        lock (_imageGate)
        {
            _images.Clear();
            _imageOrder.Clear();
            _imageBytes = 0;
        }
    }

    // Started without awaiting from _Receive, so nothing may escape it unlogged.
    private async Task _SendImageAsync(string? id, string? imageId)
    {
        try
        {
            await _SendImageCoreAsync(id, imageId).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger?.LogWarning("Sending an image to a phone failed: {Reason}", exception.GetType().Name);
        }
    }

    // One image as JPEG chunks, or one frame with `error` when it is gone or will not decode.
    private async Task _SendImageCoreAsync(string? id, string? imageId)
    {
        byte[]? source = null;
        if (imageId is not null)
        {
            lock (_imageGate)
            {
                source = _images.GetValueOrDefault(imageId);
            }
        }

        byte[]? jpeg = null;
        try
        {
            jpeg = source is null ? null : await Task.Run(() => DisplayCopy(source)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger?.LogWarning("Preparing an image for a phone failed: {Reason}", exception.GetType().Name);
        }

        if (jpeg is null)
        {
            _Send("attachment.image", writer =>
            {
                _ReplyTo(writer, id);
                writer.WriteString("imageId", imageId);
                writer.WriteString("error", "Image unavailable");
            });
            return;
        }

        var total = (jpeg.Length + MobileAttachments.MaxChunkBytes - 1) / MobileAttachments.MaxChunkBytes;
        for (var seq = 0; seq < total; seq++)
        {
            var offset = seq * MobileAttachments.MaxChunkBytes;
            var chunk = jpeg.AsSpan(offset, Math.Min(MobileAttachments.MaxChunkBytes, jpeg.Length - offset)).ToArray();
            var index = seq;
            if (!_TrySend("attachment.image", writer =>
                {
                    _ReplyTo(writer, id);
                    writer.WriteString("imageId", imageId);
                    writer.WriteNumber("seq", index);
                    writer.WriteNumber("total", total);
                    writer.WriteString("mime", "image/jpeg");
                    writer.WriteBase64String("data", chunk);
                }))
            {
                // A full queue drops the rest; the phone times out and shows the image as unavailable.
                return;
            }
        }
    }

    // A JPEG no wider or taller than MaxImageEdge, or null for bytes that are not an image.
    internal static byte[]? DisplayCopy(byte[] bytes)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0
            || codec.Info.Width > AssistantChannelImageLimits.MaxPixelsPerSide || codec.Info.Height > AssistantChannelImageLimits.MaxPixelsPerSide)
        {
            return null;
        }

        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
        {
            return null;
        }

        var factor = Math.Min(1.0, (double)MaxImageEdge / Math.Max(decoded.Width, decoded.Height));
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(decoded.Width * factor)), Math.Max(1, (int)Math.Round(decoded.Height * factor)),
            SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null)
        {
            return null;
        }

        // JPEG has no alpha: a transparent screenshot gets a white backdrop instead of black.
        surface.Canvas.Clear(SKColors.White);
        using (var image = SKImage.FromBitmap(decoded))
        {
            surface.Canvas.DrawImage(image, new SKRect(0, 0, info.Width, info.Height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, 80);
        return encoded?.ToArray();
    }
}
