# Contentverse Forms Accessibility Audit

**Standard:** WCAG 2.2 Level AA  
**Implementation review date:** August 18, 2026  
**Surfaces:** Forms catalog and creation dialog, web-form designer, shared form
renderer and preview, and the hosted respondent experience

## Outcome

The Forms accessibility implementation baseline is complete. The shared
renderer and designer now expose native form relationships, predictable
keyboard behavior, visible focus, status announcements, error recovery,
reflow, reduced-motion behavior, and forced-colors support without introducing
a separate visual language from Contentverse.

The production web build passes. A signed-in Chromium accessibility-tree and
keyboard audit verified the catalog/create flow at 320 CSS pixels. Final
release approval still requires the normal human assistive-technology matrix
with NVDA/Firefox, JAWS/Chrome, and VoiceOver/Safari against a representative
published form; this is a release sign-off activity, not an implementation gap.

## Remediation completed

| Area | Implementation | Principal WCAG criteria |
| --- | --- | --- |
| Field names and instructions | Inputs have stable IDs and explicit labels; help text is connected with `aria-describedby`; email, telephone, and OTP fields expose appropriate autocomplete purpose. | 1.3.1, 1.3.5, 3.3.2, 4.1.2 |
| Choice fields | Radio, checkbox, Yes/No, and consent controls use `fieldset`/`legend`; required state and checked state are programmatic. | 1.3.1, 3.3.2, 4.1.2 |
| Keyboard operation | Editor/page tabs and creation choices use one roving tab stop, arrow-key selection, Home/End navigation, and native buttons. Field selection and reorder controls are separate buttons, avoiding nested interactive content. | 2.1.1, 2.1.2, 2.4.3, 4.1.2 |
| Focus visibility and recovery | Interactive elements retain a two-pixel focus indicator. Submission errors receive focus, and entering Review moves focus to its heading region. | 2.4.3, 2.4.7, 2.4.11, 3.3.1 |
| Status and errors | Loading, publication, upload/scan progress, completion, and asynchronous errors are exposed through appropriate status or alert live regions. Decorative icons are hidden from accessibility APIs. | 1.1.1, 3.3.1, 4.1.3 |
| Toggle state | Design-surface, preview-device, field-selection, and signature-mode buttons expose their selected state with `aria-pressed`. | 1.3.1, 4.1.2 |
| Signature fallback | Drawn signatures identify the canvas as an image and provide an equivalent keyboard-operable typed-signature mode. | 1.1.1, 2.1.1 |
| Reflow and motion | The catalog/create flow reflows without document-level horizontal scrolling at 320 CSS pixels. Global reduced-motion rules suppress non-essential animation and smooth scrolling. | 1.4.10, 2.3.3 |
| High contrast | Forced-colors rules preserve focus and selection boundaries; meaning is exposed programmatically and is not dependent on color alone. | 1.4.1, 1.4.11 |

## Verification evidence

- `npm.cmd run build` completed successfully after TypeScript and Vite
  production compilation.
- The browser accessibility tree exposes one named `main`, the New form dialog
  with its title and description, and a named `radiogroup` containing three
  named radio choices.
- Only the checked creation choice has `tabIndex=0`; the other choices have
  `tabIndex=-1`.
- Pressing Arrow Right on Blank web form moved focus and checked state to Upload
  PDF.
- The keyboard-focused option computed to a solid 2px focus outline.
- At a 320px viewport, both document and body width remained 320px with no
  document-level horizontal overflow.
- The tested dialog heading contrast measured 17.86:1. Existing Contentverse
  semantic color tokens and native boundaries remain the source of truth for
  the other shared controls.

## Release sign-off matrix

Before GA, test one representative published form containing every field type,
conditional visibility, a validation error, a supporting-file upload, typed
signature, review, and completion in the following combinations:

1. NVDA with Firefox on Windows.
2. JAWS with Chrome on Windows.
3. VoiceOver with Safari on macOS and iOS.
4. Windows High Contrast and 200% browser zoom.
5. Keyboard-only completion from link opening through receipt.

Any product-specific failure found in that matrix blocks accessibility release
approval and must be recorded here with its bounded exception or remediation.
