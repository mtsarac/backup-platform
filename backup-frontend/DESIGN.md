# Design

The single source of truth for the Backup Platform web UI. There is one design language, and it is the shadcn default: the Base UI flavour (`base-nova` in `components.json`) with the `neutral` base color. Visual reference: the examples at ui.shadcn.com. This document is protected by rules and review; there is no fourth redesign.

Goal: a consistent, plain, easy-on-the-eyes interface. Anything not allowed here is not allowed.

## Scope

- Stack: Vite, Tailwind 4, React 19, shadcn (Base UI), TanStack Query, React Router. Unchanged.
- Roles: PlatformAdmin and UserAdmin. Each UserAdmin belongs to exactly one workspace (tenant); a workspace can have several UserAdmins. After sign-in there is no tenant picker; the user lands on the panel.
- Theme: `system` by default, with explicit light and dark. Language: Turkish and English.
- Desktop first. Mobile is view-only: status, recent backups, errors.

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

One per page. The only `h1`, optional breadcrumbs, optional meta row (a `StatusBadge`), and the page actions. One primary button per page; further actions are `outline` or `ghost`.

### DataTable

The only table. Built on the shadcn `Table` and TanStack Table. Every list of records uses it. Provides:

- Sorting, filtering, pagination.
- Loading (skeleton rows), empty (`EmptyState`), and error states, each handled inside the component.
- Row actions in a trailing `DropdownMenu`. Actions repeated per row are never primary buttons.

Pages pass columns and data. They do not render `<table>`, and do not build lists or card grids for tabular data. Small screens show the view-only layout from the mobile rule below.

### Form fields

A `Field` wraps one control with its label, hint, and error, all bound for accessibility. Inputs, selects, checkboxes, radios, and switches come from `components/ui`. Forms in dialogs use the shared dialog pattern. Validation messages say what is wrong and how to fix it.

### StatusBadge

The only way to show a status. It maps a status to a label, an icon, and a status-token variant. Colors are the status-only set above. Plain `Badge` is for neutral tags, never for status. There is no second status component: `StatusBadge` accepts a domain status, a level, or an explicit variant, and every mapping (domain dictionary, level labels, and level-to-variant) lives once in `src/lib/status.ts`. A status is never color alone: always text, and an icon where space allows.

Backup facts stay separate: backup result, integrity verification, verified copies, and restore test are shown as distinct facts, each with its own badge or count. One fact never implies another (a successful backup does not prove integrity; usable copies are not verified copies). Unknown or not measured is shown as such (for example "Bilinmiyor" or "Ölçülmedi"), never as zero and never as healthy.

### Error display

Errors are mapped once, in `src/lib/api/failure-messages.ts`. Known API validation and conflict codes become plain field-level messages (on the field, through `fieldErrors`) or a plain inline message. The alarming error banner with a copyable technical code is reserved for 5xx responses and unknown codes, where the code helps support. Known codes never show their raw code, HTTP status, or backend message in technical details. Every form and mutation goes through this mapper; a code that falls through to the banner is a bug in the mapping, not a reason to add a page-level banner.

### ConfirmDialog

Every destructive or irreversible action asks through `ConfirmDialog` (built on `AlertDialog`). It names the object and the consequence; the confirm button is the destructive variant. No `window.confirm`.

### EmptyState

Shown when a list or section has no data. A title, one sentence, and at most one action. No illustration, no decorative icon.

### Toast

Transient feedback for a completed action, through the single toast component (Sonner). Failures that need a decision stay on the page in an inline alert, not in a toast.

### Sidebar groups

Navigation uses the shadcn `Sidebar`. Items are grouped under short group labels, with one active item. The tenant surface and the platform surface use the same component with different groups. There is no tenant switcher.

## Rules for features

- Every user-visible string goes through the i18n helper (`tx()`), in TR and EN.
- State is never color alone.
- Every control has a minimum target of 36 px with a mouse and 44 px on touch.
- Mobile is view-only: status, recent backups, errors. Mutating flows stay desktop.
- Light and dark must both be checked for any change; there is no literal color to break.

## Enforcement

Lint and review reject the following under `src/features/` (and any page code outside `src/components/ui`):

1. A raw `<table>`, `<thead>`, `<tbody>`, `<tr>`, `<td>`, `<th>`.
2. A custom color class, a literal color, or a default Tailwind palette class.
3. A base control (button, input, select, textarea, dialog, card, badge, table) defined or hand-styled outside `src/components/ui`, instead of imported from it.
4. A gradient, backdrop blur, large shadow, or emoji icon.

The rule is implemented in `lint/design-language.js` and runs as an `error` in `bun run lint` and CI.

## Changing this document

A change to the look of the product starts here, in a pull request that edits this file, before any code. Code that disagrees with this file is a bug in the code.
