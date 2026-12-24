# Design

The one design language of the Backup Platform web UI: the shadcn default, Base UI flavour (`base-nova` in `components.json`), `neutral` base color. This document is the source of truth. Code that disagrees is a bug. There is no fourth redesign.

Every rule below is MUST, SHOULD or MAY and names its check: lint, component test, browser check or human review. A rule marked pending is not met yet; the linked ticket fixes it and removes the mark. Mechanics for the behaviour rules live in `INTERACTION.md`.

## Scope

- The UI MUST stay on Vite, Tailwind 4, React 19, shadcn (Base UI), TanStack Query and React Router. (human review)
- Roles MUST stay PlatformAdmin and UserAdmin. One UserAdmin belongs to exactly one workspace; a workspace can have several. There is no tenant picker after sign-in. (human review)
- Theme MUST default to `system`, with explicit light and dark. Language MUST be Turkish or English. (human review)
- The desktop layout MUST come first. Below 1024 px the app is view-only: status, recent backups and errors, plus the allowed actions in Mobile. (browser check)
- List and table pages MUST use the full content width. Settings and form pages MUST cap at about 960 px. (human review)

## Look and tokens

- The look MUST stay neutral, black, white and grays, with no extra brand or accent color. (human review)
- Code MUST use only the shadcn neutral tokens and the Tailwind names they produce (`bg-background`, `text-muted-foreground`, `border-primary`, ...). (lint)
- Code MUST NOT use a literal color, a hex value, `rgb()`, `hsl()`, `oklch()` or a default palette class such as `bg-red-500`. (lint)
- Backdrops MAY use `bg-scrim`. It is the only backdrop color and backdrops are its only use. (human review)
- Code MUST NOT add a token for surfaces, shadows or elevation. (human review)
- Keyboard focus MUST use `ring`. (human review)
- Type MUST be: page title 24 px semibold, section title 18 px semibold, body 14 px, supporting text 12 to 14 px. (human review)
- Spacing MUST be 24 px page padding, 24 px between sections, 16 px between form fields, 8 px between related elements, 240 px sidebar. (human review)
- Page spacing MUST come from shared layout components, not hand-set margins. (human review)

## Color

- Color MUST carry status only, never decoration. (human review)
- The only status colors MUST be success, warning, error or destructive, and in progress or info as neutral. (human review)
- Status colors MAY appear in `StatusBadge`, in shared notices that ask for action, in invalid fields and in destructive actions. (human review)
- Status colors MUST be defined once as status tokens next to the shadcn tokens in `src/index.css`, for light and dark, and consumed only as the color rules allow. (human review)
- `StatusBadge` MUST be the only way to show a status, and it MUST show every status. (component test)
- A status MUST NOT be color alone: always text, and an icon where space allows. (component test)
- Backup result, integrity verification, verified copies and restore test MUST stay separate facts, each with its own badge or count. One MUST NOT imply another: a successful backup does not prove integrity, and a usable copy is not a verified copy. An unmeasured fact MUST show as such, never as zero or healthy. (component test)
- Progress MUST stay neutral with visible text. (component test)
- A chart MUST NOT be added. (human review)

## Prohibitions

- Code MUST NOT use a gradient. (lint)
- Code MUST NOT use glassmorphism, backdrop blur or a frosted panel. (lint)
- Code MUST NOT use a large shadow. Only the shadcn defaults on layers are allowed; a work surface MUST stay flat. (lint and human review)
- Code MUST NOT use an emoji as an icon. Icons MUST come from `lucide-react`. (lint and human review)
- Code MUST NOT use decorative animation. Only loading indicators (`animate-spin`, `animate-pulse`) and open or close transitions (`animate-in`, `animate-out` with their fade, zoom and slide companions, and `transition-*` utilities) are allowed. (lint and human review)
- A card MUST NOT frame a single value, a page or another card. (human review)
- A page MUST NOT define its own table, list, card or button. (human review)
- Feature code MUST NOT hand-write surface or control styling, and MUST NOT use a raw `<input>`, `<button>` or `<select>`. (lint)
- A figure or empty state MUST NOT carry a decorative icon, and an icon MUST NOT sit in a bubble. (human review)
- Collapsed content MUST NOT nest. (human review)

## Layers

- `src/components/ui` MUST own base controls and neutral patterns: button, input, dialog, card, badge, `Notice`, `EmptyState`, `Section`, `PageHeader`, `StatusBadge`, `ConfirmDialog`. It owns the primitive and its accessibility. (human review)
- `src/components/data` MUST own record presentation: `DataTable`, `DataList`, `Pagination`. (human review)
- `src/components/layout` MUST own layout shells: `AppShell`, `PlatformShell`, `Sidebar`, `TopBar`, `Nav`. (human review)
- `src/features/<domain>` MUST own feature composition: one domain's screens, hooks and composed widgets. (human review)
- `src/pages/<route>` MUST own page assembly: the route entry, its data wiring and its layout. (human review)
- `src/lib` and `src/hooks` MUST stay shared helpers with no UI layer of their own. (human review)
- Dependencies MUST point toward shared code: pages to features, features to components, components to lib and hooks. `ui` and `data` MUST NOT import a feature or a page. The layout shell MAY read auth, tenant and notification context to draw the shell. (human review)
- A new base component MUST come from shadcn first. Only when shadcn has none is it written once in `src/components/ui`, with tokens only. (human review)

## Shared patterns

- `PageHeader` MUST be used once per page and once per layout, above the tab content, holding the only `h1`, optional breadcrumbs, an optional meta row, the description and the right-side actions. Tabs MUST sit below it. (human review)
- `Section` MUST be a bordered card from the shared component, never a border drawn by a page. It has a title, an optional description, an optional action on the same header row and the content. (component test)
- `plain` MAY be used only on the public product and privacy pages and inside another card or dialog, because those places already provide a frame; a new page MUST use the card default. The component test names every allowed place. (component test)
- A `Section` MUST NOT nest in another `Section` or in a card. A table MUST stand in its own frame instead of inside a section card. (human review)
- Filter and search controls MUST sit in one toolbar row above the list, wrapping only when space runs out. Active filters MUST be visible and cleared in one action. (component test)
- Form fields MUST come from `Field` plus `components/ui` controls, with label, hint and error bound for accessibility. A dialog form MUST use the shared dialog pattern. A validation message MUST say what is wrong and how to fix it. (component test)
- Errors MUST be mapped once in `src/lib/api/failure-messages.ts`. Known codes become plain field or inline messages; the technical banner is for 5xx and unknown codes only. (component test)
- A known error code MUST never show its raw code, HTTP status or backend message. A code that falls through to the technical banner MUST be fixed in the mapping, not with a page-level banner. (component test)
- A detail or settings page MUST show one topic at a time, and at 1440 x 900 its content MUST fit without scrolling with usual data; a table pages inside its frame. What does not fit MUST go into tabs with their own URL, or into one card with rows (name, present value, action on the right) instead of one card per value. A list page whose table shows its 25-row page MAY scroll. Tabs MUST NOT nest. Not met yet: the file operations tab of a backup (#1114). (browser check)
- `EmptyState` MUST be used when a list or section has no data: a title, one sentence, at most one action, no illustration. (component test)
- `Toast` MUST be used for transient feedback only. A failure that needs a decision MUST stay on the page. (human review)
- The sidebar MUST use the shadcn `Sidebar`, with an icon per item and short group labels, collapsing to icons only. There is no tenant switcher. (human review)

## Tables

- `DataTable` MUST be the only table for records compared by columns. (lint no-raw-table and human review)
- `DataTable` MUST handle loading (skeleton rows), empty (`EmptyState`) and error states inside the component. (component test)
- A page MUST pass columns and data. It MUST NOT render a table or build a list or card grid for tabular data. (lint no-raw-table and human review)
- File trees and activity feeds MAY use their own presentation. `src/features/file-browsing/file-tree-picker.tsx` is the tree example; a flat activity log may stay in `DataTable`. (human review)
- Every table MUST have search, at least one filter, sorting and paging. Once every table has them, the `DataTable` interface MUST require them so a missing one fails the type check. Two exceptions: a table whose rows all belong to one job and have nothing to search has no search field, and a list that can hold only a few rows with one meaningful field needs no filter. (component test)
- Loading, empty, no results, error, stale and unknown MUST be distinct states with distinct text. (component test)
- Stale data MUST keep its rows and show the last data time, or say the time is unknown. The backend decides what is stale; a refetch or a client fetch time does not. (component test)
- Row actions MUST live in a trailing menu inside the row. An action repeated per row MUST NOT be a primary button. (human review)
- Numeric, size, percentage and duration cells MUST be right-aligned with tabular numerals. (human review)
- A table MUST be its own frame, never a table inside a card inside a table. (human review)

## Sizes

- Every control MUST be at least 36 px with a fine pointer and 44 px on a coarse pointer. (component test)
- A dense table row MUST be 32 px at standard text size with a fine pointer. (component test)
- With a coarse pointer, a table row and every control in it, including the row menu, sorting headings and cell links, MUST be at least 44 px high and wide. (browser check)
- The in-row menu button MUST be 32 by 32 px with a fine pointer. (component test)
- A row MUST grow when larger text needs it. (browser check)
- These are product rules. The WCAG 2.2 target size criteria (24 px AA, 44 px AAA) have their own exceptions and do not replace them. (human review)

## Mobile

- Below 1024 px, a signed-in mutation MUST be hidden on pages, in dialogs and on direct links, and MUST send no request. (component test)
- Below 1024 px MAY be offered: ending one session, ending all sessions, "this was not me", sign-in and its second-factor steps, password reset, changing your own password, email verification, sign out, and opening a notification (which marks it read). (component test)
- Automatic requests that need no click MAY run below 1024 px: session refresh, passkey sign-in steps, and saving language or theme when the server stores them. (component test)
- A plain export or file link that changes nothing MAY be used below 1024 px. Starting a backup download MUST NOT be offered. (component test)
- The demo request on the public product page is not a signed-in mutation and MAY be used below 1024 px. (component test)
- Account deletion and passkey add or remove MUST NOT be offered below 1024 px. The page MUST say to use a computer. (component test)
- Below 1024 px, opening a notification MUST mark it as read, as on the desktop. Other notification changes, such as mark all as read, MUST stay hidden below 1024 px. (component test)
- If a workflow crosses below 1024 px, a new submission MUST NOT be possible, typed data MUST be kept or discarded only after asking, and the result of a request already sent MUST stay visible. When the window grows again, the workflow continues. (component test)
- A blocked action MUST say in plain words that a wider screen is needed: "Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin." (component test)

## Actions and dialogs

- One primary action per page MUST be the maximum, plus one per open dialog or wizard step. A card MUST NOT get its own. (human review)
- A secondary action MUST be outline or ghost. (human review)
- Every screen MUST be ordered as result, reason, action, detail. (human review)
- A destructive action MUST use the destructive variant and `ConfirmDialog`, naming what happens, who is affected and whether it can be undone. A high-risk action MUST ask for the object name. (component test)
- Every `ConfirmDialog` caller MUST state whether its action is destructive. A caller that does not MUST fail the type check; there is no default. (component test)
- Idle Escape MUST act like Cancel and never confirm. Focus MUST return to the control that opened the dialog, or to the row menu button when a menu item opened it. (component test)
- Escape MUST do nothing while the operation runs. An outside press MUST never close the dialog. (component test)
- An option that can lose data MUST NOT be the default. A duplicate submit MUST be blocked while an action runs. (component test)
- A button label MUST name the action, never a generic "OK". (human review)
- A question heading MAY appear only in a wizard step and a confirmation dialog. (human review)
- A wizard step MUST show one primary action; Back MUST be outline or ghost. (human review)

## Text and formatting

- Every user-visible string MUST go through the i18n helper (`tx()`), in Turkish and English. (human review)
- A shortened label MUST keep its full text available on hover, keyboard focus and touch, and showing it MUST NOT start the action behind it. (browser check; pending #1038)
- A page description, hint or error MUST wrap and MUST NOT be cut. (browser check; pending #1038)
- Switching Turkish and English MUST keep controls and table columns in place. (browser check; pending #1038)
- Sizes, dates, durations and percentages MUST use the shared formatters in `src/lib/format.ts`. A missing or unknown value MUST show as such, never as zero. (component test and lint)
- At 200% text size, content and function MUST remain complete, with nothing lost. (browser check; pending #1038)

## Outcomes

Mechanics for these rules are in `INTERACTION.md`.

- URL state: a navigable list SHOULD keep search, filter, sort and page in the URL; a transient edit MAY replace the history entry. (component test)
- Back and Forward MUST restore the list state the user left, including an out-of-range page. (component test)
- Unsaved changes: leaving a dirty form MUST ask first. Stay keeps the values; Discard leaves. (component test)
- Permissions: an action outside the role MUST be hidden; a temporarily unavailable action MUST stay visible, disabled, with a reason. The backend is the authority. (human review)
- Focus: a dialog MUST start on its first safe control (Cancel when there is no typed name) and return focus to its opener. Sorting MUST keep focus, and removing a row MUST move focus meaningfully. (component test)

## System states

Each row is a MUST. A component test checks it where one exists; otherwise human review does.

| State | Behaviour |
|---|---|
| First load | A skeleton shaped like the content |
| Background refresh | Existing data stays, with a refresh indicator if needed |
| Empty | Say there is no record; at most one action |
| No results | Say the filters matched nothing; offer to clear them |
| Error | A persistent inline message with a retry or a next step |
| No access | Say access is missing, never an empty list or a system error |
| Stale | Show the last data time; never present old data as current |
| Unknown | Never show as zero, success or healthy |

- The last successful backup and the last data update MUST stay separate facts. (component test)
- A freshness threshold MUST come from the backend or a domain rule, never an arbitrary frontend number. (component test)
- An error message MUST name the problem and the way out, without a raw exception or sensitive data. (human review)

## Checks

- Every visual change MUST be checked in light and dark. (human review)
- Every changed page MUST have a page test with an axe check. (component test)

## Lint today

Lint is not the whole document. These are exactly the rules it checks today.

- `no-raw-table`: a raw JSX `<table>`, `<thead>`, `<tbody>`, `<tfoot>`, `<tr>`, `<td>` or `<th>`.
- `no-base-control`: a raw `<button>`, `<input>`, `<select>`, `<textarea>`, `<dialog>` or `<h1>`; a hand-styled card surface; a locally defined `Table`, `Card`, `Button`, `Input`, `Select`, `Textarea`, `Dialog` or `Badge`; a direct `@base-ui/react` import.
- `no-literal-colors`: a hex, `rgb()`, `hsl()`, `oklch()` and similar literal in a JSX class string or in a color-like inline style property.
- `no-palette-classes`: a Tailwind palette class such as `bg-red-500` in a JSX class string.
- `no-decorative-effects`: `bg-gradient-*`, Tailwind 4 `bg-linear-*`, `bg-radial*` or `bg-conic*`, an arbitrary linear, radial or conic gradient, `from-`, `via-` or `to-*`, `backdrop-blur*`, `blur*`, `drop-shadow*` or `shadow*` (except `shadow-none`) in a JSX class string.
- `no-em-dash`: an em dash in a string literal, template text, JSX text or identifier.
- `no-comments`: any comment except a tooling directive (`@ts-`, oxlint or eslint, `@vitest`, biome, istanbul or c8, `#__PURE__`, `// <`).
- `no-hand-format`: `toLocaleString`, `toLocaleDateString`, `toLocaleTimeString` or `toFixed`, an `Intl.NumberFormat` or `Intl.RelativeTimeFormat`, or an `Intl.DateTimeFormat` with `dateStyle` or `timeStyle`, outside `src/lib/format.ts`. Calendar weekday and month labels and `formatToParts` parsing are not display formatting and stay allowed.
- `no-emoji`: an Extended_Pictographic character or a regional indicator in a string literal, template text or JSX text. An emoji used as an image or through a variable is human review.
- `no-decorative-animation`: an `animate-*` class other than `animate-spin`, `animate-pulse`, `animate-in`, `animate-out` or `animate-none`; an arbitrary `[animation:...]` property; or an inline `animation*` style property other than `none`. Transition choices and keyframes in `index.css` are human review.
- Production scope: the visual rules are errors on `src/features/**/*.tsx`, `src/pages/**/*.tsx`, `src/components/data/**/*.tsx` and `src/components/layout/**/*.tsx`, excluding tests. Em dash, comments and hand formatting are errors on all `src/**/*.ts` and `src/**/*.tsx`, excluding tests and `src/lib/format.ts` for hand formatting. `src/lib/api/generated.ts` is ignored.

## Changing this document

- A change to the product's look MUST start here, in a pull request that edits this file before any code. (human review)
- A rule MUST name its check, and a new lint rule MUST ship with valid and invalid cases. (human review)
- Visual checks MUST use browser screenshots taken by hand. A screenshot baseline service or a new dependency MUST NOT be added. (human review)
