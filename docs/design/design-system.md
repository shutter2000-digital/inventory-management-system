# IMS design system

The canonical theme is the project-owner preset `b7C9wSgHS`. Its Radix components live in `frontend/src/components/ui/`. The theme and semantic tokens live in `frontend/src/index.css`. [Frontend guide](../../frontend/README.md)

| Preset setting | Resolved value |
|---|---|
| CLI and framework | shadcn **4.23.1**, Vite **8.4.0** |
| Component base and style | Radix **1.8.1**, Lyra (`radix-lyra`) |
| Base, theme and chart palette | Mist |
| Body and heading fonts | Noto Sans Variable **5.3.0**, heading inherits; bundled WOFF2 with system fallback |
| Icons | Lucide React **1.84.0** |
| Radius | Preset default, `0.625rem` base token, Lyra’s square form controls and cards |
| Menu | Default translucent color, subtle accent |
| Auth compositions | `login-04` and `signup-04`, with the latter used for changing passwords |

Use the pinned CLI from `frontend/`. To review the preset or a component first, run `pnpm exec shadcn preset decode b7C9wSgHS --json` or `pnpm exec shadcn add <component> --dry-run`. A full preset apply can replace customized components. Review it in an isolated copy before migrating replacements. [Official shadcn CLI](https://ui.shadcn.com/docs/cli)

## Visual and interaction patterns

- Use the semantic background, foreground, card, muted, primary, destructive, border and sidebar tokens. The light Mist palette is the application baseline. Keep dark variables available for a future reviewed theme switch.
- Use `success` for confirmation, `warning` for low stock and pending approval, and `info` or muted styling for explanatory states. Use a text label alongside color or an icon. Use a distinct label for a pending opening baseline and a confirmed zero quantity.
- The darker Mist supporting text, input border and focus ring improve contrast over the preset surfaces. Keyboard focus uses an outline. Reduced-motion preferences suppress ornamental motion. Keep descriptive text, error associations and accessible names on icon buttons.
- Use 24 px page titles, 16 px section titles, 14 px body text and 12 px supporting labels where suitable. Use tabular numerals for numeric table columns. Build spacing in 4 px increments. Prefer 16 px internal panel spacing and 24 px gaps between sections.
- Use one primary action for the page or form. Use outline for secondary and cancel actions, ghost for low-emphasis controls, and AlertDialog for consequential confirmation. Give the dialog a title, clear consequences and a safe cancel action. Preserve Escape and focus restoration.
- Use `PageContainer` in the shell, `PageHeader` once per page, `SectionHeader` for panels, and shadcn Cards. Put related filters and actions above a Table. Use visible search and filter labels, server pagination, stable sorting and scoped total counts. Keep the Table’s scroll wrapper on narrow screens.
- Use `FieldGroup`, `FieldLabel`, `FieldDescription` and `FieldError`. Associate labels and errors with their inputs, mark required inputs, disable duplicate submissions and keep operational errors inline. Use Sonner only as supplemental feedback.
- Use a 240 px desktop sidebar with icon rail and a mobile sheet under 768 px. Keep the header compact and show the current page in breadcrumbs. In the rail, retain accessible names and tooltips. Keep the desktop photo panel hidden below 768 px and leave a solid fallback when the image is unavailable.
- Use `LoadingState`, `EmptyState`, `ErrorState` and the access-denied route state for explicit feedback. For an uncertain mutation, retain the operation identity and explain how to check its result. Use text and focus to communicate status changes.

The photo in `frontend/src/features/auth/assets/warehouse.jpg` is a locally stored, resized Pexels stock photo by **imeenhae**. It depicts a warehouse aisle. Company logo, imagery and brand approval remain open. [Photo source](https://www.pexels.com/photo/photo-of-warehouse-4277794/) · [Pexels License](https://www.pexels.com/license/)

### Operational review and output

Use readable narrow layouts for Director approval on mobile, with signed count-sheet evidence, actor, units and decision state in reading order. Test keyboard/focus and touch. Protect prior account forms and data when the shared workstation changes user. When approved, format issue slips and job summaries for print with authorized references, units and readable lines. Reuse the scoped server data and review the approved output priorities in [Q-09 and Q-10](../requirements/company-validation.md#q-09--operational-reports-and-thresholds).

## Compose a feature page

Use the same page structure for inventory balances, supplier listings and jobs. Pick each feature’s permission expression, API contract, filter and table columns from its own reviewed specification. The shell already supplies the page container.

```tsx
<PageHeader title="Stock balances" description="Available inventory by material."
  actions={<Button variant="outline" onClick={refresh}>Refresh</Button>} />
<Card>
  <CardHeader><SectionHeader title="Materials" description="Filter by material code or name." /></CardHeader>
  <CardContent className="space-y-4">
    <Field className="max-w-xs">
      <FieldLabel htmlFor="material-search">Search materials</FieldLabel>
      <Input id="material-search" type="search" value={search} onChange={updateSearch} />
    </Field>
    {/* The feature owns the Table columns, server query and Pagination controls. */}
  </CardContent>
</Card>
```

Use supplier name/code filters for suppliers and authorized status filters for jobs. Reuse the layout, status and feedback components across features while keeping feature-specific fields and access rules in their modules.

The Materials, Categories and units, and Suppliers pages show the Lyra components in use. Server-paged lists use Table, Input, Select and Pagination. Category and unit pickers combine Popover with labelled search and paged results. Forms use Field, Input, Textarea and Alert. Categories and Units use Tabs. Archive uses AlertDialog with a required reason and Escape returns focus to the triggering button. An uncertain write uses an inline Alert with the operation ID and available recovery actions. [Catalogue route and component guide](../../frontend/README.md#materials-categories-units-and-suppliers)

Open authenticated `/app/design-system` under Vite for live synthetic examples of typography, fields, buttons, cards, alerts, status, tables, pagination, loading, empty states and confirmation. Production route registration omits the example surface. The Playwright workflow retains representative auth screens under the `ims-010-visual-review` artifact.
