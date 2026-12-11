# Forms Public Security Adapters

Contentverse Forms supports a managed Cloudflare Turnstile challenge and a local
ClamAV `clamd` scanner. Both integrations fail closed: enabling CAPTCHA without
a valid provider prevents public submission starts, and an unavailable scanner
leaves uploaded files quarantined for durable retry.

## Cloudflare Turnstile

Turnstile protects both Public submission creation and Verified Email code
requests. The hosted page renders the challenge only when the deployment-wide
`CaptchaRequired` switch is enabled. Tokens are sent to Contentverse and are
validated server-side using Cloudflare Siteverify. Contentverse binds successful
responses to the fixed `contentverse_form` action and, when configured, an exact
hostname allowlist. Tokens are reset after every attempt because they are
single-use and expire after five minutes.

Configure production through environment variables or the deployment secret
mechanism. Never commit the secret key:

```text
Forms__Public__CaptchaRequired=true
Forms__Public__Captcha__Provider=CloudflareTurnstile
Forms__Public__Captcha__SiteKey=<public-site-key>
Forms__Public__Captcha__SecretKey=<secret-key>
Forms__Public__Captcha__ExpectedHostnames__0=forms.example.com
```

Create separate Turnstile widgets for development, staging, and production.
Restrict each production widget to its real hosted-form domains. The site key is
intentionally returned by the public bootstrap endpoint; the secret key never is.

Provider HTTP failures, timeouts, malformed responses, and Cloudflare internal
errors return `CaptchaProviderUnavailable` with HTTP 503. Invalid, expired,
replayed, wrong-host, and wrong-action tokens return `CaptchaRejected` with HTTP
403. Public responses never expose provider diagnostics or credentials.

## ClamAV streaming scanner

The ClamAV adapter uses the current `clamd` `INSTREAM` protocol over TCP. The API
decrypts one bounded staging object into memory, streams it to `clamd` in
length-prefixed chunks, and maps only terminal `OK` and `FOUND` responses. Clean
files become Ready; infected files become Rejected and enter immediate encrypted
staging cleanup. Connection, timeout, protocol, or size failures remain
Quarantined and follow the existing exponential retry schedule.

```text
Forms__Public__MalwareScanner__Provider=ClamAv
Forms__Public__MalwareScanner__ClamAv__Host=127.0.0.1
Forms__Public__MalwareScanner__ClamAv__Port=3310
Forms__Public__MalwareScanner__ClamAv__ConnectTimeoutSeconds=5
Forms__Public__MalwareScanner__ClamAv__ScanTimeoutSeconds=60
Forms__Public__MalwareScanner__ClamAv__ChunkSizeBytes=65536
Forms__Public__MalwareScanner__ClamAv__MaximumStreamBytes=26214400
```

Operational requirements:

- Run `clamd` on the API host or a private service network; never expose port
  3310 publicly because the daemon protocol has no application authentication.
- Set `StreamMaxLength` in `clamd.conf` to at least the configured Contentverse
  maximum (25 MiB by default), plus reasonable protocol overhead.
- Keep signature updates active with `freshclam` and monitor their age through
  the deployment monitoring system.
- Give the API network access only to the intended `clamd` endpoint.
- Keep `DevelopmentAllowClean=false` outside Development. It is ignored when the
  ClamAV provider is selected.

## Deployment verification

Before enabling a customer publication:

1. Verify a valid Turnstile token succeeds for every hosted-form domain.
2. Verify an expired/replayed token and a token from another hostname fail.
3. Upload a harmless document and confirm it moves Quarantined to Ready.
4. Use the standard EICAR test file in an isolated security test environment and
   confirm it moves to Rejected and its staging object is removed.
5. Stop `clamd`, upload a harmless file, and confirm it stays Quarantined; restart
   the daemon and confirm durable retry promotes it to Ready.
6. Confirm secrets and respondent tokens are absent from application logs.

Automated coverage lives in `FormSecurityAdapterTests` and exercises Siteverify
binding/error behavior plus byte-for-byte ClamAV streaming, clean/infected
verdicts, and daemon unavailability. The conditional PostgreSQL adversarial suite
also verifies rate limits, capability binding, quarantine enforcement, scan
promotion, and submit replay behavior.

## References

- Cloudflare Turnstile server validation:
  <https://developers.cloudflare.com/turnstile/get-started/server-side-validation/>
- Cloudflare Turnstile client rendering:
  <https://developers.cloudflare.com/turnstile/get-started/client-side-rendering/>
- ClamAV `clamd` protocol:
  <https://docs.clamav.net/manual/Usage/ClamdProtocol.html>
