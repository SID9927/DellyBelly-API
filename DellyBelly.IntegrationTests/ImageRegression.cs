using System.Net.Http.Headers;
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

    public static async Task Run(HttpClient client, string token, Action<bool,string> check)
    {
        async Task Send(byte[] bytes, int status, bool twice = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "gallery?compact=true");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var body = new MultipartFormDataContent();
            request.Content = body;
            body.Add(new ByteArrayContent(bytes), "file", "fixture.jpg");
            if (twice) body.Add(new ByteArrayContent(bytes), "file", "second.jpg");
            using var response = await client.SendAsync(request);
            check((int)response.StatusCode == status, $"upload {bytes.Length} expected {status} got {response.StatusCode}");
        }
        using var source = new Image<Rgba32>(32,32);
        using var stream = new MemoryStream();
        source.SaveAsPng(stream);
        var png = stream.ToArray();
        await Send(png,400,true);
        foreach (var size in new[]{1048575,1048576,1048577})
        {
            Array.Resize(ref png, size);
            await Send(png, size > 1048576 ? 413 : 201);
        }
        stream.SetLength(0);
        source.SaveAsJpeg(stream);
        await Send(stream.ToArray(),201);
        stream.SetLength(0);
        source.SaveAsWebp(stream);
        await Send(stream.ToArray(),201);
        await Send(new byte[128],415);
        source.Frames.AddFrame(source.Frames.RootFrame);
        stream.SetLength(0);
        source.SaveAsPng(stream);
        await Send(stream.ToArray(),413);
        using var large = new Image<L8>(4001,3000);
        stream.SetLength(0);
        large.SaveAsPng(stream);
        await Send(stream.ToArray(),413);
    }
}
