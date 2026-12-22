using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Processing;

namespace DellyBelly.Shared.Helpers
{
    public static class ImageHelper
    {
        // Max dimension (width or height) before we downscale.
        // 1920px is Full-HD – more than enough for any product/category image.
        private const int MaxDimension = 1920;

        // Lossy WebP quality (0-100). 85 is the industry sweet-spot:
        // visually near-lossless but typically 3-5× smaller than the original JPEG/PNG.
        private const int WebPQuality = 85;

        /// <summary>
        /// Converts any image stream to a lossy WebP byte array.
        /// Images wider/taller than <see cref="MaxDimension"/> are downscaled
        /// proportionally before encoding so they are never stored oversized.
        /// </summary>
        public static async Task<byte[]> ConvertToWebPAsync(Stream inputStream, CancellationToken cancel = default)
        {
            using var image = await Image.LoadAsync(new SixLabors.ImageSharp.Formats.DecoderOptions { SkipMetadata = true, MaxFrames = 4 }, inputStream, cancel);

            // Downscale only if the image exceeds the max dimension
            if (image.Width > MaxDimension || image.Height > MaxDimension)
            {
                image.Mutate(x => x.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max,
                    Size = new Size(MaxDimension, MaxDimension),
                    Sampler = KnownResamplers.Lanczos3  // high-quality downscale kernel
                }));
            }

            using var outputStream = new MemoryStream();

            // Retain the best bounded encoding. Never persist an unvalidated original.
            byte[]? best = null;
            var target = inputStream.CanSeek ? Math.Min(inputStream.Length, 1048576) : 1048576;
            foreach (var quality in new[] { WebPQuality, 75, 65 })
            {
                outputStream.SetLength(0);
                await image.SaveAsync(outputStream, new WebpEncoder
                {
                    FileFormat = WebpFileFormatType.Lossy,
                    Quality = quality
                }, cancel);
                if (outputStream.Length <= 1048576 && (best == null || outputStream.Length < best.Length))
                    best = outputStream.ToArray();
                if (best != null && best.Length <= target) break;
            }
            return best ?? throw new EncodedImageTooLargeException();
        }

        /// <summary>
        /// Converts an image stream to WebP and returns the bytes, new filename,
        /// and MIME type ready to be stored in the database.
        /// </summary>
        public static async Task<(byte[] Data, string FileName, string ContentType)> CreateWebPImageAsync(
            Stream inputStream, string originalFileName, CancellationToken cancel = default)
        {
            var webpBytes = await ConvertToWebPAsync(inputStream, cancel);
            var newFileName = Path.GetFileNameWithoutExtension(originalFileName) + ".webp";
            return (webpBytes, newFileName, "image/webp");
        }
    }
    public sealed class EncodedImageTooLargeException : Exception { }
}
