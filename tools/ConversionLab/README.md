# Contentverse Conversion Lab

A standalone local experiment, separate from the ContentverseNext API and repository.

## Start

From this directory run `pwsh -File ./Start-Lab.ps1`, then open
http://127.0.0.1:5188. Alternatively run `dotnet run --no-launch-profile`
in a terminal (Ctrl+C stops it). Requires .NET 9 and the NuGet packages in the project.
The launcher runs hidden and writes its PID and logs under `.local`.

It reuses the existing API UserSecretsId and falls back to the API's development
Syncfusion setting. `Syncfusion__LicenseKey` in the environment overrides those.
No license values are returned to the browser. Without a license it runs in
Syncfusion evaluation mode; watermarks can affect results. Status reports whether
a key was loaded, not whether every licensed product entitlement has been validated.

## Use

Choose Standard or Compact, then drop one or more files or select a built-in demo.
Select a result to inspect its PDF and download it. Re-run the same file with the
other profile. Export CSV to keep measurements; Clear removes the temporary results.

Measurements: original bytes, output bytes, percentage change, combined original
plus PDF storage, page count, converter time, server time including queue wait,
and browser request/response time. The latter does not include downloading the
PDF preview. First calls may include library warmup; repeat comparisons and use
representative files. Conversions are serialized, not a load/throughput benchmark.

## Supported conversion paths

- TIFF: all frames, including multi-page CCITT Group 4. JPEG, PNG, BMP: image to PDF.
  Images are fitted to A4 with aspect ratio preserved, no cropping/downsampling.
  Original physical page dimensions are not preserved. No OCR is performed.
- Word: DOC, DOCX, DOCM, DOT, DOTX, DOTM, RTF via DocIO/DocIORenderer.
- Excel: XLS, XLSX, XLSM, XLSB, CSV via XlsIO/XlsIORenderer. Uses workbook print
  settings; verify sheet coverage, charts, formulas and pagination with your files.
- Email: MSG/EML parsed with MsgReader, rendered as header/text paragraphs using
  DocIO. **Text baseline only, not faithful HTML email conversion.** No HTML style,
  inline image, or attachment rendering. No external email images are fetched.
- PDF: byte-for-byte baseline in Standard mode.
- DjVu is intentionally unsupported. Macros are not executed or carried into PDFs.

Standard does not apply an extra image-recompression pass; it is not a guarantee
of byte-preserving image embedding or full document fidelity. Compact uses
Syncfusion image compression at quality 60; compare readability before adopting it.

This app tests conversion and PDF preview, not annotation persistence, source-format
editing, redaction, or certificate signing. The inline preview uses your browser PDF viewer. If it is blank, download the PDF and open it in your PDF reader. Preview loading is excluded from conversion timing.

## Storage and limits

No DMS connection. Originals are read into memory and are not saved by the app.
Generated PDFs live in a disposable RAM cache, capped at 10 results / 256 MiB.
Results older than 30 minutes are removed on subsequent API activity. Restart
also clears the cache. Up to 64 MiB per input, 200 image pages, and 100 megapixels
per image page. Parsing/decompression can still consume substantial memory, so
this is a local test harness, not a production conversion service.

Self-tests write explicit fixtures and outputs to `samples`; browser downloads
are saved by the browser. Those are separate from the temporary upload cache.

## Verification

`dotnet run -- --self-test` converts demos under both profiles and reopens every
PDF. Checks include two-page TIFF, two-sheet Excel, unchanged standard PDF bytes,
and unsupported-extension rejection. Built-in TIFF/JPEG fixtures were copied
from the repository's existing generic capture test pack; additional PNG/TIFF
fixtures are synthetic. MSG and complex Office features require representative
user files for fidelity evaluation.
