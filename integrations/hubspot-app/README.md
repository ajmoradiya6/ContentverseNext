# Contentverse Next HubSpot app

This is the HubSpot developer-platform 2026.03 project for the native Contentverse record card and Deal/Ticket webhooks.

Before upload, replace every `contentverse.example.com` value with the public Contentverse host and replace the support metadata with production values. If different internal pipeline properties are configured in Contentverse, use the same properties in the webhook subscriptions. Contentverse resolves each installation through HubSpot's signed `portalId` metadata, so the marketplace app does not contain tenant connection IDs.

Run `hs project install-deps`, then `hs project upload` from this directory. The app card uses `hubspot.fetch()`, whose request signature is validated by Contentverse using the OAuth client secret. No secret is present in the card source.
