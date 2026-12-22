using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;

namespace DellyBelly.API.Middlewares;

public sealed class UploadRejectedException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

// Enter before form binding. Reject excess work instead of retaining queued request bodies.
public sealed class UploadGuard(IConfiguration config) : IAsyncResourceFilter
{
    private static readonly SemaphoreSlim Decode = new(1, 1);
    private readonly int bytes = Math.Clamp(config.GetValue("Uploads:MaxBytes", 1048576), 1, 1048576);
    private readonly int pixels = Math.Clamp(config.GetValue("Uploads:MaxPixels", 12000000), 1, 12000000);
    private readonly int frames = Math.Clamp(config.GetValue("Uploads:MaxFrames", 1), 1, 4);

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (!context.ActionDescriptor.Parameters.Any(p => p.ParameterType == typeof(IFormFile)))
        {
            await next();
            return;
        }
        var request = http.Request;
        if (!request.HasFormContentType) throw new UploadRejectedException(415, "A multipart image is required.");
        var limit = bytes + 65536L;
        if (request.ContentLength > limit) throw TooLarge();
        var feature = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
            feature.MaxRequestBodySize = Math.Min(limit, feature.MaxRequestBodySize ?? limit);
        if (!await Decode.WaitAsync(0, http.RequestAborted))
        {
            context.Result = new Microsoft.AspNetCore.Mvc.ObjectResult(new { message = "Image processor busy. Retry shortly." }) { StatusCode = 429 };
            http.Response.Headers.RetryAfter = "2";
            return;
        }
        try
        {
            var form = await request.ReadFormAsync(http.RequestAborted);
            if (form.Files.Count != 1 || form.Files[0].Length == 0)
                throw new UploadRejectedException(400, "Upload one non-empty image.");
            if (form.Files[0].Length > bytes) throw TooLarge();
            using var stream = form.Files[0].OpenReadStream();
            await Validate(stream, http.RequestAborted);
            var result = await next();
            if (result.Exception is DellyBelly.Shared.Helpers.EncodedImageTooLargeException)
            {
                result.ExceptionHandled = true;
                throw TooLarge();
            }
            if (result.Exception is ImageFormatException or UnknownImageFormatException)
            {
                result.ExceptionHandled = true;
                throw Unsupported();
            }
        }
        finally { Decode.Release(); }
    }

    public async Task Validate(Stream stream, CancellationToken cancel)
    {
        if (stream.Length > bytes) throw TooLarge();
        try
        {
            var format = await Image.DetectFormatAsync(stream, cancel);
            if (format.Name is not ("JPEG" or "PNG" or "Webp" or "WEBP")) throw Unsupported();
            stream.Position = 0;
            if (format.Name != "JPEG")
            {
                var data = new byte[checked((int)stream.Length)];
                await stream.ReadExactlyAsync(data, cancel);
                ValidateAnimation(data, format.Name == "PNG");
                stream.Position = 0;
            }
            var info = await Image.IdentifyAsync(new DecoderOptions { SkipMetadata = true, MaxFrames = (uint)frames + 1 }, stream, cancel);
            if (info.FrameMetadataCollection.Count > frames ||
                (long)info.Width * info.Height > pixels / Math.Max(1, info.FrameMetadataCollection.Count))
                throw TooLarge();
        }
        catch (Exception ex) when (ex is ImageFormatException or UnknownImageFormatException or NotSupportedException or EndOfStreamException)
        {
            throw Unsupported();
        }
    }

    private void ValidateAnimation(byte[] data, bool png)
    {
        var count = 0;
        for (int i = png ? 8 : 12; i <= data.Length - 8;)
        {
            var chunk = data.AsSpan(i);
            var length = png ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(chunk)
                             : System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (length > data.Length - i - 8) throw Unsupported();
            var type = png ? chunk.Slice(4, 4) : chunk[..4];
            if (png && type.SequenceEqual("acTL"u8))
            {
                if (length != 8) throw Unsupported();
                if (frames == 1 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(chunk[8..]) > frames)
                    throw TooLarge();
            }
            if (!png && type.SequenceEqual("ANIM"u8) && frames == 1) throw TooLarge();
            if (type.SequenceEqual(png ? "fcTL"u8 : "ANMF"u8) && ++count > frames) throw TooLarge();
            i += (int)length + (png ? 12 : 8 + (int)(length % 2));
        }
    }

    private static UploadRejectedException TooLarge() => new(413, "Image exceeds the configured size, pixel or frame limit.");
    private static UploadRejectedException Unsupported() => new(415, "Upload a valid JPEG, PNG or WebP image.");
}
