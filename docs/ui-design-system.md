# Contentverse Next UI Design System

Status: **Approved visual direction**

This document is the authoritative visual baseline for Contentverse Next. It
defines the product's color, typography, shape, spacing, icon, and surface
language. Page structure and component placement are intentionally not fixed
here; those will be defined for each workflow with product-owner input.

## Approved Reference

![Approved Contentverse Next UI direction](assets/contentverse-next-ui-reference.png)

The reference establishes the visual language, not a mandatory dashboard
layout. Future screens may use tables, trees, forms, viewers, split panes,
dialogs, or administration workspaces as their workflow requires.

## Design Character

Contentverse Next must feel:

- Clean, flat, modern, and minimal.
- Bright and calm, using white and very light neutral surfaces.
- Professional and suitable for long enterprise work sessions.
- Information-rich without appearing crowded.
- Consistent across user, administrator, processing, and viewer workflows.
- Responsive across desktop, tablet, and mobile layouts.

The interface must not become a marketing-style site. It is an operational
document-management product designed for repeated daily use.

## Color Tokens

Use semantic design tokens instead of page-specific color values.

| Token | Value | Purpose |
| --- | --- | --- |
| `color-bg-page` | `#F7F7FA` | Application background |
| `color-bg-surface` | `#FFFFFF` | Navigation, panels, dialogs, tables |
| `color-bg-subtle` | `#FAFAFC` | Secondary and read-only areas |
| `color-border` | `#E7E7EE` | Standard borders and separators |
| `color-border-strong` | `#D8D8E2` | Focused or structural separators |
| `color-text` | `#17171C` | Headings and primary text |
| `color-text-secondary` | `#62626D` | Labels and supporting text |
| `color-text-muted` | `#8A8A95` | Hints, timestamps, inactive text |
| `color-primary` | `#6550E8` | Primary actions and active navigation |
| `color-primary-hover` | `#5743D4` | Primary hover state |
| `color-primary-soft` | `#F1EEFF` | Selected rows, navigation, icon surfaces |
| `color-success` | `#15965A` | Success and approved states |
| `color-success-soft` | `#EAF8F0` | Success status backgrounds |
| `color-warning` | `#B97800` | Warnings and pending states |
| `color-warning-soft` | `#FFF6DE` | Warning status backgrounds |
| `color-danger` | `#D94343` | Errors, failed states, destructive actions |
| `color-danger-soft` | `#FDECEC` | Error status backgrounds |
| `color-info` | `#3777D3` | Informational and processing states |
| `color-info-soft` | `#EBF2FD` | Informational status backgrounds |

Violet is an accent, not a page background. Use it for the primary action,
current selection, focus, small icons, and chart highlights. Large areas remain
white or neutral.

## Typography

- Primary font: **Inter**.
- Fallback: `Inter, "Segoe UI", Roboto, Helvetica, Arial, sans-serif`.
- Use regular and medium weights for most interface text.
- Use semibold only for page titles, section headings, and important values.
- Do not use negative letter spacing or viewport-scaled font sizes.

| Role | Size | Weight | Line height |
| --- | --- | --- | --- |
| Page title | `24px` | `600` | `32px` |
| Section title | `16px` | `600` | `24px` |
| Standard body | `14px` | `400` | `20px` |
| Strong body | `14px` | `500` | `20px` |
| Compact/table text | `13px` | `400` | `18px` |
| Label/caption | `12px` | `400` or `500` | `16px` |

## Spacing and Density

- Use an `8px` spacing grid, with `4px` for compact internal adjustments.
- Default page padding: `24px` to `32px` on desktop.
- Standard panel padding: `16px` to `20px`.
- Standard control height: `36px`; compact controls may use `32px`.
- Standard table row height: `44px` to `48px`.
- Preserve useful whitespace, but do not inflate operational screens.
- Dense tables and viewer toolbars may be compact while remaining readable.

## Shape and Elevation

- Compact control radius: `4px`.
- Standard control and card radius: `6px` to `8px`.
- Large panel or dialog radius: maximum `10px`.
- Use `1px` borders for structure.
- Prefer borders and background changes over shadows.
- Shadows, when required for menus or dialogs, must be soft and subtle.
- Pill shapes are reserved for statuses, tags, and true segmented controls.

## Icons and Controls

- Use Lucide icons where an appropriate icon exists.
- Use a consistent `16px` or `18px` icon size for controls and navigation.
- Icon-only buttons require an accessible label and visible tooltip.
- Use icon buttons for familiar commands such as search, filter, edit, delete,
  upload, download, zoom, rotate, print, and overflow actions.
- Use text or icon-plus-text buttons for explicit commands such as Upload
  Document, Approve, Retry, or Create Room.
- Use checkboxes, toggles, segmented controls, menus, sliders, and tabs for the
  interaction types they conventionally represent.

## Navigation and Surfaces

- Use a bright persistent sidebar for primary product navigation on desktop.
- Group navigation items by workflow with muted uppercase group labels.
- Show the active item using `color-primary-soft`, primary text/icon color, and
  an optional thin accent indicator.
- Keep tenant and room context continuously visible where relevant.
- Keep the signed-in user and role visible in the application shell.
- Main content uses white panels over `color-bg-page` with restrained borders.
- Do not place cards inside cards.

## Data Presentation

- Tables are the default for sortable, comparable enterprise records.
- Use cards only for metrics, repeated entities, or genuinely grouped content.
- Keep table headers quiet and rows easy to scan.
- Right-align numeric values when comparison benefits from it.
- Use semantic status colors with text; never communicate status by color alone.
- Charts use thin strokes, light fills, minimal grid lines, and a limited palette.
- Empty, loading, error, disabled, read-only, and permission-denied states are
  required for every production component.

## Forms and Settings

- Keep labels visible; placeholders do not replace labels.
- Group related settings with whitespace and separators instead of nested cards.
- Put validation close to the affected field and explain how to correct it.
- Separate destructive actions from routine settings.
- Secret values must be masked and must not be returned to the browser after
  being stored.

### Form Designer

- Keep the authenticated designer inside the standard Contentverse AppShell.
- On desktop, use a restrained palette/canvas/properties layout; at narrower
  widths, reflow those regions without introducing a separate mobile product.
- Palette items support click and drag, while every drag action has an explicit
  keyboard-accessible move control.
- Keep the selected field visually clear with the existing primary, border,
  surface, and focus tokens. Do not introduce a designer-specific palette.
- Put field settings and bounded conditional rules in the contextual properties
  region. Use plain labels such as “match all conditions” and “match any
  condition”; do not expose an expression language.
- Show save state in the editor header and preserve user work with debounced
  autosave, conflict recovery, undo/redo, and unsaved-navigation protection.
- Desktop, tablet, and mobile previews use the same renderer that will serve the
  external respondent runtime; preview-only markup must not become a fork.

## Operational Dialogs

- Use the shared compact dialog treatment for routine repository and
  administration actions.
- Default maximum width is `420px`, with `18px` internal padding.
- Dialog titles use `15px/21px`; descriptions use `10px/15px`.
- Dialog inputs and action buttons use the compact `34px` control height.
- Larger dialogs are reserved for workflows that genuinely require multiple
  columns or substantial configuration, and must opt into that size explicitly.

## Viewer Workflows

- The document remains the dominant surface in viewer screens.
- Toolbars use familiar icons, compact controls, and stable dimensions.
- Standard and Advanced viewer routing must use the same Contentverse shell and
  design tokens so switching viewer engines does not feel like changing products.
- Annotation, redaction, split, print, export, version, and audit controls must
  preserve this visual system even when backed by different viewer libraries.

## Accessibility and Responsiveness

- Target WCAG 2.2 AA contrast and keyboard behavior.
- Every interactive element needs visible focus styling.
- Minimum pointer target is `40px` where layout permits; compact desktop tables
  may use `32px` controls with adequate spacing.
- Text must reflow without overlap or clipping.
- Desktop layouts may collapse the sidebar and rearrange panels for tablet and
  mobile, but colors, typography, controls, and visual hierarchy remain the same.
- Respect reduced-motion and operating-system contrast preferences.

## Prohibited Drift

Do not introduce:

- Dark navigation as the default product shell.
- Purple gradients or large purple page backgrounds.
- Glassmorphism, decorative glow, blurred color blobs, or ornamental graphics.
- Heavy shadows, oversized radii, or excessive pill-shaped controls.
- Marketing hero layouts inside the authenticated product.
- Oversized headings or excessive empty space on operational screens.
- Page-specific fonts, color palettes, or arbitrary spacing systems.
- Inline hard-coded colors when a semantic token exists.

## Implementation Governance

- Implement these values once as shared design tokens.
- Build reusable application-shell, button, form, table, status, dialog, menu,
  tabs, tree, toolbar, and empty-state components from those tokens.
- Product screens consume shared components instead of restyling local copies.
- New UI work must be checked against the approved reference image and this file.
- Component placement is approved per workflow and is not inferred from the
  dashboard reference.
- Any deliberate visual-system change requires updating this document and the
  reference assets in the same change.
