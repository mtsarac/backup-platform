# Interaction mechanics

How the behaviour rules in `DESIGN.md` are built. Outcomes stay in `DESIGN.md`; this file holds the mechanics.

## URL state and history

- Lists use `useUrlParams` from `src/features/lists/url-params.ts`. It keeps unrelated parameters, deletes empty values and accepts `{ replace: true }`.
- A meaningful choice (page, sort, filter) pushes a history entry. Typing in a search box, or clamping an out-of-range page, replaces it.
- Changing a filter resets the page to 1. `pageParam` clamps a bad page to 1 and a page past the end to the last page.
- `dayParam` accepts only a complete `YYYY-MM-DD` day. `oneOf` keeps a value only when it is an allowed option.
- `DataTable` replaces the URL when the current page is past the last page.
- Back and Forward tests cover the request mapping, sort focus and an out-of-range page, for example in `src/features/restores/restores.test.tsx`.
- A local, ephemeral picker may keep its selection in component state instead of the URL.

## Mobile

- `useLargeScreen` in `src/hooks/use-large-screen.ts` is the only width source; the breakpoint is 1024 px.
- Every mutation goes through TanStack Query. The global `MutationCache` in `src/lib/query-client.ts` refuses a mutation below 1024 px unless the mutation sets `meta: desktopException` from `src/lib/desktop-only.ts`. The exceptions are the list in `DESIGN.md`, marked at the mutation itself.
- An action that sends several requests runs in `runDesktopAction`, so the width is decided once at the start and every request of that action can finish.
- A refused mutation throws `DesktopRequiredError`, which renders as the desktop notice through `ErrorNotice`, never as a server failure.
- Controls are hidden with `useLargeScreen` at the page, dialog and row level. `DataTable` already hides row menus and bulk selection below 1024 px. `ConfirmDialog` disables its confirm and shows the notice unless it sets `desktopException`.
- A page that exists only to change data renders its header, the notice and a link back to its list, with no form.
- A direct-link page keeps its read-only data and shows the notice where the blocked action would be.
- Typed data stays when the window shrinks; a submission already sent keeps its result visible. When the window grows again, the controls return.

## Unsaved changes

- `useLeaveGuard` in `src/features/backup-jobs/discard-changes-link.tsx` combines React Router's `useBlocker` with `beforeunload`.
- A blocked navigation opens the shared `ConfirmDialog`. Stay calls `blocker.reset()`; Discard calls `blocker.proceed()`.
- The dialog states that the typed values are lost, since they cannot be recovered.
- Tests cover unload, keeping values on Stay, leaving on Discard and a reset guard after a successful save.

## Permissions

- The backend decides. The UI hides an action the role cannot use and shows a disabled control with a reason only when the action is temporarily unavailable (for example, a pending session revoke).
- A 403 maps to the shared message in `src/lib/api/failure-messages.ts`. It never becomes an empty list.
- A page without access renders a no-access state with a way back. `src/pages/platform/platform-plans-page.tsx` has an explicit forbidden branch to copy.
- The platform surface is for PlatformAdmin only. A UserAdmin gets the shared platform-only message.

## Focus and keyboard

- A modal dialog moves focus inside and keeps it there. `ConfirmDialog` starts on Cancel when no name must be typed; a typed-name dialog requires the exact name before it can confirm.
- Closing a dialog returns focus to the control that opened it. When a menu item opened it and the menu is gone, focus goes to the row menu trigger.
- Escape closes only an idle dialog. It does nothing while a request runs, and an outside press never closes a confirmation.
- Sorting keeps focus on the sorting control. Removing a row has no focus handling today, so focus falls to the document body; the target is the next row or the list heading, and no ticket covers it yet.
- Follow the WAI-ARIA Authoring Practices modal dialog pattern for details.

## Formatting

- Use `src/lib/format.ts`: `formatBytes`, `formatDateTime`, `formatDateTimeInZone`, `formatDay`, `formatDateOnly`, `formatRelativeTime`, `formatSeconds`, `formatDuration`.
- Numbers follow the current locale. Dates use the user's time zone unless a screen must show the server's zone, then `formatDateTimeInZone`.
- A null, empty or invalid value shows the fallback (`-` by default), never zero. An unknown value gets an explicit word such as "Bilinmiyor" or "Ölçülmedi".
- Durations use the shared minute and second text. Do not concatenate units by hand.
- A screen that formats a value itself is a bug. The transferred amount in copy repair is a known case and is tracked by #1039.

## Stale data

- The backend or a domain rule supplies the stale signal and the source timestamp. The frontend invents no threshold.
- Stale rows stay visible with the last data time beside them, or with an explicit "time unknown" note.
- A refetch, a pending request or a client fetch time is not staleness. Loading, empty, no results, error and stale stay separate.
- `src/pages/discovery/instance-detail-page.tsx` is the current example: it derives the stale note from the instance data and passes it to the databases section.
