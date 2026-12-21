using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using DellyBelly.Shared.Helpers;

internal static class ImageRegression
{
    public static async Task Run()
    {
        foreach (var (width, height, expectedWidth, expectedHeight) in new[]
                 { (32, 16, 32, 16), (2400, 1200, 1920, 960), (1200, 2400, 960, 1920) })
        {
            using var original = new Image<Rgba32>(width, height, Color.Red);
            using var input = new MemoryStream();
            await original.SaveAsPngAsync(input);
            input.Position = 0;
            var result = await ImageHelper.CreateWebPImageAsync(input, "fixture.png");
            using var decoded = Image.Load(result.Data);
            if (result.FileName != "fixture.webp" || result.ContentType != "image/webp" ||
                decoded.Metadata.DecodedImageFormat?.DefaultMimeType != result.ContentType ||
                decoded.Width != expectedWidth || decoded.Height != expectedHeight)
                throw new InvalidOperationException("Unexpected WebP output");
        }
        Console.WriteLine("PASS image conversion, MIME type, filename and proportional resizing");
    }
}
