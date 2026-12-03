# CI workflows

The foundation workflow verifies pull requests targeting `dev` or `main` and pushes to those branches. It runs the backend and frontend checks and a Playwright smoke test against a disposable full-stack environment. [Equivalent local commands](../../README.md#checks)
