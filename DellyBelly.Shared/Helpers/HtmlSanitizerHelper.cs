using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;

namespace DellyBelly.Shared.Helpers
{
    /// <summary>
    /// Parser-based server-side email HTML sanitizer backed by Ganss.Xss.HtmlSanitizer (AngleSharp HTML5 parser).
    /// Enforces a strict allowlist of email-safe tags, attributes, inline CSS properties, and URL schemes.
    /// </summary>
    public static partial class HtmlSanitizerHelper
    {
        private const string UnsubscribeToken = "{{{RESEND_UNSUBSCRIBE_URL}}}";
        private const string UnsubscribeSentinel = "https://unsubscribe.dellybelly.invalid/__resend_unsub__";

        private static readonly HashSet<string> AllowedImageSchemes = new(StringComparer.OrdinalIgnoreCase) { "https" };
        private static readonly HashSet<string> AllowedLinkSchemes = new(StringComparer.OrdinalIgnoreCase) { "https", "http", "mailto", "tel" };

        private static HtmlSanitizer CreateEmailSanitizer()
        {
            var sanitizer = new HtmlSanitizer();

            // Strict email-compatible tag allowlist
            sanitizer.AllowedTags.Clear();
            foreach (var tag in new[]
            {
                "a", "b", "br", "caption", "center", "code", "col", "colgroup", "div", "em",
                "h1", "h2", "h3", "h4", "h5", "h6", "hr", "i", "img", "li", "ol", "p", "pre",
                "s", "small", "span", "strong", "sub", "sup", "table", "tbody", "td", "tfoot",
                "th", "thead", "tr", "u", "ul"
            })
            {
                sanitizer.AllowedTags.Add(tag);
            }

            // Strict email-compatible attribute allowlist (no on* event handlers)
            sanitizer.AllowedAttributes.Clear();
            foreach (var attr in new[]
            {
                "align", "alt", "bgcolor", "border", "cellpadding", "cellspacing", "class",
                "colspan", "dir", "height", "href", "lang", "role", "rowspan", "src", "style",
                "target", "title", "valign", "width"
            })
            {
                sanitizer.AllowedAttributes.Add(attr);
            }

            // Strict inline CSS allowlist for branded table-based email layouts
            sanitizer.AllowedCssProperties.Clear();
            foreach (var prop in new[]
            {
                "background", "background-color", "border", "border-bottom", "border-collapse",
                "border-color", "border-left", "border-radius", "border-right", "border-spacing",
                "border-style", "border-top", "border-width", "box-sizing", "color", "display",
                "font", "font-family", "font-size", "font-style", "font-weight", "height",
                "letter-spacing", "line-height", "list-style", "list-style-type", "margin",
                "margin-bottom", "margin-left", "margin-right", "margin-top", "max-width",
                "min-width", "mso-hide", "object-fit", "opacity", "overflow", "padding",
                "padding-bottom", "padding-left", "padding-right", "padding-top", "text-align",
                "text-decoration", "text-transform", "vertical-align", "white-space", "width",
                "word-break"
            })
            {
                sanitizer.AllowedCssProperties.Add(prop);
            }

            sanitizer.AllowedSchemes.Clear();
            foreach (var scheme in AllowedLinkSchemes)
                sanitizer.AllowedSchemes.Add(scheme);

            // Prevent CSS url() data/javascript tricks and force https-only on img[src]
            sanitizer.KeepChildNodes = false;
            sanitizer.PostProcessNode += (_, e) =>
            {
                if (e.Node is IElement el)
                {
                    if (el.TagName.Equals("IMG", StringComparison.OrdinalIgnoreCase))
                    {
                        var src = el.GetAttribute("src");
                        if (!IsSafeImageSrc(src))
                            el.RemoveAttribute("src");
                    }
                    else if (el.TagName.Equals("A", StringComparison.OrdinalIgnoreCase))
                    {
                        var href = el.GetAttribute("href");
                        if (!string.IsNullOrEmpty(href) && href != "#" && !IsSafeHref(href))
                            el.SetAttribute("href", "#");
                        if (el.GetAttribute("target")?.Equals("_blank", StringComparison.OrdinalIgnoreCase) == true)
                            el.SetAttribute("rel", "noopener noreferrer");
                    }
                }
            };

            return sanitizer;
        }

        public static bool ContainsBase64Image(string? html)
        {
            if (string.IsNullOrEmpty(html)) return false;
            var decoded = WebUtility.HtmlDecode(html);
            return Base64ImageRegex().IsMatch(html) || Base64ImageRegex().IsMatch(decoded);
        }

        public static string SanitizeEmailHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return string.Empty;

            // Preserve Resend unsubscribe merge tag across HTML5 URL normalization.
            var protectedHtml = html.Replace(UnsubscribeToken, UnsubscribeSentinel, StringComparison.Ordinal);

            var sanitizer = CreateEmailSanitizer();
            var clean = sanitizer.Sanitize(protectedHtml);

            // Restore exact Resend unsubscribe merge tag.
            clean = clean.Replace(UnsubscribeSentinel, UnsubscribeToken, StringComparison.Ordinal);
            clean = clean.Replace("{{{RESEND_UNSUBSCRIBE_URL}}}", UnsubscribeToken, StringComparison.OrdinalIgnoreCase);

            // Belt-and-suspenders: reject any CSS url(javascript:/data:/vbscript:) that survived
            clean = DangerousCssUrlRegex().Replace(clean, string.Empty);

            return clean.Trim();
        }

        public static bool IsSafeHref(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return true;
            var decoded = CollapseControlChars(WebUtility.HtmlDecode(url)).Trim();
            if (decoded == "#"
                || decoded.Equals(UnsubscribeToken, StringComparison.Ordinal)
                || decoded.Equals(UnsubscribeSentinel, StringComparison.Ordinal))
                return true;

            if (!Uri.TryCreate(decoded, UriKind.Absolute, out var uri)) return false;
            return AllowedLinkSchemes.Contains(uri.Scheme);
        }

        public static bool IsSafeImageSrc(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            var decoded = CollapseControlChars(WebUtility.HtmlDecode(url)).Trim();
            if (!Uri.TryCreate(decoded, UriKind.Absolute, out var uri)) return false;
            return AllowedImageSchemes.Contains(uri.Scheme);
        }

        private static string CollapseControlChars(string input)
        {
            var chars = new char[input.Length];
            var idx = 0;
            foreach (var ch in input)
            {
                if (!char.IsControl(ch)) chars[idx++] = ch;
            }
            return new string(chars, 0, idx);
        }

        [GeneratedRegex(@"data\s*:\s*image/[^;""']+;base64,", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex Base64ImageRegex();

        [GeneratedRegex(@"url\s*\(\s*[""']?\s*(javascript|vbscript|data)\s*:[^)]*\)|expression\s*\([^)]*\)|@import[^;""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
        private static partial Regex DangerousCssUrlRegex();
    }
}
