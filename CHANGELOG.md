# Changelog

All notable changes to OfficeBuffet are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/). The version lives in `OfficeBuffet.csproj` (`<Version>`).

## [1.8.0] - 2026-12-07

### Added
- Item photos: the supervisor can upload a photo for each item (Items → edit, «عکس کالا»); the browser shrinks it
  to about 600px first. Photos are files in an `item-images` folder next to the database, so back it up with the
  database. Items without a photo show one shared placeholder picture.

### Changed
- Colleague's menu: one product per row, with the photo, the name and price, and the count buttons; two columns on
  wide screens. The manager's order screen keeps its compact tiles.

## [1.7.0] - 2026-12-02

### Added
- Menu hours per category (display only): the supervisor sets when a category is shown expanded in the colleague's
  menu, e.g. breakfast in the morning, coffee after it, snacks in the afternoon. Outside its hours it starts
  collapsed, and while the page stays open categories open and close as their hours begin and end; colleagues can
  still open any category by hand. Ordering hours are separate and unchanged. Without any menu hours the first
  category open now starts expanded, as before.

### Changed
- A payment the manager records needs a photo of the bank receipt, unless «نقدی» (cash) is chosen; the server
  refuses a non-cash payment without one. The photo is kept with the payment («مشاهده فیش» in the history), the
  same photo can't be used twice, and cash payments are marked «نقدی». Payments recorded before stay as they are.
- Colleague's request page: two tabs, «منو» and «درخواست‌های من» (with the pending count), switched in place so
  the cart is kept; after sending, it opens «درخواست‌های من». Menu categories open and close on their title
  (accordion); the first one open right now starts open, and a closed category shows how many are picked from it.

## [1.6.0] - 2026-11-23

### Added
- Two staff levels. **مسئول بوفه** (pantry supervisor) can do everything; **بوفه‌دار** (pantry operator) does the
  daily work: requests and orders (including edits, voids and undo), receipt review, payments, settling
  individual accounts and full reports. System configuration stays with the supervisor: items, menu and prices,
  people, staff groups and allowed debts, bank cards, accounts, the security log, the money unit, and starting or
  ending a settlement drive. The server enforces it; the operator doesn't see those pages. The supervisor creates
  accounts with a level and can change it (which signs that account out everywhere). Existing accounts become
  supervisors and stay logged in.
- Allowed debt per person: when set, it wins over the person's staff group limit, higher or lower; empty means
  the group's limit applies.
- Money unit: the supervisor chooses toman or rial for everyone (settings). Amounts are stored in toman, so
  switching changes only what is shown and typed (×10); rial amounts must end in 0. Notifications, messages and
  Excel price imports follow the unit.
- Receipt approvals and rejections, starting and ending a settlement drive, level changes, allowed-debt changes and
  the money unit are written to the security log, with who did them.

### Changed
- Settings, items and people are split into tabs instead of one long page: settings (general, accounts, cards,
  security; the operator sees general and password), items (items, menu categories) and people (people, staff
  groups). The add forms stay closed until «… جدید» or an edit button opens them.

## [1.5.0] - 2026-11-23

### Added
- The manager can correct a receipt's amount or card, before or after approval. After approval the recorded
  payment is voided with the reason (kept in history) and the corrected one is recorded on the same date; the
  original amount stays visible to the manager and the colleague, who is notified.
- Undo for reviewed receipts: an approved receipt goes back to pending (its payment is voided with a reason) and
  can be approved, corrected or rejected again; a rejected one simply goes back to pending. Both are refused when
  a settlement has already closed that payment's period. Corrections and undos are written to the security log.
- Before a receipt is sent, the colleague confirms the amount, shown large, in words and with the card.
- Allowed debt per staff group: during a settlement drive, members whose debt for the drive's period is within
  their group's limit can still order; above it they must pay at least the excess first. 0 (and no group) keeps
  the old rule: any debt blocks. The manager's debtor list marks who is blocked with a lock, colleagues see how
  much they must pay to order again, and limit changes are written to the security log.

### Changed
- Amount fields show thousands separators while typing and the amount in words underneath
  ("۴٬۰۰۰٬۰۰۰ — چهار میلیون تومان"); the manager's receipt cards show the amount in words too.

### Fixed
- Card balances: money paid without a card (or paid into a card beyond its purchases) now pays off the oldest
  unpaid purchases first, whatever card they belong to. Before, it filled the cards in card order, so a payment
  for last week's coffees could show this week's breakfasts as a coffee-card debt. Totals are unchanged.
- The receipt form no longer pre-selects a card that isn't owed anything; it picks where the debt actually is.

## [1.4.0] - 2026-11-14

### Added
- Payment receipts: a colleague sends a photo of the bank receipt with the amount (with "fill my debt" buttons)
  from the new «ثبت فیش» tab; the manager reviews the photo in the new «بررسی فیش‌ها» tab (with a pending count)
  and approves it (records the payment) or rejects it with a reason. Photos are stored as files, not in the
  database.
- Settlement drive "up to a date": the manager picks the last day to settle (today, yesterday, end of last month
  or any date). Only purchases up to that day must be paid; orders after it never block anyone, so someone who
  has paid can keep ordering.

### Changed
- Settlement drive notifications: only people who owe for the chosen period are notified (with their amount);
  ending a drive no longer sends a notification.
- New navigation: a bottom bar on phones (manager: 5 sections with «بیشتر», colleague: 3) instead of the long
  scrolling top menu; a grouped side rail for the manager on desktop.
- Design system across the whole app: one type scale, spacing scale, icon sizes, radius and colour tokens,
  consistent buttons, cards, lists, chips and banners, and full right-to-left layout with logical CSS properties.

### Security
- Cross-site request forgery: every state-changing API call must carry the app's `X-Buffet` header and come from
  the same origin (other apps on the same host or sibling subdomains can no longer act for a signed-in user).
- Security headers on every response: strict Content-Security-Policy (the theme script moved to `js/theme.js`),
  no framing, `nosniff`, `Referrer-Policy`, `Permissions-Policy`, COOP/CORP; HSTS and HTTPS redirect with the new
  `Security:RequireHttps` setting.
- Receipts: the whole image structure is checked (dimensions, end marker), the same photo can't be submitted twice,
  same-amount receipts within a week are flagged for the manager, photos are served with `CSP: sandbox`, uploads
  are capped at 3 MB before they are read.
- Approving a receipt and accepting/editing/undoing a request are atomic: a double click or two devices can no
  longer record a payment or orders twice.
- Manager sign-in: 5 wrong passwords lock the account for 15 minutes; unknown usernames take as long as wrong
  passwords; PBKDF2 raised to 600,000 iterations (upgraded at the next sign-in); new passwords need 8 characters;
  changing the password signs out every other device.
- Colleague sign-in stays national-ID only; 10 wrong IDs lock that device for 30 minutes.
- New append-only security log (Settings → «رویدادهای امنیتی»): sign-ins (and failures), password changes,
  manager accounts, bank cards, prices, national IDs, imports. Database triggers refuse UPDATE and DELETE.
- Push subscriptions only to real browser push services, at most 10 devices per account, only the owner can
  remove one, no redirects, endpoint URLs no longer logged (no SSRF through the notification endpoint).
- Limits: request bodies 6 MB, payments and prices at most 1,000,000,000, manager orders at most 30 lines,
  spreadsheet XML capped while it is read.
- Cookie keys are encrypted with Windows DPAPI; first-run setup can't create two managers at once.

## [1.3.0] - 2026-11-12

### Added
- Debt per card: a menu category can be tied to a bank card; balances are shown split by card (plus "other" for
  categories without a card) on the account and payments pages. Payments can be recorded to a card; a payment
  without a card pays off card debts in card order.
- The manager can edit a pending request (change counts, remove or add items) before accepting it; colleagues
  see that it was changed.
- Undo for handled requests: an accepted request goes back to pending and the orders it created are voided with
  a reason (blocked if the account was settled after it); a rejected one simply goes back to pending.
- Settlement drive: "Start settlement" notifies every colleague; until "End settlement", anyone with an open
  debt cannot send requests, free items included (enforced by the server). The manager sees who still owes.

### Changed
- Payments page: searchable one-tap person picker with balances, balance split by card with "pay this card"
  buttons, and a card choice on each payment.

## [1.2.0] - 2026-11-09

### Added
- Menu categories are now managed by the pantry manager (the four former defaults and any category already in
  use are carried over). A category can have opening hours: colleagues can only request from it in that window,
  which the server enforces. Categories are ordered with up/down buttons.
- Staff groups: define groups on the people page and put each person in one (or none). A menu category can be
  limited to one group; without a group it is for everyone. The manager's order screen only offers the
  categories of the selected person's group (opening hours are shown there but not enforced, for paper lists).
- Excel import: an unknown category creates it; the people import has an optional staff group column.

### Changed
- Request lines show a large count badge per item (instead of "2 × coffee"), and the note is highlighted.
- Notification texts say "۲ عدد قهوه", which reads correctly in right-to-left notifications.

## [1.1.0] - 2026-10-31

### Added
- Bank cards: the pantry manager defines titled card numbers in Settings; colleagues see them under their
  balance on the account page and copy a number with one tap. Numbers are checked with the Luhn digit
  (with a confirm-to-keep for unusual numbers).
- "Clear" button on the request page and on the manager's order screen that empties the selected items and
  the note in one tap.

## [1.0.0] - 2026-10-28

First public release.

### For colleagues
- Sign in with the Iranian national ID (check digit validated). Sessions stay signed in on the device.
- Price list with current prices; free items marked as such.
- Send requests to the pantry with a note; up to 3 pending at a time; cancel until handled.
- "Nudge" button to ring the pantry manager again (2 nudges per request, 2 minutes apart).
- Notifications when a request is accepted ("seen, ready in a few minutes") or rejected (with the reason),
  plus an on-screen message and sound while the app is open.
- Own orders, payments, settlements and balance, by period.

### For the pantry manager
- Fast order entry for any colleague, on phone or desktop.
- Back-dated order entry (up to 60 days) for orders written on paper; the real entry time is kept.
- Request inbox with Pending / Handled tabs; accept turns a request into orders at current prices,
  reject requires a reason.
- Web Push notifications for new requests and nudges, with a distinctive chime and vibration in the open app.
- Payments, balances, and "settle up to a date".
- Reports by today, yesterday, this week, this month, last month or all time.
- Excel (.xlsx) / CSV import of items and people with column mapping, preview, de-duplication, price updates
  and a list of invalid national IDs.
- Multiple manager accounts, password change, light and dark themes.

### Platform
- ASP.NET Core 10 + EF Core / SQLite, migrations applied automatically at startup.
- Installable PWA (Persian, RTL, Jalali dates), bundled Vazirmatn font, works offline for the app shell.
- Self-contained Windows build; Windows service scripts and IIS `web.config` included.
- `tools/new-certificate.ps1` to create a private CA and HTTPS certificate for the office network.

[1.8.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.8.0
[1.7.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.7.0
[1.6.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.6.0
[1.5.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.5.0
[1.4.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.4.0
[1.3.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.3.0
[1.2.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.2.0
[1.1.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.1.0
[1.0.0]: https://github.com/Mohamadkhadem/OfficeBuffet/releases/tag/v1.0.0
