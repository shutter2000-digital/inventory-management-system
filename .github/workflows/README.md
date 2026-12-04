# CI workflows

The foundation workflow verifies pull requests targeting `dev` or `main` and pushes to those branches. The backend job reuses its locked Release build and installs the frozen generator dependencies, then runs `node frontend/scripts/generate-api.mjs --check --no-build`. The check compares the OpenAPI artifact and generated file contents and detects missing and extra files. [Equivalent local commands](../../README.md#checks)

The browser job builds the standard Compose images and runs the signed-out SPA smoke and the generated auth contract tests. It then starts a fresh disposable database for the staff UI tests. The UI suite exercises sign-in, password rotation, scoped navigation, logout, revoked sessions, catalogue creation and revision, archive, restricted views and a committed response lost in transit. The workflow uploads the synthetic screenshots as `ims-010-visual-review` and `ims-013-visual-review`. Authentication tracing stays disabled.

## Reproduce browser checks locally

```sh
pnpm --dir frontend install --frozen-lockfile
pnpm --dir tests/e2e install --frozen-lockfile
pnpm --dir tests/e2e exec playwright install --only-shell chromium
pnpm --dir tests/e2e test
```

The smoke command can start its own loopback API and Vite. Set `IMS_E2E_BASE_URL` to a synthetic same-origin loopback stack to run against Compose. For each real-auth suite, start a fresh disposable stack, explicitly migrate it, and run the existing bootstrap command using the synthetic username `ims-e2e-admin` and a generated temporary password. Supply that username and password through `IMS_E2E_AUTH_USERNAME` and `IMS_E2E_AUTH_PASSWORD`. [Isolated stack](../../infra/README.md) · [Bootstrap command](../../backend/README.md#provision-the-first-administrator)

- Run `pnpm --dir tests/e2e test:auth-contract` against the first stack.
- For the UI suite, set the fresh disposable database name to `ims_e2e_ui` and bootstrap again. Pipe `tests/e2e/fixtures/staff-roles.sql` into `docker compose … exec -T postgres psql -qX -U ims_admin -d ims_e2e_ui` using that same disposable Compose project. Run `pnpm --dir tests/e2e test:auth-ui`.

Open `tests/e2e/test-results/ims-010-visual/` and `tests/e2e/test-results/ims-013-visual/` after the UI suite. Inspect images at desktop, tablet and mobile widths and review keyboard behavior in the browser run. Remove the disposable services and their volumes through the same Compose project. [CI provisioning and cleanup commands](ci.yaml)
