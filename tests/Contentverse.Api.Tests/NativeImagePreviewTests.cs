using System.Text;
using Contentverse.Thumbnailing;
using Xunit;
namespace Contentverse.Api.Tests;
public class NativeImagePreviewTests
{
    [Theory]
    [InlineData("image.JPG", "image/jpeg")]
    [InlineData("icon.ico", "image/x-icon")]
    [InlineData("drawing.svg", "image/svg+xml")]
    [InlineData("animation.gif", "image/gif")]
    [InlineData("scan.tiff", null)]
    public void Routes_native_images_without_raster_conversion(string name, string? expected)
        => Assert.Equal(expected, NativeImagePreview.MediaType(name));

    [Fact]
    public void Svg_remains_vector_but_active_content_and_external_references_are_removed()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 100 100' onload='alert(1)'><script>alert(1)</script><foreignObject>unsafe</foreignObject><rect id='box' width='100' height='100' fill='red'/><use href='#box'/><use href='https://example.test/external.svg#box'/></svg>"));
        var result = Encoding.UTF8.GetString(NativeImagePreview.SanitizeSvg(source));
        Assert.Contains("viewBox", result); Assert.Contains("<rect", result); Assert.Contains("#box", result);
        Assert.DoesNotContain("script", result); Assert.DoesNotContain("onload", result);
        Assert.DoesNotContain("foreignObject", result); Assert.DoesNotContain("https:", result);
    }

    [Fact]
    public void Svg_rejects_entity_definitions()
    {
        using var source = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///test'>]><svg xmlns='http://www.w3.org/2000/svg'>&x;</svg>"));
        Assert.Throws<System.Xml.XmlException>(() => NativeImagePreview.SanitizeSvg(source));
    }
}
