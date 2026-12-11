using System.Net;
using System.Text;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using ImageMagick;
using MimeKit;

namespace Contentverse.Thumbnailing;

public sealed record EmailPart(int Index, string Name, string MediaType, byte[] Data, string? ContentId, string? Location);
public sealed record EmailDocument(string Html, string Text, IReadOnlyList<EmailPart> Attachments);

public static class EmailDocumentReader
{
    public const string Notice = "Remote images and active content are blocked. Attachments are separate files; their contents are not included in the email PDF.";
    public static bool Supports(string name) => Path.GetExtension(name).ToLowerInvariant() is ".msg" or ".eml";
    static EmailDocumentReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static EmailDocument Read(Stream source, string name)
    {
        if (source.Length > 64L * 1024 * 1024) throw new InvalidDataException("Email exceeds 64 MiB.");
        var parts = new List<EmailPart>();
        var headers = new List<(string, string)>();
        string? html; string? text;
        long total = 0;
        void Add(string? fileName, string? mime, byte[] data, string? cid = null, string? location = null)
        {
            total += data.Length;
            if (parts.Count >= 100 || total > 64L * 1024 * 1024) throw new InvalidDataException("Email attachments exceed extraction limits.");
            var safeName = Path.GetFileName((fileName ?? "attachment").Replace('\\', '/'));
            safeName = string.Concat(safeName.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? '_' : c));
            if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..") safeName = "attachment";
            if (safeName.Length > 180) safeName = safeName[..160] + Path.GetExtension(safeName)[..Math.Min(Path.GetExtension(safeName).Length, 20)];
            parts.Add(new(parts.Count, safeName, MimeTypes.GetMimeType(safeName) is var inferred && inferred != "application/octet-stream" ? inferred : mime ?? "application/octet-stream", data, cid?.Trim('<','>'), location));
        }
        if (Path.GetExtension(name).Equals(".msg", StringComparison.OrdinalIgnoreCase))
        {
            using var msg = new MsgReader.Outlook.Storage.Message(source, FileAccess.Read, true);
            headers.Add(("Subject", msg.Subject ?? ""));
            headers.Add(("From", $"{msg.Sender?.DisplayName} <{msg.Sender?.Email}>"));
            headers.Add(("Recipients", string.Join(", ", msg.Recipients.Select(r => r.Email))));
            headers.Add(("Date", msg.SentOn?.ToString() ?? ""));
            html = msg.BodyHtml; text = msg.BodyText;
            foreach (var attachment in msg.Attachments)
            {
                if (attachment is MsgReader.Outlook.Storage.Attachment file)
                    Add(file.FileName, file.MimeType, file.Data, file.ContentId);
                else if (attachment is MsgReader.Outlook.Storage.Message nested)
                {
                    using var output = new MemoryStream(); nested.Save(output);
                    Add((nested.FileName ?? "Attached email").EndsWith(".msg", StringComparison.OrdinalIgnoreCase) ? nested.FileName : (nested.FileName ?? "Attached email") + ".msg", "application/vnd.ms-outlook", output.ToArray());
                }
                else throw new InvalidDataException("Unsupported embedded Outlook attachment.");
            }
        }
        else
        {
            using var message = MimeMessage.Load(source);
            headers.Add(("Subject", message.Subject ?? "")); headers.Add(("From", message.From.ToString()));
            headers.Add(("To", message.To.ToString())); headers.Add(("Cc", message.Cc.ToString())); headers.Add(("Date", message.Date.ToString()));
            html = message.HtmlBody; text = message.TextBody;
            void Visit(MimeEntity entity, int depth)
            {
                if (depth > 30) throw new InvalidDataException("Email MIME nesting exceeds the limit.");
                if (entity is Multipart multi) { foreach (var child in multi) Visit(child, depth + 1); }
                else if (entity is MessagePart nested)
                {
                    using var output = new MemoryStream(); (nested.Message ?? throw new InvalidDataException("Attached email has no message.")).WriteTo(output);
                    Add(entity.ContentDisposition?.FileName ?? "Attached email.eml", "message/rfc822", output.ToArray());
                }
                else if (entity is MimePart part && (part.IsAttachment || !string.IsNullOrEmpty(part.FileName) || !string.IsNullOrEmpty(part.ContentId) || part.ContentType.MediaType != "text"))
                {
                    using var output = new MemoryStream(); (part.Content ?? throw new InvalidDataException("Attachment has no content.")).DecodeTo(output);
                    Add(part.FileName, part.ContentType.MimeType, output.ToArray(), part.ContentId, part.ContentLocation?.ToString());
                }
            }
            if (message.Body is not null) Visit(message.Body, 0);
        }
        if ((html?.Length ?? 0) > 2_000_000 || (text?.Length ?? 0) > 2_000_000) throw new InvalidDataException("Email body exceeds the preview limit.");
        html = string.IsNullOrWhiteSpace(html) ? "<pre>" + WebUtility.HtmlEncode(text ?? "") + "</pre>" : html;
        var dom = new HtmlParser().ParseDocument(html);
        var inline = new HashSet<int>();
        var resolved = new Dictionary<string, string>();
        long inlinePixels = 0;
        foreach (var img in dom.QuerySelectorAll("img"))
        {
            var src = img.GetAttribute("src") ?? "";
            var id = src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(src[4..]).Trim('<','>') : null;
            var part = parts.FirstOrDefault(p => (id is not null && string.Equals(p.ContentId, id, StringComparison.OrdinalIgnoreCase)) || (p.Location is not null && p.Location == src));
            img.RemoveAttribute("src");
            if (part is null) { img.SetAttribute("alt", "[External or unavailable image]"); continue; }
            if (!part.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                // Decode to PNG so SVG, external references and active image content never reach the renderer.
                if (!new[]{"image/jpeg","image/png","image/gif","image/webp","image/bmp","image/tiff"}.Contains(part.MediaType.ToLowerInvariant())) continue;
                using var image = new MagickImage(); image.Ping(part.Data);
                inlinePixels += (long)image.Width * image.Height;
                if ((long)image.Width * image.Height > 20_000_000 || inlinePixels > 50_000_000) continue;
                image.Read(part.Data, new MagickReadSettings { FrameCount = 1 }); image.AutoOrient();
                var token = "cv-inline-" + part.Index;
                resolved[token] = "data:image/png;base64," + Convert.ToBase64String(image.ToByteArray(MagickFormat.Png));
                img.SetAttribute("src", token); inline.Add(part.Index);
            }
            catch (MagickException) { img.SetAttribute("alt", "[Image could not be decoded]"); }
        }
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in "p div span br hr b strong i em u s sub sup table thead tbody tfoot tr td th caption colgroup col ul ol li blockquote pre code h1 h2 h3 h4 h5 h6 img a font center".Split(' ')) sanitizer.AllowedTags.Add(tag);
        sanitizer.AllowedAttributes.Clear();
        foreach (var attr in "style src alt title width height colspan rowspan align valign color face size".Split(' ')) sanitizer.AllowedAttributes.Add(attr);
        sanitizer.AllowedCssProperties.Clear();
        foreach (var prop in "color background-color font-family font-size font-weight font-style text-align text-decoration white-space vertical-align border border-color border-width border-style border-collapse padding padding-left padding-right padding-top padding-bottom margin margin-left margin-right margin-top margin-bottom width height max-width table-layout".Split(' ')) sanitizer.AllowedCssProperties.Add(prop);
        sanitizer.AllowedSchemes.Clear();
        var clean = new HtmlParser().ParseDocument(sanitizer.Sanitize(dom.Body?.InnerHtml ?? ""));
        foreach (var element in clean.QuerySelectorAll("[style]"))
        {
            var style = element.GetAttribute("style") ?? "";
            if (style.Contains("url", StringComparison.OrdinalIgnoreCase) || style.Contains('\\') || style.Contains('@')) element.RemoveAttribute("style");
        }
        foreach (var img in clean.QuerySelectorAll("img"))
        {
            if (resolved.TryGetValue(img.GetAttribute("src") ?? "", out var data)) img.SetAttribute("src", data);
            else img.RemoveAttribute("src");
        }
        var attachments = parts.Where(p => !inline.Contains(p.Index)).ToArray();
        var headerHtml = string.Join("", headers.Where(h => !string.IsNullOrWhiteSpace(h.Item2)).Select(h => $"<div><strong>{WebUtility.HtmlEncode(h.Item1)}:</strong> {WebUtility.HtmlEncode(h.Item2)}</div>"));
        var attachmentHtml = attachments.Length == 0 ? "" : "<hr><strong>Attachments (separate files)</strong><ul>" + string.Join("", attachments.Select(a => "<li>" + WebUtility.HtmlEncode(a.Name) + "</li>")) + "</ul>";
        var result = "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\"><style>body{font-family:Arial,sans-serif;padding:20px;overflow-wrap:anywhere}img{max-width:100%;height:auto}pre{white-space:pre-wrap}table{max-width:100%}</style></head><body>" + headerHtml + "<hr>" + clean.Body?.InnerHtml + attachmentHtml + "</body></html>";
        return new(result, string.Join("\n", headers.Select(h => h.Item1 + ": " + h.Item2)) + "\n\n" + (text ?? clean.Body?.TextContent), attachments);
    }
}
