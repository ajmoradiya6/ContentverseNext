# Native image viewing

Images use the shared NativeImageViewer browser img component with zoom and TIFF page navigation. No Syncfusion Image Editor initialization is involved.

JPG/JPEG, PNG, GIF, WebP, BMP and ICO are returned unchanged by the authorized preview endpoint. SVG is filtered as SVG XML, retaining vector geometry without rasterization. The SVG allowlist removes active content, embedded foreign content, stylesheets/style attributes and nonlocal references; some styled SVGs may therefore look different. Originals remain unchanged for download. GIF playback is handled natively by the browser.

TIFF/CCIT retains server-side page decoding via SourceDocumentViewer. Edit for images and emails retains the existing PDF-copy workflow. SVG is sanitized before PDF conversion as well. Thumbnail generation remains separate background work.

Validation: production web build and targeted native-format, SVG safety and PDF-copy tests. Browser interaction was not automated.
