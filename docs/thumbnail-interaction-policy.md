# Thumbnail processing and document responsiveness

Opening, closing and saving a document must not wait for thumbnail rendering.

- The thumbnail endpoint serves a stored preview, or queues an idempotent job and returns HTTP 202 with no-store and Retry-After. It never reads the original content to render a missing preview.
- The viewer initially shows file-type placeholders. Only visible tiles request previews, after a one-second delay, with low fetch priority. Pending previews retry with backoff up to 15 seconds between requests, for at most 20 attempts per mount/revision. A failed or stopped worker leaves placeholders usable; reopening retries.
- Leaving the viewer aborts thumbnail requests and timers. Moving tiles offscreen stops scheduled polling. Saving a new content-item revision resets the thumbnail and changes its cache URL.
- Saving commits the file and metadata without scanning sibling files or queuing thumbnail work afterward. The viewer queues needed previews; administrators can use the existing backfill action for unopened files.
- The document worker currently runs one thumbnail job at a time per instance. Deployments must bound worker replicas and CPU/memory separately from the API to prevent background processing from competing with interactive traffic.
- MSG/EML thumbnails render the same sanitized HTML as the viewer, preserving supported formatting and inline images. Syncfusion ConvertToImage captures a 900 x 560 viewport cropped to the top of the email, then the raster is downsampled to 180 x 112 WebP. There is no intermediate PDF. No PDF copy or document revision is persisted for thumbnail generation; external resources and scripts remain blocked.
- This is a thumbnail-path change, not a guarantee of zero network/storage latency or an overhaul of indexing/comparison pipelines. Successful saves still require durable file and database storage. Unsaved-change protections remain.
