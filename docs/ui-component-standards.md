# Contentverse Next UI Component Standards

This file is the implementation reference for authenticated Contentverse Next
components. Read it together with `docs/ui-design-system.md` before adding or
changing UI. The design-system document defines the visual direction; this file
defines the reusable component dimensions that prevent page-to-page drift.

## Required Rules

- Reuse an existing component class before introducing page-specific styling.
- Use Inter and the semantic tokens declared in `src/Contentverse.Web/src/index.css`.
- Keep operational screens compact, flat, and optimized for repeated work.
- Use Lucide icons at `16px` or `18px` for normal controls.
- Use `6px` to `8px` radii. Pills are only for statuses and tags.
- Do not use inline colors, page-specific font systems, nested cards, gradients,
  decorative effects, or oversized headings.
- Add responsive behavior and empty, loading, error, disabled, and permission
  states with every production component.

## Core Dimensions

| Component | Standard |
| --- | --- |
| Top bar | `68px` desktop, `60px` compact |
| Sidebar | `252px` desktop |
| Standard button | `36px` high |
| Compact button | `32px` to `34px` high |
| Icon button | `36px`; compact variants `30px` to `32px` |
| Form input/select | `38px`; compact dialog variant `34px` |
| Table row | `44px` to `48px` |
| Compact toolbar | `40px` to `42px` |
| Panel padding | `16px` to `20px` |
| Page padding | `24px`; reduce to `12px` to `16px` responsively |

## Typography

| Usage | Size / line height | Weight |
| --- | --- | --- |
| Page title | `24px / 32px` | `600` |
| Section title | `16px / 24px` | `600` |
| Operational panel title | `12px` to `14px` | `600` |
| Standard body | `12px` to `14px` | `400` |
| Compact table/menu text | `10px` to `12px` | `400` or `500` |
| Label/caption | `9px` to `11px` | `400` or `500` |

Do not scale fonts with viewport width. Text must wrap or truncate deliberately;
it must never overlap adjacent controls.

## Buttons

- Use `.button` for explicit commands and `.icon-button` for familiar symbols.
- Use `.button--primary` for one primary action per surface.
- Use `.button--danger` only for confirmed destructive actions.
- Solid destructive buttons keep white text and use `--danger-hover` for a darker
  red hover state. They must never inherit the neutral button hover background.
- Use icon plus text for commands such as Upload, Archive, Restore, and Invite.
- Icon-only controls require `aria-label` and `title`.
- Keep action groups aligned and use an `8px` gap.

## Forms

- Use `.field` with a visible label.
- Place validation directly below the affected field using `.form-error`.
- Do not use placeholders as labels.
- Mask secrets and never return stored secret values to the browser.
- Use one column by default. Use multiple columns only when fields are short and
  remain readable at supported breakpoints.

## Operational Dialogs

Use `.dialog` with `.repository-dialog` for routine repository actions.

| Property | Value |
| --- | --- |
| Maximum width | `420px` |
| Internal padding | `18px` |
| Radius | `8px` |
| Title | `15px / 21px`, weight `600` |
| Description | `.dialog__description`, `10px / 15px` |
| Input/button height | `34px` |
| Close control | `32px` |
| Action gap | `8px` |

Dialog requirements:

- Title and description must state the exact operation and result.
- Rename changes only the item name. Moving is performed through Cut and Paste
  within the same room; cross-room operations are not supported.
- Archive/Restore uses a confirmation dialog and semantic action color.
- Routine dialogs stay compact. Larger dialogs require a workflow-specific class
  and a genuine need for additional fields or columns.
- All Radix `Dialog.Description` elements must use
  `className="dialog__description"` so typography is deterministic.

## Tables, Trees, and Explorer

- Tables are used for comparison; grid view is an optional visual alternative.
- Hover and selected states must occupy the same full row width.
- Use sticky table headers when the content pane scrolls.
- Tree indentation changes content position, not hover/selection width.
- Only the current folder uses the open-folder icon.
- Cut, Copy, and Paste are available from both the Explorer toolbar and context
  menu. They share one clipboard state and never permit cross-room operations.
- Explorer address bar, toolbar, location header, and status bar remain fixed.
- Folder tree, item content, and details body scroll independently.
- Context menus use compact rows and expose only valid operations.
- Copy and move operations never cross room boundaries.
- Multi-selection uses the same selected treatment in list and grid views.
- Support click, `Ctrl`/`Cmd` toggle, `Shift` range, select-all, and pointer-drag
  rectangle selection. Cap one batch at 100 visible items.
- The selection rectangle uses a subtle semantic accent fill and border and must
  not capture pointer input or obscure item labels.
- Pointer-drag selection begins only on blank Explorer content, never on an item,
  control, input, or link.
- Single-item commands such as Rename and Open are disabled for multi-selection.
- Batch lifecycle and clipboard commands must use one server-side transaction
  and show one selection-level result.

## Responsive Behavior

- Desktop Explorer: folder tree, content pane, and details pane.
- Tablet: narrower tree/content layout; details becomes an overlay.
- Mobile: hide the persistent tree, keep the content pane primary, and expose
  navigation through the compact shell.
- Controls may switch to icon-only presentation when their tooltip and accessible
  label remain available.
- Verify at desktop, tablet, and mobile widths without viewport-based font sizing.

## Syncfusion Components

- Use Syncfusion's Tailwind 3 theme as the base for React viewer and editor
  components. Do not reuse the legacy Contentverse theme or Syncfusion Material.
- Load Syncfusion styles in a component-specific stylesheet. Do not override
  Syncfusion's internal icon size, alignment, spacing, typography, or control
  selectors. Product consistency comes from selecting the supported Syncfusion
  theme rather than maintaining custom viewer CSS.
- Do not replace Syncfusion controls with look-alike markup.
- Viewer editing controls must be derived from the server-resolved document
  capabilities. A hidden or disabled control must correspond to a denied
  capability, not a hard-coded frontend flag.
- PDF page extraction is presented by Syncfusion as **Extract Pages** in Page
  Organizer. Blank-page insertion and PDF import remain distinct organizer
  operations.
- Browser-side changes are not a persisted Contentverse version until the
  version API confirms the new immutable artifact and audit event.

## New Component Checklist

Before considering a component complete:

1. Compare its typography, control heights, padding, border, and radius with an
   existing component of the same type.
2. Confirm hover, selected, focus, disabled, loading, empty, error, and
   permission-denied states.
3. Confirm text wraps or truncates without overlap.
4. Confirm keyboard operation and accessible labels.
5. Confirm desktop, tablet, and mobile behavior.
6. Add a shared class or update this document when a genuinely new component
   pattern is introduced.
# Forms catalog and editor shell

Forms is an Operations surface inside the existing `AppShell`. Its catalog reuses the Document Types table density, `room-summary-strip`, `admin-panel`, `compact-search`, existing status styles, standard buttons, and compact Radix dialogs. The editor uses the shared `page-heading` and `app-tabs`; it must not introduce a second shell, palette, typography system, generic button system, or decorative stepper. Creation choices may use three compact selectable cards because they represent genuinely different starting modes. All Forms-specific CSS must consume existing semantic tokens and collapse to a single-column settings layout on narrow screens.
