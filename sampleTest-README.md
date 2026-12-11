# Contentverse Next batch-scanning test pack

The upload-ready fixtures are in `sampleTest`. Each numbered directory is an independent scenario. Select the scenario directory in **Capture & Scan > Folder batch** unless a scenario says to select files. Only supported capture files and metadata sidecars are inside those directories, so the browser folder picker will not reject unrelated files.

The source assets were copied from generic files in Downloads. Downloads originals were not modified. Personal files such as passports, compensation documents, resumes, and employee forms were deliberately excluded.

## Scenarios

| Folder | Profile setup | Expected result |
| --- | --- | --- |
| `01-folder-grouping` | Folder batch; grouping = **Leaf folder** | Three documents: `Report-Alpha` (1 file), `Report-Beta` (2 ordered files), and `Inspection-001` (1 file). Use folder-path mappings to test customer/report routing. |
| `02-file-grouping` | Folder batch; grouping = **File** | Three documents, with each PDF becoming one document named from its source file. |
| `03-sidecar-cv-report` | Folder batch; grouping = **Leaf folder**; CV Report type | Three documents populated from JSON, XML, and CSV sidecars. The example field keys are `reportName` and `reportNumber`; update the sidecars if the active Document Type uses different keys. |
| `04-fixed-2-pages` | Standard file intake; fixed pages per document = **2** | Six ordered JPEG pages become three documents of two pages each. |
| `05-blank-separators` | Standard file intake; enable **Blank-page separators**; blank threshold = **0.50%** | Seven files become three documents: pages 1–2, pages 4–5, and page 7. White pages 3 and 6 are excluded as separators. |
| `06-mixed-format-ocr` | Standard file intake; OCR and image processing enabled | Exercises TIFF, JPEG, and PDF intake, OCR, PDF rasterization, searchable PDF output, and confidence review. |
| `07-duplicate-retry/Duplicate-Me` | Folder batch; grouping = **Leaf folder** | Upload this exact same folder twice with the same profile. The second run should be marked `Duplicate` without creating another document. |
| `08-incomplete-fixed-batch` | Standard file intake; fixed pages per document = **2**; review incomplete final group = enabled | Five pages produce 2 + 2 + 1 candidates and stop in review. Approval should create all three without looping. |
| `09-manual-workstation` | Select its five files using standard intake or connected-scanner workstation | Test page removal, rotation, reordering, manual document boundaries, preview, and final processing. |

## Additional checks

- To test barcode separation, use **Print QR separator** in the selected Capture Profile, scan that sheet between content pages, and enable **Barcode separators**.
- To test exception handling, temporarily raise the automatic threshold to 99% or leave a required index field undetected.
- To test dynamic routing, use a destination such as `Finance/{reportName}/Reports` with a matching Document Type field key.
- To test watched-folder intake, copy one scenario document folder into the enrolled watch input directory. Keep this source pack unchanged so it remains reusable.
- Boundary modes are intentionally exclusive: use only one of fixed-page, blank-page, barcode, folder, or manual grouping for a focused test.
