# Design

The single source of truth for the Backup Platform web UI. There is one design language, and it is the shadcn default: the Base UI flavour (`base-nova` in `components.json`) with the `neutral` base color. Visual reference: the examples at ui.shadcn.com. This document is protected by rules and review; there is no fourth redesign.

Goal: a consistent, plain, easy-on-the-eyes interface. Anything not allowed here is not allowed.

## Scope

- Stack: Vite, Tailwind 4, React 19, shadcn (Base UI), TanStack Query, React Router. Unchanged.
- Roles: PlatformAdmin and UserAdmin. Each UserAdmin belongs to exactly one workspace (tenant); a workspace can have several UserAdmins. After sign-in there is no tenant picker; the user lands on the panel.
- Theme: `system` by default, with explicit light and dark. Language: Turkish and English.
- Desktop first. Mobile is view-only: status, recent backups, errors.
- Width: list and table pages use the full content width; settings and form pages are limited to about 960 px.

## Surfaces

| URL | Who | Content |
|---|---|---|
| `/` | Visitor | Product introduction, plans (1, 2, 5, 20, 50 GB), Sign in and Request demo at the top right. Copy in TR and EN |
| `/tenants/:id` | UserAdmin | Computers, backup jobs, backups, restore, shares, quota, settings |
| `/platform` | PlatformAdmin | Tenants, users, plans, storage, shared backups, demo requests, notification settings |

## Theme and tokens

- Tokens are the shadcn default neutral theme: `background`, `foreground`, `card`, `popover`, `primary`, `secondary`, `muted`, `accent`, `destructive`, `border`, `input`, `ring`, `sidebar*`, `chart-*`, and `radius`. They live in `src/index.css` as CSS variables for `:root` and `.dark`, mapped through `@theme inline`.
- Use only the Tailwind names those tokens produce (`bg-background`, `text-muted-foreground`, `border`, `bg-primary`, ...). Never a literal color, hex value, `rgb()`, or a default palette class such as `bg-red-500`.
- No extra brand or accent color. The UI is neutral: black, white and grays. Keyboard focus uses `ring`.
- Do not add custom tokens for surfaces, shadows, or elevation.

### Typography and spacing

| Element | Value |
|---|---|
| Page title (`h1`) | 24 px, semibold |
| Section title (`h2`) | 18 px, semibold |
| Body text | 14 px |
| Supporting text | 12-14 px |
| Page padding (desktop) | 24 px |
| Between sections | 24 px |
| Between form fields | 16 px |
| Between related elements | 8 px |
| Sidebar width | 240 px |

- Use the shared layout components for page spacing; do not set page margins by hand.
- Content must not be clipped at 100%, 125% or 150% text size, and long Turkish and English strings must wrap.
- One page-level primary action is the maximum; secondary actions are `outline` or `ghost`.

### Color is for status only

Color carries meaning, never decoration. The only colored states:

| State | Use | Source |
|---|---|---|
| Success | Backup completed, healthy | status token |
| Warning | Partial, stale, near quota | status token |
| Error / destructive | Failed, destructive action | `destructive` |
| In progress / info | Running, queued | neutral or status token |

- Status colors are defined once, as status tokens next to the shadcn tokens in `src/index.css` (light and dark), and are consumed only by `StatusBadge` and the destructive variants of base controls.
- A status is never color alone: always text, and an icon where space allows.
- Everything else is neutral.

## Prohibitions

- No gradients.
- No glassmorphism: no backdrop blur, no translucent frosted panels.
- No large shadows. Only the shadcn defaults on layers (menus, popovers, dialogs); work surfaces are flat.
- No emoji as icons. Icons come from `lucide-react`.
- No decorative animation. Only the shadcn state transitions of the base components (open/close, hover, focus).
- No card unless it frames a real group. Never a card around a single value, a page, or another card.
- No page-specific table, list, card, or button.
- No custom color classes and no literal colors.
- No hand-written surface or control styling (`rounded-xl border ...`, raw `<input>`, raw `<button>`, raw `<select>`).
- No decorative icons on figures or empty states, no icon bubbles.
- No question as a section heading.
- No nested collapsed content.

## Base components: `src/components/ui`

`src/components/ui` is the only place base components live. Use the shadcn Base UI defaults as the starting point and preserve existing accessibility and component APIs during migration.

- Features never define a table, card, button, input, select, dialog, or any other base control. Features compose these.
- A new base component is added from shadcn first. Only when shadcn has none does it get written, once, in `src/components/ui`, with tokens only.

## Shared patterns

These shared patterns are the target for subsequent tickets. Pages will migrate to them incrementally.

### PageHeader

One per page and one per layout: the header is rendered above the tab content, never inside it, so switching tabs never changes the title, description or primary action. It holds the only `h1`, optional breadcrumbs above the title on detail pages (`Computers > prod-pc`), an optional meta row (a `StatusBadge`), the description and the page actions on the right. Tabs sit below the header. One primary button per page; further actions are `outline` or `ghost`.

### Section

Sections are bordered cards: a title, an optional description, an optional action on the same header row, and the content. Never nest a section in a section or in a card. Tables sit in their own frame instead of inside a section card.

### Filter toolbar

Filter and search controls sit in one toolbar row above the list, wrapping only when space runs out. Active filters are visible and clear in one action; filter, sort and page state belong in the URL where the list supports it.

### DataTable

The only table. Built on the shadcn `Table` and TanStack Table. Every list of records uses it. Provides:

- Sorting, filtering, pagination.
- Loading (skeleton rows), empty (`EmptyState`), and error states, each handled inside the component.
- Row actions in a trailing `DropdownMenu`. Actions repeated per row are never primary buttons.
- Dense rows: 32 px in tables.
- Numeric, size, percentage and duration cells are right-aligned with tabular numerals.
- No-results and stale states are distinct from empty and loading.
- The table is a frame of its own, never a table inside a card inside a table.

Pages pass columns and data. They do not render `<table>`, and do not build lists or card grids for tabular data. Small screens show the view-only layout from the mobile rule below.

### Form fields

A `Field` wraps one control with its label, hint, and error, all bound for accessibility. Inputs, selects, checkboxes, radios, and switches come from `components/ui`. Forms in dialogs use the shared dialog pattern. Validation messages say what is wrong and how to fix it.

### StatusBadge

The only way to show a status. It maps a status to a label, an icon, and a status-token variant. Colors are the status-only set above. Plain `Badge` is for neutral tags, never for status. There is no second status component: `StatusBadge` accepts a domain status, a level, or an explicit variant, and every mapping (domain dictionary, level labels, and level-to-variant) lives once in `src/lib/status.ts`. A status is never color alone: always text, and an icon where space allows.

Backup facts stay separate: backup result, integrity verification, verified copies, and restore test are shown as distinct facts, each with its own badge or count. One fact never implies another (a successful backup does not prove integrity; usable copies are not verified copies). Unknown or not measured is shown as such (for example "Bilinmiyor" or "Ölçülmedi"), never as zero and never as healthy.

### Error display

Errors are mapped once, in `src/lib/api/failure-messages.ts`. Known API validation and conflict codes become plain field-level messages (on the field, through `fieldErrors`) or a plain inline message. The alarming error banner with a copyable technical code is reserved for 5xx responses and unknown codes, where the code helps support. Known codes never show their raw code, HTTP status, or backend message in technical details. Every form and mutation goes through this mapper; a code that falls through to the banner is a bug in the mapping, not a reason to add a page-level banner.

### ConfirmDialog

Every destructive or irreversible action asks through `ConfirmDialog` (built on `AlertDialog`, with `bg-scrim` for the backdrop). It has alert dialog semantics: it does not dismiss on Escape or an outside press, and cancelling is an explicit button. It names the object and the consequence; the confirm button is the destructive variant. No `window.confirm`.

### EmptyState

Shown when a list or section has no data. A title, one sentence, and at most one action. No illustration, no decorative icon.

### Toast

Transient feedback for a completed action, through the single toast component (Sonner). Failures that need a decision stay on the page in an inline alert, not in a toast.

### Sidebar groups

Navigation uses the shadcn `Sidebar`. Every item has an icon, and items are grouped under short group labels: tenant `General` (Dashboard, Computers, Backup jobs, Backups), `Storage`, `Administration`. It collapses to icons only. The tenant surface and the platform surface use the same component with different groups. There is no tenant switcher.

## Rules for features

- Every user-visible string goes through the i18n helper (`tx()`), in TR and EN.
- State is never color alone.
- Every control is at least 36 px with a mouse and 44 px on touch. Dense table rows stay 32 px.
- Mobile is view-only: status, recent backups, errors. Mutating flows stay desktop.
- Light and dark must both be checked for any change; there is no literal color to break.

## Actions

- Order every screen as result, reason, action, detail.
- One primary action per page. If none is needed, add none.
- Destructive actions use the destructive variant and `ConfirmDialog`, naming what happens, who is affected and whether it can be undone. High-risk actions ask for the object name.
- Options that can lose data are never the default.
- Block duplicate submits while an action runs.
- Button labels name the action ("Delete backup"), not a generic "OK".
- Mobile never offers mutations.

## Freshness and system states

| State | Behaviour |
|---|---|
| First load | A skeleton shaped like the content |
| Background refresh | Existing data stays, with a refresh indicator if needed |
| Empty | Say there is no record; at most one action |
| No results | Say the filters matched nothing; offer to clear them |
| Error | A persistent inline message with a retry or a next step |
| No access | Say access is missing, never show an empty list or a system error |
| Stale | Show the last data time; never present old data as current |
| Unknown | Never show as zero, success or healthy |

- The last successful backup and the last data update are separate facts.
- Freshness thresholds come from the backend or domain rules, never from arbitrary frontend numbers.
- Toasts are for transient feedback only; a failure that needs a decision stays on the page.
- Error messages name the problem and the way out, without raw exceptions or sensitive data.

## Pull request review

- [ ] Matches DESIGN.md and ADR 0004, using shared components.
- [ ] Typography, spacing and control sizes match this document.
- [ ] Colors are status only; no literal or palette colors.
- [ ] Status text is understandable without color; backup result, verification and restore test are not conflated.
- [ ] At most one primary action; destructive consequences and reversibility are clear.
- [ ] Loading, empty, no-results, error, unknown and stale states are handled.
- [ ] Dates, durations, sizes and percentages use the shared formatters.
- [ ] TR and EN strings are complete.
- [ ] Light and dark, text size, keyboard, focus, accessible names and contrast are checked.
- [ ] Mobile offers no mutations.
- [ ] A page test with axe covers every changed page.
- [ ] Lint, typecheck, tests and build pass.

## Enforcement

Lint and review reject the following under `src/features/` (and any page code outside `src/components/ui`):

1. A raw `<table>`, `<thead>`, `<tbody>`, `<tr>`, `<td>`, `<th>` (`no-raw-table`).
2. A literal color or a default Tailwind palette class (`no-literal-colors`, `no-palette-classes`).
3. A base control (button, input, select, textarea, dialog, card, badge, table) defined or hand-styled outside `src/components/ui`, instead of imported from it (`no-base-control`).
4. A gradient, backdrop blur, decorative shadow, or emoji icon (`no-decorative-effects`).

The rules are implemented in `lint/design-language.js` with valid and invalid test cases, and run as `error` in `bun run lint` and CI. Every rule change ships with its test cases.

## Changing this document

A change to the look of the product starts here, in a pull request that edits this file, before any code. Code that disagrees with this file is a bug in the code.
