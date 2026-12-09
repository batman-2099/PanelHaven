# Design: Panel Haven

Shared system for the existing application screens. Preserve routes, controls, permissions, and behavior when changing presentation.

## System
- Genre: a compact reading workspace, with grouped navigation and cover-led shelves inspired by [BookOrbit](https://github.com/bookorbit/bookorbit).
- Theme: Panel Haven’s blue accent on a charcoal canvas, with navy navigation and inset panels.
- Signature: publisher shelves, comicbook cover stacks and private reading progress.
- Keep the existing icon and wordmark assets unchanged.
- Use native HTML controls and the existing JavaScript; no UI framework or font dependency.

## Tokens
`web/wwwroot/tokens.css` is the source of truth; `base.css` contains only shared platform foundations. `styles.css` owns components and screen layouts.
- Canvas: `--canvas`; surfaces: `--surface`, `--surface-inset`, `--surface-control`.
- Text: `--ink`, `--muted`; boundaries: `--line`, `--divider`.
- Blue: primary actions, links, selection and focus.
- Green: saves and progress; yellow: missing issues and intake; red: destructive actions and errors.
- Every action fill has readable paired ink; color never replaces labels.
- Typography: `--font-body`, native system sans; 16px body, 14px labels, 1.2rem section heads, 1.728rem page heads.
- Spacing: quarter-rem through 2.5rem shared tokens. Controls retain 44px minimum targets.
- Shapes: small radii on controls and cover art; a larger radius and a quiet border distinguish shelves, dialogs and settings groups.
- Secondary buttons and disclosures use divider borders; quiet actions use text without a resting outline. Inputs retain stronger boundaries and all controls retain visible keyboard focus.
- Cover titles use a semibold weight above muted metadata. Series stacks step by 2px and 4px, with a slim progress bar beside its percentage.

## Layout
- Desktop: persistent library navigation beside the workspace. On small screens navigation is compact; the reader always has the full window.
- Library: searchable catalog with a visible area heading. Keep list management, arrangement, selection and filters available without letting controls overwhelm the covers.
- Cover columns adapt to the available width; at 650px and below, covers use two columns.
- Settings: section navigation beside the form on desktop, wrapping above it on narrow screens.
- Forms and dialogs preserve existing validation, loading, empty, failure and confirmation states.
- Native dialogs contain their own scroll; wide comparisons use an explicit scroll region.

## Motion and access
- No decorative motion or reveals. Reduced motion disables transitions and animation.
- Instant visible focus rings, logical DOM order, native labels and dialogs, keyboard-operable controls.
- Content and safety guidance remain unchanged except presentation punctuation and heading hierarchy.

## Exports
`web/wwwroot/tokens.css`; no framework-specific export required.
