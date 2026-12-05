# ADR-008 — Radix shadcn/ui and semantic theme

**Status** — Historical foundation palette. [ADR-013](013-staff-frontend.md) records the current Radix preset and authentication layout.

Use the shadcn/ui Nova preset with Radix UI primitives, Lucide icons and Tailwind CSS through the supported Vite integration. Commit generated component source under `frontend/src/components/ui/` with the preset in `frontend/components.json` and exact tool and dependency versions in the frontend manifest and pnpm lockfile.

The initial desktop-first shell uses light neutral surfaces, navy primary controls and explicit status text. Color and spacing use semantic tokens. The only navigation destination is the foundation screen. The [UI design](../design/ui-ux-design.md) defines the later permission-driven navigation and screen patterns. Company branding, language and staff acceptance remain open under UX-D04.
