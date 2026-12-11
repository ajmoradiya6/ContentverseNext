# AI processing

Contentverse uses `Qwen/Qwen3-VL-8B-Instruct` as its local multimodal model. AI is an optional assistance layer; capture, Tesseract OCR, manual metadata entry, and conventional full-text indexing remain available without it.

## Safe defaults

- AI processing defaults to `Manual`, which means no page is sent to the model.
- Newly created capture profiles select manual index-field entry in the UI. Existing legacy profiles that do not contain an index-field setting retain their historical automatic OCR behavior; this compatibility fallback does not enable Qwen.
- Document classification, metadata extraction, and semantic indexing are each disabled independently by default.
- `OnDemand` permits an authenticated user to start an AI operation explicitly. Saving a profile in this mode must not run AI during capture or indexing by itself.
- `Automatic` is reserved for a future administrator-governed background-processing policy. It is currently rejected unless the server explicitly authorizes automatic processing.
- The default request limit is 20 pages and the accepted configurable range is 1–100 pages.
- An entire-document request above its configured limit is rejected and marked as requiring a background job. The server must never trust only the browser's limit.
- Rendered capture images are checked before and while reading: each image defaults to a 10 MiB ceiling and one model request defaults to 40 MiB across images.
- Direct assistant vision analysis reads at most `AssistantAI:MaximumSourceBytes` from one governed artifact. The default is 64 MiB and deployment values are clamped from 1 MiB through 256 MiB; larger files use indexed text search instead of whole-artifact buffering.

## Page scopes

| Scope | Behavior |
| --- | --- |
| First page | Sends at most the first page. Useful for cover-page classification. |
| Relevant pages | Bounds the candidate set to the configured request limit. A later selection stage will choose the strongest pages. |
| Selected pages | Uses explicit one-based page ordinals supplied with the request. Duplicates are ignored and out-of-range pages are rejected. |
| Entire document | Uses every page only when the document fits within the configured request limit. |

## Capture settings

AI policy is stored in the capture profile and copied into the capture session snapshot:

| Setting | Default |
| --- | --- |
| `contentverse.ai.processingMode` | `Manual` |
| `contentverse.ai.pageSelectionMode` | `RelevantPages` |
| `contentverse.ai.classifyDocuments` | `false` |
| `contentverse.ai.extractMetadata` | `false` |
| `contentverse.ai.createSemanticIndex` | `false` |
| `contentverse.ai.maximumPagesPerRequest` | `20` |

The session snapshot is authoritative so changing a profile cannot unexpectedly enable AI for capture work that is already in progress.

## Preflight API

`POST /api/capture/sessions/{sessionId}/ai/preflight` evaluates the session policy and selected pages before a future inference job is created. It checks capture-manager authorization, room access, page count, selected-page validity, mode, and server-side limits, and returns both the effective policy and workload decision.

Preflight does not execute the model. An authenticated user starts inference explicitly with `POST /api/capture/sessions/{sessionId}/ai/jobs`. Each request identifies one candidate document, and selected page ordinals must belong to that candidate. Job state and results are available from `GET /api/capture/ai/jobs/{jobId}`; `DELETE` on the same URI cancels a job while it is still queued. `GET /api/capture/ai/provider/health` reports whether the configured model endpoint is reachable without exposing its API key.

## Result review

Classification and extraction output is a suggestion, never an automatic mutation. In the capture review workspace a user can reject a suggestion, accept a proposed Document Type, or select individual extracted fields to apply. `POST /api/capture/ai/jobs/{jobId}/review` validates accepted values against the frozen Document Type definition, saves only the accepted subset, and records the reviewer, decision, accepted keys, and timestamp. A result can be reviewed only once, and classification or extraction cannot be accepted after the capture review session closes.

## Semantic indexing and document Q&A

Document Q&A uses retrieval-augmented generation instead of resending every page to the vision model:

1. Governed OCR/extracted text is split into bounded, overlapping, page-scoped passages.
2. `Qwen/Qwen3-Embedding-0.6B` creates normalized text vectors in a queued background job.
3. Vectors are stored per immutable document version in portable PostgreSQL `real[]` columns; the deployment does not require the `pgvector` extension.
4. A question is embedded and compared only with chunks from the authorized tenant, document, and version.
5. The eight strongest passages are sent to `Qwen/Qwen3-VL-8B-Instruct` as untrusted evidence.
6. Returned citations are accepted only when their page numbers were present in the retrieved evidence.

Semantic indexing remains manual by default. A Document Manager can start it from the viewer's **Ask** tab. A capture profile with on-demand AI and semantic indexing enabled queues the index after its durable OCR text is committed. Indexing and questions run through the worker queue, have retry limits, and never hold an API request open while a model is running.

Document endpoints are:

- `GET /api/documents/{documentId}/ai/index`
- `POST /api/documents/{documentId}/ai/index`
- `POST /api/documents/{documentId}/ai/questions`
- `GET /api/documents/{documentId}/ai/questions/{jobId}`

## Local Qwen service

The adapter uses the OpenAI-compatible `POST /v1/chat/completions` multimodal API. A GPU-backed vLLM development service is provided in `ops/qwen/docker-compose.yml`. Its first start downloads the Apache-2.0 model weights into a named Docker volume:

```powershell
docker compose -f ops/qwen/docker-compose.yml up -d
```

### Windows CPU development profile

For a Windows development computer without an NVIDIA GPU, use native llama.cpp with the official Q4_K_M GGUF instead of vLLM or Docker:

```powershell
winget install --id ggml.llamacpp --exact
.\ops\local\Start-LocalQwen.ps1
.\ops\local\Start-LocalQwenEmbeddings.ps1
```

The launcher uses `Qwen/Qwen3-VL-8B-Instruct-GGUF:Q4_K_M`, automatically obtains its vision projector, serves the application model alias `Qwen/Qwen3-VL-8B-Instruct`, binds only to `127.0.0.1:8000`, uses an 8,192-token context, and allows one concurrent request. It generates a local API key shared with the API and worker launchers. Its first run downloads the model files. Progress, errors, PID, and development secret are written under the ignored `.local` directory; model files use llama.cpp's normal user cache and are not committed to the repository.

The embedding service uses the official `Qwen/Qwen3-Embedding-0.6B-GGUF:Q8_0` model on `127.0.0.1:8001`, uses the same local API secret, and is restricted to the OpenAI-compatible embeddings endpoint. The local API and worker launchers impose a three-page/model-image ceiling even when a saved profile permits more. This server-side ceiling is intentional for CPU-only development. Production GPU deployments retain the configurable default ceiling of 20.

Apply database migrations `0074_capture_ai_results_postgresql.sql`, `0075_capture_ai_review_postgresql.sql`, and `0078_document_semantic_search_postgresql.sql`, then enable the provider in both processes:

```powershell
.\ops\local\Start-LocalApi.ps1 -Restart
.\ops\local\Start-LocalBatchScanningWorker.ps1 -Restart
```

The default endpoint is bound to `127.0.0.1:8000`. Production deployments should pin the vLLM container version, keep the endpoint on a private network, and set `CaptureAI:ApiKey` through secret configuration when authentication is enabled.

## Executable capabilities

- Document classification returns a selected configured Document Type, confidence, and short reasoning.
- Schema-guided metadata extraction returns only configured field keys, confidence, and evidence.
- Document Q&A returns a retrieval-grounded answer, confidence, and validated page evidence from the current immutable document version.

The worker processes one queued job at a time, validates the session policy again, caps both rendered pages and encoded image bytes before allocation and during the file read, uses a fixed timeout, treats document text as untrusted input, requires JSON output, and removes temporary plaintext files after the request. PDF and multi-frame TIFF expansion is checked after rendering, preventing a large file from bypassing the profile's page limit.
